using DevToolsManager.Core.Install;

namespace DevToolsManager.Core.Tests;

/// <summary>The checks that an extracted install is the version that was asked for.</summary>
public sealed class SmokeTestTests
{
    [Theory]
    [InlineData("Version:   11.0.100\n", "11.0.100", true)]
    [InlineData("  11.0.100 [/home/u/.local/share/dtm/sdks/11.0.100/sdk]", "11.0.100", true)]
    [InlineData("Version:   11.0.100\n", "11.0.10", false)]
    [InlineData("Version:   11.0.100-rc.1.25\n", "11.0.100", false)]
    [InlineData("Version:   11.0.100-rc.1.25\n", "11.0.100-rc.1.25", true)]
    public void Sdk_MatchesWholeVersionsOnly(string output, string version, bool expected) =>
        Assert.Equal(expected, SdkSmokeTest.ContainsVersion(output, version));

    [Theory]
    [InlineData("RD-261.23567.144", "261.23567.144", true)]
    [InlineData("261.23567.144", "261.23567.144", true)]
    [InlineData("RD-261.23567.144", "261.23567.14", false)]
    [InlineData("RD-261.23567.1440", "261.23567.144", false)]
    [InlineData("RD-261.23567.144", "", true)]
    public void JetBrains_MatchesTheExactBuild(string actual, string expected, bool matches) =>
        Assert.Equal(matches, IdeSmokeTest.MatchesBuild(actual, expected));
}
