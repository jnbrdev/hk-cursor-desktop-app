<img src="docs/icon.png" alt="HK-cursor icon" width="96">

# HK-cursor

A small Windows app that swaps your mouse cursors for animated ones, built from a sprite sheet you supply.

Created by Lagtn.

## Features

- **Dynamic mode:** a character follows the pointer and reacts to it.
  - Slow sideways movement walks, fast movement runs, facing the way you move.
  - Moving up climbs. Moving down glides, or dives when fast.
  - Every click plays an attack, including rapid clicking.
- **Sets:** four ready-made cursor sets, or choose an animation for each cursor type.
- **Quick switching:** `Ctrl+Alt+K` or the system tray menu.
- **Three sizes**, and an optional start with Windows.
- Your Windows cursor scheme is never edited. Quitting the app restores it.

## Build

You need 64-bit Windows 10 or 11 and Python 3. The C# compiler is the one included with Windows.

1. Put your sprite sheet (`.webp` or `.png`, transparent background) in this folder.
2. Install the Python packages:

   ```powershell
   pip install -r requirements.txt
   ```

3. Build:

   ```powershell
   powershell -ExecutionPolicy Bypass -File src\build.ps1
   ```

This creates `HK-cursor.exe`, a single file with the cursors packed inside.
On first run it unpacks them to `%LOCALAPPDATA%\HK-cursor`, where it also keeps your settings.
The `cursors` folder is only used while building.
Before rebuilding, quit the app from its tray icon.

## Sprite sheet

Apart from the icon above, no artwork is included. The app was made with a fan-made *Hollow Knight* sprite sheet;
the character and art belong to Team Cherry. This project is not affiliated with them.

The code expects a 1024 x 1024 sheet with 80-pixel cells. For a different sheet, edit
`CELL`, `ANIMATIONS` and `DYNAMIC` in `src/make_cursors.py`. Entries are `(row, column)`,
counted from 0, and sprites should face right. If you rename animations, update the
presets in `src/HK-cursor.cs` too. The `"moon"` entry is one oversized sprite
picked out by position in `slice_sheet`.

## Files

| File | Purpose |
|---|---|
| `src/make_cursors.py` | Slices the sheet and writes the cursor files |
| `src/HK-cursor.cs` | Window, tray menu, settings and cursor switching |
| `src/Dynamic.cs` | Dynamic mode: movement and click logic, and the sprite window |
| `src/build.ps1` | Builds everything |
