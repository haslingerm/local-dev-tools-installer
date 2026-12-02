using System.Text.Json;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Setup;

public sealed record SetupStepRecord(string Step, string Status, string Detail);

/// <summary>One recorded headless <c>setup</c> run (command line with secrets redacted).</summary>
public sealed record SetupRunRecord(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string CommandLine,
    bool DryRun,
    IReadOnlyList<SetupStepRecord> Steps)
{
    public bool Succeeded => Steps.All(s => s.Status != SetupHistory.Failed);

    public static SetupStepRecord ToRecord(StepResult result) => result switch
    {
        StepSucceeded ok => new SetupStepRecord(ok.Step, SetupHistory.Succeeded, ok.Detail),
        StepSkipped skipped => new SetupStepRecord(skipped.Step, SetupHistory.Skipped, skipped.Reason),
        StepFailed failed => new SetupStepRecord(failed.Step, SetupHistory.Failed, failed.Error),
    };
}

/// <summary>
/// Keeps the most recent headless runs in <c>setup-history.json</c> so the UI can show what a
/// scripted setup did.
/// </summary>
public sealed class SetupHistory
{
    public const string Succeeded = "succeeded";
    public const string Skipped = "skipped";
    public const string Failed = "failed";

    private const int MaxRuns = 20;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly IPlatformIntegration _platform;

    public SetupHistory(IPlatformIntegration platform) => _platform = platform;

    private string HistoryPath => Path.Combine(_platform.DataDir, "setup-history.json");

    /// <summary>Recorded runs, newest first.</summary>
    public IReadOnlyList<SetupRunRecord> Load()
    {
        lock (_lock)
        {
            if (!File.Exists(HistoryPath))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<SetupRunRecord>>(File.ReadAllText(HistoryPath), JsonOpts) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    public void Append(SetupRunRecord run)
    {
        lock (_lock)
        {
            using var fileLock = CrossProcessLock.Acquire(HistoryPath + ".lock");
            var runs = new List<SetupRunRecord> { run };
            runs.AddRange(Load().Take(MaxRuns - 1));
            Directory.CreateDirectory(_platform.DataDir);
            AtomicFile.WriteAllText(HistoryPath, JsonSerializer.Serialize(runs, JsonOpts));
        }
    }
}
