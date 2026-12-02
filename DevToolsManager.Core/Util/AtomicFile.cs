namespace DevToolsManager.Core.Util;

/// <summary>
///     Write-to-temp-then-rename file writes, so concurrent readers never observe a half-written
///     file and concurrent writers never collide on the same open handle.
/// </summary>
public static class AtomicFile
{
    /// <param name="unixCreateMode">
    /// When set (Linux), the temp file is created with exactly this mode before any content is
    /// written, and the final file keeps it — for secrets that must never be readable by others,
    /// not even briefly.
    /// </param>
    public static async Task WriteAllTextAsync(
        string path, string content, CancellationToken ct = default, UnixFileMode? unixCreateMode = null)
    {
        var tmp = TempPathFor(path);
        try
        {
            if (unixCreateMode is { } mode && !OperatingSystem.IsWindows())
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    UnixCreateMode = mode,
                };
                await using (var stream = new FileStream(tmp, options))
                await using (var writer = new StreamWriter(stream))
                {
                    await writer.WriteAsync(content.AsMemory(), ct);
                }

                // CreateNew applies the umask; set the exact mode explicitly (still before the rename).
                File.SetUnixFileMode(tmp, mode);
            }
            else
            {
                await File.WriteAllTextAsync(tmp, content, ct);
                CopyUnixMode(path, tmp);
            }

            File.Move(tmp, path, true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    public static void WriteAllText(string path, string content)
    {
        var tmp = TempPathFor(path);
        try
        {
            File.WriteAllText(tmp, content);
            CopyUnixMode(path, tmp);
            File.Move(tmp, path, true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static string TempPathFor(string path) => $"{path}.{Guid.NewGuid():N}.tmp";

    /// <summary>Keeps e.g. a 0600 rc file at 0600 instead of resetting it to the umask default.</summary>
    private static void CopyUnixMode(string original, string replacement)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(original))
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(replacement, File.GetUnixFileMode(original));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort: the content matters more than the mode
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup of the temp file
        }
    }
}
