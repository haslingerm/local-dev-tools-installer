namespace DevToolsManager.Cli;

public static class HelpText
{
    public const string Usage = """
        Dev Tools Manager — installs developer tools for the current user (no admin rights).

        Usage:
          DevToolsManager                      Open the desktop UI.
          DevToolsManager setup [options]      Install / activate tools without UI (scriptable).
          DevToolsManager status               Show what is installed and active.
          DevToolsManager cleanup [--dry-run]  Remove inactive versions (active ones stay).
          DevToolsManager cleanup --all [--force] [--dry-run]
                                               Remove everything this tool installed and changed (all
                                               versions, packages, shortcuts, PATH and terminal setup),
                                               e.g. after an exam. --force ends programs still running
                                               from the install location. IDE settings and pi's model
                                               configuration are kept.
          DevToolsManager launch <ide>         Start an IDE (rider, webstorm, intellij, datagrip, vscode) with
                                               the managed .NET / Node.js first on PATH (the Start Menu
                                               shortcuts on Windows use this).
          DevToolsManager --help | --version

        Setup options (each component option takes an optional version; default: latest):
          --dotnet [latest|11|11.0|11.0.100]   .NET SDK: newest stable, a channel, or an exact SDK.
          --node [lts|26|26.14.0]              Node.js incl. npm/npx (latest = newest LTS).
          --rider [latest|2026|2026.1.1]       JetBrains Rider. An exact version wins; otherwise a prefix
                                               such as 2026 picks the newest 2026.x release.
          --webstorm [latest|<version>]        JetBrains WebStorm.
          --intellij [latest|<version>]        IntelliJ IDEA.
          --datagrip [latest|<version>]        JetBrains DataGrip.
          --vscode [latest|<version>]          Visual Studio Code (user-local archive build).
          --vscode-extension <ext>             VS Code extension to install; repeatable or comma-separated.
                                               <ext> = publisher.name, publisher.name@1.2.3 or a .vsix path
                                               (.vsix files are always (re)installed).
                                               Goes to the managed VS Code, else to a system VS Code.
          --vscode-cli <path>                  Install extensions via this 'code' launcher instead.
          --pi [latest|<version>]              pi coding agent (pi.dev); needs Node.js (--node).
          --pi-base-url <url>                  Configure an OpenAI-compatible (chat completions) model
          --pi-model <name>                    for pi and make it the default.
          --pi-api-key <key>                   Optional: without a key, an existing key is kept, or users
          --pi-api-key-env <VAR>               enter it in the UI (pi page). Prefer --pi-api-key-env to keep
                                               the key out of the process list and shell history.
          --pi-provider <id>                   Provider id in pi's models.json (default: custom).
          --npm-package <name[@version]>       Global npm package (e.g. @angular/cli, typescript@5); needs
                                               Node.js (--node). Repeatable or comma-separated.
          --dotnet-tool <id[@version]>         .NET tool from nuget.org (e.g. dotnet-ef, dotnet-ef@9); uses the
                                               managed .NET SDK, else a dotnet on PATH. Repeatable.
                                               Both are installed below the install location and put on PATH.
          --jetbrains-plugin <ide>:<id>[,...]  JetBrains Marketplace plugin (the "Plugin ID" from its page) for
                                               rider, webstorm, intellij or datagrip, e.g.
                                               rider:izhangzhihao.rainbow.brackets. The IDE must be closed.
          --db-driver <ide>:<driver>[,...]     Download database drivers for the IDE's database tools
                                               (experimental): postgresql, sqlite, mongodb, oracle, mysql,
                                               mariadb, sqlserver, h2 — e.g. datagrip:postgresql,sqlite.
          --config <file>                      Read settings from a setup config file (see below).
          --ignore-system                      Install even if exactly that version is already installed
                                               system-wide (by default such a step is skipped).
          --install-cache <dir>                Use this install cache instead of looking for one (see below).
          --download-only <dir>                Install nothing: download everything the setup needs into the
                                               install cache <dir> instead (adds to an existing one).
          --platform <rid>[,...]               With --download-only: the platforms to download for —
                                               linux-x64, linux-arm64, win-x64, win-arm64 or all
                                               (default: linux-x64,win-x64).
          --dry-run                            Show what would happen; change nothing.

        Steps are idempotent: already installed and active → skipped; installed but inactive → activated;
        exactly that version installed system-wide (package manager, Toolbox, nvm, ...) → skipped.
        Every setup run is recorded and shown in the UI (Overview page), with the API key redacted.
        Every run (and every start of the UI) also sets JETBRAINS_LICENSE_SERVER for the user, so the
        JetBrains IDEs offer the school's license server on activation (override or turn off with
        DEVTOOLS_MANAGER_JETBRAINS_LICENSE_SERVER=<url>|none).

        Install cache: setups are copied from an install cache instead of being downloaded, checked
        against the vendors' checksums; whatever is missing or damaged there is downloaded. With a
        cache, 'latest' (and a version line like 'dotnet 11') means the newest version in the cache, so a
        whole class gets the same versions. The cache is, in this order: --install-cache <dir> (or an
        'install-cache <dir>' line in a setup block); DEVTOOLS_MANAGER_INSTALL_CACHE=<dir>|none;
        _install-cache on the all drive (DEVTOOLS_MANAGER_ALL_DRIVE=<dir>, else found from the user name:
        user ab3x01 → share ab3xall). Fill one with the class's setup block plus --download-only, e.g.
          DevToolsManager setup --config class.txt --download-only /media/stick/_install-cache
        JetBrains plugins and database drivers are not cached (the IDEs download them).

        Exit codes: 0 success, 1 at least one step failed, 2 invalid usage, 130 cancelled.

        Setup config file / block: the same settings without "--", one per line — e.g. handed out to a
        class and pasted into the UI ("Class setup" page) or passed with --config. '#' starts a comment.
            # Software Development, 3rd year
            dotnet 11
            rider
            vscode
            vscode-extension ms-dotnettools.csdevkit
            dotnet-tool dotnet-ef
            npm-package @angular/cli
            jetbrains-plugin rider:izhangzhihao.rainbow.brackets
            db-driver datagrip:postgresql,sqlite

        Example:
          DevToolsManager setup --dotnet 11 --rider --vscode \
            --vscode-extension ms-dotnettools.csdevkit --vscode-extension ms-dotnettools.csharp
        """;
}
