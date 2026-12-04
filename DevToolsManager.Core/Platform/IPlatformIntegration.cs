namespace DevToolsManager.Core.Platform;

public interface IPlatformIntegration
{
    public string DataDir { get; }

    /// <summary>Why <see cref="DataDir" /> is where it is, when that is not the default (override, fallback); otherwise empty.</summary>
    public string DataDirNote => "";

    /// <summary>
    /// Notes from the last environment change of this process for the user, e.g. a shell that
    /// could not be set up. Empty when everything worked.
    /// </summary>
    public IReadOnlyList<string> EnvironmentNotes => [];
    public string InstallRoot { get; }
    public string ActiveLinkPath { get; }
    public string CacheDir { get; }
    public string SideloadDir { get; }
    public string ArchiveExtension { get; }
    public string CurrentRid { get; }
    public IEnumerable<string> SystemSdkScanPaths { get; }

    public string IdeInstallRoot { get; }
    public string IdeSideloadDir { get; }

    public Task WriteEnvironmentAsync(string activeLinkPath, CancellationToken ct = default);

    /// <summary>
    /// Idempotently prepends <paramref name="directory"/> to the user's PATH (shell rc files on
    /// Linux, the user Environment registry key on Windows) and to this process's PATH.
    /// <paramref name="key"/> identifies the entry so it can be updated in place.
    /// </summary>
    public Task EnsureUserPathEntryAsync(string key, string directory, CancellationToken ct = default);
    public Task CreateOrUpdateLinkAsync(string targetPath, CancellationToken ct = default);

    /// <summary>
    /// Undoes every environment change of this tool: PATH entries into <see cref="DataDir" />,
    /// <c>DOTNET_ROOT</c>, the rc-file blocks (Linux) or the terminal hooks (Windows).
    /// </summary>
    public Task RemoveEnvironmentAsync(CancellationToken ct = default);
    public Task<string> RunInShellAsync(string command, int timeoutSeconds = 30, CancellationToken ct = default);
    public bool IsBootstrapped();

    /// <summary>
    /// Atomically points the version-stable active link
    /// <c>IdeInstallRoot/&lt;productSlug&gt;/active</c> at <paramref name="targetPath"/>,
    /// which must be inside <see cref="IdeInstallRoot"/>.
    /// </summary>
    public Task CreateOrUpdateIdeLinkAsync(
        string productSlug,
        string targetPath,
        CancellationToken ct = default);

    /// <summary>
    /// Sets (or with <c>null</c> removes) a per-user environment variable for programs started
    /// from now on — e.g. <c>JETBRAINS_LICENSE_SERVER</c>. Windows: <c>HKCU\Environment</c>; Linux:
    /// <c>~/.config/environment.d</c> (read at the next login) and the IDE launchers of this tool.
    /// <see cref="RemoveEnvironmentAsync" /> removes what was set here. The value must be safe
    /// unquoted in a shell (callers validate it).
    /// </summary>
    public Task SetUserVariableAsync(string name, string? value, CancellationToken ct = default);

    /// <summary>
    /// Puts this program itself into the application menu (Linux) / Start Menu (Windows), running a
    /// copy in the install location — so it can be started without the file manager (GNOME Files
    /// does not run executables on double-click) and after the download was deleted. Only for the
    /// published build; best-effort.
    /// </summary>
    public Task RegisterSelfAsync(Stream? iconPng, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Removes the menu entry written by <see cref="RegisterSelfAsync" />.</summary>
    public Task UnregisterSelfAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Writes the user-facing launcher for an IDE.
    /// Windows: a .lnk in the user's Start Menu.
    /// Linux: a wrapper shell script (which sets DOTNET_ROOT/PATH so the IDE sees the
    /// active SDK) plus a .desktop file in <c>~/.local/share/applications/</c>.
    /// Idempotent — overwrites any existing launcher for the same product.
    /// </summary>
    public Task CreateOrUpdateShortcutAsync(
        IdeShortcutSpec spec,
        CancellationToken ct = default);

    /// <summary>
    /// Removes the user-facing launcher previously written by
    /// <see cref="CreateOrUpdateShortcutAsync"/>. Best-effort; missing files are ignored.
    /// </summary>
    public Task RemoveShortcutAsync(
        string productSlug,
        string displayName,
        CancellationToken ct = default);

    /// <summary>
    /// Launches the installed IDE identified by <paramref name="productSlug"/>.
    /// On Linux, the generated wrapper script (which exports <c>DOTNET_ROOT</c> / <c>PATH</c>
    /// so the IDE sees the managed SDK) is used when available; the raw
    /// <paramref name="executablePath"/> is used as a fallback.
    /// On Windows, <paramref name="executablePath"/> is launched directly.
    /// </summary>
    public Task LaunchIdeAsync(
        string productSlug,
        string executablePath,
        CancellationToken ct = default);
}
