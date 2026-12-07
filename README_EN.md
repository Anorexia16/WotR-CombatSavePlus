# Pathfinder: WotR — Combat Save Plus (Full-State Combat Save & Restore)

![Game](https://img.shields.io/badge/Game-Pathfinder%3A%20Wrath%20of%20the%20Righteous-8B0000)
![Mod Loader](https://img.shields.io/badge/Loader-Unity%20Mod%20Manager%20(UMM)-blue)
![Uninstall Safe](https://img.shields.io/badge/Uninstall%20Safe-100%25%20Vanilla--Loadable%20Sidecar-brightgreen)
![License](https://img.shields.io/badge/License-MIT-green)

**[简体中文](README.md) | English**

A comprehensive, uninstall-safe **Unity Mod Manager (UMM)** mod for **Pathfinder: Wrath of the Righteous** that enables saving during combat (`ESC -> Save` and `F5` QuickSave) while solving the three fatal flaws of naive save-unlock mods: **living enemies resetting to 100% HP & losing buffs on load**, **Real-Time With Pause (RTWP) unit cooldowns & mid-cast progress being wiped**, and **Turn-Based Mode (TBM) re-rolling initiatives, resetting round numbers, and letting already-acted units act again**.

---

## Table of Contents

- [Why Naive "Save in Combat" Mods Break Encounters](#why-naive-save-in-combat-mods-break-encounters)
- [Core Features & Engine Architecture](#core-features--engine-architecture)
- [Feature Comparison Matrix](#feature-comparison-matrix)
- [In-Game Settings & Live Combat Inspector](#in-game-settings--live-combat-inspector)
- [Save Safety & Mod Compatibility](#save-safety--mod-compatibility)
- [Installation](#installation)
- [Building from Source](#building-from-source)
- [License](#license)

---

## Why Naive "Save in Combat" Mods Break Encounters

Vanilla *Wrath of the Righteous* blocks all non-Bugreport saves inside `SaveManager.IsSaveAllowed` whenever `Player.IsInCombat` is `true`. Legacy mods that simply force `IsSaveAllowed` to return `true` via a blanket `Prefix` trigger **three severe engine issues**:

1. **Living Enemies Reset to 100% HP & Lose All Buffs/Debuffs on Load**:
   During serialization, `SceneEntitiesStateConverter.CanBeOptimizedUnit` downgrades non-party units at `OptimizationLevel.Default` into `UnitPlaceholderEntityData`, stripping their `UnitDescriptor`. Upon loading, `BecomeUnit()` spawns a brand-new entity from `BlueprintUnit`—**restoring damaged enemies to full HP, wiping active crowd-control/debuff durations, and refunding spent enemy spell slots**.
2. **Complete Loss of RTWP Action Cooldowns & Turn-Based Round/Turn Progress**:
   `UnitCombatState`, `Cooldowns`, `TurnBased.Controllers.CombatController`, and `TurnController` are runtime-only controllers omitted from standard save serialization. Reloading a mid-fight save restarts combat from scratch: **every unit re-rolls initiative, Round N resets to Round 1, units that already acted in the current round get to act again, and spent actions or partial movement on the current turn are refunded**.
3. **Bypassing Non-Combat Safety Gates**:
   Forcing `IsSaveAllowed = true` unconditionally also overrides vanilla safety checks for `Dialog`, `CutsceneLock`, `Rest`, `TacticalCombat`, `Respec`, and `GameOver`, risking soft-locked area scripts.

---

## Core Features & Engine Architecture

```mermaid
flowchart TD
    subgraph SaveFlow["Save Pipeline (Unity Main Thread)"]
        S1["Press F5 or ESC -> Save"] --> S2["IsSaveAllowed Transpiler: Unlocks combat check only; keeps Cutscene/Dialog gates"]
        S2 --> S3["CanBeOptimizedUnit Postfix: Prevents active/damaged/buffed units from becoming placeholders"]
        S3 --> S4["Native Serializer preserves exact Enemy HP, Buff durations & Spellbooks"]
        S4 --> S5["ZipSaver/FolderSaver: Writes RTWP & TBM snapshot into combat_save_state.dat"]
    end

    subgraph LoadFlow["Load & Two-Phase Restoration Pipeline"]
        L1["ThreadedGameLoader.DoLoad: Thread-safe read & POCO deserialization"] --> L2["Phase 1 (MovePartyToNavmesh): Verifies Area GUID & GameTime ticks"]
        L2 --> L3["Restores Group Memory, Engagements, Initiative rolls & Action Cooldowns"]
        L3 --> L4{"Saved Combat Mode?"}
        L4 -- "Real-Time (RTWP)" --> L5["Re-attaches Move/Attack/Cast commands + TimeSinceStart + Auto-Pause"]
        L4 -- "Turn-Based (TBM)" --> L6["Phase 2 (CombatController.Activate): Suppresses vanilla Reset re-roll"]
        L6 --> L7["Restores exact queue order, Delayed sequence, Round, CurrentTurn actions/movement & Tracker UI"]
    end
```

### 1. Surgical Combat-Save Unlock (Preserving All Non-Combat Safety Gates)
- Uses a `HarmonyTranspiler` on `SaveManager.IsSaveAllowed` to intercept **only** the `Player.IsInCombat` check.
- Enables **ESC Menu Manual Save** and **F5 QuickSave** seamlessly during combat while keeping **100%** of Owlcat's non-combat safety locks (`Dialog`, `CutsceneLock`, `Rest`, `TacticalCombat`, `RespecWindowVM`, `GameOver`) intact.
- Blocks mid-combat AutoSaves by default (configurable in UMM) so scripted area autosaves never overwrite pre-combat saves, with an independent toggle for Last Azlanti (Ironman) saves.

### 2. Full Enemy Health, Buff & Resource Preservation
- Patches `SceneEntitiesStateConverter.CanBeOptimizedUnit` so any unit that is in combat, has taken damage, or carries active buffs bypasses `UnitPlaceholderEntityData` optimization. Owlcat's native serializer writes the full `UnitEntityData` + `UnitDescriptor`, preserving exact HP, temporary HP, buff remaining durations, ability cooldowns, and spent spell slots.

### 3. Real-Time With Pause (RTWP) Remaining Cooldown & Command Restoration
- **Exact Per-Unit Timers**: Records and restores `Cooldown.Initiative`, `StandardAction`, `MoveAction`, `SwiftAction`, `AttackOfOpportunity` (in seconds), and the 6-second round tick (`TimeToNextRoundTick`).
- **Combat Memory & Mid-Action Continuity**: Restores `UnitGroupMemory` awareness, melee `EngagedUnits`, `ManualTarget` / `LastTarget`, and active `UnitMoveTo`, `UnitAttack` (single/full/charge), and `UnitUseAbility` commands—including elapsed cast/execution time (`SetTimeSinceStart`).
- **Auto-Pause on Load**: Automatically pauses RTWP combat upon loading (enabled by default) so your party is never ambushed the instant the loading screen fades.

### 4. Turn-Based Mode (TBM) Initiative Lock, Mid-Round Bookmark & Turn Progress
- **Zero Initiative Re-Rolling & Strict Mid-Round Bookmarking**:
  - Preserves `Prepared = true`, rolled `Initiative`, and tie-breaker `InitiativeRandom` on every combatant while suppressing `CombatController.Reset` during load.
  - Restores `m_Units` in its exact saved order alongside `InitiativeOverride`, `InitiativeSequence` (preserving **Delayed Turn** placements), between-turn transition bookmarks (`m_NextUnit`), and deterministic twin-unit tie-breaker locks (`StabilizeExactTieOrder`)—**guaranteeing that characters who already acted in the current round (without delaying past the active unit) never act a second time before the next round**.
- **Side-Effect-Free `TurnController` Reconstruction**:
  - Reconstructs the active unit's `TurnController` (including mounted combat rider + mount pairs) **without** calling `TurnController.Prepare()` (which would otherwise wipe spent cooldowns and double-tick round buffs).
  - Preserves **spent Standard / Move / Swift actions**, **exact elapsed movement time & remaining movement feet**, **5-foot step status** (`MovementStats`), prone stand-up subscriptions, navmesh obstacle cuts, and immediately refreshes the top `InitiativeTrackerVM` UI bar.

### 5. 100% Uninstall-Safe `.zks` Sidecar Storage
- Writes custom combat state as pure, `$type`-free UTF-8 JSON bytes into `combat_save_state.dat` inside the `.zks` archive via `ISaver.SaveBytes` / `ReadBytes`.
- Completely invisible to `ThreadedGameLoader.CreateStateData`'s `.json` whitelist—**saves created with this mod remain 100% loadable in vanilla WotR even if you uninstall the mod later**.
- Includes automatic `AreaDataStash` cleanup plus dual **Area GUID + `GameTimeTicks` verification** so subsequent out-of-combat saves can never inherit stale combat snapshots.

---

## Feature Comparison Matrix

| Capability | Vanilla WotR | Legacy `SaveInCombat` Mod | `CombatSavePlus` |
| :--- | :--- | :--- | :--- |
| Manual & F5 QuickSave in combat | Blocked | Allowed | **Allowed** |
| Non-combat safety locks (Cutscene / Dialog / GameOver) | Intact | **Bypassed (script risk)** | **100% Intact** |
| Living enemy HP, active Buffs & spent Spells on load | - | **Reset to 100% HP** | **Fully Preserved** |
| RTWP per-unit remaining action cooldown seconds | - | Wiped to 0 | **Restored to exact seconds** |
| RTWP active Move / Attack / Spellcast progress | - | Dropped | **Reconstructed with elapsed time** |
| TBM rolled Initiative values & queue order | - | **Re-rolled from scratch** | **100% Locked & Preserved** |
| TBM mid-round bookmark (already-acted units don't act twice) & Delay order | - | Reset to Round 1 | **Strictly Preserved** |
| TBM current unit's spent actions, remaining movement & 5-ft step | - | Refunded / Reset | **Restored (Rider & Mount)** |
| Saves loadable after uninstalling the mod | - | Yes | **Yes (100% Vanilla-Safe)** |

---

## In-Game Settings & Live Combat Inspector

Press `Ctrl + F10` in-game and expand **Combat Save Plus** to configure:

- **Save Permissions**: Manual/QuickSave toggle, AutoSave in combat toggle (off by default), Ironman (Last Azlanti) combat save toggle.
- **State Restoration Toggles**: Enemy full-state preservation, RTWP cooldowns, RTWP active commands, RTWP auto-pause on load, Turn-Based initiative & turn progress, and automatic RTWP/TBM mode synchronization on load.
- **Live Combat Inspector**: Displays real-time unit initiatives, remaining cooldown timers (in RTWP), or round number, turn order, and current movement/action usage (in TBM).

---

## Save Safety & Mod Compatibility

Verified bytecode-compatible alongside major community mods:

- **ToyBox (`0ToyBox0`)** (includes `[HarmonyPriority(Priority.First)]` coordination on `ShowCombatStartWindow`)
- **FirstAzlanti** (compatible with Ironman overwrite saves and backups)
- **AutoPauseOnLoad**
- **VisualAdjustments2 / RespecWrath / BubbleBuffs / TabletopTweaks**
- **[WotR-FlatFootedFix](https://github.com/Anorexia16/WotR-FlatFootedFix)** (cleanly decoupled with zero overlapping patches; recommended companion mod)

---

## Installation

1. Ensure [Unity Mod Manager (UMM)](https://www.nexusmods.com/site/mods/21) is installed for *Pathfinder: Wrath of the Righteous*.
2. Download `CombatSavePlus_v1.0.0.zip` from the **Releases** page.
3. Open **Unity Mod Manager** → switch to the **Mods** tab → drag and drop the `.zip` archive into the window (or extract into `<GameDirectory>/Mods/`).
4. Launch the game and save anytime in combat via `F5` or `ESC -> Save`.

---

## Building from Source

Requirements: Visual Studio 2022 (or MSBuild Build Tools targeting `.NET Framework 4.8`) and a local installation of *Pathfinder: Wrath of the Righteous*.

```powershell
# Override WrathInstallDir if your game is installed in a custom location
msbuild CombatSavePlus.csproj /p:Configuration=Release /p:WrathInstallDir="E:\SteamLibrary\steamapps\common\Pathfinder Second Adventure"
```

The compiled `CombatSavePlus.dll` will be output to `bin/Release/`.

---

## License

Distributed under the [MIT License](LICENSE). Free to use, fork, and contribute via Issues or Pull Requests.
