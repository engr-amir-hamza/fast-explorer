# Fast Explorer

A small, fast file explorer for Windows. It looks and works like the one you know, but stays quick even in folders with tens of thousands of files. Built and tested on Windows 11.

![Details view](docs/details.png)

| Icons and preview | Dark theme |
|---|---|
| ![Large icons with preview pane](docs/icons.png) | ![Dark theme](docs/dark.png) |

One program file of about 150 KB. No installer, no background service, no network access.

## Build and run

Nothing to install: it is compiled with the C# compiler that is already part of Windows.

```powershell
git clone https://github.com/engr-amir-hamza/fast-explorer.git
cd fast-explorer
powershell -ExecutionPolicy Bypass -File build.ps1
.\FastExplorer.exe
```

You can also give it a folder: `FastExplorer.exe D:\Photos` or `FastExplorer.exe /select,D:\Photos\cat.jpg`.

## What it does

- **Tabs**, back/forward/up, clickable address bar with subfolder menus, folder tree, drives page with usage bars
- **Copy, move, rename, delete, drag and drop** through the Windows file engine: the usual progress, conflict and administrator prompts
- **Undo** (Ctrl+Z) for copy, move, rename, new items and deletes to the Recycle Bin
- **Search while you type**, in the current folder and everything below it
- **The real Windows right-click menu**, including entries added by other programs
- Details, list and three icon sizes with thumbnails; preview pane for pictures, text files and anything Windows has a thumbnail for
- Folder sizes (View > Folder sizes), hidden files, pinned folders, light and dark theme
- Folders refresh by themselves when something changes; paths longer than 260 characters can be browsed

### Search

| Type | Finds |
|---|---|
| `report 2026` | names with both words, in any order |
| `*.pdf` or `ext:pdf,docx` | by type |
| `size:>100mb`, `size:<1kb` | by size |
| `date:today`, `date:week`, `date:>2026-01-31` | by date modified |
| `kind:folder`, `"exact phrase"` | folders only, exact text |

### Keys

| Key | Action |
|---|---|
| Ctrl+T, Ctrl+W, Ctrl+Tab, Ctrl+Shift+T | new, close, next, reopen tab |
| Ctrl+L | type a path |
| Ctrl+F | search |
| Alt+Left / Right / Up | back / forward / up |
| F2, Del, Shift+Del | rename, recycle, delete permanently |
| Ctrl+Z | undo |
| Ctrl+Shift+N, Ctrl+Shift+C | new folder, copy path |
| Ctrl+H, Alt+P | hidden files, preview pane |
| Middle click | open a folder in a new tab |

## How fast

Measured on an Intel i5-8250U laptop with an SSD, files already in the Windows cache:

| | |
|---|---|
| Read System32 (4,726 items) | 5 ms (Windows shell enumeration: 15 ms) |
| Read a folder with 50,000 files | 56 ms (Windows shell enumeration: 150 ms) |
| Show a 50,000-file folder, first time / again | about 320 ms / 40 ms |
| Search all 480,000 items on C: | 4 to 22 s, depending on what is cached |
| Program start | about 0.6 to 0.8 s, longer the very first time |
| Memory | about 30 MB after opening a folder |

Where it comes from: folders are read directly with large buffers instead of through the shell; the list only holds what is on screen; icons, thumbnails and folder sizes load in the background, newest request first; and text is drawn with plain GDI calls.

## Limits

- Network computers, the Recycle Bin and the inside of ZIP files open in Windows Explorer
- Undo covers the current session only, and there is no redo
- Windows Explorer stays the default program for folders

## Tests

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Tests
.\out\Tests.exe core C:\Temp\fe-core   # the folder must not exist yet
.\out\Tests.exe gui  C:\Temp\fe-gui
.\out\Tests.exe perf C:\Temp\fe-perf
```

Settings are kept in `FastExplorer.ini` next to the program.
