using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Kingmaker.Controllers.Combat;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Persistence;
using Kingmaker.UI._ConsoleUI.TurnBasedMode;
using Kingmaker.UI.TurnBasedMode;
using TurnBased.Controllers;
using UnityModManagerNet;

namespace CombatSavePlus
{
    internal static class ReflectionCache
    {
        // ThreadedGameLoader & AreaDataStash
        public static readonly FieldInfo LoaderSaveInfoField =
            AccessTools.Field(typeof(ThreadedGameLoader), "m_SaveInfo");
        public static readonly FieldInfo LoaderIsSmokeTestField =
            AccessTools.Field(typeof(ThreadedGameLoader), "m_IsSmokeTest");
        public static readonly MethodInfo AreaDataStashGetFolderMethod =
            AccessTools.PropertyGetter(AccessTools.TypeByName("Kingmaker.EntitySystem.Persistence.AreaDataStash"), "Folder");

        // UnitCombatState non-public members
        public static readonly FieldInfo UcsLastUsageMoveTimeField =
            AccessTools.Field(typeof(UnitCombatState), "m_LastUsageOfMoveActionTime");
        public static readonly MethodInfo UcsSetExecutedAttackNumber =
            AccessTools.PropertySetter(typeof(UnitCombatState), nameof(UnitCombatState.ExecutedAttackNumber));
        public static readonly MethodInfo UcsSetHitThisRound =
            AccessTools.PropertySetter(typeof(UnitCombatState), nameof(UnitCombatState.HitThisRound));
        public static readonly MethodInfo UcsSetNotSurprised =
            AccessTools.PropertySetter(typeof(UnitCombatState), nameof(UnitCombatState.NotSurprised));

        // TurnBased.Controllers.CombatController non-public members
        public static readonly FieldInfo TbEnabledField =
            AccessTools.Field(typeof(CombatController), "m_Enabled");
        public static readonly FieldInfo TbHasSurpriseRoundField =
            AccessTools.Field(typeof(CombatController), "m_HasSurpriseRound");
        public static readonly FieldInfo TbIsUnitsChangedField =
            AccessTools.Field(typeof(CombatController), "m_IsUnitsChanged");
        public static readonly FieldInfo TbStartTimeField =
            AccessTools.Field(typeof(CombatController), "m_StartTime");
        public static readonly FieldInfo TbUnitsField =
            AccessTools.Field(typeof(CombatController), "m_Units");
        public static readonly FieldInfo TbNextUnitField =
            AccessTools.Field(typeof(CombatController), "m_NextUnit");
        public static readonly FieldInfo TbKnownInitiativeField =
            AccessTools.Field(typeof(CombatController), "m_KnownInitiative");
        public static readonly FieldInfo TbNavmeshCutsField =
            AccessTools.Field(typeof(CombatController), "m_NavmeshCuts");

