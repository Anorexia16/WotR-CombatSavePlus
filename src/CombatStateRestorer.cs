using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Controllers.Combat;
using Kingmaker.Controllers.Units;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Persistence;
using Kingmaker.PubSubSystem;
using Kingmaker.Settings;
using Kingmaker.TurnBasedMode;
using Kingmaker.UI._ConsoleUI.TurnBasedMode;
using Kingmaker.UI.TurnBasedMode;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.UnitLogic.Commands.Base;
using Kingmaker.UnitLogic.Groups;
using Kingmaker.Utility;
using Pathfinding;
using TurnBased.Controllers;
using UniRx;
using UnityEngine;

namespace CombatSavePlus
{
    public static class CombatStateRestorer
    {
        private static readonly object SyncRoot = new object();
        private static CombatSnapshot s_PendingSnapshot;
        private static bool s_NeedsPhase1Restore;
        private static bool s_NeedsPhase2TurnBasedRestore;
        private static bool s_SuppressCombatStartWindow;
        private static MethodInfo s_SetBoolSettingMethod;

        public static bool IsSuppressingTurnBasedReset => s_NeedsPhase2TurnBasedRestore;
        public static bool IsSuppressingCombatStartWindow => s_SuppressCombatStartWindow;

        public static void ClearPendingState()
        {
            lock (SyncRoot)
            {
                s_PendingSnapshot = null;
                s_NeedsPhase1Restore = false;
                s_NeedsPhase2TurnBasedRestore = false;
                s_SuppressCombatStartWindow = false;
            }
        }

        public static void SetLoadedSnapshot(CombatSnapshot snapshot)
        {
            if (snapshot == null)
            {
                ClearPendingState();
                return;
            }

            lock (SyncRoot)
            {
                s_PendingSnapshot = snapshot;
                s_NeedsPhase1Restore = true;
                s_NeedsPhase2TurnBasedRestore = snapshot.IsTurnBased
                    && snapshot.TurnBased != null
                    && Main.Settings.RestoreTurnBasedState;
                s_SuppressCombatStartWindow = true;
            }
        }

        public static void CleanupSidecarFromAreaDataStash()
        {
            try
            {
                string stashDir = ReflectionCache.AreaDataStashGetFolderMethod?.Invoke(null, null) as string;
                if (string.IsNullOrEmpty(stashDir))
                    return;

                string stalePath = System.IO.Path.Combine(stashDir, CombatSnapshot.SidecarFileName);
                if (File.Exists(stalePath))
                {
                    File.Delete(stalePath);
                    Main.LogVerbose("Cleaned combat_save_state.dat from AreaDataStash.");
                }
            }
            catch (Exception ex)
            {
                Main.LogVerbose($"Could not clean sidecar from AreaDataStash: {ex.Message}");
            }
        }

