# AGENTS.md

## 项目摘要

SeedReview（种子复盘）是《杀戮尖塔 2》的纯 DLL Mod，基于 RitsuLib + Harmony。

- 入口：`Code/ModEntry.cs`；模组声明：`SeedReview.json`；无 PCK/美术资源。
- 两种复盘模式：
  - `VanillaRewards`：用历史记录生成卡牌/药水序列，在奖励生成完成后覆写。
  - `DetailedRandom`：使用本 Mod 的详细记录，在进房前恢复奖励相关随机数，让奖励自然生成。
  - 复盘对局本身也会记录；记录中保存本局是否为复盘对局及复盘方式，再次复盘时自动沿用相同方式。
- 自动记录标准/恐惧单人（含自定义）对局以及复盘对局的节点随机数、奖励、商店、事件信息。
- 复盘状态通过 RitsuLib `RunSavedData` 写入对局存档（mod id `SeedReview`，key `review`）。
- 从主菜单「放弃」也会收尾详细记录；进程重启后按 `seed + StartTime` 从磁盘找回未完成记录。
- 详细记录与日志写到 `%APPDATA%\SlayTheSpire2\SeedReview\`。

## 构建与部署

- 构建前先关闭游戏，否则 `SeedReview.dll` 被占用：
  `Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force`
- 构建：`dotnet build SeedReview.csproj -c Release`
- 构建后自动复制 DLL + manifest + `README.md`（用户说明）到 `<游戏目录>/mods/SeedReview/`。
- RitsuLib 默认引用 Steam 创意工坊：
  `<Steam>/steamapps/workshop/content/2868840/3747602295`
  路径不同时传 `-p:RitsuWorkshopRoot=...`。
- 游戏日志：`%APPDATA%\SlayTheSpire2\logs\godot.log`，过滤 `SeedReview` / `ERROR`。
- 仓库没有自动测试或 CI，必须构建 + 游戏内手工验证。
- 发布创意工坊：`upload/Upload-SeedReview.ps1`（构建 + 校验版本 + 拷贝 + 上传），流程见 `.opencode/skills/workshop-upload/SKILL.md`。

## 代码地图

- `Code/Review/PlanBuilder.cs`：历史记录/详细记录 -> `ReviewPlan`，序列与奖励表在这里生成。
- `Code/Review/RewardOverrides.cs`：奖励序列覆写；卡牌/药水/商店/遗物奖励逻辑集中在此。
- `Code/Review/RngOverrides.cs`：随机数覆写；只允许恢复 `RewardRngPolicy` 白名单中的 RNG。
- `Code/Review/ReviewRuntime.cs`：当前复盘状态、房间键、序列分配与持久化。
- `Code/Review/ReviewStarter.cs`：校验并启动复盘对局（原始种子/角色/进阶/模式，`isCustomGame: true`）。
- `Code/Review/ReviewVersionGate.cs`：比较记录与当前游戏/Mod 版本；旧记录在随机数覆写前触发提示。
- `Code/Records/RunRecorder.cs`：正常/复盘对局自动记录；`RecordStore.cs` 负责磁盘读写。
- `Code/Patches/GamePatches.cs`：全部 Harmony 补丁，统一在这里找/加补丁。
- `Code/UI/`：历史选择、记录浏览、导入导出、Godot 窗口辅助；`UiHelpers.cs` 负责关闭 RitsuLib 设置工作区（必须 `Pop` 子菜单栈，不能只 `Hide`）。
  - `VersionWarningDialog.cs`：旧版本记录在随机数覆写前的模式选择弹窗。
  - 导入的详细记录保存到 `records`，固定归入「未指定存档」（`ProfileId = 0` + `Imported`）。
- `docs/code-structure.md`、`docs/development.md`：详细架构与开发说明。
- `docs/troubleshooting.md`、`docs/development-experience.md`：问题定位流程与开发经验。
- `docs/bugfixes.md`：历史问题修复记录（现象、根因、方案、验证）。
- `.opencode/skills/problem-diagnosis-and-fix/SKILL.md`：问题定位与修复 skill。
- `.opencode/skills/workshop-upload/SKILL.md`：创意工坊发布 skill（版本号、更新日志、构建拷贝、上传与验证）。

## 关键约束（容易踩坑）

- 奖励覆写必须发生在原奖励生成之后：
  - 卡牌在 `CardReward.Populate` Postfix 中替换 `_cards`。
  - 药水身份在 `PotionReward.Populate` Postfix 中替换 `Potion`。
  - 药水有/无在 `RewardsSet.WithRewardsFromRoom` Postfix 中增删。
  - 不要在覆写前额外消耗或回退 RNG。
- 战斗卡牌奖励的基础候选固定为 3 张；历史记录中第 4 张通常是遗物钩子追加牌（如 `LASTING_CANDY`）。
  - 计划用 `RewardGroup.Cards` 保存基础牌、`AddedCards` 保存遗物追加牌。
  - 覆写时以当前 `Populate()` 实际生成的候选数量为准，去除/补入遗物追加牌；不要把所有 4 张都当基础牌。
  - 已选追加牌会被历史记录写在首位，拆分时不能只看末尾。
- 从 RitsuLib 设置页启动对局前必须调用 `UiHelpers.CloseRitsuSettingsOverlay()`；只 `Hide()` 子菜单会留下 `_fixedBackdrop` 黑屏遮罩。
- 随机数覆写只恢复奖励相关随机流；**不要**恢复 `Shuffle`、`CombatCardGeneration`、`CombatPotionGeneration`、`CombatCardSelection`、`CombatEnergyCosts`、`CombatTargets`、`MonsterAi`。
- **不要**在 `EnterRoomInternal` 恢复 `RunRngType.UnknownMapPoint`：问号节点房间类型在 `RunManager.EnterMapPointInternal` 中、`EnterRoomInternal` 之前就已判定，快照是判定后的状态；在房间入口恢复它会把随机流倒回同一位置，导致后续问号节点反复判定成同一种房间。
  - 问号节点类型改为维护 `ReviewPlan.UnknownRooms` 序列（`DetailedRunRecord.UnknownRoomTypes`）：在 `UnknownMapPointOdds.Roll` 的 Postfix 覆写结果，第 x 个问号对应原局第 x 个；序列耗尽后用序列结束检查点里的 `UnknownMapPoint` 流（在 roll 之前应用，不是房间入口）。
  - 覆写前必须用 `Hook.ModifyUnknownMapPointRoomTypes` + `UnknownMapPointOdds` 当前权重 + 地图黑名单计算合法类型；权重 <= 0 或被遗物/卡牌移除的类型不能强制出现，遇到时顺延到序列中下一个合法类型。
  - 宝箱节点（含问号里开出的宝箱）现在也是独立分类 `Treasure`，进入时按 `RngNodeSequence` 覆写 `TreasureRoomRelics`，保证遗物稀有度与原局一致。
- 随机数覆写是“恢复快照 + 奖励自然消费随机流”，随机流会顺着原局后续位置前进：没有录制节点的房间必须使用“序列结束随机数”检查点（`ReviewPlan.SequenceEndRng`，进入时 `RngOverrides.ApplySequenceEnd` 覆写、`RunManager.RoomExited` 时回填），否则后续房间会依次复现原局更靠后的奖励。
- 房间内部还可能发生录制节点恢复（宝箱/精英遗物 `ApplyForRelic`、录制事件等）：恢复前必须调用 `RememberSequenceEndBeforeReplay` 把倒回前的状态写回检查点，并让退出回填按 `MergeForward` 只前进不回退，否则检查点会被倒回录制区间，精英/战斗奖励会再次复现原局。
- 遗物直接奖励要记录来源并按序列覆写：`RelicRewardSource` 标记奖励实例，详细记录写入 `DetailedNodeRecord.RelicTriggers`，计划汇总到 `ReviewPlan.Relics`；可重复触发的遗物（`TINY_MAILBOX`、`DREAM_CATCHER`）按触发顺序消费，随机数覆写模式下也只覆写这些被标记来源的奖励。
- 可选事件战斗通过 `CombatRoom.ParentEventId` 识别，记录 `IsOptionalEventCombat`、实际选项与 `RegularRewardsCancelled`。常规 RNG/奖励和事件额外奖励分表保存；未进入战斗时常规序列不动，当前是事件战斗或使用其 RNG 时才在战斗结束后覆写常规奖励，额外奖励仅在事件 + 选项 + 原局进入战斗一致时覆写。`ShouldGiveRewards = false` 的事件战斗不占常规序列，旧记录按同层事件 + 战斗节点推导。
- 常规奖励覆写必须按 `RngNode.CardSequenceIndex` / `PotionSequenceIndex` 加房间内奖励组序号取项，不能让 RNG 与奖励序列各自只按 `Next` 推进；旧计划缺少索引时才回退到 RNG 节点序号。
- 可选事件战斗 SL 必须直接以原版存档快照恢复 RNG 与常规奖励分配，不要在覆写时实时持久化后再回滚；改选不战斗时节点自然留给下一场战斗，奖励界面反复 SL 不得逐组推进。
- 序列消费必须使用分配键（`roomKey:kind:ordinal`），读档后不能重复推进 `Next`。覆写只更新内存，统一在 `RunManager.ToSave` Prefix 调用 `ReviewRuntime.CaptureForSave`；原版读档会在 `InitializeSavedRun` 前执行 `IncrementNumReloads`，此阶段不得把上一 `RunState` 的 `Active` / `RunRecorder.Current` 写回新对局。
- `ReviewLog.SaveRun` / `Override` 只在 `ReviewRuntime.IsActive` 时写日志；不要污染上一局复盘日志。
- 详细记录的复盘对局也会写 `records`，以便玩家对复盘对局再次复盘。
- `RunRecorder.Finish` 必须能在没有存活 `RunState` 时工作（主菜单放弃），按 `seed + StartTime` 从磁盘兜底。
- `RunManager.EnterRoomInternal` Prefix 里 `EventRoom.LocalMutableEvent` 还不可用（`EventSynchronizer.BeginEvent` 尚未执行），访问会 `IndexOutOfRange`；事件选项必须放到 `EventSynchronizer.BeginEvent` Postfix 记录。
- 水晶球占卜事件（`CRYSTAL_SPHERE`）按需求显式跳过，不覆写奖励或随机数。
- 修改 `SeedReview.json` 的 `id` 会导致设置和已有复盘存档失配；不要改。
- `ReviewPlan` / `DetailedRunRecord` 是持久化 JSON 模型：字段只增不删，改名要加兼容。
- 旧记录没有 `ModVersion` 时必须视为旧版本；版本提示只在默认进入 `DetailedRandom` 时出现，玩家选择奖励序列模式要让 `PlanBuilder` 用 `modeOverride` 重建计划（不能只改 `Mode`，否则奖励表不会生成）。

## 开发技巧

- 可以在 `tmp_scripts/` 目录创建 Python 脚本辅助开发和测试（解析 `godot.log`、读取 `current_run.save` 的 `_ritsulib` 数据、分析 `SeedReview/logs` 与 `records`、批量校验 JSON 等）。该目录用于临时工具，不要放运行时依赖。
- 游戏内开发控制台命令：
  - `seedreview latest`：用最新历史开始复盘
  - `seedreview history`：打开历史选择器
  - `seedreview record`：打开详细记录浏览器
  - `seedreview export`：打开历史复盘日志选择窗口，可单独导出或删除
- 可用 `sts2-modding` MCP 的 GodotExplorer 检查场景树；注意当前 `explorer_call_method` 实际只调用**无参数**方法。
- 快速验证复盘：
  - 开启复盘 → 控制台 `fight CULTISTS_NORMAL` 强制战斗 → `kill all` → 打开卡牌奖励。
  - 对照 `review-start.json`：基础 3 张应与 `RewardGroup.Cards` 一致；`AddedCards` 只有在当前遗物会触发时才应出现。
- 存档中的复盘状态：搜索 `current_run.save` 里的 `_ritsulib` → `SeedReview` → `review`。
- 排障时先按 `docs/troubleshooting.md` 收集 `review-start.json`、`floors.jsonl`、`save-XXX.json` 和 `godot.log`。
- 快速查看计划中的基础牌/遗物追加牌和原历史候选：
  `python .opencode/skills/problem-diagnosis-and-fix/scripts/inspect_review_log.py "<复盘日志目录>"`。
- 用户文档在 `README.md`，开发文档在 `docs/`；新增/修改行为时同步更新，并在 `docs/bugfixes.md` 记录修复。
