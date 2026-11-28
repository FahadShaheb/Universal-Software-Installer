# Universal Software Installer architecture

The application runs as a standard Windows 11 desktop user. C# and WPF provide the interface, SQLite stores per-user state, and source adapters handle package-manager and approved direct downloads. Users select a specific package before the application downloads or launches anything. Each selected source supplies the installation defaults, including the normal destination.

## Project layout

```text
UniversalSoftwareInstaller/
  UniversalSoftwareInstaller.slnx
  README.md
  docs/
    architecture.md
  src/
    UniversalSoftwareInstaller.Core/
      Models/                  Shared settings, history, profile and package records
      Persistence/             Storage contracts for the application
      Search/                  Source contracts, normalization and result ranking
      Installation/            Queue processing, execution policy and progress
    UniversalSoftwareInstaller.Infrastructure/
      Persistence/
        Migrations/            Ordered and embedded SQLite schema changes
      PackageManagers/         WinGet, Chocolatey and Scoop adapters
      Catalog/                 Approved vendor and GitHub adapters
      Downloads/               HTTPS transfer, cache and retention
      Security/                URL, hash, signature and publisher checks
      Windows/                 Process execution, elevation and inventory
      Diagnostics/             Per-user logs and diagnostic paths
    UniversalSoftwareInstaller.Desktop/
      App.xaml                 Composition root and startup
      MainWindow.xaml          WPF navigation shell
      Themes/                  Light and dark palettes and shared styles
      ViewModels/              UI state, binding and commands
      Views/                   Screen layouts
  tests/                       Tests added as each feature lands
```

The active release includes WinGet search, package details, download-only, sequential installation, queue retry, and per-item outcomes. Later phases add the remaining source adapters and services at their listed locations.

## Modules and data flow

| Module | Responsibility |
| --- | --- |
| WPF presentation | Shows the dashboard, search, queue, progress, installation history, profiles and settings. View models bind commands and state. Views handle presentation and accessibility. |
| Application logic | Coordinates search, package selection, profile review, queue processing, settings and reporting. UI work stays on the dispatcher. External processes and disk work run independently of UI input. |
| Search | Splits comma- or line-separated input, searches enabled providers, and groups results for each term. Uses exact IDs, then names, then aliases and partial matches. Spelling suggestions require explicit selection. |
| Package providers | Resolve metadata and supported modes for a selected catalog entry. Use typed process arguments and enforce provider and source identities on both discovery and execution. |
| Official catalog | Maps known products to approved vendor domains or exact GitHub owners and repositories. Exposes official pages and supported installer assets with provenance. |
| Download manager | Streams permitted direct installers to a per-user staging directory, records byte and speed observations, supports cancellation and bounded retries, and validates a partial transfer before resuming it. Reuses files keyed by installer identity and verification evidence. |
| Installation engine | Resolves a reviewed selection, checks trust and compatibility, and installs sequentially by default. Preserves the source's default destination and records per-attempt outcomes. |
| Verification and Windows integration | Validates URL chains, hashes, Authenticode and publisher identity, and handles elevation with Windows prompts. Records process exit codes and corroborates completion through provider or Windows inventory where available. |
| SQLite persistence | Uses versioned migrations, parameterized SQL, foreign keys, write-ahead logging and short transactions. SQLite calls run on a worker thread when invoked by WPF because this provider's async APIs execute synchronously. |
| Diagnostics | Stores rotating local logs with operation IDs and trimmed command output. Keeps credentials, authorization headers and signed URL query parameters out of logs. |

Dependencies flow from Desktop to Core and Infrastructure, and from Infrastructure to Core. Core has no WPF or SQLite dependency.

## Database schema

The per-user database is `%LOCALAPPDATA%\UniversalSoftwareInstaller\installer.db`. IDs are text, timestamps are UTC ISO 8601 strings, and download byte counts are 64-bit integers. The [initial SQL migration](../src/UniversalSoftwareInstaller.Infrastructure/Persistence/Migrations/001_initial.sql) defines keys, constraints and indexes.

