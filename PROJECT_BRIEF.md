# Heft: Project Brief

*Version 3, December 26, 2026. Version 1.0.0 of the app is built, with an installer.*

**Changed since version 2:** the app has a name, it uses the fast scan with the administrator prompt, and it is built.

## What it is

A Windows desktop app for one person: you. It scans your internal drives, lists files from largest to smallest, and lets you delete the ones you pick.

The app gives you facts (name, size, location, dates). It never suggests, rates or labels what should go. You investigate and you decide.

## Version 1

**Scan**
- Scan a whole internal drive (hard drive or SSD), then narrow the list to one folder if you like.
- USB drives are ignored and never appear in the app. Today that means only C: shows up. Internal drives you add later will appear too.
- Live progress, and a Cancel button that works right away.

**Left out of the list**
- The Windows folder
- Startup and recovery files
- Files Windows manages itself, such as the page file and hibernation file
- System restore data and what's already in the Recycle Bin
- Windows account and security files, such as saved credentials and encryption keys

Because these are left out, the app's total will be lower than the used space Windows reports. Installed programs and their files are still listed.

**List**
- One table: name, size, type, date modified, folder.
- Largest first by default. Click any column to re-sort.
- Running totals: files shown, files selected, and the size of each.

**Search and filter**
- Search by name or path, with results updating as you type.
- Filter by file type (video, images, archives and so on), minimum size, and age.

**Investigate**
- Select a file to see a preview and its details.
- Open it, show it in File Explorer, or copy its path.

**Delete**
- Select one file or many, then press Delete.
- A confirmation shows the number of files and their total size.
- Files go to the Recycle Bin, so you can restore them. Space is freed when you empty it.
- If a file can't go to the Recycle Bin, the app stops and tells you. It does not quietly delete it for good.
- Files that are in use or blocked are reported by name, and the rest still go through.

## Not in version 1

- Suggestions, ratings or "safe to delete" labels (left out on purpose)
- USB drives (left out on purpose)
- Automatic or scheduled cleaning
- Folder size view and duplicate finder (possible later additions)
- Internet access of any kind: no accounts, no tracking, nothing leaves your PC

## The administrator prompt

Heft asks for permission once each time you open it. Rescans don't ask again.

Only the scanner gets administrator rights. It's a separate hidden process that can only read a drive's file index, and it closes with the app. The window, and all deleting, run as a normal program. If you say no to the prompt, Heft uses the slower standard scan instead.

Measured on your C: drive:

| Measured | Result |
|---|---|
| Fast scan, first run | 2.4 seconds |
| Fast scan after that | 0.6 to 0.9 seconds |
| Standard scan | 2 to 6 seconds |
| Search across all files | Under 15 milliseconds |
| Files listed | About 718,000 (443 GB as Windows counts it) |

Sizes are the space a file really takes up on the drive. A file that appears in several folders but is stored once is listed once.

## Look and feel

One window: drive picker and search along the top, the file list filling the middle, and a slim bar at the bottom with totals and the Delete button. It follows your Windows light or dark setting. Common actions also have keyboard shortcuts.

## How it will be built

**C# with WPF on .NET 10**, Microsoft's own toolkit for Windows desktop apps.

- It's native, so there is no web browser running inside the app using up memory.
- Its table only draws the rows on screen, which is what keeps very long lists smooth.
- Scanning, sorting and searching all run in the background so the window never freezes.

## Shortcuts

| Key | Action |
|---|---|
| Ctrl+F | Search |
| Space | Tick or untick the selected file |
| Shift+click a tick box | Tick a range |
| Enter or double-click | Show in File Explorer |
| Delete | Delete the ticked files, or the selected one (asks first) |
| F5 | Rescan |

## Where things are

- `dist/HeftSetup.exe`: the installer, made by `build.ps1`. It includes .NET, so it works on any 64-bit Windows 10 or 11 PC.
- `Heft/`: the source code. `Heft/Core` is the scanner, search and deleting.
- `Heft.Tests/`: the tests. They only ever delete dummy files they create.
