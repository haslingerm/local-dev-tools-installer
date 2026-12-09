using System.Formats.Tar;
using System.IO.Compression;
using DevToolsManager.Core.Install;
using DevToolsManager.Core.Tests.TestSupport;
using DevToolsManager.Core.Util;

namespace DevToolsManager.Core.Tests;

public sealed class ArchiveExtractorTests
{
    [Fact]
    public async Task UnverifiedTarball_KeepsLinksInsideTheDestination()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating symlinks needs developer mode on Windows");
        using var temp = new TempDir();
        var archive = WriteTarGz(temp,
            new PaxTarEntry(TarEntryType.Directory, "node/"),
            TarFileEntry("node/lib/cli.js", "cli"),
            new PaxTarEntry(TarEntryType.SymbolicLink, "node/bin/npm") { LinkName = "../lib/cli.js" },
            new PaxTarEntry(TarEntryType.HardLink, "node/lib/copy.js") { LinkName = "node/lib/cli.js" });
        var dest = temp.Combine("out");

        await ArchiveExtractor.ExtractAsync(archive, dest, new ArchiveExtractionLimits(), TestContext.Current.CancellationToken);

        var npm = Path.Combine(dest, "node", "bin", "npm");
        Assert.True(FileSystemLinks.IsLink(npm));
        Assert.Equal("cli", File.ReadAllText(npm));
        Assert.Equal("cli", File.ReadAllText(Path.Combine(dest, "node", "lib", "copy.js")));
    }

    [Theory]
    [InlineData("../../outside")]
    [InlineData("/etc/passwd")]
    public async Task UnverifiedTarball_RejectsLinksLeavingTheDestination(string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "tarballs are extracted on Linux / macOS only");
        using var temp = new TempDir();
        var archive = WriteTarGz(temp,
            new PaxTarEntry(TarEntryType.SymbolicLink, "pkg/evil") { LinkName = target });

        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(
            archive, temp.Combine("out"), new ArchiveExtractionLimits(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnverifiedTarball_NeverWritesThroughALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating symlinks needs developer mode on Windows");
        using var temp = new TempDir();
        // "a/up" -> ".." stays inside on its own; "a/up/../x" would not.
        var archive = WriteTarGz(temp,
            new PaxTarEntry(TarEntryType.Directory, "a/"),
            new PaxTarEntry(TarEntryType.SymbolicLink, "a/up") { LinkName = ".." },
            TarFileEntry("a/up/x.txt", "x"));
        var dest = temp.Combine("out");

        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(
            archive, dest, new ArchiveExtractionLimits(), TestContext.Current.CancellationToken));
    }

    private static PaxTarEntry TarFileEntry(string name, string content) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)) };

    private static string WriteTarGz(TempDir temp, params TarEntry[] entries)
    {
        var path = temp.Combine("archive-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        using var writer = new TarWriter(gz, TarEntryFormat.Pax);
        foreach (var entry in entries)
        {
            writer.WriteEntry(entry);
        }

        return path;
    }
}
