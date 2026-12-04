using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DevToolsManager.Core.Platform;

/// <summary>
/// Generates the Windows terminal hooks that put the managed tools <em>before</em> system-wide
/// installations. Windows builds a process's PATH as machine PATH + user PATH, so a user PATH
/// entry (all a non-admin can write) never beats e.g. <c>C:\Program Files\dotnet</c>. New
/// <c>cmd</c> windows run the per-user <c>AutoRun</c> command and new PowerShell windows run the
/// user's profile; both prepend the managed directories there.
/// Pure string functions (no registry or file access), so they are tested on every OS.
/// </summary>
public static class ShellHookScripts
{
    /// <summary>Set by the cmd hook to a fingerprint of what it applied, so nested cmd windows skip it.</summary>
    public const string CmdMarkerVariable = "DEVTOOLS_MANAGER_ENV";

    public const string ProfileMarkerStart = "# >>> dev-tools-manager >>>";
    public const string ProfileMarkerEnd = "# <<< dev-tools-manager <<<";

    private const string CmdSegmentStart = "if exist \"";

    /// <summary>Characters cmd would interpret even inside quotes (or that end the quoting).</summary>
    private static readonly char[] CmdUnsafeChars = ['%', '"', '!', '\r', '\n'];

    /// <summary>Whether a path can be written into the cmd hook literally.</summary>
    public static bool IsCmdSafe(string path) => path.IndexOfAny(CmdUnsafeChars) < 0;

    /// <summary>
    /// The command the cmd hook runs, e.g.
    /// <code>if exist "C:\DevTools\me\" if not "%DEVTOOLS_MANAGER_ENV%"=="1a2b3c4d" (set "DEVTOOLS_MANAGER_ENV=1a2b3c4d" &amp; set "PATH=C:\DevTools\me\active;%PATH%" &amp; set "DOTNET_ROOT=C:\DevTools\me\active")</code>
    /// The <c>if exist</c> guard keeps it harmless where the data directory is missing (a roaming
    /// profile on another computer). The marker keeps nested cmd processes (build scripts run
    /// <c>cmd /c</c> a lot) from prepending the same directories again and again.
    /// </summary>
    public static string CmdAutoRunSegment(string dataDir, IReadOnlyList<string> pathEntries, string? dotnetRoot)
    {
        foreach (var path in pathEntries.Append(dataDir).Append(dotnetRoot ?? ""))
        {
            if (!IsCmdSafe(path))
            {
                throw new ArgumentException($"Path cannot be used in a cmd hook: '{path}'.");
            }
        }

        var fingerprint = Fingerprint(pathEntries, dotnetRoot);
        var commands = new List<string> { $"set \"{CmdMarkerVariable}={fingerprint}\"" };
        if (pathEntries.Count > 0)
        {
            commands.Add($"set \"PATH={string.Join(';', pathEntries)};%PATH%\"");
        }

        if (dotnetRoot is not null)
        {
            commands.Add($"set \"DOTNET_ROOT={dotnetRoot}\"");
        }

        var guardDir = Path.TrimEndingDirectorySeparator(dataDir) + "\\";

        return $"{CmdSegmentStart}{guardDir}\" if not \"%{CmdMarkerVariable}%\"==\"{fingerprint}\" ({string.Join(" & ", commands)})";
    }

    /// <summary>
    /// Replaces this tool's segment in an existing <c>AutoRun</c> value (other programs, such as
    /// conda or clink, use it too) or appends it. <paramref name="segment" /> <c>null</c> removes it.
    /// Returns <c>null</c> when nothing is left.
    /// </summary>
    public static string? MergeCmdAutoRun(string? existing, string? segment)
    {
        var rest = RemoveCmdSegment(existing ?? "").Trim();
        if (segment is null)
        {
            return rest.Length == 0 ? null : rest;
        }

        return rest.Length == 0 ? segment : $"{rest} & {segment}";
    }

    private static string RemoveCmdSegment(string autoRun)
    {
        var marker = $"\"%{CmdMarkerVariable}%\"";
        var markerIndex = autoRun.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return autoRun;
        }

        var start = autoRun.LastIndexOf(CmdSegmentStart, markerIndex, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return autoRun;
        }

        // The segment ends with the parenthesis that closes its command block (quotes may hold
        // parentheses, e.g. "C:\Program Files (x86)\...").
        var depth = 0;
        var inQuotes = false;
        var end = -1;
        for (var i = markerIndex; i < autoRun.Length && end < 0; i++)
        {
            switch (autoRun[i])
            {
                case '"':
                    inQuotes = !inQuotes;
                    break;
                case '(' when !inQuotes:
                    depth++;
                    break;
                case ')' when !inQuotes && --depth == 0:
                    end = i;
                    break;
            }
        }