        /// <summary>
        /// Phase 1: Executed on Unity main thread at the end of AfterSceneLoaderFinishedArea (MovePartyToNavmesh Postfix),
        /// when all scene units, views, groups, and navmesh are initialized.
        /// </summary>
        public static void TryExecutePhase1Restore()
        {
            CombatSnapshot snap;
            lock (SyncRoot)
            {
                if (!s_NeedsPhase1Restore || s_PendingSnapshot == null)
                    return;
                s_NeedsPhase1Restore = false;
                snap = s_PendingSnapshot;
            }

            // Immediately remove extracted sidecar from AreaDataStash so future non-combat saves in this session never inherit it
            CleanupSidecarFromAreaDataStash();

            if (!Main.Enabled)
            {
                ClearPendingState();
                return;
            }

            try
            {
                var game = Game.Instance;
                var player = game?.Player;
                if (game == null || player == null)
                {
                    ClearPendingState();
                    return;
                }

                // Cross-check Area GUID & exact GameTime ticks against player.json to guarantee snapshot belongs to THIS save
                string loadedAreaGuid = game.CurrentlyLoadedArea?.AssetGuidThreadSafe;
                if (!string.IsNullOrEmpty(snap.AreaAssetGuid)
                    && !string.IsNullOrEmpty(loadedAreaGuid)
                    && !string.Equals(snap.AreaAssetGuid, loadedAreaGuid, StringComparison.Ordinal))
                {
                    Main.Log($"Ignored mismatched combat snapshot (saved area={snap.AreaAssetGuid}, loaded area={loadedAreaGuid}).");
                    ClearPendingState();
                    return;
                }

                if (snap.GameTimeTicks > 0L && game.TimeController != null)
                {
                    long deltaTicks = Math.Abs(game.TimeController.GameTime.Ticks - snap.GameTimeTicks);
                    if (deltaTicks > TimeSpan.FromSeconds(5).Ticks)
                    {
                        Main.Log($"Ignored stale combat snapshot (delta={TimeSpan.FromTicks(deltaTicks).TotalSeconds:F1}s).");
                        ClearPendingState();
                        return;
                    }
                }

                Main.Log($"Restoring combat state (Phase 1): Mode={(snap.IsTurnBased ? "Turn-Based" : "RTWP")}, Units={snap.Units.Count}");

                // 1. Synchronize combat mode (Turn-Based vs RTWP) if configured
                if (Main.Settings.SyncCombatModeOnLoad && !player.IsTurnBasedStateMandatory)
                {
                    TrySyncTurnBasedSetting(snap.IsTurnBased);
                }

                // 2. Build lookup maps for loaded units and groups
                var unitsById = new Dictionary<string, UnitEntityData>(StringComparer.Ordinal);
                var groupsById = new Dictionary<string, UnitGroup>(StringComparer.Ordinal);
                if (game.State?.Units != null)
                {
                    foreach (UnitEntityData u in game.State.Units)
                    {
                        if (u == null || u.Destroyed || string.IsNullOrEmpty(u.UniqueId))
                            continue;
                        unitsById[u.UniqueId] = u;
                        if (u.Group != null && !string.IsNullOrEmpty(u.Group.Id))
                            groupsById[u.Group.Id] = u.Group;
                    }
                }

                // 3. Restore UnitGroup.Memory enemy links & LeaveCombatTimer so groups do not immediately drop combat
                if (snap.Groups != null)
                {
                    foreach (GroupMemorySnapshot gSnap in snap.Groups)
                    {
                        if (string.IsNullOrEmpty(gSnap?.GroupId) || !groupsById.TryGetValue(gSnap.GroupId, out UnitGroup group))
                            continue;

                        group.LeaveCombatTimer = gSnap.LeaveCombatTimer > 0f ? gSnap.LeaveCombatTimer : 3f;
                        if (group.Memory != null && gSnap.EnemyUnitIds != null)
                        {
                            foreach (string enemyId in gSnap.EnemyUnitIds)
                            {
                                if (!string.IsNullOrEmpty(enemyId) && unitsById.TryGetValue(enemyId, out UnitEntityData enemyUnit))
                                {
                                    group.Memory.Add(enemyUnit);
                                }
                            }
                        }
                    }
                }

                // 4. Join combat & restore UnitCombatState fields, engagements, cooldowns, and RTWP commands
                bool restoreCooldowns = snap.IsTurnBased
                    ? Main.Settings.RestoreTurnBasedState
                    : Main.Settings.RestoreRtwpCooldowns;

                var unitSnapPairs = new List<KeyValuePair<UnitEntityData, UnitCombatSnapshot>>(snap.Units.Count);
                foreach (UnitCombatSnapshot uSnap in snap.Units)
                {
                    if (uSnap == null || string.IsNullOrEmpty(uSnap.UnitId))
                        continue;
                    if (!unitsById.TryGetValue(uSnap.UnitId, out UnitEntityData unit))
                        continue;
                    if (unit.Descriptor != null && unit.Descriptor.State.IsFinallyDead)
                        continue;

                    // Safety fallback for unit HP if a unit was somehow recreated without damage
                    if (uSnap.Damage > 0 && unit.Damage == 0)
                    {
                        unit.Damage = uSnap.Damage;
                    }

                    unitSnapPairs.Add(new KeyValuePair<UnitEntityData, UnitCombatSnapshot>(unit, uSnap));

                    if (uSnap.IsInCombat && !unit.IsInCombat)
                    {
                        unit.CombatState.JoinCombat(uSnap.NotSurprised);
                    }
                }

                // Second pass over units: apply detailed state, targets, engagements, cooldowns, and commands
                foreach (var kvp in unitSnapPairs)
                {
                    RestoreDetailedUnitState(kvp.Key, kvp.Value, unitsById, snap.IsTurnBased, restoreCooldowns);
                }

                // 5. Update Player.IsInCombat so UI and combat controllers recognize active combat
                player.UpdateIsInCombat();

                // 6. If RTWP mode, apply pause preference and finalize immediately
                if (!s_NeedsPhase2TurnBasedRestore)
                {
                    if (!snap.IsTurnBased)
                    {
                        if (Main.Settings.AutoPauseOnRtwpLoad)
                            game.IsPaused = true;
                        else
                            game.IsPaused = snap.IsPaused;
                    }

                    ClearPendingState();
                    Main.Log("RTWP combat state restoration completed.");
                }
            }
            catch (Exception ex)
            {
                Main.LogError("Failed during Phase 1 combat state restoration", ex);
                ClearPendingState();
            }
        }

