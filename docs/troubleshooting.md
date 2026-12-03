---
title: Troubleshooting
parent: Reference
nav_order: 2
description: "Solutions for common ROM Validator problems."
---

# Troubleshooting

## The application will not start and shows "Invalid Location"

On Windows, ROM Validator refuses to run from a temporary folder or directly from a zip archive.
Extract the release bundle to a permanent folder (for example `C:\Program Files\ROM Validator`)
and run `RomValidator.exe` from there.

## The application does not start (missing .NET runtime)

The release bundles are framework-dependent. Install the **.NET 11 Desktop Runtime** on Windows,
or the **.NET 11 runtime** on Linux and macOS, from
<https://dotnet.microsoft.com/download/dotnet/11.0>, then start the application again.

## The application does not start on Linux

Some extraction tools do not preserve the executable bit. Make the file executable and start it
again:

```bash
chmod +x RomValidator
./RomValidator
```

## Windows SmartScreen blocks the installer

The Windows installers are not code-signed, so SmartScreen may show "Windows protected your PC".
Click **More info > Run anyway**. The portable zip is an alternative if you prefer not to run an
installer.

## macOS refuses to open the application

The app in the `.dmg` is ad-hoc signed rather than notarized, so Gatekeeper may block the first
launch. Open the app from Finder with **right-click > Open**, or allow it under
**System Settings > Privacy & Security**, then start it again.

## The Linux AppImage does not start

AppImages need FUSE. On distributions that do not ship `libfuse2` by default (for example newer
Ubuntu releases), install it (`sudo apt install libfuse2`) or start the image with
`./release_<version>_linux-x64.AppImage --appimage-extract-and-run`.

## The 7-Zip fallback is not available (Linux/macOS)

Archive operations that SharpCompress cannot handle need a system 7-Zip executable named `7zz`,
`7z` or `7za`, either next to the application or on the `PATH`. Install 7-Zip with your package
manager to enable the fallback. Zip reading and creation still work without it; the missing
fallback is logged at startup. Windows bundles include `7za.exe` and `7za_arm64.exe` next to
`RomValidator.exe`.

## A DAT file is rejected

Only No-Intro XML DAT files are supported. ClrMamePro, MAME, binary and zip files are rejected
on purpose. Download a No-Intro XML DAT from [no-intro.org](https://no-intro.org/).

## Validation reports files as "unknown"

- The file is not present in the selected DAT file.
- The file name does not match and the hash does not match either (a different dump, a modified
  file, or a bad rip).
- The file is inside an archive whose internal name differs and renaming is disabled.

## Files are reported as "failed" but look correct

- Check the log line for the mismatch reason (size, CRC32, MD5, SHA-1 or SHA-256).
- A corrupt or partially downloaded archive is reported as failed; re-download it.
- Cloud-only placeholder files are reported as user errors; download them locally first.

## Files stored in OneDrive (or another cloud folder) cannot be read

If a ROM is available only in the cloud, Windows may report "The cloud file provider is not
running" when ROM Validator tries to read it. Open the file once in File Explorer or Finder to
download it, or mark it as **Always keep on this device**, then run validation again. These
files are reported as user errors rather than application errors.

## Validation stops because the output folder cannot be created

When moving successful or failed files is enabled, ROM Validator creates `_success` and `_fail`
folders inside the selected ROMs folder. If it cannot create them, validation stops and shows a
permission message. Check that:

- The ROMs folder is not read-only and you can create files in it.
- On macOS, ROM Validator is allowed under **System Settings > Privacy & Security**, and the app
  runs from **Applications** rather than directly from the mounted `.dmg` (Gatekeeper
  translocation can block writes).
- On Windows, the folder is not controlled by another user or protected by Controlled Folder
  Access.

## "File is locked" dialog

Another program (antivirus scanner, cloud sync client, emulator) is holding the file. Close the
other program and click **Retry**. The application retries automatically before showing the
dialog.

## A RAR archive became a ZIP file

RAR creation is not supported, so an archive that needed an internal rename was repacked as zip.
This is expected behavior. See [Archive Support](archive-support).

## Archive processing stops with a disk space message

Repacking needs temporary free space (roughly twice the uncompressed size plus twice the archive
size). Free space on one of your drives or disable renaming inside archives, then run again.

## Screenshots are not in the application folder

When the application folder is read-only (for example under `C:\Program Files` or `/usr`),
screenshots go to the `Screenshot` folder in the per-user data directory
(`%LOCALAPPDATA%\ROM Validator` on Windows, `~/Library/Application Support/ROM Validator` on
macOS, `~/.local/share/ROM Validator` on Linux). Click **App Data** to open that folder.

## Finding logs

Logs are stored in the `Logs` folder of the per-user data directory and retained for seven days.
Include the relevant log file when you
[open an issue](https://github.com/purelogiccode/RomValidator/issues).

## Reporting a bug

1. Reproduce the problem once so it is captured in the log.
2. Open an issue and describe what you did, what you expected, and what happened.
3. Attach the log file and, if useful, an F8 screenshot.

Warnings, errors and fatal events are also forwarded automatically to the developer, but a
GitHub issue with context is always welcome.

## Related pages

- [Screenshots and Application Data](screenshots-and-data)
- [Archive Support](archive-support)
- [Supported Formats](supported-formats)
