using DevToolsManager.Core.Platform;

namespace DevToolsManager.Core.Tests;

/// <summary>
/// The Windows cmd / PowerShell hooks that put managed tools before system-wide installations.
/// The generators are pure string functions, so they run on every OS.
/// </summary>
public sealed class ShellHookScriptsTests
{
    private const string DataDir = @"C:\DevTools\me";
    private static readonly string[] Entries = [@"C:\DevTools\me\ides\nodejs\active", @"C:\DevTools\me\active"];

    [Fact]
    public void CmdSegment_PrependsEntriesOnceAndSetsDotnetRoot()
    {
        var segment = ShellHookScripts.CmdAutoRunSegment(DataDir, Entries, @"C:\DevTools\me\active");

        Assert.StartsWith(@"if exist ""C:\DevTools\me\"" if not ""%DEVTOOLS_MANAGER_ENV%""==""", segment, StringComparison.Ordinal);
        Assert.Contains(@"set ""PATH=C:\DevTools\me\ides\nodejs\active;C:\DevTools\me\active;%PATH%""", segment, StringComparison.Ordinal);
        Assert.Contains(@"set ""DOTNET_ROOT=C:\DevTools\me\active""", segment, StringComparison.Ordinal);
        Assert.EndsWith(")", segment, StringComparison.Ordinal);
    }

    [Fact]
    public void CmdSegment_FingerprintChangesWithTheEntries()
    {
        var a = ShellHookScripts.CmdAutoRunSegment(DataDir, Entries, null);
        var b = ShellHookScripts.CmdAutoRunSegment(DataDir, Entries[..1], null);

        Assert.NotEqual(a, b);
        Assert.Equal(a, ShellHookScripts.CmdAutoRunSegment(DataDir, Entries, null));
    }

    [Theory]
    [InlineData(@"C:\100%\x")]
    [InlineData(@"C:\a""b")]
    public void CmdSegment_RejectsPathsCmdWouldInterpret(string path) =>
        Assert.Throws<ArgumentException>(() => ShellHookScripts.CmdAutoRunSegment(DataDir, [path], null));

    [Fact]
    public void MergeCmdAutoRun_AppendsToAndReplacesWithinForeignCommands()
    {
        var first = ShellHookScripts.CmdAutoRunSegment(DataDir, Entries, null);
        var second = ShellHookScripts.CmdAutoRunSegment(@"C:\Program Files (x86)\Dev", [@"C:\Program Files (x86)\Dev\bin"], null);

        var merged = ShellHookScripts.MergeCmdAutoRun(@"""C:\clink\clink.bat"" inject", first);
        Assert.Equal($@"""C:\clink\clink.bat"" inject & {first}", merged);

        var replaced = ShellHookScripts.MergeCmdAutoRun(merged, second);
        Assert.Equal($@"""C:\clink\clink.bat"" inject & {second}", replaced);

        // Parentheses inside quotes do not end the segment early.
        Assert.Equal(@"""C:\clink\clink.bat"" inject", ShellHookScripts.MergeCmdAutoRun(replaced, null));
    }

    [Fact]
    public void MergeCmdAutoRun_KeepsCommandsAfterTheSegment()
    {
        var segment = ShellHookScripts.CmdAutoRunSegment(DataDir, Entries, null);

        Assert.Equal("echo a & echo b", ShellHookScripts.MergeCmdAutoRun($"echo a & {segment} & echo b", null));
        Assert.Null(ShellHookScripts.MergeCmdAutoRun(segment, null));
        Assert.Equal(segment, ShellHookScripts.MergeCmdAutoRun(null, segment));
    }

    [Fact]
    public void ProfileBlock_IsAsciiAndPutsTheFirstEntryFirst()
    {
        var block = ShellHookScripts.PowerShellProfileBlock(@"C:\DevTools\Müller", [@"C:\DevTools\Müller\a", @"C:\DevTools\Müller\b"], null);

        Assert.All(block, c => Assert.True(c < 128, $"non-ASCII character {c}"));
        // Moved to the front in reverse order, so 'a' ends up first.
        Assert.True(
            block.IndexOf(@"ller\b'", StringComparison.Ordinal) < block.IndexOf(@"ller\a'", StringComparison.Ordinal),
            block);
        Assert.Contains("[char]0x00FC", block, StringComparison.Ordinal);
        Assert.DoesNotContain("DOTNET_ROOT", block, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\x", @"'C:\x'")]
    [InlineData("it's", "'it''s'")]
    [InlineData("ü", "[char]0x00FC")]
    [InlineData("aü", "('a' + [char]0x00FC)")]
    [InlineData("", "''")]
    public void PowerShellLiteral_EscapesQuotesAndNonAscii(string value, string expected) =>
        Assert.Equal(expected, ShellHookScripts.PowerShellLiteral(value));

    [Fact]
    public void MergeProfile_AppendsReplacesAndRemovesTheBlock()
    {
        var block1 = ShellHookScripts.PowerShellProfileBlock(DataDir, Entries, null);
        var block2 = ShellHookScripts.PowerShellProfileBlock(DataDir, Entries[..1], @"C:\DevTools\me\active");
        const string user = "Set-Alias ll Get-ChildItem\r\n";

        var withBlock = ShellHookScripts.MergeProfile(user, block1);
        Assert.StartsWith(user.TrimEnd(), withBlock, StringComparison.Ordinal);
        Assert.Contains(block1, withBlock, StringComparison.Ordinal);

        var replaced = ShellHookScripts.MergeProfile(withBlock, block2);
        Assert.DoesNotContain(block1, replaced, StringComparison.Ordinal);
        Assert.Contains(block2, replaced, StringComparison.Ordinal);
        Assert.Equal(replaced, ShellHookScripts.MergeProfile(replaced, block2));

        Assert.Equal("Set-Alias ll Get-ChildItem", ShellHookScripts.MergeProfile(replaced, null).TrimEnd());
        Assert.Equal(block1 + "\r\n", ShellHookScripts.MergeProfile("", block1));
    }
}
