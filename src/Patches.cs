using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Persistence;
using Kingmaker.EntitySystem.Persistence.JsonUtility;
using Kingmaker.UI.TurnBasedMode;
using Kingmaker.View;
using Newtonsoft.Json;
using TurnBased.Controllers;

namespace CombatSavePlus
{
    internal static class Patches
    {
        /// <summary>
        /// Replaces ONLY the Player.IsInCombat check inside SaveManager.IsSaveAllowed via IL Transpiler,
        /// preserving all non-combat safety gates (GameOver, Dialog, CutsceneLock, Rest, TacticalCombat, Respec, etc.).
        /// </summary>
        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.IsSaveAllowed))]
        public static class SaveManager_IsSaveAllowed_Patch
        {
            private static readonly MethodInfo PlayerGetIsInCombat =
                AccessTools.PropertyGetter(typeof(Player), nameof(Player.IsInCombat));

            private static readonly MethodInfo ReplacementCheck =
                AccessTools.Method(typeof(SaveManager_IsSaveAllowed_Patch), nameof(ShouldBlockSaveInCombat));

            public static bool ShouldBlockSaveInCombat(Player player, SaveInfo.SaveType saveType)
            {
                if (player == null || !player.IsInCombat)
                    return false;

                if (!Main.Enabled)
                    return true;

                switch (saveType)
                {
                    case SaveInfo.SaveType.Manual:
                    case SaveInfo.SaveType.Quick:
                        return !Main.Settings.AllowManualAndQuickSave;

                    case SaveInfo.SaveType.Auto:
                        return !Main.Settings.AllowAutoSaveInCombat;

                    case SaveInfo.SaveType.IronMan:
                        return !Main.Settings.AllowIronManSaveInCombat;

                    case SaveInfo.SaveType.Bugreport:
                        return false;

                    default:
                        return true;
                }
            }

            [HarmonyTranspiler]
            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var codes = new List<CodeInstruction>(instructions);
                int patchedCount = 0;

                for (int i = 0; i < codes.Count; i++)
                {
                    if (codes[i].Calls(PlayerGetIsInCombat))
                    {
                        // Stack currently has [Player]. Push arg 1 (SaveInfo.SaveType) and call ShouldBlockSaveInCombat(Player, SaveType).
                        var labels = codes[i].labels;
                        var ldSaveType = new CodeInstruction(OpCodes.Ldarg_1);
                        if (labels != null && labels.Count > 0)
                        {
                            ldSaveType.labels.AddRange(labels);
                            codes[i].labels.Clear();
                        }

                        codes[i] = new CodeInstruction(OpCodes.Call, ReplacementCheck);
                        codes.Insert(i, ldSaveType);
                        i++;
                        patchedCount++;
                        break;
                    }
                }

                if (patchedCount == 0)
                {
                    Main.LogError("SaveManager.IsSaveAllowed Transpiler could not find Player.get_IsInCombat call!");
                }
                else
                {
                    Main.Log("SaveManager.IsSaveAllowed Transpiler applied cleanly.");
                }

                return codes;
            }
        }

        /// <summary>
        /// Prevents Owlcat's SceneEntitiesStateConverter from downgrading active combat/damaged/buffed NPCs into
        /// UnitPlaceholderEntityData (which was the root cause of living enemies resetting to 100% HP on load!).
        /// </summary>
        [HarmonyPatch(typeof(SceneEntitiesStateConverter), "CanBeOptimizedUnit")]
        public static class SceneEntitiesStateConverter_CanBeOptimizedUnit_Patch
        {
            [HarmonyPostfix]
            public static void Postfix(UnitEntityData u, ref bool __result)
            {
                if (!__result || !Main.Enabled || !Main.Settings.PreserveEnemyFullState)
                    return;

                if (u == null)
                    return;

                bool playerInCombat = Game.Instance?.Player?.IsInCombat == true;
                if (!playerInCombat)
                    return;

                bool hasActiveBuffs = u.Buffs?.RawFacts != null && u.Buffs.RawFacts.Count > 0;
                if (u.IsInCombat || u.Damage > 0 || hasActiveBuffs)
                {
                    __result = false;
                }
            }
        }

        /// <summary>
        /// Captures the live CombatSnapshot on the Unity main thread right when "header" is written at the start of SaveRoutine
        /// (before LoadedAreaState.TurnOff runs) and stores it in "combat_save_state.dat" inside the .zks / folder save.
        /// </summary>
        [HarmonyPatch]
        public static class Saver_SaveJson_Patch
        {
            public static IEnumerable<MethodBase> TargetMethods()
            {
                Type zipSaverType = AccessTools.TypeByName("Kingmaker.EntitySystem.Persistence.ZipSaver");
                if (zipSaverType != null)
                    yield return AccessTools.Method(zipSaverType, "SaveJson", new[] { typeof(string), typeof(string) });

                Type folderSaverType = AccessTools.TypeByName("Kingmaker.EntitySystem.Persistence.FolderSaver");
                if (folderSaverType != null)
                    yield return AccessTools.Method(folderSaverType, "SaveJson", new[] { typeof(string), typeof(string) });
            }

            [HarmonyPostfix]
            public static void Postfix(ISaver __instance, string name)
            {
                if (name != "header" || __instance == null)
                    return;

                try
                {
                    // Always scrub any stale sidecar from AreaDataStash before saving so out-of-combat saves never inherit old combat data
                    CombatStateRestorer.CleanupSidecarFromAreaDataStash();

                    if (!Main.Enabled || Game.Instance?.Player?.IsInCombat != true)
                        return;

                    CombatSnapshot snapshot = CombatStateCollector.CaptureCurrentCombatState();
                    if (snapshot == null)
                        return;

                    string json = JsonConvert.SerializeObject(snapshot, Formatting.None);
                    byte[] utf8Bytes = Encoding.UTF8.GetBytes(json);
                    __instance.SaveBytes(CombatSnapshot.SidecarFileName, utf8Bytes);
                    Main.Log($"Saved combat state sidecar ({utf8Bytes.Length} bytes) into archive.");
                }
                catch (Exception ex)
                {
                    Main.LogError("Failed to write combat_save_state.dat sidecar (vanilla save proceeds unaffected)", ex);
                }
            }
        }

        /// <summary>
        /// Clears any stale pending snapshot at the start of a game load.
        /// </summary>
        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.LoadRoutine))]
        public static class SaveManager_LoadRoutine_Patch
        {
            [HarmonyPrefix]
            public static void Prefix()
            {
                CombatStateRestorer.ClearPendingState();
            }
        }

        /// <summary>
        /// Reads "combat_save_state.dat" from the archive during ThreadedGameLoader.DoLoad().
        /// Only performs pure byte/JSON deserialization (thread-safe); entity restoration happens on the main thread.
        /// </summary>
        [HarmonyPatch(typeof(ThreadedGameLoader), "DoLoad")]
        public static class ThreadedGameLoader_DoLoad_Patch
        {
            [HarmonyPostfix]
            public static void Postfix(ThreadedGameLoader __instance)
            {
                if (!Main.Enabled || __instance == null)
                    return;

                try
                {
                    if (ReflectionCache.LoaderIsSmokeTestField != null
                        && (bool)ReflectionCache.LoaderIsSmokeTestField.GetValue(__instance))
                    {
                        return;
                    }

                    var saveInfo = ReflectionCache.LoaderSaveInfoField?.GetValue(__instance) as SaveInfo;
                    ISaver saver = saveInfo?.Saver;
                    if (saver == null)
                        return;

                    byte[] bytes = saver.ReadBytes(CombatSnapshot.SidecarFileName);
                    if (bytes == null || bytes.Length == 0)
                        return;

                    string json = Encoding.UTF8.GetString(bytes);
                    var snapshot = JsonConvert.DeserializeObject<CombatSnapshot>(json);
                    if (snapshot != null)
                    {
                        CombatStateRestorer.SetLoadedSnapshot(snapshot);
                        Main.Log($"Loaded combat state sidecar ({bytes.Length} bytes, Mode={(snapshot.IsTurnBased ? "Turn-Based" : "RTWP")}).");
                    }
                }
                catch (Exception ex)
                {
                    Main.LogError("Failed to read combat_save_state.dat sidecar during load", ex);
                    CombatStateRestorer.ClearPendingState();
                }
            }
        }

        /// <summary>
        /// Runs Phase 1 restoration on the main thread at the end of Game.AfterSceneLoaderFinishedArea.
        /// </summary>
        [HarmonyPatch(typeof(UnitsPlacer), nameof(UnitsPlacer.MovePartyToNavmesh))]
        public static class UnitsPlacer_MovePartyToNavmesh_Patch
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                CombatStateRestorer.TryExecutePhase1Restore();
            }
        }

        /// <summary>
        /// Prevents CombatController.Reset from re-rolling initiatives, clearing cooldowns, or advancing round 1
        /// while a saved Turn-Based combat state is waiting to be restored.
        /// </summary>
        [HarmonyPatch(typeof(CombatController), "Reset")]
        public static class TurnBasedCombatController_Reset_Patch
        {
            [HarmonyPrefix]
            public static bool Prefix()
            {
                if (Main.Enabled && CombatStateRestorer.IsSuppressingTurnBasedReset)
                {
                    Main.LogVerbose("Suppressed vanilla CombatController.Reset while awaiting Turn-Based snapshot restoration.");
                    return false;
                }
                return true;
            }
        }

        /// <summary>
        /// Suppresses the "Combat Started!" popup banner when loading directly into an already-ongoing Turn-Based fight.
        /// Runs at Priority.First so it also precedes ToyBox's Difficulty_Override_Patch Prefix on ShowCombatStartWindow.
        /// </summary>
        [HarmonyPatch(typeof(TurnBasedModeUIController), "ShowCombatStartWindow")]
        public static class TurnBasedModeUIController_ShowCombatStartWindow_Patch
        {
            [HarmonyPrefix]
            [HarmonyPriority(Priority.First)]
            public static bool Prefix()
            {
                return !(Main.Enabled && CombatStateRestorer.IsSuppressingCombatStartWindow);
            }
        }

        /// <summary>
        /// Runs Phase 2 Turn-Based restoration right after CombatController.Activate() finishes (and on Tick as a safety fallback).
        /// </summary>
        [HarmonyPatch(typeof(CombatController), nameof(CombatController.Activate))]
        public static class TurnBasedCombatController_Activate_Patch
        {
            [HarmonyPostfix]
            public static void Postfix(CombatController __instance)
            {
                if (Main.Enabled && CombatStateRestorer.IsSuppressingTurnBasedReset)
                {
                    CombatStateRestorer.TryExecutePhase2TurnBasedRestore(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(CombatController), nameof(CombatController.Tick))]
        public static class TurnBasedCombatController_Tick_Patch
        {
            [HarmonyPrefix]
            public static void Prefix(CombatController __instance)
            {
                if (Main.Enabled && CombatStateRestorer.IsSuppressingTurnBasedReset)
                {
                    CombatStateRestorer.TryExecutePhase2TurnBasedRestore(__instance);
                }
            }
        }
    }
}
