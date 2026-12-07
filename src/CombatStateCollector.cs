using System;
using System.Collections.Generic;
using Kingmaker;
using Kingmaker.Controllers.Combat;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.UnitLogic.Commands.Base;
using Kingmaker.UnitLogic.Groups;
using TurnBased.Controllers;

namespace CombatSavePlus
{
    public static class CombatStateCollector
    {
        public static CombatSnapshot CaptureCurrentCombatState()
        {
            var game = Game.Instance;
            var player = game?.Player;
            if (game == null || player == null || !player.IsInCombat)
                return null;

            bool isTurnBased = player.IsTurnBasedModeOn();
            var snapshot = new CombatSnapshot
            {
                SchemaVersion = 1,
                SavedAtUtc = DateTime.UtcNow.ToString("o"),
                AreaName = game.CurrentlyLoadedArea?.ToString() ?? string.Empty,
                AreaAssetGuid = game.CurrentlyLoadedArea?.AssetGuidThreadSafe ?? string.Empty,
                IsTurnBased = isTurnBased,
                IsPaused = game.IsPaused,
                GameTimeTicks = game.TimeController?.GameTime.Ticks ?? 0L
            };

            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            var allUnits = game.State?.Units;
            if (allUnits != null)
            {
                foreach (UnitEntityData unit in allUnits)
                {
                    if (unit == null || unit.Destroyed)
                        continue;

                    // Capture group combat memory for any group involved in combat or holding enemies
                    UnitGroup group = unit.Group;
                    if (group != null && !string.IsNullOrEmpty(group.Id) && seenGroups.Add(group.Id))
                    {
                        CaptureGroupMemory(group, snapshot.Groups);
                    }

                    bool relevantUnit = unit.IsInCombat
                        || unit.IsPlayerFaction
                        || (unit.CombatState != null && unit.CombatState.Prepared);

                    // Also include any unit referenced in Turn-Based m_Units
                    if (!relevantUnit && isTurnBased && game.TurnBasedCombatController != null)
                    {
                        relevantUnit = game.TurnBasedCombatController.FindUnitInfo(unit) != null;
                    }

                    if (!relevantUnit)
                        continue;

                    if (unit.Descriptor != null && unit.Descriptor.State.IsFinallyDead && !unit.IsPlayerFaction)
                        continue;

                    snapshot.Units.Add(CaptureUnitSnapshot(unit, isTurnBased));
                }
            }

            if (isTurnBased && game.TurnBasedCombatController != null)
            {
                snapshot.TurnBased = CaptureTurnBasedSnapshot(game.TurnBasedCombatController);
            }

            Main.LogVerbose($"Captured combat snapshot: TurnBased={snapshot.IsTurnBased}, Units={snapshot.Units.Count}, Groups={snapshot.Groups.Count}, Round={snapshot.TurnBased?.RoundNumber ?? 0}");
            return snapshot;
        }

        private static void CaptureGroupMemory(UnitGroup group, List<GroupMemorySnapshot> targetList)
        {
            if (group.Memory == null)
                return;

            var rememberedIds = new List<string>();
            var unitsList = group.Memory.UnitsList;
            if (unitsList != null)
            {
                foreach (var info in unitsList)
                {
                    UnitEntityData memUnit = info?.Unit;
                    if (memUnit != null && !memUnit.Destroyed && !string.IsNullOrEmpty(memUnit.UniqueId))
                    {
                        rememberedIds.Add(memUnit.UniqueId);
                    }
                }
            }

            if (!group.IsInCombat && rememberedIds.Count == 0 && group.LeaveCombatTimer <= 0f)
                return;

            targetList.Add(new GroupMemorySnapshot
            {
                GroupId = group.Id,
                LeaveCombatTimer = group.LeaveCombatTimer,
                EnemyUnitIds = rememberedIds
            });
        }

