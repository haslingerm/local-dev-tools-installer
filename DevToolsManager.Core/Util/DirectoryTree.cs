namespace DevToolsManager.Core.Util;

/// <summary>Deleting install trees robustly.</summary>
public static class DirectoryTree
{
    /// <summary>
    /// Deletes <paramref name="dir" /> and everything in it without following links (a junction or
    /// symlink inside — e.g. one pointing at a system SDK — is removed, never its target), and clears
    /// read-only attributes first (git objects, npm packages, some archives on Windows), which make
    /// <see cref="Directory.Delete(string, bool)" /> fail. <paramref name="keep" /> names one file
    /// to leave in place (with the directories leading to it).
    /// </summary>
    public static void Delete(string dir, string? keep = null)
    {
        // First: on Unix, removing an entry needs write permission on the directory holding it
        // (tar extraction restores e.g. a 0555 directory mode from the archive).
        ClearReadOnly(dir);
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.TopDirectoryOnly))
        {
            if (FileSystemLinks.IsLink(entry))
            {
                FileSystemLinks.RemoveLink(entry);
            }
            else if (Directory.Exists(entry))
            {
                Delete(entry, keep);
            }
            else if (keep is not null && string.Equals(Path.GetFullPath(entry), Path.GetFullPath(keep), PathSafety.PathComparison))
            {
                continue;
            }
            else
            {
                ClearReadOnly(entry);
                File.Delete(entry);
            }
        }

        if (keep is null || !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
        }
    }

    /// <summary>
    /// Removes an install directory so that it disappears as a whole: it is first renamed to a hidden
    /// sibling (discovery skips dot-directories), then deleted. A failed delete half-way through so
    /// no longer leaves a broken version listed as installed. If the rename itself fails (on Windows:
    /// a file inside is in use) nothing was changed.
    /// </summary>
    public static void DeleteInstall(string installDir)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
        var parent = Path.GetDirectoryName(full) ?? throw new ArgumentException($"'{installDir}' has no parent.", nameof(installDir));
        var doomed = Path.Combine(parent, $".removing-{Path.GetFileName(full)}-{Guid.NewGuid():N}");
        Directory.Move(full, doomed);
        // A moved directory keeps its old timestamp: mark it as fresh, so that a concurrent
        // install's leftover sweep does not delete it under our feet.
        try
        {
            Directory.SetLastWriteTimeUtc(doomed, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only protects against the leftover sweep
        }

        Delete(doomed);
    }

    /// <summary>Best-effort <see cref="Delete" />: a missing directory or a failure is ignored.</summary>
    public static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !FileSystemLinks.IsLink(dir))
            {
                Delete(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup
        }
    }

    /// <summary>
    /// Deletes leftovers of interrupted operations in <paramref name="root" />: hidden staging /
    /// removal directories older than <paramref name="minAge" /> (so a concurrent
    /// operation's directories are left alone). Best-effort.
    /// </summary>
    public static void SweepLeftovers(string root, TimeSpan minAge)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(dir);
                // Not "<ver>.backup-*": after a failed swap and rollback that can be the only copy
                // of the previous install, so it is left for the user to recover or remove.
                var isLeftover = name.StartsWith(".staging-", StringComparison.Ordinal) ||
                                 name.StartsWith(".removing-", StringComparison.Ordinal);
                if (isLeftover && !FileSystemLinks.IsLink(dir) &&
                    DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > minAge)
                {
                    TryDelete(dir);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best-effort
        }
    }

    private static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }
}
