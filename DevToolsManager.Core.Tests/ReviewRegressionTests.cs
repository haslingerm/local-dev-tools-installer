using System.Diagnostics;
using System.Runtime.Versioning;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using DevToolsManager.Core.Catalog;
using DevToolsManager.Core.Catalog.JetBrains;
using DevToolsManager.Core.Catalog.Node;
using DevToolsManager.Core.Catalog.VsCode;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.InstallCache;
using DevToolsManager.Core.Models;
using DevToolsManager.Core.Pi;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Process;
using DevToolsManager.Core.State;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;
using DevToolsManager.Core.VsCode;
using NSubstitute;

namespace DevToolsManager.Core.Tests;

/// <summary>Regression tests for the issues found in the independent code review.</summary>
public sealed class ReviewRegressionTests
{
    [Fact]
    public void CmdArguments_AreQuotedForCmdNotForTheCRuntime()
    {
        var args = VsCodeExtensionManager.BuildCmdArguments(
            @"C:\Users\Jane Doe\AppData\Local\Programs\Microsoft VS Code\bin\code.cmd",
            ["--install-extension", "ms-python.python"]);

        Assert.Equal(
            "/d /s /c \"\"C:\\Users\\Jane Doe\\AppData\\Local\\Programs\\Microsoft VS Code\\bin\\code.cmd\" \"--install-extension\" \"ms-python.python\"\"",
            args);
        Assert.DoesNotContain("\\\"", args);
    }

    [Theory]
    [InlineData(@"C:\%USERPROFILE%\code.cmd")]
    [InlineData(@"C:\a&b\code.cmd")]
    public void CmdArguments_RejectCharactersCmdInterpretsInsideQuotes(string cliPath) =>
        Assert.Throws<ArgumentException>(() => VsCodeExtensionManager.BuildCmdArguments(cliPath, ["--list-extensions"]));

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task PiModelsJson_IsOwnerOnlyFromCreation_AndAgentDirIsPrivate()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions");
        using var temp = new TempDir();
        var agentDir = temp.Combine("agent");

