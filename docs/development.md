# Developer guide

[← SuckMyDisk for Windows](../README.md) · English / [简体中文](development.zh-Hans.md)

## Build and test

Run these commands from the repository root on Windows with the .NET 10 SDK. The tests need a local NTFS volume with hard links, sparse files, and compression. They use temporary samples and a separate history file.

```powershell
dotnet build .\SuckMyDisk.Windows.csproj -c Release
dotnet run --project .\SuckMyDisk.Tests -c Release
dotnet publish .\SuckMyDisk.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\release\portable-win-x64
```

Distribute the contents of `release\portable-win-x64` together so both READMEs can load their images and links. The executable includes the runtime and translations. WPF extracts native components to a writable temporary directory on first launch.

## How scans work

### Scope

Choose a folder on a local fixed or removable drive. Use **Scan drive** for a volume root. The scanner skips protected locations, version control metadata, reparse points, and offline placeholders. Hover over the skipped count for a breakdown.

### Results

The scanner flags files of at least 512 MiB, common build and dependency folders, developer caches, model folders, and possible sequences of 12 or more numbered images. It uses names, paths, and metadata. It doesn’t inspect file contents or Git tracking status.

The sidebar groups pages under Space analysis, Development and Local data. Empty categories disappear after a scan. The UI maps findings to `PageId` while the timeline retains the original `FindingKind` keys for historical comparisons.

Dev cache includes package caches, `__pycache__` and `.pytest_cache`. Caches inside `.venv` count towards the virtual environment. Development pages can group folders by the nearest project marker in the scan. Python bytecode folders without a marker share an unassigned group. Type filters and search apply to individual folders before grouping. Cleanup uses only checked folders, never the group’s parent path.

### Sizes

Charts count logical bytes per path. The allocation total counts each file ID once per volume, including hard links. It covers the main data stream and reports unknown allocations separately. Shared blocks and links outside the scan can affect how much space deletion frees.

### History

Snapshots live in `%LOCALAPPDATA%\SuckMyDisk.Windows\space-timeline.json`. A volume GUID and serial number keep history together across drive letter changes. Legacy entries with only a letter stay separate. Cancelling leaves partial results on screen without saving a snapshot.

### Recycle Bin

Only the four Development pages offer cleanup for eligible dependencies, build output, virtual environments and caches on local fixed drives. Scan roots, incomplete directories, paths identified only by NuGet environment variables and cancelled scans are excluded. Changing the filter clears hidden selections.

After confirmation, each folder is rescanned and its identity and metadata checked before the Windows shell moves it with `ITransferSource.RecycleItem`. A concurrent change is still possible. There is no fallback to permanent deletion. Failures are listed by path. A batch with successful moves triggers one refresh and leaves timeline snapshots untouched.

### Limitations

A rename during a scan can make a displayed path stale or cause a file to be missed. Avoid using results for automated cleanup or system audits. Cancellation may wait for an active file system call to return.

## Code and translations

`Services` handles scanning, classification, and history. `Models` and `ViewModels` supply data to WPF views in `Views` and the treemap in `Controls`. Rescans revalidate cached directory identities. Fixed drives that report no seek penalty use up to four concurrent directory checks.

Preferences are stored in `%LOCALAPPDATA%\SuckMyDisk.Windows\settings.json`. Turning off daily snapshots preserves existing history. Missing or unreadable settings files restore the defaults at startup.

The app follows the Windows display language unless you choose a language in Settings. Simplified Chinese uses `Resources/Localization/Strings.zh-Hans.resx` and other languages fall back to English in `Strings.resx`. Numbers and dates follow regional settings.

To add a language, copy the default file to `Strings.<language-tag>.resx`, set `LanguageTag`, register the language in `AppSettings`, `SettingsStore`, and `SettingsPanel`, and extend `SuckMyDisk.Tests/LocalizationTests.cs`. Preserve keys and format placeholders such as `{1:N0}`. Keep satellite resource DLLs with multi-file builds.
