using System.Text.Json;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.State;

/// <summary>
///     Persists <see cref="AppState" /> as <c>state.json</c> in the data dir. All access is
///     serialized and writes are atomic; use <see cref="Update" /> for read-modify-write so
///     concurrent installs (e.g. Rider and WebStorm at once) cannot lose each other's changes.
/// </summary>
public sealed class StateManager
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly IPlatformIntegration _platform;

    public StateManager(IPlatformIntegration platform) => _platform = platform;

    private string StatePath => Path.Combine(_platform.DataDir, "state.json");

    // Serializes read-modify-write across processes (UI + headless run); _lock covers threads.
    private CrossProcessLock AcquireFileLock() => CrossProcessLock.Acquire(StatePath + ".lock");

    public AppState Load()
    {
        lock (_lock)
        {
            return LoadUnlocked();
        }
    }

    public void Save(AppState state)
    {
        lock (_lock)
        {
            using var fileLock = AcquireFileLock();
            SaveUnlocked(state);
        }
    }

    /// <summary>Atomically loads, mutates and saves the state; returns the saved state.</summary>
    public AppState Update(Action<AppState> mutate)
    {
        lock (_lock)
        {
            using var fileLock = AcquireFileLock();
            var state = LoadUnlocked();
            mutate(state);
            SaveUnlocked(state);

            return state;
        }
    }

    private AppState LoadUnlocked()
    {
        if (!File.Exists(StatePath))
        {
            return new AppState();
        }

        try
        {
            return JsonSerializer.Deserialize<AppState>(File.ReadAllText(StatePath), JsonOpts) ?? new AppState();
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection instead of silently overwriting it on the
            // next save (which would lose e.g. the active IDE records for good).
            try
            {
                File.Move(StatePath, $"{StatePath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", true);
            }
            catch (IOException)
            {
                // best-effort backup
            }

            return new AppState();
        }
    }

    private void SaveUnlocked(AppState state)
    {
        Directory.CreateDirectory(_platform.DataDir);
        AtomicFile.WriteAllText(StatePath, JsonSerializer.Serialize(state, JsonOpts));
    }
}
