using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Tests;

public sealed class FileSystemLinksTests
{
    [Fact]
    public void RemoveLink_RemovesDanglingLinkSoItCanBeRecreated()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating symlinks needs developer mode on Windows");
        using var temp = new TempDir();
        var target = Directory.CreateDirectory(temp.Combine("target")).FullName;
        var link = temp.Combine("active");
        Directory.CreateSymbolicLink(link, target);
        Directory.Delete(target);

        Assert.False(Directory.Exists(link));
        Assert.True(FileSystemLinks.EntryExists(link));

        FileSystemLinks.RemoveLink(link);
        Directory.CreateSymbolicLink(link, temp.Path);

        Assert.True(FileSystemLinks.IsLink(link));
    }

    [Fact]
    public void RemoveLink_NeverDeletesTheLinkTarget()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating symlinks needs developer mode on Windows");
        using var temp = new TempDir();
        var target = Directory.CreateDirectory(temp.Combine("target")).FullName;
        File.WriteAllText(Path.Combine(target, "keep.txt"), "x");
        var link = temp.Combine("active");
        Directory.CreateSymbolicLink(link, target);

        FileSystemLinks.RemoveLink(link);

        Assert.False(FileSystemLinks.EntryExists(link));
        Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
    }

    [Fact]
    public void RemoveLink_RefusesNonEmptyRealDirectory()
    {
        using var temp = new TempDir();
        var dir = Directory.CreateDirectory(temp.Combine("real")).FullName;
        File.WriteAllText(Path.Combine(dir, "file.txt"), "x");

        Assert.Throws<IOException>(() => FileSystemLinks.RemoveLink(dir));
        Assert.True(File.Exists(Path.Combine(dir, "file.txt")));
    }

    [Fact]
    public void ReplaceSymbolicLink_SwitchesTheTargetAndLeavesNoTempLink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating symlinks needs developer mode on Windows");
        using var temp = new TempDir();
        var a = Directory.CreateDirectory(temp.Combine("a")).FullName;
        var b = Directory.CreateDirectory(temp.Combine("b")).FullName;
        var link = temp.Combine("active");

        FileSystemLinks.ReplaceSymbolicLink(link, a);
        FileSystemLinks.ReplaceSymbolicLink(link, b);

        Assert.Equal(b, new FileInfo(link).LinkTarget);
        Assert.True(Directory.Exists(a));
        // The atomic path itself works (libc resolves), not only the remove-and-create fallback.
        var c = temp.Combine("c-link");
        File.CreateSymbolicLink(c, a);
        Assert.Equal(0, FileSystemLinks.Rename(c, link));
        Assert.Equal(a, new FileInfo(link).LinkTarget);
        Assert.Equal(["a", "active", "b"], Directory.EnumerateFileSystemEntries(temp.Path).Select(Path.GetFileName).Order());
    }
}
