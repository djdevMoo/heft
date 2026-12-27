<p align="center">
  <img src="docs/images/banner.png" alt="Heft: see what's filling your PC, biggest files first" width="100%">
</p>

<p align="center">
  <a href="https://github.com/djdevMoo/heft/releases/latest/download/HeftSetup.exe"><img src="docs/images/download.svg" alt="Download for Windows"></a>
</p>

<p align="center">
  <a href="https://github.com/djdevMoo/heft/releases/latest"><img src="https://img.shields.io/github/v/release/djdevMoo/heft?label=version&color=6CA8FF" alt="Latest version"></a>
  <img src="https://img.shields.io/badge/Windows-10_and_11-55CF83" alt="Windows 10 and 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-MIT-F2C744" alt="MIT licence"></a>
</p>

Heft lists the files on your internal drives from largest to smallest. Find the ones you don't need, tick them, and move them to the Recycle Bin.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/main-light.png">
  <img src="docs/images/main-dark.png" alt="Heft's main window: a list of files sorted by size, a coloured bar showing space by file type, and a preview of the selected file">
</picture>

## Why Heft

- **Fast.** On the PC it was built on, it scanned about 700,000 files in under 3 seconds.
- **Safe.** Files go to the Recycle Bin, so you can restore them. If one can't go there, Heft leaves it alone and tells you.
- **Windows is left out.** Windows system files never appear in the list, so you can't delete them by accident.
- **You decide.** Heft shows the facts about a file and never tells you what to delete.
- **Private.** No account, no tracking and no internet access.

## See it work

Search, filter, tick, delete:

<img src="docs/images/demo.gif" alt="Animation: searching for downloads, showing only files over 1 GB, ticking three, and moving them to the Recycle Bin">

### Find anything as you type

Search file and folder names, then narrow the list by type, size or how long a file has gone unchanged.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/search-light.png">
  <img src="docs/images/search-dark.png" alt="Searching for the word drone lists the files in the Drone folder">
</picture>

### Check before you delete

Heft lists every file you ticked, with the total size, before anything moves.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/delete-light.png">
  <img src="docs/images/delete-dark.png" alt="A confirmation listing five files and their sizes before moving them to the Recycle Bin">
</picture>

<sub>These pictures show the real app with made-up files. Heft follows your Windows light or dark setting.</sub>

## Install

1. [Download HeftSetup.exe](https://github.com/djdevMoo/heft/releases/latest/download/HeftSetup.exe) and run it. .NET is included, so nothing else is needed.
2. Heft isn't code-signed, so Windows may say the publisher is unknown. Choose **More info**, then **Run anyway**.

You need 64-bit Windows 10 (version 1809 or later) or Windows 11.

To uninstall: Windows Settings > Apps > Installed apps > Heft.

### Why it asks for administrator permission

Reading a drive's file index is what makes the scan fast, and Windows only allows that with administrator rights. Only the scanner gets them, as a hidden second process that can do nothing but read the index. The window and all deleting run as a normal program. If you say no, Heft uses a slower standard scan.

## Keyboard shortcuts

| Key | Action |
|---|---|
| <kbd>Ctrl</kbd>+<kbd>F</kbd> | Search |
| <kbd>Space</kbd> | Tick or untick the selected file |
| <kbd>Shift</kbd>+click a tick box | Tick a range |
| <kbd>Enter</kbd> or double-click | Show in File Explorer |
| <kbd>Delete</kbd> | Delete the ticked files, or the selected one (asks first) |
| <kbd>F5</kbd> | Rescan |

<details>
<summary><b>Build it yourself</b></summary>

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
powershell -ExecutionPolicy Bypass -File build.ps1
```

The installer ends up in `dist\HeftSetup.exe`. For a new version, raise `<Version>` in `Heft/Heft.csproj` first.

Tests (they only delete dummy files they create): `dotnet run --project Heft.Tests -c Release`

**How it's laid out**

- `Heft/Core`: scanner, search and deleting. `MftScanner.cs` is the fast scan, `FolderWalker.cs` the fallback, `Protected.cs` decides what counts as a Windows system file.
- `Heft`: the window, made with C# and WPF.
- `installer`: the installer script.

</details>

## Licence

[MIT](LICENSE). Heft comes with no warranty, so check what you've ticked before you delete it.