| Table | Columns and relationships |
| --- | --- |
| `preferences` | `key` primary key, `value`, `updated_at_utc`. Stores theme, source selections, default install mode, staging directory, concurrency, updates and startup preferences as their features are implemented. |
| `profiles` | `id` primary key, case-insensitive unique `name`, `description`, `created_at_utc`, `updated_at_utc`. |
| `profile_items` | `profile_id` foreign key, `position`, `category`, `display_name`, optional `provider` and `package_id`. Primary key is the profile and position. Deleting a profile removes its items. |
| `queue_items` | `id` primary key, `position`, `provider`, `source_id`, `package_id`, `display_name`, `publisher`, optional `version` and `architecture`, `install_mode`, `status`, `is_selected`, `added_at_utc`. A package can have one queue row per provider and source. |
| `installation_attempts` | `id` primary key, optional `queue_item_id` foreign key, `provider`, `source_id`, `package_id`, `display_name`, `publisher`, optional `version`, `status`, `started_at_utc`, optional `finished_at_utc`, `exit_code` and `message`. History survives queue removal. |
| `downloads` | `id` primary key, optional `attempt_id` foreign key, redacted `source_url`, optional `cache_key`, `local_path`, `expected_sha256` and `actual_sha256`, `bytes_received`, optional `total_bytes`, `status`, `retained`, `started_at_utc`, optional `finished_at_utc` and `message`. |
| `source_configurations` | `id` primary key, `provider`, `display_name`, optional `endpoint`, `enabled`, `updated_at_utc`. Effective trust comes from source policy and independent verification. |

`PRAGMA user_version` tracks migrations. The first migration creates the workspace and inserts the starter profile. The second records reviewed installer checksums and URLs on queue entries and distinguishes WinGet's already-installed outcome from a new installation in history.

## Search and installation