        await PiConfigWriter.WriteAsync(
            new PiModelConfig("custom", "https://llm.example.com/v1", "sk-example-0123456789abcdef", "m"),
            agentDir, true, TestContext.Current.CancellationToken);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(agentDir, "models.json")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(agentDir));
        Assert.Empty(Directory.GetFiles(agentDir, "*.tmp"));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AtomicFile_WithCreateMode_NeverCreatesAWorldReadableTempFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions");
        using var temp = new TempDir();
        var path = temp.Combine("secret.json");
        var observed = new List<UnixFileMode>();
        using var watcher = new FileSystemWatcher(temp.Path, "*.tmp") { EnableRaisingEvents = true };
        watcher.Created += (_, e) =>
        {
            try
            {
                lock (observed)
                {
                    observed.Add(File.GetUnixFileMode(e.FullPath));
                }
            }
            catch (IOException)
            {
                // already renamed
            }
        };

        for (var i = 0; i < 20; i++)
        {
            await AtomicFile.WriteAllTextAsync(path, new string('x', 100_000), TestContext.Current.CancellationToken,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await Task.Delay(200, TestContext.Current.CancellationToken);
        lock (observed)
        {
            Assert.All(observed, mode => Assert.Equal(UnixFileMode.None, mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)));
        }
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void PiModelConfig_ToStringNeverContainsTheKey()
    {
        var text = new PiModelConfig("custom", "https://llm.example.com/v1", "sk-example-secret-value", "m").ToString();

        Assert.DoesNotContain("secret", text);
        Assert.Contains("***", text);
    }

    [Theory]
    [InlineData("short-key")]
    [InlineData("sk-0123456789abcde")]
    public void Mask_HidesShortKeysCompletely(string key) =>
        Assert.Equal("••••••••", PiConfigWriter.Mask(key));

    [Fact]
    public void BaseUrlWithCredentials_IsRejected() =>
        Assert.NotNull(new PiModelConfig("custom", "https://user:token@llm.example.com/v1", null, "m").Validate());

    [Fact]
    public async Task ReadCurrent_FlagsBuiltInDefaultProvider()
    {
        using var temp = new TempDir();
        await File.WriteAllTextAsync(temp.Combine("settings.json"),
            """{ "defaultProvider": "anthropic", "defaultModel": "some-model" }""", TestContext.Current.CancellationToken);

        var current = PiConfigWriter.ReadCurrent(temp.Path);

        Assert.Equal("anthropic", current.ProviderId);
        Assert.False(current.IsCustomProvider);
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task RcPathGuard_DoesNotDuplicateEntriesWhenSourcedRepeatedly()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && File.Exists("/bin/sh"), "POSIX shell needed");
        using var temp = new TempDir();
        var dir = temp.Combine("dir with space", "bin");
        var block = $"case \":$PATH:\" in *:'{dir}':*) ;; *) export PATH='{dir}':$PATH ;; esac\n";
        var script = temp.Combine("block.sh");
        await File.WriteAllTextAsync(script, block, TestContext.Current.CancellationToken);

        // Same template as LinuxPlatformIntegration; also verify it against the generated file.
        var generated = await GenerateRcBlockAsync(temp, dir);
        Assert.Contains($"*:'{dir}':*)", generated);

        foreach (var shell in new[] { "/bin/sh", "/bin/bash" }.Where(File.Exists))
        {
            var psi = new ProcessStartInfo(shell, ["-c", ". \"$1\"; . \"$1\"; . \"$1\"; printf %s \"$PATH\"", "sh", script])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            psi.Environment.Clear();
            psi.Environment["PATH"] = "/usr/bin:/bin";
            using var process = System.Diagnostics.Process.Start(psi)!;
            var path = (await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken)).Trim();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);

            // Shell startup files on the host may add unrelated entries; ours must appear exactly once.
            Assert.Single(path.Split(':'), entry => entry == dir);
            Assert.StartsWith(dir + ":", path);
        }
    }

    [Fact]
    public async Task SideloadMatchingCatalogRelease_IsVerifiedAgainstCatalogHash()
    {
        using var temp = new TempDir();
        var archive = CreateVsCodeArchive(temp, "1.148.0");
        var platform = PlatformSubstitute.Create(temp.Path);
        var ct = TestContext.Current.CancellationToken;
        var release = new IdeRelease(IdeProduct.VsCode, "1.148.0", "", "https://example.invalid/dl",
            "https://example.invalid/meta", 0, "VSCode-linux-x64-1.148.0.tar.gz") { SideloadPath = archive };

        var good = CreateInstaller(platform);
        var installed = await good.InstallAsync(release with { Sha256 = Sha256Of(archive) }, null, ct);
        Assert.True(Directory.Exists(installed));

        var tampered = CreateInstaller(platform);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tampered.InstallAsync(release with { Version = "1.148.0", Sha256 = new string('0', 64) }, null, ct));
        Assert.Contains("Hash mismatch", ex.Message);
    }

    [Fact]
    public void CrossProcessLock_IsExclusive()
    {
        using var temp = new TempDir();
        var lockPath = temp.Combine("state.json.lock");

        using (CrossProcessLock.Acquire(lockPath))
        {
            Assert.Throws<IOException>(() => CrossProcessLock.Acquire(lockPath, TimeSpan.FromMilliseconds(200)));
        }

        using var again = CrossProcessLock.Acquire(lockPath, TimeSpan.FromMilliseconds(200));
    }

    private static IdeInstaller CreateInstaller(IPlatformIntegration platform)
    {
        var http = new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("offline")));
        var catalog = new IdeCatalog(
            new JetBrainsCatalogClient(http, platform),
            new VsCodeCatalogClient(http, platform),
            new NodeCatalogClient(http, platform));

        return new IdeInstaller(platform, new ProductInstaller(http, platform), catalog,
            new StateManager(platform), Substitute.For<IProcessRunner>(), new InstallCacheReader(platform, _ => "none"));
    }

    [SupportedOSPlatform("linux")]
    private static async Task<string> GenerateRcBlockAsync(TempDir temp, string dir)
    {
        var home = Directory.CreateDirectory(temp.Combine("home")).FullName;
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("HOME", home);
            var platform = new LinuxPlatformIntegration(Substitute.For<IProcessRunner>());
            await platform.EnsureUserPathEntryAsync("test", dir, TestContext.Current.CancellationToken);

            return await File.ReadAllTextAsync(Path.Combine(home, ".profile"), TestContext.Current.CancellationToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("PATH", previousPath);
        }
    }

    private static string CreateVsCodeArchive(TempDir temp, string version)
    {
        var root = Directory.CreateDirectory(temp.Combine("src", "VSCode-linux-x64", "resources", "app")).Parent!.Parent!.FullName;
        // The launcher the smoke test looks for on this OS ("code" on Linux, "Code.exe" on Windows).
        File.WriteAllText(Path.Combine(root, IdeProductInfo.LauncherForCurrentOs(IdeProduct.VsCode)), "");
        File.WriteAllText(Path.Combine(root, "resources", "app", "package.json"), $$"""{ "version": "{{version}}" }""");
        var archive = temp.Combine("VSCode-linux-x64-1.148.0.tar.gz");
        using (var fs = File.Create(archive))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        {
            TarFile.CreateFromDirectory(temp.Combine("src"), gz, false);
        }

        return archive;
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);

        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
