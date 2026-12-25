<div align="center">
  <img src="src/WSLCC.App/Assets/AppIcon.png" alt="WSLCC" width="120" />
  <p><strong>WSLCC | Fork in Portuguese (pt-BR), with its own fixes and features</strong></p>
  <h1><a href="https://github.com/iwvw/wslcc">Original project: iwvw/wslcc</a></h1>
  <p>WSLCC was developed by iwvw and the original project's contributors. This fork translates the interface and documentation into Brazilian Portuguese and English, fixes defects and adds features.</p>
  <p>Languages of the app: Portuguese (pt-BR), English, 简体中文</p>
</div>

[Portugues (Brasil)](README.md) | [English](README.en.md) | [简体中文](README.zh-CN.md)

## Why the fork rebuilds three SQLite DLLs for its release

WSLCC uses `Microsoft.Data.Sqlite` 10.0.11 to store local data, including the selected interface language. That package uses SQLitePCLRaw 2.1.12 to call SQLite. While inspecting the NuGet files, we found the maintainer's build directory in three DLLs. [SQLitePCLRaw 2.1.12 source](https://github.com/ericsink/SQLitePCL.raw/tree/v2.1.12)

| File | Role in the application |
| --- | --- |
| `SQLitePCLRaw.core.dll` | Provides the .NET interface for calling SQLite. |
| `SQLitePCLRaw.provider.e_sqlite3.dll` | Forwards those calls to the native `e_sqlite3.dll` library. |
| `SQLitePCLRaw.batteries_v2.dll` | Selects and initializes that provider when the application uses SQLite. |

Each DLL had a **CodeView** debug record containing the path to the `.pdb` symbol file produced during compilation. A debugger uses this path to find the symbols. The path was already present when WSLCC downloaded the dependency. The user's database and settings are stored separately from this build metadata.

