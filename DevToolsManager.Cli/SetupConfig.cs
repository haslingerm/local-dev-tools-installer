using System.Text;

namespace DevToolsManager.Cli;

/// <summary>
/// The setup config block: a plain-text list of the same settings as the <c>setup</c> command
/// line, one per line, meant to be handed out (e.g. to a class) and pasted into the UI or passed
/// with <c>setup --config &lt;file&gt;</c>.
/// <code>
/// # Software Development, 3rd year
/// dotnet 11
/// rider
/// vscode
/// vscode-extension ms-dotnettools.csdevkit
/// pi-base-url: https://llm.example.com/v1
/// </code>
/// Each line is <c>name [value]</c>; <c>name = value</c>, <c>name: value</c> and a leading
/// <c>--</c> work too. Blank lines and lines starting with <c>#</c> or <c>//</c> are ignored, as is
/// text after <c> #</c>. A pasted command line (<c>DevToolsManager setup --dotnet 11 ...</c>) is
/// accepted as well.
/// </summary>
public static class SetupConfig
{
    private static readonly HashSet<string> KnownSettings = new(StringComparer.Ordinal)
    {
        "dotnet", "node", "pi", "rider", "webstorm", "intellij", "datagrip", "vscode",
        "vscode-extension", "vscode-extensions", "vscode-cli",
        "npm-package", "npm-packages", "dotnet-tool", "dotnet-tools",
        "jetbrains-plugin", "jetbrains-plugins", "db-driver", "db-drivers",
        "pi-base-url", "pi-model", "pi-api-key", "pi-api-key-env", "pi-provider",
        "install-cache", "download-only", "platform", "platforms",
        "dry-run", "ignore-system",
    };

    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "dry-run", "ignore-system" };

    /// <summary>
    /// Converts a config block to <c>setup</c> arguments (<c>--name=value</c> / <c>--name</c>,
    /// without the leading <c>setup</c>). Only the syntax and the setting names are checked here;
    /// values are validated by <see cref="CommandLineParser" />.
    /// </summary>
    public static bool TryToArguments(string text, out List<string> args, out string error)
    {
        args = [];
        error = "";
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var n = 0; n < lines.Length; n++)
        {
            var line = StripComment(lines[n]).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (IsCommandLine(line))
            {
                if (!TryAddCommandLine(line, args, out var tokenError))
                {
                    error = $"Line {n + 1}: {tokenError}";
                    return false;
                }

                continue;
            }

            var separator = line.IndexOfAny([' ', '\t', '=', ':']);
            var name = (separator < 0 ? line : line[..separator]).TrimStart('-').ToLowerInvariant();
            var value = separator < 0 ? "" : line[separator..].TrimStart();
            if (value.StartsWith('=') || value.StartsWith(':'))
            {
                value = value[1..].Trim();
            }

            value = Unquote(value);

            if (name == "config")
            {
                error = $"Line {n + 1}: a config block cannot include another config file.";
                return false;
            }

            if (!KnownSettings.Contains(name))
            {
                error = $"Line {n + 1}: unknown setting '{name}'. Known settings: {string.Join(", ", KnownSettings)}.";
                return false;
            }

            if (Flags.Contains(name) && value.Length > 0)
            {
                error = $"Line {n + 1}: '{name}' takes no value.";
                return false;
            }

            args.Add(value.Length == 0 ? $"--{name}" : $"--{name}={value}");
        }

        return true;
    }

    /// <summary>Removes a whole-line comment or a trailing <c> # comment</c>.</summary>
    private static string StripComment(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith('#') || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return "";
        }

        for (var i = 1; i < line.Length; i++)
        {
            if (line[i] == '#' && char.IsWhiteSpace(line[i - 1]))
            {
                return line[..i];
            }
        }

        return line;
    }

    private static bool IsCommandLine(string line)
    {
        var first = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        var program = Path.GetFileName(first.Trim('"', '\''));

        return program.StartsWith("DevToolsManager", StringComparison.OrdinalIgnoreCase) ||
               first == "setup" ||
               (first.StartsWith("--", StringComparison.Ordinal) && line.Contains(" --", StringComparison.Ordinal));
    }

    private static bool TryAddCommandLine(string line, List<string> args, out string error)
    {
        error = "";
        var tokens = Tokenize(line);
        var start = 0;
        if (start < tokens.Count && Path.GetFileName(tokens[start]).StartsWith("DevToolsManager", StringComparison.OrdinalIgnoreCase))
        {
            start++;
        }

        if (start < tokens.Count && tokens[start] == "setup")
        {
            start++;
        }

        foreach (var token in tokens.Skip(start))
        {
            // Line continuations of bash (\), cmd (^) and PowerShell (`).
            if (token is "\\" or "^" or "`")
            {
                continue;
            }

            if (token == "--config" || token.StartsWith("--config=", StringComparison.Ordinal))
            {
                error = "a config block cannot include another config file.";
                return false;
            }

            args.Add(token);
        }

        return true;
    }

    /// <summary>Splits on whitespace; single or double quotes group words.</summary>
    private static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inToken = false;
        char? quote = null;
        foreach (var c in line)
        {
            if (quote is not null)
            {
                if (c == quote)
                {
                    quote = null;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                inToken = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
            }
            else
            {
                current.Append(c);
                inToken = true;
            }
        }

        if (inToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0]
            ? value[1..^1]
            : value;
}