        public static readonly MethodInfo TbSetCurrentTurn =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.CurrentTurn));
        public static readonly MethodInfo TbSetHadEnemyAtSomePoint =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.HadEnemyAtSomePoint));
        public static readonly MethodInfo TbSetInitialized =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.Initialized));
        public static readonly MethodInfo TbSetRoundNumber =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.RoundNumber));
        public static readonly MethodInfo TbSetTimeSinceStart =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.TimeSinceStart));
        public static readonly MethodInfo TbSetTimeToNextRound =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.TimeToNextRound));
        public static readonly MethodInfo TbSetRoundStartTime =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.RoundStartTime));
        public static readonly MethodInfo TbSetTurnStartTime =
            AccessTools.PropertySetter(typeof(CombatController), nameof(CombatController.TurnStartTime));

        public static readonly MethodInfo TbClearMethod =
            AccessTools.Method(typeof(CombatController), "Clear", Type.EmptyTypes);
        public static readonly MethodInfo TbHandleDelayTurnMethod =
            AccessTools.Method(typeof(CombatController), "HandleDelayTurn", new[] { typeof(UnitEntityData), typeof(UnitEntityData) });
        public static readonly MethodInfo TbPrepareUnitNavmeshMethod =
            AccessTools.Method(typeof(CombatController), "PrepareUnitNavmeshUpdateObject", new[] { typeof(CombatController.TBUnitInfo) });
        public static readonly MethodInfo TbUpdateNavGridTagsMethod =
            AccessTools.Method(typeof(CombatController), "UpdateNavigationGridTags", Type.EmptyTypes);

        // CombatController.TBUnitInfo internal fields
        public static readonly FieldInfo TbUnitInfoActingInSurpriseField =
            AccessTools.Field(typeof(CombatController.TBUnitInfo), "ActingInSurpriseRound");
        public static readonly FieldInfo TbUnitInfoMarkedAsLeaveField =
            AccessTools.Field(typeof(CombatController.TBUnitInfo), "MarkedAsLeave");

        // TurnBased.Controllers.TurnController non-public types & members
        public static readonly Type MovementStatsType =
            AccessTools.Inner(typeof(TurnController), "MovementStats");
        public static readonly Type AttackModeType =
            AccessTools.Inner(typeof(TurnController), "AttackMode");

        public static readonly FieldInfo MsTimeMovedField =
            MovementStatsType != null ? AccessTools.Field(MovementStatsType, "TimeMoved") : null;
        public static readonly FieldInfo MsTimeMovedForceField =
            MovementStatsType != null ? AccessTools.Field(MovementStatsType, "TimeMovedInForceMode") : null;
        public static readonly FieldInfo MsTimeMovedFiveFootField =
            MovementStatsType != null ? AccessTools.Field(MovementStatsType, "TimeMovedByFiveFootStep") : null;
        public static readonly FieldInfo MsMetersMovedFiveFootField =
            MovementStatsType != null ? AccessTools.Field(MovementStatsType, "MetersMovedByFiveFootStep") : null;

        public static readonly FieldInfo TcRiderMovementStatsField =
            AccessTools.Field(typeof(TurnController), "m_RiderMovementStats");
        public static readonly FieldInfo TcMountMovementStatsField =
            AccessTools.Field(typeof(TurnController), "m_MountMovementStats");
        public static readonly FieldInfo TcActingInSurpriseField =
            AccessTools.Field(typeof(TurnController), "m_ActingInSurpriseRound");
        public static readonly FieldInfo TcAiUsedFiveFootField =
            AccessTools.Field(typeof(TurnController), "m_AIUsedFiveFootStep");
        public static readonly FieldInfo TcAttackModeField =
            AccessTools.Field(typeof(TurnController), "m_AttackMode");
        public static readonly FieldInfo TcMountAttackModeField =
            AccessTools.Field(typeof(TurnController), "m_MountAttackMode");
        public static readonly FieldInfo TcGroundMovementLimitField =
            AccessTools.Field(typeof(TurnController), "m_GroundMovementLimit");
        public static readonly FieldInfo TcAutoStopAfterFirstMoveField =
            AccessTools.Field(typeof(TurnController), "m_AutoStopAfterFirstMoveAction");
        public static readonly FieldInfo TcRiderActionStateField =
            AccessTools.Field(typeof(TurnController), "m_RiderActionState");
        public static readonly FieldInfo TcMountActionStateField =
            AccessTools.Field(typeof(TurnController), "m_MountActionState");

        public static readonly MethodInfo TcSetStatus =
            AccessTools.PropertySetter(typeof(TurnController), nameof(TurnController.Status));
        public static readonly MethodInfo TcSetImmuneAooOnDisengage =
            AccessTools.PropertySetter(typeof(TurnController), nameof(TurnController.ImmuneAttackOfOpportunityOnDisengage));
        public static readonly MethodInfo TcSetHasControllableUnit =
            AccessTools.PropertySetter(typeof(TurnController), "HasControllableUnit");

        public static readonly MethodInfo TcComputeCurrentActionStatesMethod =
            AccessTools.Method(typeof(TurnController), "ComputeCurrentActionStates", new[] { typeof(UnitEntityData) });
        public static readonly MethodInfo TcUpdateActionPredictionsMethod =
            AccessTools.Method(typeof(TurnController), "UpdateActionPredictions", Type.EmptyTypes);
        public static readonly MethodInfo TcInvokeCursorUpdateMethod =
            AccessTools.Method(typeof(TurnController), "InvokeCursorUpdate", Type.EmptyTypes);
        public static readonly MethodInfo TcSetMountMethod =
            AccessTools.Method(typeof(TurnController), "SetMount", new[] { typeof(UnitEntityData), typeof(bool) });
        public static readonly FieldInfo TcNeedNewPredictionsField =
            AccessTools.Field(typeof(TurnController), "m_NeedNewPredictions");
        public static readonly FieldInfo TcWaitForGetUpField =
            AccessTools.Field(typeof(TurnController), "m_WaitForGetUp");
        public static readonly FieldInfo TcUnitCanGetUpDisposeField =
            AccessTools.Field(typeof(TurnController), "m_UnitCanGetUpOnCommandDispose");
        public static readonly MethodInfo TcPrepareSmartCursorVariantsMethod =
            AccessTools.Method(typeof(TurnController), "PrepareSmartCursorVariants", Type.EmptyTypes);
        public static readonly MethodInfo TcTrySelectControllableMethod =
            AccessTools.Method(typeof(TurnController), "TrySelectDirectControllableUnit", new[] { typeof(bool) });

        // TurnBasedModeUIController & InitiativeTrackerVM
        public static readonly FieldInfo TbUiTrackerVmField =
            AccessTools.Field(typeof(TurnBasedModeUIController), "m_InitiativeTrackerVm");
        public static readonly MethodInfo TbUiShowTrackerMethod =
            AccessTools.Method(typeof(TurnBasedModeUIController), "ShowInitiativeTracker", Type.EmptyTypes);
        public static readonly FieldInfo TrackerVmNeedUpdateField =
            AccessTools.Field(typeof(InitiativeTrackerVM), "m_NeedUpdate");
        public static readonly MethodInfo TrackerVmUpdateUnitsMethod =
            AccessTools.Method(typeof(InitiativeTrackerVM), "UpdateUnits", Type.EmptyTypes);

        public static bool ValidateAll(UnityModManager.ModEntry.ModLogger logger)
        {
            var fields = typeof(ReflectionCache).GetFields(BindingFlags.Public | BindingFlags.Static);
            int ok = 0;
            var missing = new List<string>();
            foreach (var f in fields)
            {
                if (f.GetValue(null) == null)
                    missing.Add(f.Name);
                else
                    ok++;
            }

            if (missing.Count > 0)
            {
                logger.Warning($"[CombatSavePlus] Reflection check: {ok} resolved, {missing.Count} missing: {string.Join(", ", missing)}");
                return false;
            }

            logger.Log($"[CombatSavePlus] Reflection check passed ({ok}/{fields.Length} members resolved).");
            return true;
        }
    }
}
