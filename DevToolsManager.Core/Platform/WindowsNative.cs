using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DevToolsManager.Core.Platform;

/// <summary>
/// Win32 / COM interop used by <see cref="WindowsPlatformIntegration" />. Everything is
/// source-generated (<c>LibraryImport</c>, <c>GeneratedComInterface</c>), so it works in trimmed
/// and Native AOT builds, where built-in COM interop is not available.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsNative
{
    public const int FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    public const int FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint OPEN_EXISTING = 3;
    public const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    public const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;

    private const int SW_SHOWNORMAL = 1;
    private const uint CLSCTX_INPROC_SERVER = 0x1;

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly StrategyBasedComWrappers ComWrappers = new();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, uint nInBufferSize,
        IntPtr lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, in Guid riid, out IntPtr ppv);

    [LibraryImport("mpr.dll", EntryPoint = "WNetGetConnectionW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int WNetGetConnection(string localName, char* remoteName, ref int length);

    /// <summary>The UNC path a drive letter (<c>"Z:"</c>) is mapped to, or <c>null</c> when it is not a network drive.</summary>
    public static unsafe string? MappedDriveRemoteName(string drive)
    {
        const int Capacity = 1024;
        var buffer = stackalloc char[Capacity];
        var length = Capacity;
        return WNetGetConnection(drive, buffer, ref length) == 0 ? new string(buffer) : null;
    }

    /// <summary>Tells running applications (Explorer, new shells) that the user environment changed.</summary>
    public static void BroadcastSettingChange()
    {
        const uint WM_SETTINGCHANGE = 0x001A;
        const uint SMTO_ABORTIFHUNG = 0x0002;
        SendMessageTimeout(new IntPtr(-1), WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 5000, out _);
    }

    /// <summary>Writes a <c>.lnk</c> shortcut via the shell's <c>IShellLinkW</c> (no admin rights needed).</summary>
    public static void CreateShortcut(
        string lnkPath, string targetPath, string workingDirectory, string description, string iconPath, string arguments = "")
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(
            ClsidShellLink, IntPtr.Zero, CLSCTX_INPROC_SERVER, IidShellLinkW, out var unknown));
        object comObject;
        try
        {
            comObject = ComWrappers.GetOrCreateObjectForComInstance(unknown, CreateObjectFlags.UniqueInstance);
        }
        finally
        {
            Marshal.Release(unknown);
        }

        try
        {
            var link = (IShellLinkW)comObject;
            link.SetPath(targetPath);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription(description);
            link.SetIconLocation(iconPath, 0);
            link.SetShowCmd(SW_SHOWNORMAL);
            ((IPersistFile)comObject).Save(lnkPath, fRemember: true);
        }
        finally
        {
            ((ComObject)comObject).FinalRelease();
        }
    }
}

/// <summary>Shell link (<c>IShellLinkW</c>); only the setters are used, getters keep the vtable layout.</summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("000214F9-0000-0000-C000-000000000046")]
internal partial interface IShellLinkW
{
    void GetPath(IntPtr pszFile, int cch, IntPtr pfd, int fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription(IntPtr pszName, int cch);
    void SetDescription(string pszName);
    void GetWorkingDirectory(IntPtr pszDir, int cch);
    void SetWorkingDirectory(string pszDir);
    void GetArguments(IntPtr pszArgs, int cch);
    void SetArguments(string pszArgs);
    void GetHotkey(out short pwHotkey);
    void SetHotkey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation(IntPtr pszIconPath, int cch, out int piIcon);
    void SetIconLocation(string pszIconPath, int iIcon);
    void SetRelativePath(string pszPathRel, int dwReserved);
    void Resolve(IntPtr hwnd, int fFlags);
    void SetPath(string pszFile);
}

/// <summary><c>IPersistFile</c> (including the inherited <c>IPersist.GetClassID</c>).</summary>
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("0000010b-0000-0000-C000-000000000046")]
internal partial interface IPersistFile
{
    void GetClassID(out Guid pClassID);

    [PreserveSig]
    int IsDirty();

    void Load(string pszFileName, int dwMode);
    void Save(string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    void SaveCompleted(string pszFileName);
    void GetCurFile(out IntPtr ppszFileName);
}
