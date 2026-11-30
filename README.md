# Sulfur Save Manager

A BepInEx 5 plugin for **SULFUR** that adds manual save slots, automatic
backups and safe loading.

## Features

- **Manual saves** - snapshot the current run at any time, with your own name.
  Default names match the game's own save cards, including the roman-numeral
  stage (for example `Caves III`).
- **Automatic backups** - when the game writes the active save, a copy is
  stored in the mod's backup folder. Snapshots of the same slot are limited to
  one every 5 minutes by default, because the game saves frequently during
  normal play. In Church, one rolling **Church** snapshot is kept; later Church
  saves replace it, and a separate **Church checkpoint** is added every 5
  minutes. Moving to a different area takes an immediate transition snapshot, then the
  normal interval resumes. Loading a save does not create a new automatic
  backup; it suppresses snapshots for 60 seconds so the load transition cannot
  fill the list. All of these timers and limits are tracked per save slot. Old
  backups are trimmed to 25 in total; permanent saves are unlimited.
- **Load from the menu** - a new **Load Game** entry on the main menu opens the
  save manager without starting a new run.
- **Load from the pause menu** - a **Save Manager** button is added to the pause
  menu; the same window can also be opened with `F8`.
- **Safe quit to menu** - leaving through the pause menu saves the current
  inventory and keeps the run instead of applying death consequences.
- **Between-stage exit** - choosing to save and exit at the between-stage
  prompt immediately backs up that transition save, even if a previous load
  is still in its snapshot-suppression window.
- **Slot deletion** - deleting a playthrough slot through the game's own save
  selector also moves that slot's manual saves and automatic backups to the
  mod's Trash folder. Orphaned mod data for already-deleted slots is cleaned
  on startup.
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

- Open from the main menu **Load Game** button or the pause menu
  **Save Manager** button. `F8` is also available as an optional shortcut.
- The window shows one expandable row per save slot. The whole row is
  clickable; click it to expand or collapse the slot. A row contains the
  current game save and a LOAD button.
- In the main menu all slots start collapsed. Opened from inside a run, the
  slot currently being played starts expanded.
- Expanding a slot lists its manual saves and automatic backups, newest first.
  Each row is tagged with its type, slot and save time.
- Loading a save from inside a run uses a full-screen loading cover, so the
  main menu is not shown during the transition.
- **Create Save** makes a permanent save from the current run. Permanent
  saves are unlimited. New manual and automatic saves use the same area and
  stage name the game shows on its save cards (for example `Caves III`). If the
  game's current save only has a Church/None resume point, a manual snapshot
  records the live area and level instead, so it loads where it was created
  (at the start of that level).
- Hover a save name to make it an editable white field, then click and type
  directly. The new name is stored when you click away or press Enter, and
  `Esc` cancels the edit; there is no separate rename/confirm button. Game-slot
  rows keep the game's own location-based naming.
- Automatic backups have a wide white keep button on the left. Its check
  symbol appears only while hovering; click it to keep the backup permanently.
  In Church, a single **Church** snapshot is replaced as the hub saves, and a
  **Church checkpoint** is added every 5 minutes. Leaving and re-entering
  Church keeps using the same rolling snapshot.
- Pressed-in states are thin non-interactive strips: a thin gold strip means
  the save is permanent, and a thin pale-red strip means the remove side is
  inactive. The indicator strips touch the save bar on both sides.
- Permanent saves get a wide red remove button on the right. Its X symbol
  appears only while hovering. Pressing it returns a save that was promoted
  from an auto-backup to automatic status. Pressing it on a save the user
  created manually moves that save to the trash folder. Automatic backups
  themselves have no delete control and are trimmed automatically.
- Load buttons are larger, outlined, and inset from the right side of the bar.
- Existing saves using the old default names are migrated to location names
  when they are first listed; custom names are left alone.
- **Load** on a slot row loads the current game save. **Load** on a sub-row
  loads that manual/auto snapshot. Load buttons are larger for easier use.
  From inside a run the manager saves first, then reloads the selected slot;
  the selected file is staged before that, so trimming auto backups cannot
  invalidate the load.

`Esc` closes the window when no save name is being edited. The config file is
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
| AutoBackup | MinIntervalMinutes | 5 | Per-slot snapshot interval and Church checkpoint interval (0 = every save, no Church checkpoints). |
| AutoBackup | MaxAuto | 25 | Automatic snapshots kept in total (0 = unlimited). |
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
