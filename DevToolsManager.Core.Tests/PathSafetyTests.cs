using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Tests;

public sealed class PathSafetyTests
{
    [Fact]
    public void PathListContains_MatchesWholeElementsOnly()
    {
        const string PathList = "/usr/bin:/home/u/.local/share/dev-tools-manager/active2:/bin";

        Assert.False(PathSafety.PathListContains(PathList, "/home/u/.local/share/dev-tools-manager/active", ':'));
        Assert.True(PathSafety.PathListContains(PathList, "/usr/bin/", ':'));
        Assert.False(PathSafety.PathListContains(null, "/usr/bin", ':'));
    }

    [Fact]
    public void ResolveRealPath_ResolvesSymlinkedParentDirectories()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink resolution is a no-op on Windows");
        using var temp = new TempDir();
        var real = Directory.CreateDirectory(temp.Combine("real", "share")).FullName;
        Directory.CreateSymbolicLink(temp.Combine("link"), temp.Combine("real"));
        Directory.CreateDirectory(Path.Combine(real, "sdks"));

        var resolved = PathSafety.ResolveRealPath(temp.Combine("link", "share", "sdks"));

        Assert.Equal(PathSafety.ResolveRealPath(Path.Combine(real, "sdks")), resolved);
        Assert.DoesNotContain("/link/", resolved);
    }
}