        if (end < 0)
        {
            return autoRun; // not ours after all (or damaged): leave it alone
        }

        var before = autoRun[..start].TrimEnd().TrimEnd('&').TrimEnd();
        var after = autoRun[(end + 1)..].TrimStart().TrimStart('&').TrimStart();

        return before.Length > 0 && after.Length > 0 ? $"{before} & {after}" : before + after;
    }

    /// <summary>
    /// The PowerShell profile block. Moves every managed directory to the front of <c>$env:Path</c>
    /// (removing other copies, so re-running the profile is harmless) and sets <c>DOTNET_ROOT</c>.
    /// The block is plain ASCII — non-ASCII characters are written as <c>[char]</c> expressions —
    /// because Windows PowerShell reads a BOM-less profile in the ANSI code page and PowerShell 7
    /// in UTF-8.
    /// </summary>
    public static string PowerShellProfileBlock(string dataDir, IReadOnlyList<string> pathEntries, string? dotnetRoot)
    {
        var sb = new StringBuilder();
        sb.Append(ProfileMarkerStart).Append("\r\n");
        sb.Append("# Written by Dev Tools Manager: its tools come before system-wide installations.\r\n");
        sb.Append("if (Test-Path -LiteralPath ").Append(PowerShellLiteral(dataDir)).Append(") {\r\n");
        if (pathEntries.Count > 0)
        {
            // Reverse order: the last directory moved to the front ends up first.
            var dirs = string.Join(", ", pathEntries.Reverse().Select(PowerShellLiteral));
            sb.Append("    foreach ($dtmDir in @(").Append(dirs).Append(")) {\r\n");
            sb.Append("        $env:Path = (@($dtmDir) + @($env:Path -split ';' | Where-Object { $_ -and $_.TrimEnd('\\') -ne $dtmDir })) -join ';'\r\n");
            sb.Append("    }\r\n");
            sb.Append("    Remove-Variable dtmDir\r\n");
        }

        if (dotnetRoot is not null)
        {
            sb.Append("    $env:DOTNET_ROOT = ").Append(PowerShellLiteral(dotnetRoot)).Append("\r\n");
        }

        sb.Append("}\r\n");
        sb.Append(ProfileMarkerEnd);

        return sb.ToString();
    }

    /// <summary>
    /// Replaces the marked block in <paramref name="existing" /> (or appends it);
    /// <paramref name="block" /> <c>null</c> removes it.
    /// </summary>
    public static string MergeProfile(string existing, string? block)
    {
        var start = existing.IndexOf(ProfileMarkerStart, StringComparison.Ordinal);
        var end = start < 0 ? -1 : existing.IndexOf(ProfileMarkerEnd, start, StringComparison.Ordinal);
        if (start >= 0 && end > start)
        {
            var after = existing[(end + ProfileMarkerEnd.Length)..];
            if (block is not null)
            {
                return existing[..start] + block + after;
            }

            var before = existing[..start].TrimEnd();
            after = after.TrimStart('\r', '\n');
            return before.Length == 0 ? after : before + "\r\n" + (after.Length == 0 ? "" : "\r\n" + after);
        }

        if (block is null)
        {
            return existing;
        }

        var trimmed = existing.TrimEnd();

        return trimmed.Length == 0 ? block + "\r\n" : trimmed + "\r\n\r\n" + block + "\r\n";
    }

    /// <summary>A PowerShell expression for <paramref name="value" />, using only ASCII characters.</summary>
    public static string PowerShellLiteral(string value)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var c in value)
        {
            if (c is >= ' ' and <= '~')
            {
                current.Append(c == '\'' ? "''" : c.ToString());
                continue;
            }

            if (current.Length > 0)
            {
                parts.Add($"'{current}'");
                current.Clear();
            }

            parts.Add($"[char]0x{(int)c:X4}");
        }

        if (current.Length > 0 || parts.Count == 0)
        {
            parts.Add($"'{current}'");
        }

        return parts.Count == 1 ? parts[0] : $"({string.Join(" + ", parts)})";
    }

    private static string Fingerprint(IReadOnlyList<string> pathEntries, string? dotnetRoot)
    {
        var text = string.Join('\n', pathEntries) + "\n" + dotnetRoot;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant()));

        return Convert.ToHexString(hash, 0, 4).ToLower(CultureInfo.InvariantCulture);
    }
}
