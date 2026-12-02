namespace DevToolsManager.Core.Util;

/// <summary>
///     Helpers for the symlinks (Linux) and junctions (Windows) used as "active" pointers.
///     <see cref="File.Exists" /> and <see cref="Directory.Exists" /> both follow links, so they
///     report <c>false</c> for a dangling link — which then makes link creation fail with
///     "file exists". These helpers look at the link itself.
/// </summary>
public static class FileSystemLinks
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
}