        private static void RestoreDetailedUnitState(
            UnitEntityData unit,
            UnitCombatSnapshot uSnap,
            Dictionary<string, UnitEntityData> unitsById,
            bool isTurnBased,
            bool restoreCooldowns)
        {
            UnitCombatState cs = unit.CombatState;
            if (cs == null)
                return;

            cs.Prepared = uSnap.Prepared;
            cs.Initiative = uSnap.Initiative;
            cs.InitiativeRandom = uSnap.InitiativeRandom;
            ReflectionCache.UcsSetNotSurprised?.Invoke(cs, new object[] { uSnap.NotSurprised });
            cs.HadTurnInTMBCombat = uSnap.HadTurnInTMBCombat;
            cs.AttackOfOpportunityCount = uSnap.AttackOfOpportunityCount;
            ReflectionCache.UcsSetExecutedAttackNumber?.Invoke(cs, new object[] { uSnap.ExecutedAttackNumber });
            ReflectionCache.UcsSetHitThisRound?.Invoke(cs, new object[] { uSnap.HitThisRound });
            cs.LastSurpriseActionTime = TimeSpan.FromTicks(uSnap.LastSurpriseActionTicks);
            ReflectionCache.UcsLastUsageMoveTimeField?.SetValue(cs, TimeSpan.FromTicks(uSnap.LastUsageOfMoveActionTicks));

            cs.StartCombatPosition = uSnap.StartCombatPosition.ToVector3();
            cs.ReturnPosition = uSnap.HasReturnPosition ? uSnap.ReturnPosition.ToVector3() : (Vector3?)null;
            cs.ReturnOrientation = uSnap.ReturnOrientation;

            if (!string.IsNullOrEmpty(uSnap.ManualTargetUnitId) && unitsById.TryGetValue(uSnap.ManualTargetUnitId, out UnitEntityData manualTarget))
                cs.ManualTarget = manualTarget;
            if (!string.IsNullOrEmpty(uSnap.LastTargetUnitId) && unitsById.TryGetValue(uSnap.LastTargetUnitId, out UnitEntityData lastTarget))
                cs.LastTarget = lastTarget;

            if (uSnap.EngagedUnitIds != null)
            {
                foreach (string engagedId in uSnap.EngagedUnitIds)
                {
                    if (!string.IsNullOrEmpty(engagedId) && unitsById.TryGetValue(engagedId, out UnitEntityData engagedTarget))
                    {
                        if (!cs.IsEngage(engagedTarget))
                            cs.Engage(engagedTarget);
                    }
                }
            }

            if (restoreCooldowns && cs.Cooldown != null)
            {
                ApplyUnitCooldowns(cs.Cooldown, uSnap);
                unit.TimeToNextRoundTick = uSnap.TimeToNextRoundTick;
            }

            if (!isTurnBased && Main.Settings.RestoreRtwpActiveCommands && uSnap.ActiveCommands != null && uSnap.ActiveCommands.Count > 0)
            {
                RestoreUnitRtwpCommands(unit, uSnap.ActiveCommands, unitsById);
            }
        }

        private static void ApplyUnitCooldowns(UnitCombatState.Cooldowns cd, UnitCombatSnapshot uSnap)
        {
            cd.Initiative = uSnap.CooldownInitiative;
            cd.StandardAction = uSnap.CooldownStandardAction;
            cd.MoveAction = uSnap.CooldownMoveAction;
            cd.SwiftAction = uSnap.CooldownSwiftAction;
            cd.AttackOfOpportunity = uSnap.CooldownAttackOfOpportunity;
        }

        private static void RestoreUnitRtwpCommands(
            UnitEntityData unit,
            List<ActiveCommandSnapshot> commands,
            Dictionary<string, UnitEntityData> unitsById)
        {
            if (unit.Commands == null)
                return;

            foreach (ActiveCommandSnapshot cmdSnap in commands)
            {
                try
                {
                    UnitCommand created = ReconstructCommand(unit, cmdSnap, unitsById);
                    if (created == null)
                        continue;

                    created.CreatedByPlayer = cmdSnap.CreatedByPlayer;
                    if (cmdSnap.ApproachRadius > 0f)
                        created.ApproachRadius = cmdSnap.ApproachRadius;

                    // Temporarily bypass action cooldown check when re-attaching an already-running command
                    created.IgnoreCooldown(null);
                    unit.Commands.Run(created);
                    if (cmdSnap.TimeSinceStart > 0f)
                        created.SetTimeSinceStart(cmdSnap.TimeSinceStart);
                }
                catch (Exception ex)
                {
                    Main.LogVerbose($"Skipped restoring RTWP command ({cmdSnap?.Kind}) for {unit.CharacterName}: {ex.Message}");
                }
            }
        }

