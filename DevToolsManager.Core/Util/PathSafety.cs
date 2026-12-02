using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace DevToolsManager.Core.Util;

public static partial class PathSafety
{
    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:[-+.][A-Za-z0-9._-]+)?$")]
    private static partial Regex SdkVersionRegex();

    [GeneratedRegex(@"^\d+\.\d+(?:\.\d+)?(?:[-+.][A-Za-z0-9._-]+)?$")]
    private static partial Regex ChannelVersionRegex();

    // JetBrains stable version: 2-4 numeric parts (2026.1, 2026.1.1, 2026.1.1.1).
    // Deliberately does not allow suffixes; EAP / preview versions are skipped.
    [GeneratedRegex(@"^\d+\.\d+(?:\.\d+){0,2}$")]
    private static partial Regex IdeVersionRegex();

    public static bool IsValidSdkVersion([NotNullWhen(true)] string? version) =>
        !string.IsNullOrWhiteSpace(version) && SdkVersionRegex().IsMatch(version);

    public static bool IsValidChannelVersion([NotNullWhen(true)] string? version) =>
        !string.IsNullOrWhiteSpace(version) && ChannelVersionRegex().IsMatch(version);

    public static bool IsValidIdeVersion([NotNullWhen(true)] string? version) =>
        !string.IsNullOrWhiteSpace(version) && IdeVersionRegex().IsMatch(version);

    public static string RequireValidSdkVersion(string version, string paramName)
    {
        if (!IsValidSdkVersion(version))
        {
            throw new ArgumentException($"Invalid SDK version: '{version}'.", paramName);
        }
        return version;
    }

    public static string RequireValidChannelVersion(string version, string paramName)
    {
        if (!IsValidChannelVersion(version))
        {
            throw new ArgumentException($"Invalid channel version: '{version}'.", paramName);
        }
        return version;
    }

    public static string RequireValidIdeVersion(string version, string paramName)
    {
        if (!IsValidIdeVersion(version))
        {
            throw new ArgumentException($"Invalid IDE version: '{version}'.", paramName);
        }
        return version;
    }

    public static string RequireValidFileName(string name, string paramName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("File name must not be empty.", paramName);
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"File name contains invalid characters: '{name}'.", paramName);
        }

        if (name.Contains(Path.DirectorySeparatorChar) ||
            name.Contains(Path.AltDirectorySeparatorChar) ||
            name == "." || name == "..")
        {
            throw new ArgumentException($"File name must not be a path: '{name}'.", paramName);
        }

        return name;
    }

    public static string CombineSafe(string root, string childName)
    {
        RequireValidFileName(childName, nameof(childName));

        var fullRoot = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, childName));

        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSeparator, PathComparison) &&
            !string.Equals(fullPath, fullRoot, PathComparison))
        {
            throw new InvalidOperationException(
                $"Resolved path '{fullPath}' escapes the intended root '{fullRoot}'.");
        }

        return fullPath;
    }

    public static bool IsInsideRoot(string root, string candidate)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullCandidate = Path.GetFullPath(candidate);

        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        return fullCandidate.StartsWith(rootWithSeparator, PathComparison) ||
               string.Equals(fullCandidate, fullRoot, PathComparison);
    }

    /// <summary>Windows paths are case-insensitive; Linux paths are not.</summary>
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    ///     Resolves every symlink along <paramref name="path" /> (like <c>realpath(3)</c>). Tools such
    ///     as <c>dotnet --info</c> report real paths, so comparisons against them need this when e.g.
    ///     <c>~/.local/share</c> is itself a symlink. Returns the full path unchanged on Windows or on error.
    /// </summary>
    public static string ResolveRealPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            return full;
        }

        try
        {
            var current = Path.GetPathRoot(full) ?? "/";
            foreach (var part in full[current.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Path.Combine(current, part);
                var target = new DirectoryInfo(next).ResolveLinkTarget(true);
                current = target is null ? next : Path.GetFullPath(target.FullName);
            }

            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return full;
        }
    }

    /// <summary>
    ///     True if <paramref name="pathList" /> (a PATH-style list) contains <paramref name="entry" />
    ///     as a whole element — not merely as a substring of a longer entry.
    /// </summary>
    public static bool PathListContains(string? pathList, string entry, char separator)
    {
        if (string.IsNullOrEmpty(pathList))
        {
            return false;
        }

        var normalized = entry.TrimEnd('/', '\\');
        foreach (var element in pathList.Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(element.Trim().TrimEnd('/', '\\'), normalized, PathComparison))
            {
                return true;
            }
        }

        return false;
    }
}
