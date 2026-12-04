using DevToolsManager.Core.Models;
using DevToolsManager.Core.Setup;

namespace DevToolsManager.Cli;

/// <summary>No arguments: start the desktop UI.</summary>
public sealed record RunGui;

public sealed record ShowHelp;

public sealed record ShowVersion;

/// <summary>Print what is installed (<c>status</c>).</summary>
public sealed record ShowStatus;

/// <summary>Headless setup (<c>setup ...</c>). <see cref="RedactedCommandLine" /> is safe to log.</summary>
public sealed record RunSetup(SetupRequest Request, string RedactedCommandLine);

/// <summary>
/// <c>cleanup</c>: remove inactive versions; with <see cref="All" /> everything this tool
/// installed and changed. <see cref="Force" /> ends programs still running from the install location.
/// </summary>
public sealed record RunCleanup(bool All, bool Force, bool DryRun);

/// <summary><c>launch &lt;product&gt;</c>: start the active version with the managed tools first on PATH (used by Start Menu shortcuts).</summary>
public sealed record RunLaunch(IdeProduct Product);

public sealed record CliError(string Message);

public union CliCommand(RunGui, ShowHelp, ShowVersion, ShowStatus, RunSetup, RunCleanup, RunLaunch, CliError);