        private static UnitCommand ReconstructCommand(
            UnitEntityData unit,
            ActiveCommandSnapshot cmdSnap,
            Dictionary<string, UnitEntityData> unitsById)
        {
            if (cmdSnap == null || string.IsNullOrEmpty(cmdSnap.Kind))
                return null;

            switch (cmdSnap.Kind)
            {
                case "MoveTo":
                    if (!cmdSnap.HasTargetPoint)
                        return null;
                    return new UnitMoveTo(cmdSnap.TargetPoint.ToVector3());

                case "Attack":
                    if (string.IsNullOrEmpty(cmdSnap.TargetUnitId) || !unitsById.TryGetValue(cmdSnap.TargetUnitId, out UnitEntityData atkTarget))
                        return null;
                    return new UnitAttack(atkTarget, null)
                    {
                        IsSingleAttack = cmdSnap.IsSingleAttack,
                        ForceFullAttack = cmdSnap.ForceFullAttack,
                        IsCharge = cmdSnap.IsCharge
                    };

                case "UseAbility":
                    AbilityData abilityData = FindAbilityDataOnUnit(unit, cmdSnap.AbilityBlueprintGuid, cmdSnap.SpellbookBlueprintGuid, cmdSnap.SpellLevel);
                    if (abilityData == null)
                        return null;

                    TargetWrapper targetWrapper = null;
                    if (!string.IsNullOrEmpty(cmdSnap.TargetUnitId) && unitsById.TryGetValue(cmdSnap.TargetUnitId, out UnitEntityData abilityTarget))
                        targetWrapper = new TargetWrapper(abilityTarget);
                    else if (cmdSnap.HasTargetPoint)
                        targetWrapper = new TargetWrapper(cmdSnap.TargetPoint.ToVector3());
                    else
                        targetWrapper = new TargetWrapper(unit);

                    return new UnitUseAbility(abilityData, targetWrapper, (UnitCommand.CommandType)cmdSnap.CommandType);

                default:
                    return null;
            }
        }

        private static AbilityData FindAbilityDataOnUnit(
            UnitEntityData unit,
            string abilityGuid,
            string spellbookGuid,
            int? spellLevel)
        {
            if (string.IsNullOrEmpty(abilityGuid))
                return null;

            // 1. Check spellbooks first if SpellbookBlueprintGuid was recorded
            if (!string.IsNullOrEmpty(spellbookGuid) && unit.Descriptor?.Spellbooks != null)
            {
                foreach (var sb in unit.Descriptor.Spellbooks)
                {
                    if (sb?.Blueprint == null || sb.Blueprint.AssetGuidThreadSafe != spellbookGuid)
                        continue;

                    foreach (AbilityData spell in sb.GetAllKnownSpells())
                    {
                        if (spell?.Blueprint != null
                            && spell.Blueprint.AssetGuidThreadSafe == abilityGuid
                            && (!spellLevel.HasValue || spell.SpellLevel == spellLevel.Value))
                        {
                            return spell;
                        }
                    }

                    if (spellLevel.HasValue)
                    {
                        foreach (var slot in sb.GetMemorizedSpells(spellLevel.Value))
                        {
                            if (slot?.SpellShell?.Blueprint != null && slot.SpellShell.Blueprint.AssetGuidThreadSafe == abilityGuid)
                                return slot.SpellShell;
                        }
                    }
                }
            }

            // 2. Check innate / class / item abilities
            if (unit.Abilities?.RawFacts != null)
            {
                foreach (Ability ab in unit.Abilities.RawFacts)
                {
                    if (ab?.Blueprint != null && ab.Blueprint.AssetGuidThreadSafe == abilityGuid && ab.Data != null)
                        return ab.Data;
                }
            }

            return null;
        }

