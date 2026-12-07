# 正义之怒：全状态战斗存档增强 (Combat Save Plus)

![Game](https://img.shields.io/badge/Game-Pathfinder%3A%20Wrath%20of%20the%20Righteous-8B0000)
![Mod Loader](https://img.shields.io/badge/Loader-Unity%20Mod%20Manager%20(UMM)-blue)
![Uninstall Safe](https://img.shields.io/badge/Uninstall%20Safe-100%25%20Vanilla--Loadable%20Sidecar-brightgreen)
![License](https://img.shields.io/badge/License-MIT-green)

**简体中文 | [English](README_EN.md)**

面向 **《开拓者：正义之怒》(Pathfinder: Wrath of the Righteous)** 的全状态战斗中存档与进度还原 Unity Mod Manager (UMM) 模组。在安全放行战斗存档（支持 `ESC` 菜单存档与 `F5` 快速存档）的同时，彻底解决传统强行开锁类模组**「读档后敌人满血复活丢 Buff」「即时制全员动作冷却清零」「回合制先攻重投、轮数归零、本轮已动角色重复行动」**三大核心痛点，且存档在卸载模组后依然可被原版正常读取。

---

## 目录

- [为什么传统「战斗存档 Mod」会破坏战局？](#为什么传统战斗存档-mod会破坏战局)
- [核心功能与底层架构](#核心功能与底层架构)
- [方案特性对比表](#方案特性对比表)
- [游戏内设置与实时监控面板](#游戏内设置与实时监控面板)
- [存档安全与模组兼容性](#存档安全与模组兼容性)
- [安装方法](#安装方法)
- [从源码编译](#从源码编译)
- [开源协议](#开源协议)

---

## 为什么传统「战斗存档 Mod」会破坏战局？

原版《正义之怒》在 `SaveManager.IsSaveAllowed` 中禁止了战斗期间除 Bugreport 以外的一切存档。社区早期仅通过一行 `Prefix` 强行返回 `true` 解锁保存按钮的做法，在游戏引擎底层会引发 **3 个严重问题**：

1. **读档后活着的敌人满血重置、清空 Buff 与法术消耗**：
   原版 `SceneEntitiesStateConverter.CanBeOptimizedUnit` 会将默认优化级别（`OptimizationLevel.Default`）的非队友单位在存档时降级替换为 `UnitPlaceholderEntityData` 占位符，直接剥离其 `UnitDescriptor`。读档时引擎根据蓝图重新刷出全新敌人——**导致打残血的敌人瞬间回满 100% 生命值，已挂上的控制/减益 Buff 与消耗掉的法术位全部归零**。
2. **即时制冷却与回合制先攻/回合进度彻底丢失**：
   原版 `UnitCombatState`、`Cooldowns`（动作冷却）、`TurnBased.Controllers.CombatController` 与 `TurnController` 均为纯运行时状态，不参与常规存档序列化。直接读档会导致全员重新进战、**重投所有先攻骰**、当前轮数重置回第 1 轮、本轮已出手过的角色再次行动，当前角色走了一半的步数与用掉的标准/迅捷动作也全部重置。
3. **误拆非战斗安全锁导致剧情卡死**：
   粗暴令 `IsSaveAllowed` 恒返回 `true` 会连带绕过原版的对话（`Dialog`）、过场动画锁（`CutsceneLock`）、营地休息（`Rest`）、战术圣战（`TacticalCombat`）与死亡界面（`GameOver`）检查，极易写出坏死任务脚本的废档。

---

## 核心功能与底层架构

```mermaid
flowchart TD
    subgraph SaveFlow["战斗中存档阶段 (Main Thread)"]
        S1["按下 F5 或 ESC 保存"] --> S2["IsSaveAllowed Transpiler: 仅放行战斗限制，保留过场/对话安全锁"]
        S2 --> S3["CanBeOptimizedUnit Postfix: 禁止参战/受伤/带Buff敌人降级为占位符"]
        S3 --> S4["原生序列化完整保留敌人当前 HP、Buff 剩余轮数与法术位"]
        S4 --> S5["ZipSaver/FolderSaver: 捕获即时制冷却与回合制先攻/回合快照写入 combat_save_state.dat"]
    end

    subgraph LoadFlow["战斗存档读取还原阶段"]
        L1["ThreadedGameLoader.DoLoad: 线程安全读取并解析旁路快照"] --> L2["Phase 1 (MovePartyToNavmesh): 校验区域 GUID 与游戏时钟帧"]
        L2 --> L3["恢复视野仇恨记忆、交战锁定、先攻点数与各项动作剩余冷却秒数"]
        L3 --> L4{"存档战斗模式?"}
        L4 -- "即时制 (RTWP)" --> L5["重挂移动/攻击/施法指令与已读条进度 + 自动暂停"]
        L4 -- "回合制 (TBM)" --> L6["Phase 2 (CombatController.Activate): 拦截原版 Reset 重投"]
        L6 --> L7["按原序还原先攻队列、延后顺位、轮数、当回合剩余动作与五尺步距离并刷新 UI"]
    end
```

### 1. 手术刀级解锁战斗存档（保留全部非战斗安全门）
- 通过 `HarmonyTranspiler` 仅替换 `SaveManager.IsSaveAllowed` 内部的 `Player.IsInCombat` 检查。
- 原生支持 **ESC 菜单手动存档** 与 **F5 快速存档**；对话、过场动画锁、休息、洗点窗口、战术战役与 Game Over 等原版防坏档检查 **100% 原样保留**。
- 默认关闭战斗中自动存档（可在 UMM 面板开启），避免脚本或区域自动档意外覆盖进战前的安全档；支持最后阿兹兰特（钢铁模式）存档开关。

### 2. 完整保留参战敌人血量、Buff 与法术资源
- 拦截 `SceneEntitiesStateConverter.CanBeOptimizedUnit`：在战斗存档时，对所有处于战斗中、已受伤害或挂有 Buff 的单位禁用 `UnitPlaceholderEntityData` 占位符降级，交由 Owlcat 原生序列化器完整保存其真实剩余生命值、临时生命值、Buff 剩余持续时间、技能冷却与法术位消耗。

### 3. 即时制（RTWP）毫秒级剩余冷却与执行中指令还原
- **全维度动作冷却记录**：精确保存并还原每个参战单位的 `Cooldown.Initiative`（起手先攻等待）、`StandardAction`（标准动作剩余秒数）、`MoveAction`（移动动作剩余秒数）、`SwiftAction`（迅捷动作剩余秒数）、`AttackOfOpportunity`（借机冷却）以及 `TimeToNextRoundTick`（6 秒轮周期剩余时间）。
- **仇恨交战与读条续接**：还原小队记忆（`UnitGroupMemory`）、近战交战关系（`EngagedUnits`）、手动目标，以及存档瞬间尚未完成的**移动、普通/全力/冲锋攻击、施法/技能指令及已读条时间**（`SetTimeSinceStart`）。
- **防暴毙自动暂停**：读取即时制战斗存档完成后默认自动暂停游戏（可在设置中关闭）。

### 4. 回合制（TBM）零重投先攻队列与当回合进度重建
- **先攻骰与本轮行动书签严格锁定**：
  - 完整保存每个单位的 `Prepared = true`、先攻检定值 `Initiative` 与平局骰 `InitiativeRandom`，并在读档期间拦截 `CombatController.Reset`，**绝不重新投骰**。
  - 原序重建 `m_Units` 队列、`InitiativeOverride`、`InitiativeSequence`（完整保留**延后回合 Delay** 后的顺位）、回合切换间隙书签 `m_NextUnit` 以及完全同属性双胞胎单位的平局序列锁（`StabilizeExactTieOrder`）——**确保存档时本轮已经行动过（且未延后到当前之后）的角色在本轮绝不会再次行动**。
- **无副作用重建当前回合控制器（`TurnController`）**：
  - 跳过会清空动作冷却并导致 Buff 重复跳轮的 `TurnController.Prepare()`，直接重建当前行动单位（及骑乘状态下的坐骑）的 `TurnController`。
  - 精确保留当回合**已消耗的标准/移动/迅捷动作**、**已移动时间与剩余可移动英尺数**、**五尺步剩余额度**（`MovementStats`）、倒地起身按钮订阅与寻路网格阻挡，并同步刷新顶部先攻条 UI（`InitiativeTrackerVM`）。

### 5. 100% 卸载安全的 `.zks` 旁路存储设计
- 所有扩展战斗数据以**不含 `$type` 多态标记**的纯 UTF-8 JSON 字节流写入 `.zks` 存档包内的独立旁路文件 `combat_save_state.dat`。
- 严格避开原版 `ThreadedGameLoader.CreateStateData` 的 `.json` 文件名白名单校验：**即便日后直接卸载本模组，由本模组保存的所有存档依然可以被原版游戏无报错正常读取**。
- 内置 `AreaDataStash` 自动清理与**区域 GUID + 游戏时钟帧（`GameTimeTicks`）双重校验**，彻底杜绝战斗结束后普通存档串入旧战斗快照。

---

## 方案特性对比表

| 对比维度 | 原版游戏 (Vanilla) | 传统强开锁 Mod (`SaveInCombat`) | 本模组 (`CombatSavePlus`) |
| :--- | :--- | :--- | :--- |
| 战斗中手动 / F5 快速存档 | 禁止 | 允许 | **允许** |
| 保留过场动画 / 对话 / 死亡防坏档锁 | 保留 | **全部绕过（易坏档）** | **100% 保留** |
| 读档后敌人剩余血量、Buff 与法术消耗 | - | **活着的敌人满血重置** | **完整保留** |
| 即时制（RTWP）各单位剩余动作冷却秒数 | - | 全部丢失清零 | **精确记录并还原** |
| 即时制（RTWP）施法读条 / 移动 / 攻击续接 | - | 全部中断丢失 | **自动重建并续接进度** |
| 回合制（TBM）先攻点数与队列顺序 | - | **重新投骰洗牌** | **100% 原样锁定** |
| 回合制（TBM）已行动角色不二动 & 延后顺位 | - | 重置回第 1 轮重动 | **精确保持本轮进度与延后顺位** |
| 回合制（TBM）当前角色已耗动作与剩余移动距离 | - | 全部刷新重置 | **精确还原（含骑乘与五尺步）** |
| 卸载模组后旧存档能否用原版读取 | - | 可读取 | **100% 原版兼容可读取** |

---

## 游戏内设置与实时监控面板

进入游戏后按 `Ctrl + F10` 展开 **战斗中存档增强 (Combat Save Plus)** 面板，可随时调整以下选项并查看实时状态：

- **存档权限开关**：手动/快速存档开关、战斗中自动存档开关（默认关）、钢铁模式战斗保存开关。
- **状态还原开关**：敌人完整状态保留、即时制冷却还原、即时制执行中指令还原、即时制读档自动暂停、回合制完整先攻与回合进度还原、读档自动同步即时/回合模式。
- **实时战斗冷却 / 先攻监控器**：在面板内实时展示当前参战单位的先攻值、剩余冷却秒数或回合制当前轮数、当回合动作与五尺步消耗情况。

---

## 存档安全与模组兼容性

已通过字节码与反射交叉验证，与以下常见模组完全兼容：

- **ToyBox (`0ToyBox0`)**（内置 `[HarmonyPriority(Priority.First)]` 协同抑制读档时的开战横幅）
- **FirstAzlanti**（兼容钢铁模式菜单覆盖存档与自动备份）
- **AutoPauseOnLoad**（兼容读档暂停逻辑，互不覆盖）
- **VisualAdjustments2 / RespecWrath / BubbleBuffs / TabletopTweaks**
- **[WotR-FlatFootedFix](https://github.com/Anorexia16/WotR-FlatFootedFix)**（职责完全解耦，零重复补丁，推荐搭配使用）

---

## 安装方法

1. 确保已安装 [Unity Mod Manager (UMM)](https://www.nexusmods.com/site/mods/21) 并已挂载至《开拓者：正义之怒》。
2. 前往本仓库 **Releases** 页面下载最新版本的 `CombatSavePlus_v1.0.0.zip`。
3. 打开 **Unity Mod Manager** → 切换到 **Mods** 标签页 → 将 `.zip` 压缩包直接拖入窗口完成安装（或解压至游戏根目录下的 `Mods/` 文件夹中）。
4. 启动游戏即可在战斗中使用 `F5` 或 `ESC -> 保存`。

---

## 从源码编译

环境要求：Visual Studio 2022（或 MSBuild 构建工具，支持 `.NET Framework 4.8`）及本地安装的《开拓者：正义之怒》。

```powershell
# 若游戏未安装在默认路径，可通过 WrathInstallDir 传入你的游戏根目录
msbuild CombatSavePlus.csproj /p:Configuration=Release /p:WrathInstallDir="E:\SteamLibrary\steamapps\common\Pathfinder Second Adventure"
```

编译生成的 `CombatSavePlus.dll` 位于 `bin/Release/` 目录。

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源，欢迎自由使用、Fork 与提交 Issue / PR。
