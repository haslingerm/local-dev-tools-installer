# Dev Tools Manager

Dev Tools Manager installs and manages developer tools in your user profile — **no admin rights
needed**. It is a single executable: double-click it for the desktop UI, or run it from a terminal
or script with command-line options for a fully unattended (headless) setup.

It manages:

| Component | Notes |
|---|---|
| .NET SDK | Sets `PATH` / `DOTNET_ROOT` for the user; switch between installed SDKs |
| Node.js | Official binary build incl. `npm`, `npx`, `corepack`; put on the user `PATH` |
| pi coding agent ([pi.dev](https://pi.dev)) | Installed with the managed Node.js; model configuration included |
| JetBrains Rider, WebStorm | Start Menu / `.desktop` launcher |
| Visual Studio Code | User-local archive build with launcher |
| VS Code extensions | For the managed VS Code **or a VS Code already installed on the system** |

Every download is verified against the vendor's published SHA-256/SHA-512 checksum before it is
extracted. Each product keeps an *active* version pointer, so updating or switching versions is
atomic, and old versions can be removed in the Cleanup tab.

Supported platforms: Linux and Windows (x64; arm64 where the vendors publish builds).
Release binaries are published for `linux-x64` and `win-x64`.

## Desktop UI

Start `DevToolsManager` without arguments (or double-click it).

- **Overview** — what is installed and active (with versions and locations), the configured pi
  model, VS Code extensions, and the results of recent scripted setup runs.
- **One tab per product** — install the latest version with one click, update, open the IDE,
  or pick any older version under *Show all versions*.
- **VS Code tab** — manage extensions: install by id (`publisher.name`, optionally `@version`) or
  from a local `.vsix`, remove extensions. If both a managed and a system VS Code exist, choose
  which one to manage.
- **pi tab** — install/update pi and configure its model: base URL, model name and provider id
  are shown and editable; the API key has its own field, so a scripted setup can prepare
  everything else and users only paste their key.
- **Cleanup** — remove old versions; active versions are protected.

## Headless / scripted setup

```text
DevToolsManager setup [options]      install / activate tools without UI
DevToolsManager status               show what is installed and active
DevToolsManager --help | --version
```

Component options take an optional version; without one, the latest release is used.

| Option | Meaning |
|---|---|
| `--dotnet [latest\|11\|11.0\|11.0.100]` | Newest stable SDK, the newest SDK of a channel, or an exact SDK |
| `--node [lts\|26\|26.14.0]` | Node.js; `latest`/`lts` = newest LTS release |
| `--rider [latest\|2026\|2026.1.1]` | JetBrains Rider. An exact version wins; otherwise a prefix such as `2026` picks the newest `2026.x` release (same for all components) |
| `--webstorm [latest\|<version>]` | JetBrains WebStorm |
| `--vscode [latest\|<version>]` | Visual Studio Code |
| `--vscode-extension <ext>` | Extension to install: `publisher.name`, `publisher.name@1.2.3` or a `.vsix` path. Repeatable or comma-separated |
| `--vscode-cli <path>` | Install extensions through this `code` launcher instead of the auto-detected one |
| `--pi [latest\|<version>]` | pi coding agent (needs Node.js, e.g. `--node`) |
| `--pi-base-url <url>` | Base URL of an OpenAI-compatible (chat completions) API |
| `--pi-model <name>` | Model name; becomes pi's default model |
| `--pi-api-key <key>` / `--pi-api-key-env <VAR>` | Optional API key (or the name of an environment variable holding it) |
| `--pi-provider <id>` | Provider id in pi's `models.json` (default: `custom`) |
| `--dry-run` | Resolve versions and show what would happen without changing anything |

Behaviour:

- **Idempotent** — a version that is already installed and active is skipped; an installed but
  inactive version is activated. Running the same script twice is safe (`.vsix` files are the
  exception: they are always reinstalled).
- **Independent steps** — a failing step is reported and the remaining steps still run.
- **Exit codes** — `0` success, `1` at least one step failed, `2` invalid usage, `130` cancelled.
- **Audit trail** — every run is recorded (API keys redacted) and shown in the UI's Overview tab;
  `status` prints the current state.
- **VS Code extensions** go to the managed VS Code if there is one, otherwise to a VS Code found
  on the system (`PATH` and the default install locations), unless `--vscode-cli` is given.
- New `PATH` entries apply to new terminals / after logging in again.

### Examples

.NET 11, Rider and VS Code with two extensions:

```bash
DevToolsManager setup --dotnet 11 --rider --vscode \
  --vscode-extension ms-dotnettools.csdevkit \
  --vscode-extension ms-dotnettools.csharp
```

Web development with Node.js LTS, WebStorm and pi using a self-hosted model — the API key is left
out and entered by each user in the pi tab of the UI:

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

## pi model configuration

pi reads custom models from `models.json` and the default model from `settings.json` in its agent
directory (`$PI_CODING_AGENT_DIR`, default `~/.pi/agent`). Dev Tools Manager writes a provider
entry of type `openai-completions` with your base URL, model name and (when given) API key, makes
it the default, and keeps all other providers and settings. `models.json` is readable only by you
(on Linux: mode `0600`). Keys starting with `!` are rejected because pi would execute them as a
shell command.

## Offline installs (sideloading)

Archives placed next to the executable or in the data directory's `sideload/` (.NET) or
`sideload-ides/` (IDEs, VS Code) folder are offered in the UI and installed without downloading:

- .NET: the official `dotnet-sdk-<version>-<rid>.tar.gz|.zip`
- JetBrains: the official `Rider-<version>.tar.gz`, `Rider-<version>.win.zip`, `-aarch64` variants
- VS Code: `VSCode-<platform>-<version>.zip|.tar.gz`, e.g. the official
  `VSCode-win32-x64-1.148.0.zip`; rename the Linux download to `VSCode-linux-x64-<version>.tar.gz`

A sideloaded archive that matches a catalog release is verified against the catalog checksum when
the catalog is reachable; otherwise (offline, or no catalog entry) it is installed as unverified,
with stricter extraction limits.

## Data locations

| | Linux | Windows |
|---|---|---|
| Data root | `${XDG_DATA_HOME:-~/.local/share}/dev-tools-manager` | `%LOCALAPPDATA%\DevToolsManager` |
| Environment | marked blocks in `~/.profile`, `~/.bashrc`, `~/.zshrc`; fish `conf.d` | user `Path` / `DOTNET_ROOT` registry values |

Below the data root: `sdks/` (.NET), `ides/<product>/<version>` (IDEs, VS Code, Node.js),
`npm-global/` (pi), `cache/`, `state.json` and `setup-history.json`.

Existing system-wide installations (from an administrator, a package manager or JetBrains
Toolbox) are left untouched.

## Building from source

Prerequisite: .NET SDK 11 (pinned via `global.json`).

```bash
dotnet restore DevToolsManager.slnx --locked-mode
dotnet build DevToolsManager.slnx -c Release
dotnet test                      # Microsoft.Testing.Platform runner (see global.json)
dotnet run --project DevToolsManager.App -- --help
```

Single-file release binaries:

```bash
./publish.sh      # writes publish/linux-x64/DevToolsManager and publish/win-x64/DevToolsManager.exe
```

Project structure:

- `DevToolsManager.App` — Avalonia desktop UI and the executable's entry point
- `DevToolsManager.Cli` — command-line parsing, headless host, shared service registration
- `DevToolsManager.Core` — catalogs, installers, discovery, state, platform integration, setup engine
- `DevToolsManager.Core.Tests` — xUnit v3 tests (NSubstitute for platform/process doubles); the
  Linux integration tests use a sandboxed `HOME` and never touch your real shell files

Shared build settings live in `Directory.Build.props`: target framework `net11.0`, version,
nullable, lock files, the HTL Leonding analyzers, and .NET 11 runtime async
(`<Features>runtime-async=on</Features>`).

The release workflow (`.github/workflows/release.yml`, manual dispatch) runs the tests,
publishes both binaries with the requested version and creates a GitHub release.

## License

Copyright (C) 2026 Markus Haslinger

This program is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. See [LICENSE](LICENSE).
