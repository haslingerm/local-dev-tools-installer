using System.Runtime.InteropServices;

namespace DevToolsManager.Core.Util;

/// <summary>
///     Helpers for the symlinks (Linux) and junctions (Windows) used as "active" pointers.
///     <see cref="File.Exists" /> and <see cref="Directory.Exists" /> both follow links, so they
///     report <c>false</c> for a dangling link — which then makes link creation fail with
///     "file exists". These helpers look at the link itself.
/// </summary>
public static partial class FileSystemLinks
{
    /// <summary>True if anything — file, directory or (possibly dangling) link — exists at <paramref name="path" />.</summary>
    public static bool EntryExists(string path) =>
        IsLink(path) || File.Exists(path) || Directory.Exists(path);

    public static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Removes the link at <paramref name="path" /> (never its target). A stray regular file or an
    ///     empty directory at that location is removed as well; a non-empty real directory is refused.
    ///     Missing entries are ignored.
    /// </summary>
    public static void RemoveLink(string path)
    {
        if (IsLink(path))
        {
            // Windows: junctions / directory symlinks carry the Directory attribute (the attribute of
            // the reparse point itself, not of the target) and must be removed with RemoveDirectory.
            // Unix: unlink() removes a symlink regardless of what it points to.
            if (OperatingSystem.IsWindows() && (File.GetAttributes(path) & FileAttributes.Directory) != 0)
            {
                Directory.Delete(path, false);
            }
            else
            {
                File.Delete(path);
            }

            return;
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                throw new IOException($"'{path}' is a real, non-empty directory, not a link; refusing to delete it.");
            }

            Directory.Delete(path, false);
        }
    }

    /// <summary>
    ///     Points the symlink at <paramref name="linkPath" /> to <paramref name="targetPath" />. On Unix
    ///     the new link is created next to it and renamed over the old one, which is atomic: there is
    ///     no moment without a link (a terminal starting then would miss <c>dotnet</c> on PATH), and an
    ///     interruption leaves the old link, never none. Elsewhere, or when the rename is refused (a
    ///     real directory in the way), the old link is removed and a new one created.
    /// </summary>
    public static void ReplaceSymbolicLink(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(linkPath))!;
            var tmp = Path.Combine(dir, $".{Path.GetFileName(linkPath)}.{Guid.NewGuid():N}.tmp");
            File.CreateSymbolicLink(tmp, targetPath);
            if (Rename(tmp, linkPath) == 0)
            {
                return;
            }

            File.Delete(tmp);
        }

        RemoveLink(linkPath); // also handles a dangling link
        File.CreateSymbolicLink(linkPath, targetPath);
    }

    [LibraryImport("libc", EntryPoint = "rename", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    internal static partial int Rename(string oldPath, string newPath);
}
