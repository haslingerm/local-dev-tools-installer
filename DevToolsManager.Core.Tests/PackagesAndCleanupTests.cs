using DevToolsManager.Core.Packages;
using DevToolsManager.Core.Platform;

namespace DevToolsManager.Core.Tests;

public sealed class PackagesAndCleanupTests
{
    private static readonly string[] Versions = ["8.0.1", "9.0.0", "9.0.23", "10.0.0-rc.1", "10.0.0-rc.2", "9.1.0-preview.1"];

    [Theory]
    [InlineData("latest", "9.0.23")]
    [InlineData("9", "9.0.23")]
    [InlineData("9.0", "9.0.23")]
    [InlineData("8.0.1", "8.0.1")]
    [InlineData("10.0.0-rc.1", "10.0.0-rc.1")]
    [InlineData("10", null)]
    [InlineData("7", null)]
    public void DotnetTool_PickVersion_PrefersStableAndExactMatches(string spec, string? expected) =>
        Assert.Equal(expected, DotnetToolPackages.PickVersion(Versions, spec));

    [Fact]
    public void RemoveRcBlocks_RemovesMainAndKeyedBlocksOnly()
    {
        const string text = """
            # user stuff
            export EDITOR=vim

            # >>> dev-tools-manager >>>
            export DOTNET_ROOT='/x/active'
            # <<< dev-tools-manager <<<

            # >>> dev-tools-manager:npm-global >>>
            case ":$PATH:" in *:'/x/npm-global/bin':*) ;; *) export PATH='/x/npm-global/bin':$PATH ;; esac
            # <<< dev-tools-manager:npm-global <<<
            alias ll='ls -l'

            """;

        // Both line endings (the test source itself is checked out with CRLF on Windows).
        foreach (var variant in new[] { text.ReplaceLineEndings("\n"), text.ReplaceLineEndings("\r\n") })
        {
            var cleaned = RcFileBlocks.Remove(variant);

            Assert.DoesNotContain("dev-tools-manager", cleaned, StringComparison.Ordinal);
            Assert.Contains("export EDITOR=vim", cleaned, StringComparison.Ordinal);
            Assert.Contains("alias ll='ls -l'", cleaned, StringComparison.Ordinal);
        }
    }
}
