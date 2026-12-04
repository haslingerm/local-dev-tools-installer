using System.Text.RegularExpressions;
using DevToolsManager.Core.Platform;

namespace DevToolsManager.Core.JetBrains;

/// <summary>
/// The JetBrains floating license server the IDEs offer on activation, via the documented
/// <c>JETBRAINS_LICENSE_SERVER</c> variable ("automatic server discovery"): the IDE pre-fills the
/// license server address, the student only clicks <i>Activate</i>. Set at every start of the
/// app and of <c>setup</c> (idempotent), also when nothing else is installed.
/// </summary>
public static partial class JetBrainsLicenseServer
{
    public const string Variable = "JETBRAINS_LICENSE_SERVER";

    public const string Default = "http://ghost.htl-leonding.ac.at:8081";

    /// <summary>Overrides <see cref="Default" />; <c>none</c> (or empty) turns the setting off.</summary>
    public const string OverrideVariable = "DEVTOOLS_MANAGER_JETBRAINS_LICENSE_SERVER";

    // Plain http(s) URLs only: the value is written unquoted to environment.d / sourced by sh.
    [GeneratedRegex(@"^https?://[A-Za-z0-9.-]+(?::\d{1,5})?(?:/[A-Za-z0-9._~/-]*)?$")]
    private static partial Regex UrlRegex();

    public static bool IsValid(string url) => UrlRegex().IsMatch(url);

    /// <summary>The URL to configure, or <c>null</c> when turned off.</summary>
    public static string? Configured()
    {
        var value = Environment.GetEnvironmentVariable(OverrideVariable);
        if (value is null)
        {
            return Default;
        }

        value = value.Trim();

        return value.Length == 0 || value.Equals("none", StringComparison.OrdinalIgnoreCase) || !IsValid(value)
            ? null
            : value;
    }

    /// <summary>Sets the variable for the user; returns the URL, or <c>null</c> if turned off.</summary>
    public static async Task<string?> EnsureAsync(IPlatformIntegration platform, CancellationToken ct = default)
    {
        if (Configured() is not { } url)
        {
            return null;
        }

        await platform.SetUserVariableAsync(Variable, url, ct);

        return url;
    }
}
