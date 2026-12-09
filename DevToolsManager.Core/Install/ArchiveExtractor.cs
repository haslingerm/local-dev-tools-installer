using System.Formats.Tar;
using System.IO.Compression;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Install;

/// <summary>
/// Limits for extracting an archive that was not verified against a published checksum. Links in
/// such a tarball are allowed only when they stay inside the destination (Node.js archives need
/// them: bin/npm, bin/npx), and nothing is ever written through a link.
/// </summary>
public sealed record ArchiveExtractionLimits(
    long MaxTotalUncompressedBytes = 5L * 1024 * 1024 * 1024,
    long MaxFileBytes = 1L * 1024 * 1024 * 1024,
    int MaxEntries = 200_000);

public static class ArchiveExtractor
{
    public static async Task ExtractAsync(
        string archivePath,
        string destinationDir,
        ArchiveExtractionLimits? limits = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationDir);
        var fullDest = Path.GetFullPath(destinationDir);

        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await ExtractZipAsync(archivePath, fullDest, limits, ct);
        }
        else if (archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            await ExtractTarGzAsync(archivePath, fullDest, limits, ct);
        }
        else
        {
            throw new NotSupportedException($"Unknown archive format: {archivePath}");
        }

        if (OperatingSystem.IsLinux())
        {
            var dotnetExe = Path.Combine(fullDest, "dotnet");
            if (File.Exists(dotnetExe))
            {
                try
                {
                    var mode = File.GetUnixFileMode(dotnetExe);
                    File.SetUnixFileMode(dotnetExe,
                        mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }
                catch
                {
                    // best-effort
                }
            }
        }
    }

    private static readonly ArchiveExtractionLimits Unlimited = new(long.MaxValue, long.MaxValue, int.MaxValue);

    private static Task ExtractZipAsync(string path, string dest, ArchiveExtractionLimits? limits, CancellationToken ct)
    {
        // Verified archives too go entry by entry (with the path checks), so that cancelling
        // stops a long extraction.
        limits ??= Unlimited;

        using var archive = ZipFile.OpenRead(path);
        long totalBytes = 0;
        var entries = 0;
        var rootWithSep = dest.EndsWith(Path.DirectorySeparatorChar) ? dest : dest + Path.DirectorySeparatorChar;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            entries++;
            if (entries > limits.MaxEntries)
            {
                throw new InvalidDataException($"Archive exceeds entry limit ({limits.MaxEntries}).");
            }

            if (entry.Length > limits.MaxFileBytes)
            {
                throw new InvalidDataException(
                    $"Archive entry '{entry.FullName}' exceeds per-file limit ({limits.MaxFileBytes} bytes).");
            }

            totalBytes += entry.Length;
            if (totalBytes > limits.MaxTotalUncompressedBytes)
            {
                throw new InvalidDataException(
                    $"Archive total uncompressed size exceeds limit ({limits.MaxTotalUncompressedBytes} bytes).");
            }

            var name = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.Split('/').Any(p => p == ".."))
            {
                throw new InvalidDataException($"Archive entry rejects suspicious path: '{entry.FullName}'.");
            }

            var fullTarget = Path.GetFullPath(Path.Combine(dest, name));
            if (!fullTarget.StartsWith(rootWithSep, StringComparison.Ordinal) &&
                !string.Equals(fullTarget, dest, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Archive entry resolves outside destination: '{entry.FullName}'.");
            }

            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(fullTarget);
                continue;
            }

            var dir = Path.GetDirectoryName(fullTarget);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            entry.ExtractToFile(fullTarget, overwrite: true);
        }

        return Task.CompletedTask;
    }

    private static async Task ExtractTarGzAsync(string path, string dest, ArchiveExtractionLimits? limits, CancellationToken ct)
    {
        await using var fileStream = File.OpenRead(path);
        await using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);

        if (limits is null)
        {
            await TarFile.ExtractToDirectoryAsync(gzipStream, dest, overwriteFiles: true, cancellationToken: ct);
            return;
        }

        await using var tarReader = new TarReader(gzipStream, leaveOpen: true);
        long totalBytes = 0;
        var entries = 0;
        var rootWithSep = dest.EndsWith(Path.DirectorySeparatorChar) ? dest : dest + Path.DirectorySeparatorChar;

        TarEntry? entry;
        while ((entry = await tarReader.GetNextEntryAsync(copyData: false, ct)) is not null)
        {
            ct.ThrowIfCancellationRequested();
            entries++;
            if (entries > limits.MaxEntries)
            {
                throw new InvalidDataException($"Archive exceeds entry limit ({limits.MaxEntries}).");
            }

            var name = entry.Name.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.Split('/').Any(p => p == ".."))
            {
                throw new InvalidDataException($"Archive entry rejects suspicious path: '{entry.Name}'.");
            }

            var fullTarget = Path.GetFullPath(Path.Combine(dest, name));
            if (!fullTarget.StartsWith(rootWithSep, StringComparison.Ordinal) &&
                !string.Equals(fullTarget, dest, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Archive entry resolves outside destination: '{entry.Name}'.");
            }

            // Never create anything below a link an earlier entry made: a link to "." or ".." plus
            // a relative path through it would land outside the destination.
            RequireNoLinkInPath(dest, fullTarget, entry.Name);

            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                case TarEntryType.DirectoryList:
                    Directory.CreateDirectory(fullTarget);
                    break;

                case TarEntryType.RegularFile:
                case TarEntryType.V7RegularFile:
                case TarEntryType.ContiguousFile:
                {
                    if (entry.Length > limits.MaxFileBytes)
                    {
                        throw new InvalidDataException(
                            $"Archive entry '{entry.Name}' exceeds per-file limit ({limits.MaxFileBytes} bytes).");
                    }

                    totalBytes += entry.Length;
                    if (totalBytes > limits.MaxTotalUncompressedBytes)
                    {
                        throw new InvalidDataException(
                            $"Archive total uncompressed size exceeds limit ({limits.MaxTotalUncompressedBytes} bytes).");
                    }

                    var dir = Path.GetDirectoryName(fullTarget);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    // Replace (not write through) a link of the same name.
                    RemoveIfLink(fullTarget);
                    await entry.ExtractToFileAsync(fullTarget, overwrite: true, ct);
                    break;
                }

                case TarEntryType.SymbolicLink:
                {
                    // Relative to the link's directory; it must resolve inside the destination.
                    var linkName = entry.LinkName.Replace('\\', '/');
                    var linkDir = Path.GetDirectoryName(fullTarget) ?? dest;
                    var resolved = Path.GetFullPath(Path.Combine(linkDir, linkName));
                    if (Path.IsPathRooted(linkName) || !IsInside(resolved, dest, rootWithSep))
                    {
                        throw new InvalidDataException(
                            $"Archive link points outside the destination: '{entry.Name}' -> '{entry.LinkName}'.");
                    }

                    Directory.CreateDirectory(linkDir);
                    RemoveIfLink(fullTarget);
                    if (File.Exists(fullTarget))
                    {
                        File.Delete(fullTarget);
                    }
                    File.CreateSymbolicLink(fullTarget, linkName);
                    break;
                }

                case TarEntryType.HardLink:
                {
                    // Names another entry of the archive (relative to its root): copied.
                    var source = Path.GetFullPath(Path.Combine(dest, entry.LinkName.Replace('\\', '/')));
                    if (!IsInside(source, dest, rootWithSep) || FileSystemLinks.IsLink(source) || !File.Exists(source))
                    {
                        throw new InvalidDataException(
                            $"Archive hard link does not name an extracted file: '{entry.Name}' -> '{entry.LinkName}'.");
                    }

                    RequireNoLinkInPath(dest, source, entry.LinkName);
                    Directory.CreateDirectory(Path.GetDirectoryName(fullTarget) ?? dest);
                    RemoveIfLink(fullTarget);
                    File.Copy(source, fullTarget, true);
                    break;
                }

                default:
                    // skip block/char devices, fifos, etc.
                    break;
            }
        }
    }

    private static bool IsInside(string fullPath, string dest, string rootWithSep) =>
        fullPath.StartsWith(rootWithSep, StringComparison.Ordinal) || string.Equals(fullPath, dest, StringComparison.Ordinal);

    /// <summary>Throws if a directory between <paramref name="dest" /> and <paramref name="fullTarget" /> is a link.</summary>
    private static void RequireNoLinkInPath(string dest, string fullTarget, string entryName)
    {
        var current = Path.GetDirectoryName(fullTarget);
        while (current is not null && current.Length > dest.Length)
        {
            if (FileSystemLinks.IsLink(current))
            {
                throw new InvalidDataException($"Archive entry '{entryName}' would be written through a link.");
            }

            current = Path.GetDirectoryName(current);
        }
    }

    private static void RemoveIfLink(string path)
    {
        if (FileSystemLinks.IsLink(path))
        {
            File.Delete(path);
        }
    }
}
