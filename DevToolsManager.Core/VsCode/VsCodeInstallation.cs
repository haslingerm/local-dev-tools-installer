namespace DevToolsManager.Core.VsCode;

public enum VsCodeInstallationKind
{
    /// <summary>Installed and managed by this tool.</summary>
    Managed,

    /// <summary>Installed by other means (package manager, official installer, snap, ...).</summary>
    System,

    /// <summary>Explicitly given by the user (e.g. <c>--vscode-cli</c>).</summary>
    Custom,
}

/// <summary>A VS Code installation, identified by its command-line launcher (<c>bin/code</c>, <c>bin\code.cmd</c>).</summary>
public sealed record VsCodeInstallation(VsCodeInstallationKind Kind, string CliPath)
{
    public string Label => Kind switch
    {
        VsCodeInstallationKind.Managed => $"Managed VS Code ({CliPath})",
        VsCodeInstallationKind.System => $"System VS Code ({CliPath})",
        VsCodeInstallationKind.Custom => $"VS Code ({CliPath})",
        _ => CliPath,
    };
}

/// <summary>An extension as reported by <c>code --list-extensions --show-versions</c>.</summary>
public sealed record InstalledExtension(string Id, string Version);
