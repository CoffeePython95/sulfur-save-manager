# Sulfur Save Manager

A BepInEx 5 plugin for **SULFUR** that adds manual save slots, automatic
backups and safe loading.

## Features

- **Manual saves** - snapshot the current run at any time, with your own name.
- **Automatic backups** - whenever the game writes the active save, a copy is
  stored in the mod's backup folder. Old backups are trimmed per slot.
- **Load from the menu** - a new **Load Game** entry on the main menu opens the
  save manager without starting a new run.
- **Load from the pause menu** - a **Save Manager** button is added to the pause
  menu; the same window can also be opened with `F8`.
- **Safe quit to menu** - leaving through the pause menu saves the current
  inventory and keeps the run instead of applying death consequences.
- No save-format changes: manual snapshots are ordinary `.sss` files.

## Requirements

- SULFUR (tested on 1.0.7, Unity 6 build)
- BepInEx 5.4.23.5 or newer 5.x build for Unity 6

## Install

1. Install BepInEx 5 into the game folder.
2. Copy `SulfurSaveManager.dll` into:

   ```text
   <game>\BepInEx\plugins\SulfurSaveManager\SulfurSaveManager.dll
   ```

3. Start the game.

From this repository you can build and install with:

```powershell
.\build.ps1 -GameDir "E:\SteamLibrary\steamapps\common\SULFUR" -Install
```

## Use

- Open with `F8`, the main menu **Load Game** button, or the pause menu
  **Save Manager** button.
- **Game Slots** loads one of the game's five built-in slots.
- **Manual Saves** shows snapshots you created. Use **Create Save** while
  playing (or from the menu) and give it a name.
- **Auto Backups** shows automatic snapshots. The newest is at the top.
- **Load** replaces the target slot's save (the current file is snapshotted
  first). From inside a run it saves the current state, returns to the menu and
  continues into the selected save automatically.
- **Delete** moves manual/auto snapshots to the mod's trash folder. Game slots
  must be deleted from the game's own save selector.

`Esc` closes the window. The config file is
`BepInEx\config\sulfur.save_manager.cfg`.

## Where files are stored

Game saves remain where the game puts them:

```text
%USERPROFILE%\AppData\LocalLow\Perfect Random\Sulfur\Sulfur_SaveSlot_<n>.sss
```

Mod files:

```text
%USERPROFILE%\AppData\LocalLow\Perfect Random\Sulfur\SaveManager\Manual\
%USERPROFILE%\AppData\LocalLow\Perfect Random\Sulfur\SaveManager\Auto\
%USERPROFILE%\AppData\LocalLow\Perfect Random\Sulfur\SaveManager\Trash\
```

`RollingBackups` created by the game itself are not touched.

## Configuration

| Section | Key | Default | Meaning |
| --- | --- | --- | --- |
| General | Enabled | true | Enable the plugin. |
| General | ToggleKey | F8 | Key that opens the window. |
| General | Notify | true | Show small in-game save notifications. |
| AutoBackup | Enabled | true | Snapshot the save when the game writes it. |
| AutoBackup | IntervalSeconds | 5 | How often save files are checked. |
| AutoBackup | MaxPerSlot | 25 | Snapshots kept per slot (0 = unlimited). |
| QuitToMenu | PreserveRun | true | Keep the run/inventory when quitting to the menu. |

## Build

```powershell
.\build.ps1
```

The DLL is produced in `dist\SulfurSaveManager`. Pass `-Install` to copy it to
the game's `BepInEx\plugins` folder.

## Notes

- The plugin reads the game's compressed JSON save files directly through the
  game's own save types, so it follows save-version changes made by the game.
- Restoring a save writes it to the selected game slot. Keep the automatic
  backups enabled if you experiment with loading older runs.
- This is a client-side single-player utility. It does not modify achievements
  or the game's save format.
