using System.Collections.Generic;
using UnityEngine;

namespace CombatSavePlus
{
    /// <summary>
    /// Pure POCO data models stored as UTF-8 JSON inside the .zks archive under "combat_save_state.dat".
    /// Uses zero $type polymorphism so saves remain 100% loadable even if this mod is uninstalled.
    /// </summary>
    public class CombatSnapshot
    {
        public const string SidecarFileName = "combat_save_state.dat";
        public int SchemaVersion = 1;
        public string SavedAtUtc;
        public string AreaName;
        public string AreaAssetGuid;
        public bool IsTurnBased;
        public bool IsPaused;
        public long GameTimeTicks;

        public List<GroupMemorySnapshot> Groups = new List<GroupMemorySnapshot>();
        public List<UnitCombatSnapshot> Units = new List<UnitCombatSnapshot>();
        public TurnBasedSnapshot TurnBased;
    }

    public struct Vec3Dto
    {
        public float X;
        public float Y;
        public float Z;

        public Vec3Dto(Vector3 v)
        {
            X = v.x;
            Y = v.y;
            Z = v.z;
        }

        public Vector3 ToVector3() => new Vector3(X, Y, Z);
    }

    public class GroupMemorySnapshot
    {
        public string GroupId;
        public float LeaveCombatTimer;
        public List<string> EnemyUnitIds = new List<string>();
    }

    public class UnitCombatSnapshot
    {
        public string UnitId;
        public string CharacterName;
        public bool IsInCombat;
        public int Damage;
        public Vec3Dto Position;
        public float Orientation;
        public float TimeToNextRoundTick;

        // Initiative & combat state flags
        public bool Prepared;
        public int Initiative;
        public int InitiativeRandom;
        public bool NotSurprised;
        public bool HadTurnInTMBCombat;
        public int AttackOfOpportunityCount;
        public int ExecutedAttackNumber;
        public bool HitThisRound;
        public long LastUsageOfMoveActionTicks;
        public long LastSurpriseActionTicks;

        public Vec3Dto StartCombatPosition;
        public bool HasReturnPosition;
        public Vec3Dto ReturnPosition;
        public float? ReturnOrientation;

        public string ManualTargetUnitId;
        public string LastTargetUnitId;
        public List<string> EngagedUnitIds = new List<string>();

        // Remaining action cooldowns (seconds in RTWP; action slots 0/3/6 in TBM)
        public float CooldownInitiative;
        public float CooldownStandardAction;
        public float CooldownMoveAction;
        public float CooldownSwiftAction;
        public float CooldownAttackOfOpportunity;

        // Active RTWP commands at the moment of save
        public List<ActiveCommandSnapshot> ActiveCommands = new List<ActiveCommandSnapshot>();
    }

    public class ActiveCommandSnapshot
    {
        public string Kind; // "MoveTo", "Attack", "UseAbility"
        public int CommandType;
        public string TargetUnitId;
        public bool HasTargetPoint;
        public Vec3Dto TargetPoint;

        public string AbilityBlueprintGuid;
        public string SpellbookBlueprintGuid;
        public int? SpellLevel;

        public float TimeSinceStart;
        public bool IsStarted;
        public bool IsActed;
        public bool CreatedByPlayer;
        public float ApproachRadius;

        public bool IsSingleAttack;
        public bool ForceFullAttack;
        public bool IsCharge;
    }

    public class TurnBasedSnapshot
    {
        public bool Initialized;
        public bool HasEnemyInCombat;
        public bool HadEnemyAtSomePoint;
        public bool HasSurpriseRound;
        public int RoundNumber;
        public float TimeSinceStart;
        public float TimeToNextRound;
        public long StartTimeTicks;
        public long RoundStartTimeTicks;
        public long TurnStartTimeTicks;

        public Dictionary<string, int> KnownInitiative = new Dictionary<string, int>();
        public List<TBUnitInfoSnapshot> UnitsOrder = new List<TBUnitInfoSnapshot>();
        public string NextUnitId;
        public CurrentTurnSnapshot CurrentTurn;
    }

    public class TBUnitInfoSnapshot
    {
        public string UnitId;
        public bool InitiativeProcessed;
        public bool Surprising;
        public bool Surprised;
        public int? InitiativeOverride;
        public int InitiativeSequence;
        public bool ActingInSurpriseRound;
        public bool MarkedAsLeave;
    }

    public class CurrentTurnSnapshot
    {
        public string RiderUnitId;
        public string MountUnitId;
        public int Status;
        public bool ActingInSurpriseRound;
        public bool AIUsedFiveFootStep;
        public int AttackMode;
        public int MountAttackMode;
        public int GroundMovementLimit;
        public int CurrentMovementLimit;
        public bool AutoStopAfterFirstMoveAction;
        public bool ImmuneAttackOfOpportunityOnDisengage;

        public MovementStatsSnapshot RiderMovement;
        public MovementStatsSnapshot MountMovement;
    }

    public class MovementStatsSnapshot
    {
        public float TimeMoved;
        public float TimeMovedInForceMode;
        public float TimeMovedByFiveFootStep;
        public float MetersMovedByFiveFootStep;
    }
}