        /// <summary>
        /// Phase 2: Executed right after TurnBased.Controllers.CombatController.Activate() finishes (or on first Tick),
        /// reconstructing the exact initiative order, round counter, delayed sequence, and active TurnController progress.
        /// </summary>
        public static void TryExecutePhase2TurnBasedRestore(CombatController tbController)
        {
            CombatSnapshot snap;
            lock (SyncRoot)
            {
                if (!s_NeedsPhase2TurnBasedRestore || s_PendingSnapshot?.TurnBased == null)
                    return;
                s_NeedsPhase2TurnBasedRestore = false;
                snap = s_PendingSnapshot;
            }

            try
            {
                if (!Main.Enabled || tbController == null || Game.Instance?.Player == null)
                {
                    ClearPendingState();
                    return;
                }

                TurnBasedSnapshot tbSnap = snap.TurnBased;
                Main.Log($"Restoring Turn-Based state (Phase 2): Round={tbSnap.RoundNumber}, OrderedUnits={tbSnap.UnitsOrder.Count}, Current={tbSnap.CurrentTurn?.RiderUnitId}");

                var unitsById = new Dictionary<string, UnitEntityData>(StringComparer.Ordinal);
                var unitSnapsById = new Dictionary<string, UnitCombatSnapshot>(StringComparer.Ordinal);
                if (Game.Instance.State?.Units != null)
                {
                    foreach (UnitEntityData u in Game.Instance.State.Units)
                    {
                        if (u != null && !u.Destroyed && !string.IsNullOrEmpty(u.UniqueId))
                            unitsById[u.UniqueId] = u;
                    }
                }
                foreach (UnitCombatSnapshot us in snap.Units)
                {
                    if (us != null && !string.IsNullOrEmpty(us.UnitId))
                        unitSnapsById[us.UnitId] = us;
                }

                // 1. Clean controller state and mark enabled
                ReflectionCache.TbClearMethod?.Invoke(tbController, null);
                ReflectionCache.TbEnabledField?.SetValue(tbController, true);

                // Populate NavmeshCuts cache like HandleCombatStart does
                if (ReflectionCache.TbNavmeshCutsField?.GetValue(tbController) is List<NavmeshCut> cutsList)
                {
                    cutsList.Clear();
                    var foundCuts = Resources.FindObjectsOfTypeAll<NavmeshCut>();
                    if (foundCuts != null)
                        cutsList.AddRange(foundCuts);
                }

                // 2. Restore controller round & timer state
                tbController.HasEnemyInCombat = tbSnap.HasEnemyInCombat;
                ReflectionCache.TbSetHadEnemyAtSomePoint?.Invoke(tbController, new object[] { tbSnap.HadEnemyAtSomePoint });
                ReflectionCache.TbHasSurpriseRoundField?.SetValue(tbController, tbSnap.HasSurpriseRound);
                ReflectionCache.TbStartTimeField?.SetValue(tbController, TimeSpan.FromTicks(tbSnap.StartTimeTicks));
                ReflectionCache.TbSetRoundStartTime?.Invoke(tbController, new object[] { TimeSpan.FromTicks(tbSnap.RoundStartTimeTicks) });
                ReflectionCache.TbSetTurnStartTime?.Invoke(tbController, new object[] { TimeSpan.FromTicks(tbSnap.TurnStartTimeTicks) });
                ReflectionCache.TbSetRoundNumber?.Invoke(tbController, new object[] { tbSnap.RoundNumber });
                ReflectionCache.TbSetTimeSinceStart?.Invoke(tbController, new object[] { tbSnap.TimeSinceStart });
                ReflectionCache.TbSetTimeToNextRound?.Invoke(tbController, new object[] { tbSnap.TimeToNextRound });
                ReflectionCache.TbIsUnitsChangedField?.SetValue(tbController, false);

                if (ReflectionCache.TbKnownInitiativeField?.GetValue(tbController) is Dictionary<string, int> knownInit)
                {
                    knownInit.Clear();
                    if (tbSnap.KnownInitiative != null)
                    {
                        foreach (var kvp in tbSnap.KnownInitiative)
                            knownInit[kvp.Key] = kvp.Value;
                    }
                }

                // 3. Populate m_Units in the EXACT saved initiative & delay order
                var restoredUnitInfos = new List<CombatController.TBUnitInfo>();
                if (ReflectionCache.TbUnitsField?.GetValue(tbController) is List<CombatController.TBUnitInfo> mUnits)
                {
                    mUnits.Clear();
                    foreach (TBUnitInfoSnapshot infoSnap in tbSnap.UnitsOrder)
                    {
                        if (infoSnap == null || string.IsNullOrEmpty(infoSnap.UnitId))
                            continue;
                        if (!unitsById.TryGetValue(infoSnap.UnitId, out UnitEntityData u))
                            continue;
                        if (u.Descriptor != null && u.Descriptor.State.IsFinallyDead)
                            continue;

                        var info = new CombatController.TBUnitInfo
                        {
                            UnitRef = u,
                            InitiativeProcessed = infoSnap.InitiativeProcessed,
                            Surprising = infoSnap.Surprising,
                            Surprised = infoSnap.Surprised,
                            InitiativeOverride = infoSnap.InitiativeOverride,
                            InitiativeSequence = infoSnap.InitiativeSequence
                        };
                        ReflectionCache.TbUnitInfoActingInSurpriseField?.SetValue(info, infoSnap.ActingInSurpriseRound);
                        ReflectionCache.TbUnitInfoMarkedAsLeaveField?.SetValue(info, infoSnap.MarkedAsLeave);

                        mUnits.Add(info);
                        restoredUnitInfos.Add(info);
                    }

                    // Lock deterministic tie-break sequence for any adjacent units that previously relied on process-random Object.GetHashCode()
                    StabilizeExactTieOrder(mUnits);
                }

                ReflectionCache.TbSetInitialized?.Invoke(tbController, new object[] { tbSnap.Initialized });

                // Restore m_NextUnit bookmark (critical if player quick-saved in the transition window between two turns)
                UnitEntityData nextUnit = null;
                if (!string.IsNullOrEmpty(tbSnap.NextUnitId))
                    unitsById.TryGetValue(tbSnap.NextUnitId, out nextUnit);
                ReflectionCache.TbNextUnitField?.SetValue(tbController, nextUnit);

                // Re-apply exact unit cooldowns so nothing could have touched them before TurnController attaches
                foreach (var kvp in unitSnapsById)
                {
                    if (unitsById.TryGetValue(kvp.Key, out UnitEntityData u) && u.CombatState?.Cooldown != null)
                    {
                        ApplyUnitCooldowns(u.CombatState.Cooldown, kvp.Value);
                        u.TimeToNextRoundTick = kvp.Value.TimeToNextRoundTick;
                    }
                }

                // 4. Reconstruct CurrentTurn (TurnController) without triggering Prepare() (which would reset cooldowns & re-tick buffs)
                UnitEntityData currentRider = null;
                if (tbSnap.CurrentTurn != null
                    && !string.IsNullOrEmpty(tbSnap.CurrentTurn.RiderUnitId)
                    && unitsById.TryGetValue(tbSnap.CurrentTurn.RiderUnitId, out currentRider))
                {
                    RestoreCurrentTurnController(tbController, tbSnap.CurrentTurn, currentRider, restoredUnitInfos);
                }

                // 5. Refresh Turn-Based Initiative Tracker UI
                RefreshTurnBasedUi(tbSnap, currentRider ?? nextUnit);

                if (snap.IsPaused)
                    Game.Instance.IsPaused = true;

                Main.Log("Turn-Based combat state restoration completed.");
            }
            catch (Exception ex)
            {
                Main.LogError("Failed during Phase 2 Turn-Based combat restoration", ex);
            }
            finally
            {
                ClearPendingState();
            }
        }

