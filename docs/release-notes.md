---
title: Release Notes
nav_order: 7
description: "Release history for ROM Validator. Full details on GitHub Releases."
---

# Release Notes

The full release history, with commit-level detail and downloadable bundles, is available on the
[GitHub Releases](https://github.com/purelogiccode/RomValidator/releases) page.

## 3.0.4

### Highlights

- **Windows installers**: self-contained setup programs for x64 and ARM64
  (`release_<version>_win-x64.Setup.exe` / `release_<version>_win-arm64.Setup.exe`) install the
  application and its .NET runtime, create Start Menu and optional desktop shortcuts, and register
  an uninstaller.
- **Linux AppImages**: self-contained x64 and ARM64 AppImages
  (`release_<version>_linux-x64.AppImage` / `release_<version>_linux-arm64.AppImage`) run without a
  separate .NET installation.
- **Portable bundles unchanged**: the framework-dependent Windows zip, Linux tar.gz and macOS dmg
  bundles remain available for users who prefer them.

### Notes

- The installers and AppImages are unsigned; Windows SmartScreen and macOS Gatekeeper may ask for
  confirmation on first launch.
- On Linux, AppImages may require `libfuse2` (or run with `--appimage-extract-and-run`).

## 3.0.3

### Highlights

- **Fewer false bug reports for cloud files**: files stored in OneDrive or another cloud folder
  are reported as user errors with an actionable message when the cloud provider is not running or
  the file is not available offline, instead of being forwarded to the bug-report API.
- **Clear handling of permission problems**: if the `_success` or `_fail` output folder cannot be
  created, validation stops with a permission message (including macOS Privacy & Security and
  Applications-folder guidance) instead of creating an application bug report.
- **No spurious completion summary**: the "Validation complete" dialog is no longer shown when
  validation stops before processing any files, such as after a permission error or when the
  selected folder is empty.
- **Dependency updates**: Avalonia 12.2.1, Serilog 4.4.1, SharpCompress 0.50.12,
  Meziantou.Analyzer 3.0.344 and coverlet.collector 10.1.1.
- **CI inspection fix**: the InspectCode job analyzes the solution as C# 14 because the current
  JetBrains command-line tools do not recognize the C# 15 language level; the code uses no
  C# 15-only syntax.
- **Release pipeline fix**: restored `latestFeature` SDK roll-forward so every packaging runner
  installs .NET 11, including the macOS x64 runner.

## 3.0.2

### Highlights

- **2.9.2-style bundle layout**: each bundle contains one single-file, framework-dependent
  `RomValidator.exe`/`RomValidator`. Windows bundles ship `7za.exe` and `7za_arm64.exe` alongside
  the application instead of embedding them.
- **Smaller single-file bundles**: the application binary no longer contains the 7-Zip fallback.
- **No XML documentation in bundles**: the release workflow excludes `RomValidator.xml` together
  with debug symbol files.
- **Runtime requirement**: the .NET 11 Desktop Runtime is required on Windows; the .NET 11 runtime
  is required on Linux and macOS.

## 3.0.1

### Highlights

- **Single-file bundles**: all six release targets are now published as single-file,
  self-contained executables. Windows and Linux bundles contain `RomValidator.exe`/`RomValidator`
  plus the license, readme and what's new; macOS bundles contain `ROM Validator.app`.
- **Embedded Windows archive fallback**: the architecture-matched 7-Zip executable is embedded in
  `RomValidator.exe` and extracted to the per-user data folder on first use. Linux and macOS keep
  using a system-installed `7zz`, `7z` or `7za` when available.
- **Leaner packages**: native and managed `.pdb` files and the XML documentation file are excluded
  from release bundles.
- **Validation fixes**: the completion summary is no longer shown when validation never started,
  and the F8 screenshot shortcut works on every application window.

## 3.0.0

### Highlights

- **Avalonia port**: the user interface was ported to Avalonia 12.1.6 with the Fluent theme and a
  custom professional dark palette.
- **Cross-platform desktop**: ROM Validator now runs on Windows, Linux and macOS on x64 and ARM64,
  and targets .NET 11 (`net11.0`).
- **Self-contained bundles**: Windows `.zip`, Linux `.tar.gz` and macOS `.dmg` bundles include the
  runtime, so no separate .NET installation is required. macOS bundles contain `ROM Validator.app`.
- **Archive fallback per platform**: Windows bundles keep `7za.exe` / `7za_arm64.exe`; Linux and
  macOS use a system-installed `7zz`, `7z` or `7za` when one is present.
- **Themed dialogs and native pickers**: message dialogs are rendered by the application, and file
  and folder selection uses the Avalonia storage provider.
- **Activity log on the right**: the validation screen uses a two-column layout with a full-height,
  resizable live log panel next to the validation controls and DAT information.
- **Fewer false bug reports**: corrupt archive entries are surfaced as per-file user errors instead
  of being forwarded to the bug-report API.
- **Validation flow fixes**: the completion summary is no longer shown when validation never
  started, and the F8 screenshot shortcut works on all application windows.
- **Platform-aware data folders**: logs and fallback screenshots use the per-user data directory
  of each operating system.
- **CI on three platforms**: builds and tests run on Windows, Linux and macOS, and `jb inspectcode`
  must report zero findings.

### Notes

- Primary screenshots still go to a `Screenshot` folder next to the executable when it is writable.
- The temporary-folder/zip launch check remains a Windows-specific guard.

## 2.9.2

### Highlights

- **Donate button**: a new **Donate** button in the header (next to **About**) opens the
  [donation page](https://www.purelogiccode.com/donate) in your default browser.

### Notes

- Windows bundles from this era; superseded by the cross-platform 3.0.0 bundles.

## 2.9.1

### Highlights

- **Reliable release verification**: fixed a race in the bug-report sink test that could make the
  release verification job fail intermittently.
- **Generated release notes**: the publish job now checks out the full repository history before
  creating the GitHub release, so `gh release create --generate-notes` works reliably.

### Notes

- Maintenance release; the application behavior is unchanged from 2.9.0.

## 2.9.0

### Highlights

- **Single-file executables**: each bundle contains one `RomValidator.exe`.
- **Complete bundles**: the zips now include `LICENSE.txt`, `ReadMe.md` and `WhatsNew.md`
  alongside the bundled 7-Zip fallback executables.
- **Update-checker compatible names**: `release_<version>_win-x64.zip` and
  `release_<version>_win-arm64.zip`, matching the tag convention parsed by the in-app update
  check.
- **Safer archive repacking**: internal renames target the file whose hash matches the DAT entry
  (not just the first file), folder structure is preserved, and converting a `.rar` to `.zip`
  never overwrites an existing zip.
- **Fewer false bug reports**: files locked by another process are logged locally instead of
  being reported as bugs.
- **UTF-16/UTF-32 XML DAT files** are accepted again, and disk-full errors while moving files
  stop the validation queue cleanly.
- **Documentation** published to GitHub Pages and mirrored to the GitHub Wiki, both with side
  navigation, plus CI and an automated release workflow.

### Notes

- RAR archives are converted to ZIP when their internal filenames must be renamed.

## 2.8.0

### Highlights

- **Archive support** for `.zip`, `.7z` and `.rar` using SharpCompress, with the bundled 7-Zip
  26.03 standalone executables (`7za.exe`, `7za_arm64.exe`) as a fallback for reading and
  creating archives.
- **DAT generation** from a folder of ROMs with CRC32, MD5, SHA-1 and SHA-256, duplicate
  detection and a No-Intro compliant XML export.
- **Validation** against No-Intro XML DAT files with automatic renaming when the hash matches a
  different file name, including files inside archives.
- **Safe result organization**: `_success`, `_fail` and `_duplicate` folders; deletion is opt-in
  and confirmed.
- **Automatic update checks** against GitHub releases.
- **Diagnostics**: rolling log files, F8 screenshots, and automatic bug reports for Warning,
  Error and Fatal events.
- **Fluent-styled dark theme**.

### Notes

- Only No-Intro XML DAT files are accepted; ClrMamePro, MAME and binary formats are rejected with
  a clear message.

## Earlier releases

See [GitHub Releases](https://github.com/purelogiccode/RomValidator/releases) for release notes
of earlier versions.

## Related pages

- [Updates](updates)
- [Getting Started](getting-started)
