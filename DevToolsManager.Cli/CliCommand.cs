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

public sealed record CliError(string Message);

public union CliCommand(RunGui, ShowHelp, ShowVersion, ShowStatus, RunSetup, CliError);
