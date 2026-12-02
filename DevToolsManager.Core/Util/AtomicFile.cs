namespace DevToolsManager.Core.Util;

/// <summary>
///     Write-to-temp-then-rename file writes, so concurrent readers never observe a half-written
///     file and concurrent writers never collide on the same open handle.
/// </summary>
public static class AtomicFile
{
    public static async Task WriteAllTextAsync(string path, string content, CancellationToken ct = default)
    {
        var tmp = TempPathFor(path);
        try
        {
            await File.WriteAllTextAsync(tmp, content, ct);
            CopyUnixMode(path, tmp);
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