        private static UnitCombatSnapshot CaptureUnitSnapshot(UnitEntityData unit, bool isTurnBased)
        {
            UnitCombatState cs = unit.CombatState;
            var uSnap = new UnitCombatSnapshot
            {
                UnitId = unit.UniqueId,
                CharacterName = unit.CharacterName,
                IsInCombat = unit.IsInCombat,
                Damage = unit.Damage,
                Position = new Vec3Dto(unit.Position),
                Orientation = unit.Orientation,
                TimeToNextRoundTick = unit.TimeToNextRoundTick
            };

            if (cs != null)
            {
                uSnap.Prepared = cs.Prepared;
                uSnap.Initiative = cs.Initiative;
                uSnap.InitiativeRandom = cs.InitiativeRandom;
                uSnap.NotSurprised = cs.NotSurprised;
                uSnap.HadTurnInTMBCombat = cs.HadTurnInTMBCombat;
                uSnap.AttackOfOpportunityCount = cs.AttackOfOpportunityCount;
                uSnap.ExecutedAttackNumber = cs.ExecutedAttackNumber;
                uSnap.HitThisRound = cs.HitThisRound;
                uSnap.LastSurpriseActionTicks = cs.LastSurpriseActionTime.Ticks;

                if (ReflectionCache.UcsLastUsageMoveTimeField != null)
                {
                    var moveTime = (TimeSpan)ReflectionCache.UcsLastUsageMoveTimeField.GetValue(cs);
                    uSnap.LastUsageOfMoveActionTicks = moveTime.Ticks;
                }

                uSnap.StartCombatPosition = new Vec3Dto(cs.StartCombatPosition);
                if (cs.ReturnPosition.HasValue)
                {
                    uSnap.HasReturnPosition = true;
                    uSnap.ReturnPosition = new Vec3Dto(cs.ReturnPosition.Value);
                }
                uSnap.ReturnOrientation = cs.ReturnOrientation;

                uSnap.ManualTargetUnitId = cs.ManualTarget?.UniqueId;
                uSnap.LastTargetUnitId = cs.LastTarget?.UniqueId;

                if (cs.EngagedUnits != null)
                {
                    foreach (UnitEntityData engaged in cs.EngagedUnits)
                    {
                        if (engaged != null && !engaged.Destroyed && !string.IsNullOrEmpty(engaged.UniqueId))
                            uSnap.EngagedUnitIds.Add(engaged.UniqueId);
                    }
                }

                if (cs.Cooldown != null)
                {
                    uSnap.CooldownInitiative = cs.Cooldown.Initiative;
                    uSnap.CooldownStandardAction = cs.Cooldown.StandardAction;
                    uSnap.CooldownMoveAction = cs.Cooldown.MoveAction;
                    uSnap.CooldownSwiftAction = cs.Cooldown.SwiftAction;
                    uSnap.CooldownAttackOfOpportunity = cs.Cooldown.AttackOfOpportunity;
                }
            }

            if (!isTurnBased && unit.Commands?.Raw != null)
            {
                foreach (UnitCommand cmd in unit.Commands.Raw)
                {
                    if (cmd == null || cmd.IsFinished)
                        continue;

                    ActiveCommandSnapshot cmdSnap = TryCaptureCommand(cmd);
                    if (cmdSnap != null)
                        uSnap.ActiveCommands.Add(cmdSnap);
                }
            }

            return uSnap;
        }

        private static ActiveCommandSnapshot TryCaptureCommand(UnitCommand cmd)
        {
            var snap = new ActiveCommandSnapshot
            {
                CommandType = (int)cmd.Type,
                TargetUnitId = cmd.TargetUnit?.UniqueId,
                TimeSinceStart = cmd.TimeSinceStart,
                IsStarted = cmd.IsStarted,
                IsActed = cmd.IsActed,
                CreatedByPlayer = cmd.CreatedByPlayer,
                ApproachRadius = cmd.ApproachRadius
            };

            if (cmd.Target != null && !cmd.Target.IsUnit)
            {
                snap.HasTargetPoint = true;
                snap.TargetPoint = new Vec3Dto(cmd.Target.Point);
            }

            if (cmd is UnitMoveTo)
            {
                snap.Kind = "MoveTo";
                if (!snap.HasTargetPoint && cmd.Target != null)
                {
                    snap.HasTargetPoint = true;
                    snap.TargetPoint = new Vec3Dto(cmd.Target.Point);
                }
                return snap;
            }

            if (cmd is UnitAttack atk)
            {
                if (string.IsNullOrEmpty(snap.TargetUnitId))
                    return null;

                snap.Kind = "Attack";
                snap.IsSingleAttack = atk.IsSingleAttack;
                snap.ForceFullAttack = atk.ForceFullAttack;
                snap.IsCharge = atk.IsCharge;
                return snap;
            }

            if (cmd is UnitUseAbility useAbility && useAbility.Ability?.Blueprint != null)
            {
                // Avoid re-triggering an ability whose effect already fired (OnAction already executed)
                if (cmd.IsActed)
                    return null;

                snap.Kind = "UseAbility";
                snap.AbilityBlueprintGuid = useAbility.Ability.Blueprint.AssetGuidThreadSafe;
                snap.SpellbookBlueprintGuid = useAbility.Ability.SpellbookBlueprint?.AssetGuidThreadSafe;
                snap.SpellLevel = useAbility.Ability.SpellLevel;
                return snap;
            }

            return null;
        }

