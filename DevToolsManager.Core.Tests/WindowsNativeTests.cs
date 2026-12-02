using System.Runtime.Versioning;
using DevToolsManager.Core.Platform;
using DevToolsManager.Core.Tests.TestSupport;

namespace DevToolsManager.Core.Tests;

/// <summary>
/// Exercises the source-generated COM interop (IShellLinkW / IPersistFile) for Start Menu
/// shortcuts. Runs on Windows only (CI has a Windows leg); a wrong vtable layout would crash or
/// write a broken file here.
/// </summary>
public sealed class WindowsNativeTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void CreateShortcut_WritesALnkFile()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows shell COM");
        using var temp = new TempDir();
        var lnk = temp.Combine("Test App.lnk");
        var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");

        WindowsNative.CreateShortcut(lnk, target, Path.GetDirectoryName(target)!, "test shortcut", target);

        var bytes = File.ReadAllBytes(lnk);
        // Shell link header: HeaderSize 0x4C, then the ShellLink CLSID {00021401-0000-0000-C000-000000000046}.
        Assert.True(bytes.Length > 0x4C);
        Assert.Equal(0x4C, BitConverter.ToInt32(bytes, 0));
        Assert.Equal(new Guid("00021401-0000-0000-C000-000000000046"), new Guid(bytes.AsSpan(4, 16)));
    }
}
