using DevToolsManager.Core.State;
using DevToolsManager.Core.Tests.TestSupport;

namespace DevToolsManager.Core.Tests;

public sealed class StateManagerTests
{
    [Fact]
    public void Update_PersistsMutation()
    {
        using var temp = new TempDir();
        var manager = new StateManager(PlatformSubstitute.Create(temp.Path));

        manager.Update(s => s.ActiveIdes["RD"] = "2026.1");
        manager.Update(s => s.ActiveIdes["WS"] = "2026.2");

        var state = manager.Load();
        Assert.Equal("2026.1", state.ActiveIdes["RD"]);
        Assert.Equal("2026.2", state.ActiveIdes["WS"]);
    }

    [Fact]
    public void Update_IsSafeUnderConcurrency()
    {
        using var temp = new TempDir();
        var manager = new StateManager(PlatformSubstitute.Create(temp.Path));

        Parallel.For(0, 50, i => manager.Update(s => s.ActiveIdes[$"P{i}"] = i.ToString()));

        Assert.Equal(50, manager.Load().ActiveIdes.Count);
    }

    [Fact]
    public void Load_BacksUpCorruptStateInsteadOfDiscardingIt()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("state.json"), "{ not json");
        var manager = new StateManager(PlatformSubstitute.Create(temp.Path));

        var state = manager.Load();

        Assert.Null(state.ActiveVersion);
        Assert.Single(Directory.GetFiles(temp.Path, "state.json.corrupt-*"));
    }
}
