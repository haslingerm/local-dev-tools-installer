using System.Globalization;

namespace DevToolsManager.Core.Util;

/// <summary>
///     Orders version strings such as <c>11.0.100</c>, <c>11.0.100-rc.2.25502.107</c> or
///     <c>2026.1.1</c>. The numeric core is compared component by component (missing
///     components count as 0); a release sorts above its own prereleases; prerelease
///     identifiers follow SemVer 2 precedence. Build metadata (<c>+...</c>) is ignored.
/// </summary>
public sealed class VersionComparer : IComparer<string?>
{
    public static VersionComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var (xCore, xPre) = Split(x);
        var (yCore, yPre) = Split(y);

        var core = CompareCore(xCore, yCore);
        if (core != 0)
        {
            return core;
        }

        if (xPre.Length == 0)
        {
            return yPre.Length == 0 ? 0 : 1;
        }

        return yPre.Length == 0 ? -1 : ComparePrerelease(xPre, yPre);
    }

    private static (string Core, string Prerelease) Split(string version)
    {
        var plus = version.IndexOf('+');
        if (plus >= 0)
        {
            version = version[..plus];
        }

        var dash = version.IndexOf('-');

        return dash < 0 ? (version, "") : (version[..dash], version[(dash + 1)..]);
    }

    private static int CompareCore(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        var length = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < length; i++)
        {
            var na = i < pa.Length ? ParseNumber(pa[i]) : 0;
            var nb = i < pb.Length ? ParseNumber(pb[i]) : 0;
            var c = na.CompareTo(nb);
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    private static int ComparePrerelease(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        var length = Math.Min(pa.Length, pb.Length);
        for (var i = 0; i < length; i++)
        {
            var aNumeric = long.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out var na);
            var bNumeric = long.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nb);

            var c = (aNumeric, bNumeric) switch
            {
                (true, true) => na.CompareTo(nb),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(pa[i], pb[i])
            };
            if (c != 0)
            {
                return c;
            }
        }

        return pa.Length.CompareTo(pb.Length);
    }

    private static long ParseNumber(string part) =>
        long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
}
