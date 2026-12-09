using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Tests;

public sealed class DirectoryTreeTests
{
    [Fact]
    public void DeleteInstall_RemovesReadOnlyFilesButNotLinkTargets()
    {
        using var temp = new TempDir();
        var install = Directory.CreateDirectory(temp.Combine("ides", "1.0")).FullName;
        var readOnly = Path.Combine(install, "locked.txt");
        File.WriteAllText(readOnly, "x");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var outside = Directory.CreateDirectory(temp.Combine("outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(install, "link"), outside);
        }

        DirectoryTree.DeleteInstall(install);

        Assert.False(Directory.Exists(install));
        Assert.Empty(Directory.GetDirectories(temp.Combine("ides")));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    [Fact]
    public void DeleteInstall_RemovesTheContentOfReadOnlyDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("a read-only directory does not protect its entries on Windows");
            return;
        }

        using var temp = new TempDir();
        var install = Directory.CreateDirectory(temp.Combine("sdks", "1.0.0")).FullName;
        var locked = Directory.CreateDirectory(Path.Combine(install, "locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "file.txt"), "x");
        const UnixFileMode ReadAndList = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        File.SetUnixFileMode(locked, ReadAndList);
        try
        {
            DirectoryTree.DeleteInstall(install);

            Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Combine("sdks")));
        }
        finally
        {
            // Let the temp dir cleanup in, should the delete have failed.
            foreach (var dir in Directory.EnumerateDirectories(temp.Path, "*", SearchOption.AllDirectories))
            {
                File.SetUnixFileMode(dir, ReadAndList | UnixFileMode.UserWrite);
            }
        }
    }

    [Fact]
    public void SweepLeftovers_RemovesOnlyOldInterruptedOperations()
    {
        using var temp = new TempDir();
        var oldStaging = Directory.CreateDirectory(temp.Combine(".staging-1.0-abc")).FullName;
        Directory.SetLastWriteTimeUtc(oldStaging, DateTime.UtcNow.AddDays(-3));
        var freshStaging = Directory.CreateDirectory(temp.Combine(".staging-2.0-def")).FullName;
        var oldVersion = Directory.CreateDirectory(temp.Combine("0.9")).FullName;
        Directory.SetLastWriteTimeUtc(oldVersion, DateTime.UtcNow.AddDays(-3));

        DirectoryTree.SweepLeftovers(temp.Path, TimeSpan.FromDays(1));

        Assert.False(Directory.Exists(oldStaging));
        Assert.True(Directory.Exists(freshStaging));
        Assert.True(Directory.Exists(oldVersion));
    }
}