1. Search enabled providers with time limits. Display source priority as WinGet, Chocolatey, Scoop, approved official websites and official GitHub releases. Return partial results with source-specific errors when a provider is unavailable. Only consult the official catalog for terms without a suitable package-manager match.
2. Combine variants of the same product using known cross-provider IDs or matching product and publisher evidence. Preserve alternate sources and distinguish stable, preview, architecture, and materially different editions. Show the exact package ID, source, publisher, version, description, architectures, installation behavior and elevation when known. Report unknown fields explicitly.
3. Add the selected candidate to the persistent queue. Resolve profiles by reviewed package references, or by name when the profile has yet to be resolved. Present missing or ambiguous items for selection. Profiles imported from JSON may carry names and package IDs. They cannot supply direct URLs, scripts or installer arguments.
4. Before execution, re-resolve the package, verify it has the reviewed source and version, and check compatibility, disk space and permissions to the extent the provider exposes them. Prompt on changed trust evidence or risk. Recheck SHA-256 and publisher evidence immediately before launching cached or newly downloaded files.
5. Execute using provider defaults, with interactive setup when supported and desired. WinGet has explicit interactive and silent modes. Chocolatey packages often choose their own flags and can contain PowerShell package scripts. Scoop usually installs portable packages under its normal Scoop root and may run manifest hooks. Show these behaviors before confirmation, and use an alternate approved source when the user requires vendor-default interactive setup. Direct installers use their native default mode and no destination override. [WinGet install](https://learn.microsoft.com/en-us/windows/package-manager/winget/install) · [Chocolatey install](https://docs.chocolatey.org/en-us/choco/commands/install/) · [Scoop](https://scoop.sh/Scoop/)
6. Record Waiting, Downloading, Verifying, Installing, Completed, Failed or Cancelled as observed. Show indeterminate progress when the provider supplies no measurable progress. A cancellation during interactive setup is best-effort and may need an inventory check. Continue independent queue items, retain errors with actionable messages, and create a new attempt on retry. Recover interrupted attempts explicitly at next startup before offering retry. Recognize documented reboot outcomes and leave reboot control to the user.

## Security and verification

- Use explicit source identities and exact package IDs. Preserve package-manager and Windows security checks. Evaluate trust separately from provider health and availability.
- WinGet's community catalog carries manifest hashes. For Chocolatey and Scoop, show the package or manifest's origin separately from the vendor's identity. Apply provider checksum enforcement and require explicit confirmation before launching eligible community packages that can execute package scripts or hooks. Never enable checksum bypass, execution policy bypass or arbitrary shell commands.
- Approve vendor HTTPS hosts and exact GitHub repository identities in a maintained catalog. Validate each redirect and the final host, allow only supported installer formats, and keep discovery results inert. Block unsafe or mismatched URLs, hashes and signatures. Show a publisher's official download page for manual review when a safe automated asset cannot be resolved.
- Use Windows Authenticode trust validation for signed EXE and MSI files and check the signer against catalog metadata when available. For unsigned or unverifiable assets, display available evidence and require explicit approval before any eligible execution. Keep hash mismatches, invalid signatures and blocked sources ineligible for launch.
- Start as the current user and let the installer or an explicit, narrowly scoped operation request elevation through UAC. Credentials stay with Windows. Revalidate trusted artifact identity across the elevation boundary. Seek approval for automatic or silent modes only where supported by package or publisher documentation.
- Automated source discovery has finite coverage. Expand the catalog through reviewed vendor entries and approved GitHub repositories. Search results from arbitrary web pages can support manual discovery only.

## Roadmap and acceptance checks

| Phase | Delivery | Exit checks |
| --- | --- | --- |
| 1. Foundation | WPF MVVM shell, seven screens, first SQLite migration, starter profile, real read views and persistent theme | Launch, navigate, change and reopen the theme, verify persistence, verify schema and seed, and build a developer preview. |
| 2. WinGet | Availability probe, search, metadata, exact ID selection and interactive installation | Exercise no-result and ambiguous queries, missing manager, metadata, documented flags and exit outcomes. Test real interactive install in a disposable Windows environment. |
| 3. Chocolatey and Scoop | Approved source adapters, catalog merging, trust labels and provider mode disclosure | Check parsers and live queries, missing tools, conflicts, deduplication and policy handling. |
| 4. Downloads and queue | Streaming and cache, queue state, progress, cancellation, retry and logs | Test a network interruption, cancellation, cache reuse, disk failures and bulk continuation. Exercise mixed results and restart recovery. |
| 5. Official fallback | Approved vendor and GitHub download discovery, HTTPS and file verification, installer handlers and confirmations | Test redirects, mismatch rejection, trusted and unsigned assets, architecture selection, and native installer defaults. |
| 6. Profiles and settings | Profile editor, validated import/export and review, inventory, update checking and advanced settings | Test profile round trips, malformed inputs, settings across restart, and inventory and update reporting. |
| 7. Packaging | Self-contained Windows distributions and clean-machine validation | Test standard user and UAC paths, multiple managers, missing managers, cancellation, interrupted attempts and representative x64 and ARM64 systems before release. |

## Development environment

- Windows 11 x64 or ARM64 for building and testing WPF, PowerShell, and Git. Visual Studio with the **.NET desktop development** workload is optional.
- A supported .NET 10 SDK and the Windows Desktop runtime it includes. The final self-contained distribution bundles its runtime. [NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Self-contained publishing](https://learn.microsoft.com/en-us/dotnet/core/deploying/)
- `Microsoft.Data.Sqlite` 10.0.x and its native SQLite dependencies, restored from NuGet. Uses the WPF SDK and built-in binding and command APIs. [SQLite provider](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/) · [SQLite async limitations](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async)
- WinGet from App Installer for Phase 2. Chocolatey, Scoop, and a disposable Windows test machine are needed for their integration checks. End users only need the managers they choose to use. [WinGet and App Installer](https://learn.microsoft.com/en-us/windows/package-manager/winget/)