        private static MethodInfo s_StartProneCallbackMethod;
        private static bool s_SearchedProneCallback;

        private static void RestoreCurrentTurnController(
            CombatController tbController,
            CurrentTurnSnapshot cSnap,
            UnitEntityData rider,
            List<CombatController.TBUnitInfo> allUnitInfos)
        {
            var turn = new TurnController(rider);

            // Wire OnDelay callback to CombatController.HandleDelayTurn
            if (ReflectionCache.TbHandleDelayTurnMethod != null)
            {
                var delayHandler = (Action<UnitEntityData, UnitEntityData>)Delegate.CreateDelegate(
                    typeof(Action<UnitEntityData, UnitEntityData>),
                    tbController,
                    ReflectionCache.TbHandleDelayTurnMethod);
                turn.OnDelay += delayHandler;
            }

            var savedStatus = (TurnController.TurnStatus)cSnap.Status;
            if (savedStatus == TurnController.TurnStatus.None || savedStatus == TurnController.TurnStatus.Scrolling)
            {
                // Turn had not executed Prepare() yet when saved; let normal Start() run
                ReflectionCache.TbSetCurrentTurn?.Invoke(tbController, new object[] { turn });
                turn.Start(cSnap.ActingInSurpriseRound);
                UpdateNavmeshForTurn(tbController, rider, turn.Mount, allUnitInfos);
                tbController.OnNextTern?.Execute();
                return;
            }

            if (turn.Mount != null)
            {
                ReflectionCache.TcSetMountMethod?.Invoke(turn, new object[] { turn.Mount, false });
            }

            // Wire Prone stand-up command subscription just like TurnController.Start() does
            WireProneGetUpSubscription(turn, rider);

            // Restore movement statistics (preserves exact remaining movement distance & 5-foot step allowance)
            ApplyMovementStats(ReflectionCache.TcRiderMovementStatsField?.GetValue(turn), cSnap.RiderMovement);
            ApplyMovementStats(ReflectionCache.TcMountMovementStatsField?.GetValue(turn), cSnap.MountMovement);

            ReflectionCache.TcActingInSurpriseField?.SetValue(turn, cSnap.ActingInSurpriseRound);
            ReflectionCache.TcAiUsedFiveFootField?.SetValue(turn, cSnap.AIUsedFiveFootStep);
            ReflectionCache.TcAutoStopAfterFirstMoveField?.SetValue(turn, cSnap.AutoStopAfterFirstMoveAction);
            ReflectionCache.TcSetImmuneAooOnDisengage?.Invoke(turn, new object[] { cSnap.ImmuneAttackOfOpportunityOnDisengage });

            bool isRiderProne = rider.Descriptor?.State?.Prone != null && rider.Descriptor.State.Prone.Active;
            ReflectionCache.TcWaitForGetUpField?.SetValue(turn, isRiderProne);

            if (ReflectionCache.AttackModeType != null)
            {
                object riderAtkMode = Enum.ToObject(ReflectionCache.AttackModeType, cSnap.AttackMode);
                object mountAtkMode = Enum.ToObject(ReflectionCache.AttackModeType, cSnap.MountAttackMode);
                ReflectionCache.TcAttackModeField?.SetValue(turn, riderAtkMode);
                ReflectionCache.TcMountAttackModeField?.SetValue(turn, mountAtkMode);
            }

            var groundLimit = (TurnController.MovementLimit)cSnap.GroundMovementLimit;
            var currentLimit = (TurnController.MovementLimit)cSnap.CurrentMovementLimit;
            ReflectionCache.TcGroundMovementLimitField?.SetValue(turn, groundLimit);
            turn.CurrentMovementLimit = currentLimit;

            // Attach CurrentTurn BEFORE computing ActionStates because unit.TBM queries CombatController.CurrentTurn
            ReflectionCache.TbSetCurrentTurn?.Invoke(tbController, new object[] { turn });

            // Rebuild ActionsState for Rider (and Mount if mounted) to match current Cooldowns & MovementStats
            RebuildUnitActionState(turn, rider, isMount: false, tbController.IsSurprising(rider));
            if (turn.Mount != null)
            {
                RebuildUnitActionState(turn, turn.Mount, isMount: true, tbController.IsSurprising(turn.Mount));
            }

            ReflectionCache.TcPrepareSmartCursorVariantsMethod?.Invoke(turn, null);

            // Set controllable state & active Acting status
            bool controllable = rider.IsDirectlyControllable || (turn.Mount != null && turn.Mount.IsDirectlyControllable);
            ReflectionCache.TcSetHasControllableUnit?.Invoke(turn, new object[] { controllable });
            ReflectionCache.TcSetStatus?.Invoke(turn, new object[] { TurnController.TurnStatus.Acting });

            if (!cSnap.ActingInSurpriseRound)
            {
                ReflectionCache.TcUpdateActionPredictionsMethod?.Invoke(turn, null);
                turn.GetActionsStates(rider)?.UpdateMoveDistance(rider);
                if (turn.Mount != null)
                    turn.GetActionsStates(turn.Mount)?.UpdateMoveDistance(turn.Mount);
            }

            ReflectionCache.TcNeedNewPredictionsField?.SetValue(turn, true);
            ReflectionCache.TcInvokeCursorUpdateMethod?.Invoke(turn, null);

            UpdateNavmeshForTurn(tbController, rider, turn.Mount, allUnitInfos);

            ReflectionCache.TcTrySelectControllableMethod?.Invoke(turn, new object[] { false });
            tbController.OnNextTern?.Execute();
        }

