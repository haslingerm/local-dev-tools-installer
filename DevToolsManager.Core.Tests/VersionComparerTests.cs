using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Tests;

public sealed class VersionComparerTests
{
    [Theory]
    [InlineData("11.0.100", "10.0.100")]
    [InlineData("10.0.200", "10.0.105")]
    [InlineData("11.0.100", "11.0.100-rc.2.25502.107")]
    [InlineData("11.0.100-rc.2", "11.0.100-rc.1")]
    [InlineData("11.0.100-rc.1", "11.0.100-preview.7")]
    [InlineData("11.0.100-preview.10", "11.0.100-preview.9")]
    [InlineData("2026.1.1", "2026.1")]
    [InlineData("2026.2", "2026.1.3")]
    [InlineData("1.10.0", "1.9.9")]
    public void Compare_OrdersHigherFirst(string higher, string lower)
    {
        Assert.True(VersionComparer.Instance.Compare(higher, lower) > 0);
        Assert.True(VersionComparer.Instance.Compare(lower, higher) < 0);
    }

    [Theory]
    [InlineData("2026.1", "2026.1.0")]
    [InlineData("11.0.100", "11.0.100+build.5")]
    public void Compare_TreatsEquivalentVersionsAsEqual(string a, string b) =>
        Assert.Equal(0, VersionComparer.Instance.Compare(a, b));
}