        private static TurnBasedSnapshot CaptureTurnBasedSnapshot(CombatController tb)
        {
            var tbSnap = new TurnBasedSnapshot
            {
                Initialized = tb.Initialized,
                HasEnemyInCombat = tb.HasEnemyInCombat,
                HadEnemyAtSomePoint = tb.HadEnemyAtSomePoint,
                HasSurpriseRound = ReflectionCache.TbHasSurpriseRoundField != null && (bool)ReflectionCache.TbHasSurpriseRoundField.GetValue(tb),
                RoundNumber = tb.RoundNumber,
                TimeSinceStart = tb.TimeSinceStart,
                TimeToNextRound = tb.TimeToNextRound,
                StartTimeTicks = ReflectionCache.TbStartTimeField != null ? ((TimeSpan)ReflectionCache.TbStartTimeField.GetValue(tb)).Ticks : 0L,
                RoundStartTimeTicks = tb.RoundStartTime.Ticks,
                TurnStartTimeTicks = tb.TurnStartTime.Ticks,
                NextUnitId = (ReflectionCache.TbNextUnitField?.GetValue(tb) as UnitEntityData)?.UniqueId
            };

            if (ReflectionCache.TbKnownInitiativeField?.GetValue(tb) is Dictionary<string, int> knownInit)
            {
                foreach (var kvp in knownInit)
                    tbSnap.KnownInitiative[kvp.Key] = kvp.Value;
            }

            if (ReflectionCache.TbUnitsField?.GetValue(tb) is List<CombatController.TBUnitInfo> unitsList)
            {
                foreach (CombatController.TBUnitInfo info in unitsList)
                {
                    UnitEntityData u = info?.Unit;
                    if (u == null || u.Destroyed || string.IsNullOrEmpty(u.UniqueId))
                        continue;

                    tbSnap.UnitsOrder.Add(new TBUnitInfoSnapshot
                    {
                        UnitId = u.UniqueId,
                        InitiativeProcessed = info.InitiativeProcessed,
                        Surprising = info.Surprising,
                        Surprised = info.Surprised,
                        InitiativeOverride = info.InitiativeOverride,
                        InitiativeSequence = info.InitiativeSequence,
                        ActingInSurpriseRound = ReflectionCache.TbUnitInfoActingInSurpriseField != null
                            && (bool)ReflectionCache.TbUnitInfoActingInSurpriseField.GetValue(info),
                        MarkedAsLeave = ReflectionCache.TbUnitInfoMarkedAsLeaveField != null
                            && (bool)ReflectionCache.TbUnitInfoMarkedAsLeaveField.GetValue(info)
                    });
                }
            }

            TurnController turn = tb.CurrentTurn;
            if (turn?.Rider != null && !string.IsNullOrEmpty(turn.Rider.UniqueId))
            {
                var cSnap = new CurrentTurnSnapshot
                {
                    RiderUnitId = turn.Rider.UniqueId,
                    MountUnitId = turn.Mount?.UniqueId,
                    Status = (int)turn.Status,
                    ActingInSurpriseRound = ReflectionCache.TcActingInSurpriseField != null && (bool)ReflectionCache.TcActingInSurpriseField.GetValue(turn),
                    AIUsedFiveFootStep = ReflectionCache.TcAiUsedFiveFootField != null && (bool)ReflectionCache.TcAiUsedFiveFootField.GetValue(turn),
                    AttackMode = ReflectionCache.TcAttackModeField != null ? Convert.ToInt32(ReflectionCache.TcAttackModeField.GetValue(turn)) : 0,
                    MountAttackMode = ReflectionCache.TcMountAttackModeField != null ? Convert.ToInt32(ReflectionCache.TcMountAttackModeField.GetValue(turn)) : 0,
                    GroundMovementLimit = ReflectionCache.TcGroundMovementLimitField != null ? Convert.ToInt32(ReflectionCache.TcGroundMovementLimitField.GetValue(turn)) : 0,
                    CurrentMovementLimit = (int)turn.CurrentMovementLimit,
                    AutoStopAfterFirstMoveAction = ReflectionCache.TcAutoStopAfterFirstMoveField != null && (bool)ReflectionCache.TcAutoStopAfterFirstMoveField.GetValue(turn),
                    ImmuneAttackOfOpportunityOnDisengage = turn.ImmuneAttackOfOpportunityOnDisengage,
                    RiderMovement = CaptureMovementStats(ReflectionCache.TcRiderMovementStatsField?.GetValue(turn)),
                    MountMovement = CaptureMovementStats(ReflectionCache.TcMountMovementStatsField?.GetValue(turn))
                };
                tbSnap.CurrentTurn = cSnap;
            }

            return tbSnap;
        }

        private static MovementStatsSnapshot CaptureMovementStats(object statsObj)
        {
            if (statsObj == null)
                return null;

            return new MovementStatsSnapshot
            {
                TimeMoved = ReflectionCache.MsTimeMovedField != null ? (float)ReflectionCache.MsTimeMovedField.GetValue(statsObj) : 0f,
                TimeMovedInForceMode = ReflectionCache.MsTimeMovedForceField != null ? (float)ReflectionCache.MsTimeMovedForceField.GetValue(statsObj) : 0f,
                TimeMovedByFiveFootStep = ReflectionCache.MsTimeMovedFiveFootField != null ? (float)ReflectionCache.MsTimeMovedFiveFootField.GetValue(statsObj) : 0f,
                MetersMovedByFiveFootStep = ReflectionCache.MsMetersMovedFiveFootField != null ? (float)ReflectionCache.MsMetersMovedFiveFootField.GetValue(statsObj) : 0f
            };
        }
    }
}
