namespace DevToolsManager.Core.Install;

/// <summary>The smoke test accepted the staged install; <see cref="Output" /> is informational.</summary>
public sealed record SmokeTestPassed(string Output);

/// <summary>The smoke test rejected the staged install; <see cref="Reason" /> is shown to the user.</summary>
public sealed record SmokeTestFailed(string Reason);

/// <summary>Outcome of validating a freshly extracted (still staged) install.</summary>
public union SmokeTestResult(SmokeTestPassed, SmokeTestFailed);
