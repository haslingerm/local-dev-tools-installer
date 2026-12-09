# Dev Tools Manager

Dev Tools Manager installs and manages developer tools for the current user — **no admin rights
needed**. It is a single executable: double-click it for the desktop UI, or run it from a terminal
or script with command-line options for a fully unattended (headless) setup.

Download the zip for your platform from the releases page and extract it. On Linux the extracted
`DevToolsManager` keeps its executable bit (a binary downloaded on its own would need
`chmod +x DevToolsManager` first).

**First start on Linux:** GNOME Files (Ubuntu) and other file managers do not run programs on
double-click. Right-click `DevToolsManager` → **Run as a Program**, or run `./DevToolsManager` in a
terminal. From then on it is in the application menu as *Dev Tools Manager* (on Windows also in the
Start Menu): every start copies the program into the install location (`bin/`) and adds the menu
entry, so the downloaded file can be deleted.

![Dev Tools Manager: the Overview page with the navigation sidebar](docs/screenshots/overview.png)

It manages:

| Component | Notes |
|---|---|
| .NET SDK | Sets `PATH` / `DOTNET_ROOT` for the user (ahead of a system-wide .NET); switch between installed SDKs |
| Node.js | Official binary build incl. `npm`, `npx`, `corepack`; put on the user `PATH` (ahead of a system-wide Node.js) |
| pi coding agent ([pi.dev](https://pi.dev)) | Installed with the managed Node.js; model configuration included |
| JetBrains Rider, WebStorm, IntelliJ IDEA, DataGrip | Start Menu / `.desktop` launcher that starts the IDE with the managed .NET / Node.js |
| Visual Studio Code | User-local archive build with launcher |
| VS Code extensions | For the managed VS Code **or a VS Code already installed on the system** |
| Global npm packages | e.g. `@angular/cli`, `typescript`; installed with the managed Node.js |
| .NET tools | e.g. `dotnet-ef`; from nuget.org, with the managed .NET SDK (or a `dotnet` on PATH) |
| JetBrains plugins | From the JetBrains Marketplace, for the managed **or a system / Toolbox** IDE |
| JetBrains database drivers | PostgreSQL, SQLite, MongoDB, Oracle, MySQL, MariaDB, SQL Server, H2 — pre-downloaded for DataGrip and the Database tool window of IntelliJ IDEA, Rider and WebStorm (experimental) |
| JetBrains license server | `JETBRAINS_LICENSE_SERVER` set for the user (see [below](#jetbrains-license-server)) |

Every download is verified against the vendor's published SHA-256/SHA-512 checksum before it is
extracted. Each product keeps an *active* version pointer, so updating or switching versions is
atomic, and old versions can be removed on the Cleanup page.

Installations that already exist on the computer (package manager, official installer, JetBrains
Toolbox, nvm, pi's own installer, ...) are detected and shown next to every tool, so nobody
installs a second copy of what is already there. They are never changed.

Supported platforms: Linux and Windows (x64; arm64 where the vendors publish builds).
Release binaries are published for `linux-x64` and `win-x64`.

## Desktop UI

Start `DevToolsManager` without arguments (or double-click it). A sidebar on the left lists the
pages and, for each tool, the installed version (or `system: <version>` for an installation made
by other means).

- **Overview** (start page) — what is installed and active (with versions and locations), what is
  installed system-wide, the configured pi model, VS Code extensions, and the results of recent
  setup runs. Links to the instructions.
- **Instructions** — a short guide for first-time users.
- **Class setup** — paste a [setup block](#setup-blocks-class-setup) (e.g. handed out by a
  teacher) or open it from a file, preview it and install everything in it with one click.
- **One page per tool** — shows any system-wide installation first ("Already installed on this
  computer", with version and location), then installs the latest version with one click,
  updates, opens the IDE, or picks any older version under *Show all versions*.
- **VS Code page** — manage extensions: install by id (`publisher.name`, optionally `@version`) or
  from a local `.vsix`, remove extensions. If both a managed and a system VS Code exist, choose
  which one to manage.
- **pi page** — install/update pi and configure its model: base URL, model name and provider id
  are shown and editable; the API key has its own field, so a scripted setup can prepare
  everything else and users only paste their key.
- **Cleanup** — remove versions with two clicks (*Remove*, then *Confirm?*); removing the active
  version switches to the newest other one (headless: `cleanup` removes all inactive versions).
  *Remove everything* removes all that this tool installed and changed, also the active versions
  (headless: `cleanup --all`), e.g. at the end of an exam.

Every installed IDE has an **Open** button on its page and on the Overview.

![Node.js page: a system-wide Node.js is detected and shown before installing](docs/screenshots/nodejs.png)

![Cleanup page: managed versions with their size, and Remove everything](docs/screenshots/cleanup.png)

## Setup blocks (class setup)

A setup block is a plain-text list of the tools to install — the [command-line
options](#headless--scripted-setup) without the leading `--`, one per line. Hand it out to a
class; students paste it on the **Class setup** page (or open it as a file) and click
*Install all*. The same block works headless with `DevToolsManager setup --config <file>`.

```text
# Software Development, 3rd year
dotnet 11
rider
vscode
vscode-extension ms-dotnettools.csdevkit
vscode-extension ms-dotnettools.csharp
dotnet-tool dotnet-ef
jetbrains-plugin rider:izhangzhihao.rainbow.brackets
db-driver rider:postgresql,sqlite

# Node.js and the pi coding agent with the school's model
# (each student enters their own API key on the pi page)
node lts
npm-package @angular/cli
pi
pi-base-url https://llm.example.com/v1
pi-model my-model
```

- One setting per line: `name [value]`; `name = value`, `name: value` and a leading `--` work too.
  Without a version, the latest release is installed.
- `#` (at the start of a line or after a space) and `//` start comments; blank lines are ignored.
- A pasted command line (`DevToolsManager setup --dotnet 11 --rider ...`, also with `\`, `^` or
  `` ` `` line continuations) is accepted as well.
- Unknown settings are reported with their line number before anything is installed.
- *Preview* shows what would happen without changing anything (like `--dry-run`).
- A tool whose exact version is already installed system-wide is skipped; add the line
  `ignore-system` to install it anyway.

![Class setup page with a pasted setup block](docs/screenshots/class-setup.png)

## Headless / scripted setup

```text
DevToolsManager setup [options]      install / activate tools without UI
DevToolsManager status               show what is installed and active (and where)
DevToolsManager cleanup [--all] [--force] [--dry-run]
                                     remove inactive versions, or with --all everything
DevToolsManager launch <ide>         start an IDE with the managed tools first on PATH
DevToolsManager --help | --version
```

Component options take an optional version; without one, the latest release is used.

| Option | Meaning |
|---|---|
| `--dotnet [latest\|11\|11.0\|11.0.100]` | Newest stable SDK, the newest SDK of a channel, or an exact SDK |
| `--node [lts\|26\|26.14.0]` | Node.js; `latest`/`lts` = newest LTS release |
| `--rider [latest\|2026\|2026.1.1]` | JetBrains Rider. An exact version wins; otherwise a prefix such as `2026` picks the newest `2026.x` release (same for all components) |
| `--webstorm [latest\|<version>]` | JetBrains WebStorm |
| `--intellij [latest\|<version>]` | IntelliJ IDEA (the unified distribution) |
| `--datagrip [latest\|<version>]` | JetBrains DataGrip |
| `--vscode [latest\|<version>]` | Visual Studio Code |
| `--vscode-extension <ext>` | Extension to install: `publisher.name`, `publisher.name@1.2.3` or a `.vsix` path. Repeatable or comma-separated |
| `--vscode-cli <path>` | Install extensions through this `code` launcher instead of the auto-detected one |
| `--pi [latest\|<version>]` | pi coding agent (needs Node.js, e.g. `--node`) |
| `--pi-base-url <url>` | Base URL of an OpenAI-compatible (chat completions) API |
| `--pi-model <name>` | Model name; becomes pi's default model |
| `--pi-api-key <key>` / `--pi-api-key-env <VAR>` | Optional API key (or the name of an environment variable holding it) |
| `--pi-provider <id>` | Provider id in pi's `models.json` (default: `custom`) |
| `--npm-package <name[@version]>` | Global npm package, e.g. `@angular/cli`, `typescript@5` (version, range or dist-tag). Needs Node.js. Repeatable or comma-separated |
| `--dotnet-tool <id[@version]>` | .NET tool, e.g. `dotnet-ef`, `dotnet-ef@9` (newest 9.x). Repeatable or comma-separated |
| `--jetbrains-plugin <ide>:<id>[,...]` | JetBrains Marketplace plugin for `rider`, `webstorm`, `intellij` or `datagrip`, by its *Plugin ID* (on its Marketplace page), e.g. `rider:izhangzhihao.rainbow.brackets`. An id without `<ide>:` belongs to the previous IDE |
| `--db-driver <ide>:<driver>[,...]` | Database drivers for that IDE (experimental): `postgresql`, `sqlite`, `mongodb`, `oracle`, `mysql`, `mariadb`, `sqlserver`, `h2`, e.g. `datagrip:postgresql,sqlite` |
| `--config <file>` | Read settings from a [setup block](#setup-blocks-class-setup) file; can be combined with other options |
| `--ignore-system` | Install even if exactly the resolved version is already installed system-wide |
| `--dry-run` | Resolve versions and show what would happen without changing anything |

Behaviour:

- **Idempotent** — a version that is already installed and active is skipped; an installed but
  inactive version is activated. A version that is already installed system-wide (not by this
  tool) is skipped too, unless `--ignore-system` is given. Running the same script twice is safe (`.vsix` files are the
  exception: they are always reinstalled).
- **Independent steps** — a failing step is reported and the remaining steps still run.
- **Exit codes** — `0` success, `1` at least one step failed, `2` invalid usage, `130` cancelled.
- **Audit trail** — every run (headless or class setup) is recorded (API keys redacted) and shown
  on the UI's Overview page; `status` prints the current state, including system-wide installations.
- **VS Code extensions** go to the managed VS Code if there is one, otherwise to a VS Code found
  on the system (`PATH` and the default install locations), unless `--vscode-cli` is given.
- New `PATH` entries apply to new terminals / after logging in again. The output names the
  install location and the directory of every installed version.

Global npm packages go to `npm-global/` and .NET tools to `dotnet-tools/` below the install
location (not to `%APPDATA%\npm` / `~/.dotnet/tools` in the profile); both folders are put on the
user `PATH`, so they work in every terminal and IDE, and `dotnet ef` finds `dotnet-ef`. The user's
`~/.npmrc` gets `prefix=<install location>/npm-global` (unless it sets a prefix already), so a
`npm install -g` typed later lands there as well. A .NET tool needs a matching .NET runtime: e.g.
`dotnet-ef@9` needs .NET 9 — install the tool version that matches the SDK.

### JetBrains plugins and database drivers

Both go to the IDE installed by this tool, otherwise to a system-wide one (JetBrains Toolbox, a
package): into the IDE's own settings, so every version keeps its plugins and drivers. They use
the IDE's own headless commands, which start it without a window for a few seconds — the IDE
**must be closed** (the step fails otherwise and says so).

- Plugins: `<ide> installPlugins <id>` ([documented by JetBrains](https://www.jetbrains.com/help/idea/install-plugins-from-the-command-line.html));
  the newest version compatible with the IDE. Unknown ids fail with a hint.
- Database drivers (**experimental**): the database plugin's `dumpArtifacts` command downloads the
  drivers (as on *Download missing driver files*) into the IDE's driver cache
  (`<settings>/jdbc-drivers`), and the tool selects them in `options/databaseDrivers.xml` the way the
  IDE does after a download. So connecting to e.g. PostgreSQL works offline, without the download
  prompt. Undocumented by JetBrains and therefore experimental; if the IDE wants a different
  version, it simply offers the usual download.

### JetBrains license server

Every start of the app and every `setup` run sets the user environment variable
`JETBRAINS_LICENSE_SERVER=http://ghost.htl-leonding.ac.at:8081` — also when nothing else is
installed. JetBrains IDEs read it at start ([automatic server discovery](https://www.jetbrains.com/help/license_server/configure_automatic_server_discovery.html))
and pre-fill the license server address on activation: students only click *Activate*. A license
server URL the IDE already used takes precedence. Windows: in `HKCU\Environment`, for programs
started afterwards. Linux: in `~/.config/environment.d/60-dev-tools-manager.conf`, read by the
desktop session at the next login, and by the IDE launchers of this tool right away.
`DEVTOOLS_MANAGER_JETBRAINS_LICENSE_SERVER=<url>` overrides the URL, `=none` turns it off.
`cleanup --all` removes it.

### Cleanup (e.g. after an exam)

```text
DevToolsManager cleanup                    remove all inactive versions (active versions stay)
DevToolsManager cleanup --all              remove everything this tool installed and changed
DevToolsManager cleanup --all --force      ... and end programs still running from the install location
```

`cleanup --all` removes all .NET SDKs, IDEs, Node.js versions, global packages and .NET tools,
the shortcuts, the `PATH` / `DOTNET_ROOT` entries, the terminal setup (rc-file blocks; on Windows
the cmd `AutoRun` and PowerShell profile blocks), its `~/.npmrc` prefix line, the
`JETBRAINS_LICENSE_SERVER` variable and the *Dev Tools Manager* menu entry. Sideload archives
in the install location, IDE settings and pi's model configuration are kept. Without `--force`, it
stops before deleting anything if a program (an IDE, `node`, ...) is still running from the install
location. `--dry-run` lists what would be removed.

### Examples

.NET 11, Rider and VS Code with two extensions:

```bash
DevToolsManager setup --dotnet 11 --rider --vscode \
  --vscode-extension ms-dotnettools.csdevkit \
  --vscode-extension ms-dotnettools.csharp
```

Web development with Node.js LTS, WebStorm and pi using a self-hosted model — the API key is left
out and entered by each user on the pi page of the UI:

```bash
DevToolsManager setup --node --webstorm --pi \
  --pi-base-url https://llm.example.com/v1 --pi-model my-model
```

The same with the key taken from an environment variable (keeps it out of the process list and
shell history):

```bash
export PI_KEY=...   # e.g. from your secret store
DevToolsManager setup --node --pi \
  --pi-base-url https://llm.example.com/v1 --pi-model my-model --pi-api-key-env PI_KEY
```

Add extensions to a VS Code that is already installed on the machine:

```bash
DevToolsManager setup --vscode-extension ms-python.python,ms-toolsai.jupyter
```

Offline extension from a file, and a dry run first:

```bash
DevToolsManager setup --vscode-extension ./my-extension-1.0.0.vsix --dry-run
```

### Windows notes

The Windows build is a GUI executable (so double-clicking it shows no console window). Its output
appears in the console it was started from, but interactive `cmd` and PowerShell do not wait for
GUI executables — wait explicitly to get the exit code and to keep later commands from starting
early. Batch files (`.cmd`/`.bat`) wait on their own.

```bat
start "" /wait DevToolsManager.exe setup --dotnet 11 --rider
echo %ERRORLEVEL%
```

```powershell
# PowerShell, including GitHub Actions / CI runners
$p = Start-Process .\DevToolsManager.exe -ArgumentList 'setup','--dotnet','11','--rider' -NoNewWindow -Wait -PassThru
$p.ExitCode
```

pi needs a bash on Windows (e.g. Git for Windows); see the pi documentation.

**Managed tools come first in new terminals.** Windows builds a program's `PATH` from the
machine `PATH` followed by the user `PATH`, and only administrators can change the machine part —
so a user `PATH` entry alone never beats e.g. `C:\Program Files\dotnet` or `C:\Program Files\nodejs`.
Dev Tools Manager therefore also sets up the terminals (no admin rights needed):

- **cmd**: a command in the per-user `AutoRun` value (`HKCU\Software\Microsoft\Command Processor`)
  puts the managed directories first. Other `AutoRun` commands (clink, conda, ...) are kept.
- **PowerShell** (Windows PowerShell and PowerShell 7): a marked block in `profile.ps1` in
  `Documents\WindowsPowerShell` and `Documents\PowerShell` does the same. Windows PowerShell only
  runs a profile if the execution policy allows local scripts: if no policy was chosen (the
  client default, *Restricted*), the current user's policy is set to `RemoteSigned` (what Windows'
  *For developers* settings page does). A policy set by group policy, an administrator or the
  user is left alone, and the output says that the profile was skipped.

IDEs get the same: their Start Menu shortcuts run a copy of Dev Tools Manager kept in the install
location (`bin\DevToolsManager.exe launch <ide>`, no console window), which starts the IDE with the
managed directories first on `PATH` and `DOTNET_ROOT` set — so Rider builds with the managed .NET SDK
and VS Code finds the managed Node.js. The *Open* buttons do the same. Other programs started from
Explorer still see a system-wide version first.

## pi model configuration

pi reads custom models from `models.json` and the default model from `settings.json` in its agent
directory (`$PI_CODING_AGENT_DIR`, default `~/.pi/agent`). Dev Tools Manager writes a provider
entry of type `openai-completions` with your base URL, model name and (when given) API key, makes
it the default, and keeps all other providers and settings. `models.json` is readable only by you
(on Linux: mode `0600`). Keys starting with `!` are rejected because pi would execute them as a
shell command.

## Install cache (the class's all drive)

So a class of students does not download the same gigabytes thirty times, installs can copy
the archives and packages from an **install cache**, a directory with a `manifest.json`. That is
usually `_install-cache` on the class's read-only all drive. Every copied file is checked against
the vendor's checksum recorded in the manifest. Anything missing or damaged in the cache is
downloaded as usual, so a cache never stops an install.

With a cache, `latest` and version lines (`dotnet 11`, `node 24`, `dotnet-tool dotnet-ef@9`) mean
the newest version **in the cache**. That way the whole class gets the same versions, and the
catalogs are not even asked. Exact versions that are not in the cache are downloaded.

**Filling a cache.** Run the class's setup with `--download-only <dir>` to download everything it
needs into `<dir>` instead of installing it, then copy `<dir>` to `_install-cache` on the all drive:

```bash
DevToolsManager setup --config class-3x.txt --download-only ./_install-cache
DevToolsManager setup --config class-3x.txt --download-only ./_install-cache --platform all
```

- `--platform linux-x64,win-x64` is the default; `all` adds `linux-arm64` and `win-arm64`.
- Running it again adds to the cache: files already in it are not downloaded again. Both
  `--dry-run` and setup blocks (`download-only <dir>`) work.
- What it fills:
  - **.NET SDKs, JetBrains IDEs, VS Code and Node.js**: archives per platform.
  - **.NET tools**: `.nupkg` files.
  - **npm packages and pi**: an npm cache with all their dependencies. This needs Node.js: the
    managed one, or the one put into the same cache, so list `node` in the setup.
  - **VS Code extensions**: the `.vsix` per platform, plus their dependencies and extension-pack
    members.
- JetBrains plugins and database drivers are not cached; the IDE downloads them.

**Finding the cache**, first match wins:

1. `--install-cache <dir>`, or an `install-cache <dir>` line in a setup block.
2. `DEVTOOLS_MANAGER_INSTALL_CACHE=<dir>`; `none` turns the install cache off.
3. `_install-cache` on the all drive:
   - `DEVTOOLS_MANAGER_ALL_DRIVE=<dir>`, if set.
   - Otherwise the first existing location configured in `AllDrive.cs` for the OS.
   - Otherwise a mounted network share named after the user: the user name without its trailing
     digits plus `all` (`ab3x01` → `ab3xall`). On Windows this is a mapped drive whose UNC path
     ends in `\ab3xall`. On Linux it is a CIFS/NFS mount or a GNOME (gvfs) mount of that share.

`DevToolsManager status` and every setup run print which cache is used.

## Offline installs (sideloading)

Archives placed next to the executable or in the data directory's `sideload/` (.NET) or
`sideload-ides/` (IDEs, VS Code) folder are offered in the UI and installed without downloading:

- .NET: the official `dotnet-sdk-<version>-<rid>.tar.gz|.zip`
- JetBrains: the official `Rider-<version>.tar.gz`, `Rider-<version>.win.zip`, `-aarch64` variants
  (likewise `WebStorm-`, `idea-` for IntelliJ IDEA and `datagrip-`)
- VS Code: `VSCode-<platform>-<version>.zip|.tar.gz`, e.g. the official
  `VSCode-win32-x64-1.148.0.zip`; rename the Linux download to `VSCode-linux-x64-<version>.tar.gz`

A sideloaded archive that matches a catalog release is verified against the catalog checksum when
the catalog is reachable; otherwise (offline, or no catalog entry) it is installed as unverified,
with stricter extraction limits.

## Data locations

| | Linux | Windows |
|---|---|---|
| Data root | `${XDG_DATA_HOME:-~/.local/share}/dev-tools-manager` | `%SystemDrive%\DevTools\<user name>` (outside the user profile) |
| Environment | marked blocks in `~/.profile`, `~/.bashrc`, `~/.zshrc`; fish `conf.d` | user `Path` / `DOTNET_ROOT` registry values, cmd `AutoRun`, PowerShell `profile.ps1` |

The data root is shown on the Overview page and by `status`. Set `DEVTOOLS_MANAGER_HOME` to an
absolute path to use another location (e.g. a second drive).

On Linux, centrally managed homes (LDAP / Active Directory users with NFS or SMB home directories)
have the same problem as small Windows profiles: quotas, and slow installs over the network. Linux
has no standard folder outside the home that every user may write to, so ask the administrators for
a local per-user folder (e.g. `/local/$USER`) and set `DEVTOOLS_MANAGER_HOME` to it, e.g. in
`/etc/profile.d/`. The Overview and `status` point this out when the install location is on a
network file system. The rc-file blocks only take effect where their folder exists, so a roaming
home is harmless on computers without the installation.

On Windows, user profiles are often small (quotas, roaming profiles), so the data lives in
`C:\DevTools\<user name>` instead. Several users can share a computer safely: `C:\DevTools` is
created so that users can only add their own folder (no non-admin can rename, delete or
re-permission it), and each user's folder is accessible to that user, SYSTEM and Administrators
only. If an existing `C:\DevTools` or user folder does not meet that (or the folder cannot be
created), the profile (`%LOCALAPPDATA%\DevToolsManager`) is used and the Overview says why.
Installations made by version 0.11 or earlier stay in `%LOCALAPPDATA%\DevToolsManager`; remove
that folder and install again to move out of the profile.

Below the data root: `sdks/` (.NET), `ides/<product>/<version>` (IDEs, VS Code, Node.js),
`npm-global/` (pi and other npm packages), `dotnet-tools/`, `bin/` (Windows: the launcher used by
the Start Menu shortcuts), `cache/`, `state.json` and `setup-history.json`.

Existing system-wide installations (from an administrator, a package manager, JetBrains
Toolbox or nvm) are detected and shown, but left untouched.

## Building from source

Prerequisite: .NET SDK 11 (pinned via `global.json`).

```bash
dotnet restore DevToolsManager.slnx --locked-mode
dotnet build DevToolsManager.slnx -c Release
dotnet test                      # Microsoft.Testing.Platform runner (see global.json)
dotnet run --project DevToolsManager.App -- --help
```

Single-file release binaries (self-contained and trimmed, about 22–24 MB):

```bash
./publish.sh      # writes publish/linux-x64/DevToolsManager and publish/win-x64/DevToolsManager.exe
```

The binaries are trimmed, so the code must stay trim-safe: no reflection-based
`System.Text.Json` (use the source-generated contexts in `Core/Util/JsonContexts.cs`), no
name-based view lookup (register new views in `ViewLocator`), and source-generated interop only
(`LibraryImport`, `GeneratedComInterface`; see `Core/Platform/WindowsNative.cs`). The trim
analyzer reports violations at build time. Native AOT works too, but is larger here (≈44 MB in
three files: no single-file compression, and the SkiaSharp/HarfBuzz native libraries stay separate).

Project structure:

- `DevToolsManager.App` — Avalonia desktop UI and the executable's entry point
- `DevToolsManager.Cli` — command-line parsing, headless host, shared service registration
- `DevToolsManager.Core` — catalogs, installers, discovery, state, platform integration, setup engine
- `DevToolsManager.Core.Tests` — xUnit v3 tests (NSubstitute for platform/process doubles); the
  Linux integration tests use a sandboxed `HOME` and never touch your real shell files

Shared build settings live in `Directory.Build.props`: target framework `net11.0`, version,
nullable, lock files, the HTL Leonding analyzers, and .NET 11 runtime async
(`<Features>runtime-async=on</Features>`).

CI:

- `.github/workflows/build_and_test.yml` — on pushes to and pull requests into `main`: locked
  restore, build and tests on Linux and Windows, plus a trimmed publish that fails on trim warnings.
- `.github/workflows/release.yml` (manual dispatch) — runs the tests, publishes both trimmed
  binaries with the requested version (trim warnings fail the release), zips them (one zip per
  platform; the Linux zip keeps the executable bit) and creates a GitHub release.

## License

Copyright (C) 2026 Markus Haslinger

This program is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. See [LICENSE](LICENSE).