        private static void WireProneGetUpSubscription(TurnController turn, UnitEntityData rider)
        {
            try
            {
                if (turn.UnitCanGetUpOnCommand == null)
                    return;

                if (!s_SearchedProneCallback)
                {
                    s_SearchedProneCallback = true;
                    s_StartProneCallbackMethod = AccessTools.FirstMethod(
                        typeof(TurnController),
                        m => m.Name.StartsWith("<Start>b__", StringComparison.Ordinal)
                             && m.ReturnType == typeof(void)
                             && m.GetParameters().Length == 1
                             && m.GetParameters()[0].ParameterType == typeof(bool));
                }

                if (s_StartProneCallbackMethod != null)
                {
                    var cb = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), turn, s_StartProneCallbackMethod);
                    IDisposable sub = ObservableExtensions.Subscribe(turn.UnitCanGetUpOnCommand, cb);
                    ReflectionCache.TcUnitCanGetUpDisposeField?.SetValue(turn, sub);
                }

                bool canGetUp = rider.IsDirectlyControllable
                    && rider.Descriptor?.State?.Prone != null
                    && rider.Descriptor.State.Prone.Active
                    && !UnitProneController.ShouldBeProne(rider);
                turn.UnitCanGetUpOnCommand.Value = canGetUp;
            }
            catch (Exception ex)
            {
                Main.LogVerbose($"Non-fatal prone subscription warning: {ex.Message}");
            }
        }

        private static void RebuildUnitActionState(TurnController turn, UnitEntityData unit, bool isMount, bool isSurprise)
        {
            if (ReflectionCache.TcComputeCurrentActionStatesMethod == null)
                return;

            var currentActions = (ActionsState.Actions)ReflectionCache.TcComputeCurrentActionStatesMethod.Invoke(turn, new object[] { unit });
            var actionState = new ActionsState(currentActions, isSurprise);

            FieldInfo targetField = isMount ? ReflectionCache.TcMountActionStateField : ReflectionCache.TcRiderActionStateField;
            targetField?.SetValue(turn, actionState);

            actionState.UpdateMoveDistance(unit);
        }

        private static void ApplyMovementStats(object statsObj, MovementStatsSnapshot snap)
        {
            if (statsObj == null || snap == null)
                return;

            ReflectionCache.MsTimeMovedField?.SetValue(statsObj, snap.TimeMoved);
            ReflectionCache.MsTimeMovedForceField?.SetValue(statsObj, snap.TimeMovedInForceMode);
            ReflectionCache.MsTimeMovedFiveFootField?.SetValue(statsObj, snap.TimeMovedByFiveFootStep);
            ReflectionCache.MsMetersMovedFiveFootField?.SetValue(statsObj, snap.MetersMovedByFiveFootStep);
        }

        private static void UpdateNavmeshForTurn(
            CombatController tbController,
            UnitEntityData currentRider,
            UnitEntityData currentMount,
            List<CombatController.TBUnitInfo> allUnitInfos)
        {
            try
            {
                if (AstarPath.active != null && ReflectionCache.TbPrepareUnitNavmeshMethod != null)
                {
                    foreach (CombatController.TBUnitInfo info in allUnitInfos)
                    {
                        UnitEntityData u = info?.Unit;
                        if (u == null || u == currentRider || u == currentMount)
                            continue;

                        ReflectionCache.TbPrepareUnitNavmeshMethod.Invoke(tbController, new object[] { info });
                        if (info.LastNavmeshUpdateObject != null)
                        {
                            AstarPath.active.UpdateGraphs(info.LastNavmeshUpdateObject);
                        }
                    }
                }

                ReflectionCache.TbUpdateNavGridTagsMethod?.Invoke(tbController, null);
            }
            catch (Exception ex)
            {
                Main.LogVerbose($"Non-fatal navmesh update warning during TBM restore: {ex.Message}");
            }
        }

        private static void RefreshTurnBasedUi(TurnBasedSnapshot tbSnap, UnitEntityData currentRider)
        {
            try
            {
                TurnBasedModeUIController tbUi = Game.Instance?.UI?.TurnBasedUI;
                if (tbUi != null)
                {
                    tbUi.HideCombatStartWindow();

                    var vm = ReflectionCache.TbUiTrackerVmField?.GetValue(tbUi) as InitiativeTrackerVM;
                    if (vm == null)
                    {
                        ReflectionCache.TbUiShowTrackerMethod?.Invoke(tbUi, null);
                        vm = ReflectionCache.TbUiTrackerVmField?.GetValue(tbUi) as InitiativeTrackerVM;
                    }

                    if (vm != null)
                    {
                        if (vm.RoundCounter != null)
                            vm.RoundCounter.Value = tbSnap.RoundNumber;
                        ReflectionCache.TrackerVmNeedUpdateField?.SetValue(vm, true);
                        ReflectionCache.TrackerVmUpdateUnitsMethod?.Invoke(vm, null);
                    }
                }

                if (currentRider != null)
                {
                    EventBus.RaiseEvent<ITurnBasedModeHandler>(h => h.HandleTurnStarted(currentRider));
                }
            }
            catch (Exception ex)
            {
                Main.LogVerbose($"Non-fatal UI refresh warning during TBM restore: {ex.Message}");
            }
        }

        /// <summary>
        /// Ensures that if two units in m_Units had identical Initiative, InitiativeSequence, Initiative stat,
        /// Dexterity stat, and InitiativeRandom (which vanilla breaks via process-random Object.GetHashCode()),
        /// their saved relative order is locked via InitiativeSequence so a mid-round SortUnits (e.g. summon/delay)
        /// can never swap an already-acted unit ahead of or behind the current turn bookmark.
        /// </summary>
        private static void StabilizeExactTieOrder(List<CombatController.TBUnitInfo> units)
        {
            if (units == null || units.Count < 2)
                return;

            int i = 0;
            while (i < units.Count)
            {
                UnitEntityData uStart = units[i]?.Unit;
                if (uStart?.CombatState == null)
                {
                    i++;
                    continue;
                }

                int effInit = units[i].InitiativeOverride ?? uStart.CombatState.Initiative;
                int groupEnd = i;
                while (groupEnd + 1 < units.Count)
                {
                    UnitEntityData uNext = units[groupEnd + 1]?.Unit;
                    if (uNext?.CombatState == null)
                        break;
                    int nextEffInit = units[groupEnd + 1].InitiativeOverride ?? uNext.CombatState.Initiative;
                    if (nextEffInit != effInit)
                        break;
                    groupEnd++;
                }

                for (int j = i; j < groupEnd; j++)
                {
                    var a = units[j];
                    var b = units[j + 1];
                    UnitEntityData ua = a.Unit;
                    UnitEntityData ub = b.Unit;
                    if (ua?.Stats == null || ub?.Stats == null || ua.CombatState == null || ub.CombatState == null)
                        continue;

                    bool exactTieWithoutHashCode =
                        Equals(ReflectionCache.TbUnitInfoActingInSurpriseField?.GetValue(a), ReflectionCache.TbUnitInfoActingInSurpriseField?.GetValue(b))
                        && a.InitiativeSequence == b.InitiativeSequence
                        && ua.Stats.Initiative.ModifiedValue == ub.Stats.Initiative.ModifiedValue
                        && ua.Stats.Dexterity.ModifiedValue == ub.Stats.Dexterity.ModifiedValue
                        && ua.CombatState.InitiativeRandom == ub.CombatState.InitiativeRandom;

                    if (exactTieWithoutHashCode)
                    {
                        for (int k = j + 1; k <= groupEnd; k++)
                        {
                            units[k].InitiativeSequence++;
                        }
                    }
                }

                i = groupEnd + 1;
            }
        }

        private static void TrySyncTurnBasedSetting(bool shouldEnableTurnBased)
        {
            try
            {
                var player = Game.Instance?.Player;
                if (player == null || player.IsTurnBasedModeOn() == shouldEnableTurnBased)
                    return;

                var settingObj = SettingsRoot.Game?.TurnBased?.EnableTurnBasedMode;
                if (settingObj == null)
                    return;

                if (s_SetBoolSettingMethod == null)
                {
                    s_SetBoolSettingMethod = AccessTools.Method(settingObj.GetType(), "SetValueAndConfirm", new[] { typeof(bool) });
                }

                s_SetBoolSettingMethod?.Invoke(settingObj, new object[] { shouldEnableTurnBased });
            }
            catch (Exception ex)
            {
                Main.LogVerbose($"Could not sync Turn-Based setting: {ex.Message}");
            }
        }
    }
}