This fork avoids distributing personal build paths. For the Windows x64 release, we rebuilt these three DLLs from the source for the same version. The native SQLite engine, `e_sqlite3.dll`, still comes from the original package. The release notes identify the source and provide SHA-256 hashes for checking the downloads. [Fork releases](https://github.com/mauriciomenon/wslcc/releases)

**Source and verification.** We used SQLitePCLRaw tag `v2.1.12` and mapped build paths to the neutral prefix `/_/`. We checked each assembly's name, assembly version `2.1.12.3116`, public key identity, and public and protected API signatures. Running from the extracted ZIP, WSLCC opened a temporary database, saved `pt-BR` when the language changed, and reopened in Portuguese. SQLite's integrity check on that database returned `ok`. A standard build from this repository still uses the NuGet DLLs. [Exact source commit](https://github.com/ericsink/SQLitePCL.raw/commit/ca835d21508bff43121c65081035840ac5006c4c)

The original WSLCC is MIT-licensed, copyright DSUK (2026). The three rebuilt DLLs are distributed under SQLitePCLRaw's Apache 2.0 license. Both licenses ship in the `licenses` directory. [WSLCC license](LICENSE) | [SQLitePCLRaw license](https://github.com/ericsink/SQLitePCL.raw/blob/v2.1.12/LICENSE.TXT)

## Interface language

In this fork, open **Settings > Appearance > Language** to follow the system language or choose English, Portuguese (Brazil) or Simplified Chinese. Quit WSLCC completely, including the tray icon, then reopen it to apply the change.

See the [original project documentation](https://github.com/iwvw/wslcc/tree/main/docs).

## Documentation from the original project

The sections below are an English translation of the iwvw/wslcc README. [Read the original Chinese README](https://github.com/iwvw/wslcc#readme)

WSLCC is a Windows desktop manager for WSL containers (wslc). Manage images, containers, Compose projects, volumes and logs through Microsoft's WSL Container API and the wslc CLI.

## Features

- **Dashboard.** Check the environment status, resource quotas and active sessions. Open a session terminal with one click.
- **WSL.** List the distributions and open the terminal, the files or the processes of each one. Stop, compact, export, import, install or delete a distribution. The dashboard shows the memory and CPU that containers and distributions use now.
- **Containers.** List containers with automatically retrieved website icons, inspect resource usage and details, and start, stop, restart or remove containers. Open exposed ports in a browser, launch a terminal and copy files with the option to follow symbolic links. View logs by tail length, timestamp or time range. Create containers with volumes, mounts, environment variables, health checks, network aliases and resource limits.
- **Compose.** Deploy, edit, rebuild, stop and remove projects. Follow each deployment step in the progress view and logs. Reuse local images or pull the latest versions.
- **Images.** Inspect images, digests and intermediate layers. View pull history, pull all tags, remove individual images or prune unused ones.
- **Volumes.** Manage mounted volumes and prune unused ones.
- **Networks.** List, inspect, create and remove networks. Connect or disconnect containers and prune unused networks.
- **Events.** Look up past container and network lifecycle events or watch them live.
- **Cleanup.** Prune containers, images, volumes and networks with one click.
- **Logs and auditing.** View container logs and the audit trail for operations.
- **Mini panel.** Left-click the tray icon to open a panel in the lower-right corner. Check container status, start, stop or restart containers, open exposed ports and start or stop the wslc session. Swipe down to dismiss it.
- **Error reporting.** Copy diagnostic information and open a new GitHub issue with one click.
- **Settings.** Configure the session in the official wslc `settings.yaml`, set an image registry mirror, choose the theme and background material, or start minimized to the tray. Settings are grouped in Windows 11-style cards.
- **Memory usage.** Hiding WSLCC in the tray releases the main window's pages and can reduce its working set to about 40 MB.

## Requirements

- Windows 10 or 11 (x64).
- Microsoft's WSL Containers CLI, now generally available. Update WSL with `wsl --update`. [WSL Containers documentation](https://github.com/MicrosoftDocs/wsl/blob/main/WSL/wsl-container.md)
- .NET 10 SDK for development builds.
- The framework-dependent edition also requires .NET 10 Desktop Runtime and Windows App Runtime 2.4. The self-contained edition includes its runtimes.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

The first build downloads the `Microsoft.WSL.Containers` SDK package to `nuget-packages/`. Microsoft distributes this package exclusively through GitHub releases for microsoft/WSL. You can also run `scripts/fetch-wslc-sdk.ps1` manually.

## Packaging and releases

- **Self-contained.** This larger edition includes the .NET runtime and runs after extraction.
- **Framework-dependent.** This smaller edition uses the .NET 10 Desktop Runtime and Windows App Runtime 2.4 installed on the system.

```powershell
# Self-contained (default)
powershell -ExecutionPolicy Bypass -File publish.ps1

# Framework-dependent
powershell -ExecutionPolicy Bypass -File publish.ps1 -Framework
```

Each command produces a ZIP archive containing a single application directory. Extract it and run WSLCC. Add `-InnoSetup` to also build the installer for that edition.

Pushing a tag matching `v*` triggers the GitHub Actions workflow that builds and creates a release with these files.

| Edition | ZIP archive | Installer |
| --- | --- | --- |
| Self-contained | `WSLCC-win-x64.zip` | `WSLCC-Setup.exe` |
| Framework-dependent | `WSLCC-win-x64-framework.zip` | `WSLCC-Setup-framework.exe` |

In this fork, updates from inside the app are turned off: the updater looks at the releases of the original project, and that installer replaces an installed copy of the fork. Get new versions from the [releases of this fork](https://github.com/mauriciomenon/wslcc/releases).

## Contributors

- Application icon design by [lemonno2333](https://github.com/lemonno2333).
- Project development by [DSUK](https://github.com/iwvw).

## Community

- Technology discussions on [Linux.do](https://linux.do).

## License

WSLCC uses the [MIT License](LICENSE).
