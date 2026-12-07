using System;
using HarmonyLib;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using TurnBased.Controllers;
using UnityEngine;
using UnityModManagerNet;

namespace CombatSavePlus
{
    public static class Main
    {
        public static bool Enabled { get; private set; }
        public static Settings Settings { get; private set; }
        public static UnityModManager.ModEntry ModEntry { get; private set; }

        private static Harmony s_Harmony;

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            ModEntry = modEntry;
            Settings = UnityModManager.ModSettings.Load<Settings>(modEntry);

            modEntry.OnToggle = OnToggle;
            modEntry.OnGUI = OnGUI;
            modEntry.OnSaveGUI = OnSaveGUI;
            modEntry.OnUnload = OnUnload;

            ReflectionCache.ValidateAll(modEntry.Logger);

            s_Harmony = new Harmony(modEntry.Info.Id);
            try
            {
                s_Harmony.PatchAll(typeof(Main).Assembly);
            }
            catch (Exception ex)
            {
                LogError("Harmony PatchAll failed", ex);
                return false;
            }

            return true;
        }

        private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            Enabled = value;
            if (!value)
            {
                CombatStateRestorer.ClearPendingState();
            }
            return true;
        }

        private static bool OnUnload(UnityModManager.ModEntry modEntry)
        {
            CombatStateRestorer.ClearPendingState();
            s_Harmony?.UnpatchAll(modEntry.Info.Id);
            return true;
        }

        private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
        {
            Settings.Save(modEntry);
        }

        private static void OnGUI(UnityModManager.ModEntry modEntry)
        {
            GUILayout.Label("<b>存档权限设置</b>");
            Settings.AllowManualAndQuickSave = GUILayout.Toggle(
                Settings.AllowManualAndQuickSave,
                " 允许战斗中手动存档与快速存档（ESC 菜单存档 / F5 快速存档）");
            Settings.AllowAutoSaveInCombat = GUILayout.Toggle(
                Settings.AllowAutoSaveInCombat,
                " 允许战斗中触发自动存档（默认关闭，防止区域/脚本自动档覆盖）");
            Settings.AllowIronManSaveInCombat = GUILayout.Toggle(
                Settings.AllowIronManSaveInCombat,
                " 允许最后阿兹兰特（钢铁模式）在战斗中保存");

            GUILayout.Space(8f);
            GUILayout.Label("<b>战斗状态深度保存与还原</b>");
            Settings.PreserveEnemyFullState = GUILayout.Toggle(
                Settings.PreserveEnemyFullState,
                " 完整保留参战/受伤敌人的生命值、Buff 剩余轮数与法术位（修复旧 Mod 读档后敌人满血重置问题）");
            Settings.RestoreRtwpCooldowns = GUILayout.Toggle(
                Settings.RestoreRtwpCooldowns,
                " 即时制（RTWP）：记录并还原每个单位剩余动作冷却时间（先攻/标准/移动/迅捷/借机/6秒轮计时）");
            Settings.RestoreRtwpActiveCommands = GUILayout.Toggle(
                Settings.RestoreRtwpActiveCommands,
                " 即时制（RTWP）：记录并还原存档瞬间的移动/攻击/施法指令与已读条进度");
            Settings.AutoPauseOnRtwpLoad = GUILayout.Toggle(
                Settings.AutoPauseOnRtwpLoad,
                " 即时制（RTWP）：读取战斗存档后自动暂停游戏");
            Settings.RestoreTurnBasedState = GUILayout.Toggle(
                Settings.RestoreTurnBasedState,
                " 回合制（TBM）：记录并还原先攻数值与顺序、延后顺位、当前轮数、当前行动单位、已用动作与剩余移动距离");
            Settings.SyncCombatModeOnLoad = GUILayout.Toggle(
                Settings.SyncCombatModeOnLoad,
                " 读档时自动切换回存档时的战斗模式（即时制 / 回合制）");

            GUILayout.Space(8f);
            GUILayout.Label("<b>调试与状态监控</b>");
            Settings.ShowLiveInspectorInGui = GUILayout.Toggle(
                Settings.ShowLiveInspectorInGui,
                " 在此面板实时显示当前战斗各单位剩余冷却 / 先攻进度");
            Settings.VerboseLogging = GUILayout.Toggle(
                Settings.VerboseLogging,
                " 输出详细调试日志");

            if (Settings.ShowLiveInspectorInGui)
            {
                DrawLiveCombatInspector();
            }
        }

        private static void DrawLiveCombatInspector()
        {
            GUILayout.Space(8f);
            var player = Game.Instance?.Player;
            if (player == null)
            {
                GUILayout.Label("<i>当前未加载存档。</i>");
                return;
            }

            if (!player.IsInCombat)
            {
                GUILayout.Label("<i>当前状态：非战斗状态</i>");
                return;
            }

            bool isTb = player.IsTurnBasedModeOn();
            if (isTb)
            {
                CombatController tb = Game.Instance.TurnBasedCombatController;
                TurnController turn = tb?.CurrentTurn;
                UnitEntityData cur = turn?.Rider;
                string curInfo = cur != null
                    ? $"{cur.CharacterName} (标准:{cur.CombatState.Cooldown.StandardAction:F1}s 移动:{cur.CombatState.Cooldown.MoveAction:F1}s 迅捷:{cur.CombatState.Cooldown.SwiftAction:F1}s 已移动时间:{turn.GetTimeMoved(cur):F2}s 五尺步已用:{turn.GetMetersMovedByFiveFootStep(cur):F1}m)"
                    : "无";

                GUILayout.Label($"<b>当前状态：回合制战斗 | 第 {tb?.RoundNumber ?? 0} 轮 | 当前行动：{curInfo}</b>");
                if (tb?.SortedUnits != null)
                {
                    foreach (UnitEntityData u in tb.SortedUnits)
                    {
                        if (u == null || u.Destroyed)
                            continue;
                        string marker = u == cur ? "▶ " : "   ";
                        GUILayout.Label($"{marker}[先攻 {u.CombatState.Initiative}] {u.CharacterName} (HP: {u.HPLeft}/{u.MaxHP})");
                    }
                }
            }
            else
            {
                GUILayout.Label($"<b>当前状态：即时制战斗（暂停：{Game.Instance.IsPaused}）</b>");
                if (Game.Instance.State?.Units != null)
                {
                    int shown = 0;
                    foreach (UnitEntityData u in Game.Instance.State.Units)
                    {
                        if (u == null || u.Destroyed || !u.IsInCombat)
                            continue;
                        var cd = u.CombatState.Cooldown;
                        GUILayout.Label(
                            $" • {u.CharacterName} (HP:{u.HPLeft}/{u.MaxHP}) | 先攻点数:{u.CombatState.Initiative} | " +
                            $"剩余冷却 -> 先攻:{cd.Initiative:F2}s 标准:{cd.StandardAction:F2}s 移动:{cd.MoveAction:F2}s 迅捷:{cd.SwiftAction:F2}s 轮计时:{u.TimeToNextRoundTick:F2}s");
                        if (++shown >= 20)
                        {
                            GUILayout.Label("   ...（仅展示前 20 名参战单位）");
                            break;
                        }
                    }
                }
            }
        }

        public static void Log(string message)
        {
            ModEntry?.Logger?.Log($"[CombatSavePlus] {message}");
        }

        public static void LogVerbose(string message)
        {
            if (Settings != null && Settings.VerboseLogging)
            {
                ModEntry?.Logger?.Log($"[CombatSavePlus][Verbose] {message}");
            }
        }

        public static void LogError(string message, Exception ex = null)
        {
            if (ex != null)
                ModEntry?.Logger?.Error($"[CombatSavePlus] {message}: {ex}");
            else
                ModEntry?.Logger?.Error($"[CombatSavePlus] {message}");
        }
    }
}
