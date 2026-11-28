# Universal Software Installer

Search Microsoft's WinGet community catalog and install directly from the results. You can also save an installer or queue apps for a batch. The Windows Fresh Install profile is an optional starting point with 13 examples.

## Install software

1. Open **Software search**. Enter one or more software names, separated by commas or new lines, and select **Search**.
2. Click **Install** on a result to download and verify that package, install it at its normal location, and clean up the temporary installer when setup exits. WinGet requests silent setup where the package supports it. Windows permissions and some installers can still require input.
3. Select a result to see its publisher, version and download host. Choose **Download installer** to keep a verified copy in a folder, or **Add to queue** for batch installation.
4. For a batch, open **Installation queue**, check the apps, and choose **Install selected** for interactive setup. Check **Progress** for the session and **Installation queue** for each result. You can retry failed or cancelled items and stop after the current app.

This release covers the WinGet community catalog. It requires the current Microsoft App Installer with the WinGet app execution alias enabled. WinGet installs a version you reviewed and skips apps it detects as already installed. Some packages require an agreement in WinGet or are unavailable for particular Windows devices. Catalog coverage and installer progress vary by package. [Microsoft's WinGet documentation](https://learn.microsoft.com/en-us/windows/package-manager/winget/)

In **Saved profiles**, choose **Search for profile apps** to review matches for a collection before adding them to the queue.

## Screenshots

### Software search

![WinGet search results for OBS Studio with package details and install controls](docs/screenshots/software-search.png)

### Dashboard

![Dashboard with installation counts, recent activity, and quick access to profiles](docs/screenshots/dashboard.png)

### Saved profiles in dark mode

![Windows Fresh Install profile with apps grouped by category](docs/screenshots/saved-profiles.png)

## Architecture

The [technical architecture](docs/architecture.md) covers project layout, module responsibilities, schema, search and install workflows, verification and the full roadmap. The [initial migration](src/UniversalSoftwareInstaller.Infrastructure/Persistence/Migrations/001_initial.sql) defines the schema and starter profile.

| Location | Contents |
| --- | --- |
| `UniversalSoftwareInstaller.slnx` | The desktop, core, infrastructure and smoke test projects. |
| `src/UniversalSoftwareInstaller.Core/` | Workspace records and the persistence contract. |
| `src/UniversalSoftwareInstaller.Infrastructure/` | SQLite storage and migrations, WinGet integration, Windows process execution, and diagnostic logging. |
| `src/UniversalSoftwareInstaller.Desktop/` | WPF startup and navigation, screen XAML, view models and theme resources. |
| `tests/UniversalSoftwareInstaller.SmokeTests/` | SQLite and WPF checks using a temporary workspace. |

## Build and run

Run these commands in PowerShell on Windows 11 from the project folder. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) first if needed. Visual Studio is optional.

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --source winget
```

Open a new PowerShell session after installing the SDK. On the original development PC, the SDK is also available at `%LOCALAPPDATA%\UniversalSoftwareInstaller.Dev\dotnet\dotnet.exe`. Prepend its directory to the current session's PATH to use that copy.

```powershell
$env:Path = "$(Join-Path $env:LOCALAPPDATA 'UniversalSoftwareInstaller.Dev\dotnet');$env:Path"
```

From the project folder, restore dependencies, build and launch.

```powershell
dotnet restore .\UniversalSoftwareInstaller.slnx
dotnet build .\UniversalSoftwareInstaller.slnx --no-restore
dotnet run --project .\src\UniversalSoftwareInstaller.Desktop --no-build
```

The first launch creates `%LOCALAPPDATA%\UniversalSoftwareInstaller\installer.db`. Startup and preference errors are written to `logs\desktop.log` within the same folder.

## Verify the build

```powershell
dotnet run --project .\tests\UniversalSoftwareInstaller.SmokeTests
dotnet run --project .\tests\UniversalSoftwareInstaller.SmokeTests -- --live-winget
```

The smoke tests exercise SQLite migrations, profiles, themes, and the WPF search-to-queue workflow with simulated installer outcomes. The live test performs WinGet searches and downloads a real 7-Zip installer to a temporary directory, then independently checks its SHA-256. Run both on Windows.

## Publish the developer preview

```powershell
dotnet publish .\src\UniversalSoftwareInstaller.Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o .\artifacts\win-x64
& .\artifacts\win-x64\UniversalSoftwareInstaller.exe
```

The preview bundles the Windows Desktop runtime and SQLite. Publish with `win-arm64` and a separate output directory for an ARM64 build. Release signing and clean-machine validation are part of Phase 7.
