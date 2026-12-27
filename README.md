# Heft

A fast file finder and cleaner for Windows. It lists every file on your internal drives from largest to smallest, and moves the ones you pick to the Recycle Bin.

## Install

Download `HeftSetup.exe` from this repository's **Releases** page and run it. Nothing else is needed; .NET is included.

The app isn't code-signed, so Windows may say the publisher is unknown. Choose **More info**, then **Run anyway**.

To uninstall: Windows Settings > Apps > Installed apps > Heft.

## Keyboard shortcuts

| Key | Action |
|---|---|
| Ctrl+F | Search |
| Space | Tick or untick the selected file |
| Shift+click a tick box | Tick a range |
| Enter or double-click | Show in File Explorer |
| Delete | Delete the ticked files, or the selected one (asks first) |
| F5 | Rescan |

## Build it yourself

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
powershell -ExecutionPolicy Bypass -File build.ps1
```

The installer ends up in `dist\HeftSetup.exe`. For a new version, raise `<Version>` in `Heft/Heft.csproj` first.

Tests (they only delete dummy files they create): `dotnet run --project Heft.Tests -c Release`

## How it's laid out

- `Heft/Core`: scanner, search and deleting. `MftScanner.cs` is the fast scan, `FolderWalker.cs` the fallback, `Protected.cs` decides what counts as a Windows system file.
- `Heft`: the window.
- `installer`: the installer script.

Only the scanner runs as administrator, as a hidden second process that can do nothing but read a drive's file index. The window and all deleting run as a normal program.

## License

[MIT](LICENSE). Heft comes with no warranty, so check what you've ticked before you delete it.
