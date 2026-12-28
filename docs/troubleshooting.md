# 问题定位手册

本文是 SeedReview 的通用排障入口，说明如何从用户描述、复盘日志和游戏源码定位问题。
具体修复记录见 [问题修复记录](bugfixes.md)，开发约定见 [开发经验](development-experience.md)。

---

## 1. 证据收集

### 1.1 先收集，不修改

原始终端输出、导出日志和存档是定位问题的第一手证据。不要为了“看起来干净”修改或删除它们；需要临时处理时复制到 `tmp_scripts/` 或系统临时目录。

### 1.2 证据优先级

1. **用户可复现步骤和预期**
   - 从哪个入口启动（RitsuLib 设置页 / 原版历史页面 / 开发控制台 / 导入）。
   - 哪一局、哪一层、哪个房间、哪个遗物或事件。
   - “预期是什么”和“实际是什么”分别是什么。
2. **复盘日志目录**（用户导出的 `复盘记录/...`，或 `mod_data/seedreview-*\data\logs\<yyyyMMdd-HHmmss>_<Seed>_<Unix>/...`；旧版目录为 `<StartTime>_<Unix>`）
   - `review-start.json`：复盘计划 + 原历史记录 + 导入源 JSON。
   - `floors.jsonl`：每个房间的楼层、房间类型、随机数快照、牌组和遗物。
   - `save-XXX.json`：每次存档的随机数、牌组、遗物、序列进度和覆写记录。
3. **游戏日志**
   - `%APPDATA%\SlayTheSpire2\logs\godot.log`
   - 先过滤 `SeedReview`、`ERROR`、`Exception`。
4. **当前对局存档**
   - `current_run.save` 中搜索 `_ritsulib` → `SeedReview` → `review`，确认复盘状态是否写入/恢复。
5. **游戏与依赖源码**
   - 游戏反编译源码：`C:\Users\joyce\Documents\sts_mods\sts2_src`
   - RitsuLib 源码：`C:\Users\joyce\Documents\sts_mods\STS2-RitsuLib`

### 1.3 日志目录结构

```text
<复盘日志目录>/
├── review-start.json   # 计划、原历史、导入 JSON
├── review-record.json  # 本次复盘详细记录 ID（新版且开启自动记录时）
├── floors.jsonl        # 每层一行
└── save-XXX.json       # 每次存档一份
```

`review-start.json` 的 `plan` 是**运行时实际使用的计划**，优先于用户口述；`history` 是原版历史记录，用来核对计划是否由历史正确生成。

---

## 2. 快速分诊

| 现象 | 首要怀疑 | 首要证据 |
|------|----------|----------|
| 进入复盘后黑屏/深色遮罩，按 Esc 才消失 | RitsuLib 设置工作区未真正关闭（只 `Hide` 未 `Pop`） | 启动入口是否为设置页；`UiHelpers.CloseRitsuSettingsOverlay`；`RitsuOverlayHost` 的 `_fixedBackdrop` |
| 战斗卡牌奖励多出/缺少卡牌 | 计划把遗物追加牌当成了基础牌，或当前遗物未生效 | `review-start.json` 中对应 `RewardGroup.Cards` / `AddedCards`；原历史 `card_choices`；当前遗物列表 |
| 卡牌奖励内容整体偏移 | 序列分组错误（3/4 张分组、多次卡牌奖励同房间） | `review-start.json` 的计划序列；`floors.jsonl` 的楼层顺序 |
| 商店/事件奖励不对 | 事件选项键、遗物奖励表、商店库存记录不完整 | `review-start.json` 的 `Events` / `Relics` / `Merchants`；`EventChoices` 的选项键 |
| 商店从某个节点开始整体不同 | 「送货员」/「星系仪」使历史商店记录混入补货或额外卡牌奖励；计划对应项被标记 `Skip` | `review-start.json` 的 `Merchants` 中该商店 `Skip` 是否为 `true`；覆写日志 `shop_card` / `shop_potion` / `shop_relic` |
| 读档后同一奖励重复推进或跳过 | 未使用分配键，或读档重存编号时把旧 `RunState` 的实时进度写回新对局 | `save-XXX.json` 的 `Assignments` / `Next`；`RunManager.ToSave` 与 `IncrementNumReloads` 时序 |
| 可选事件战斗分支 / SL 后发牌不同，或奖励重复上一场 | 常规与额外奖励混表、可选战斗标记或选项缺失、无常规奖励战斗占了序列、RNG 与奖励各自按 `Next` 错位、读档时旧内存进度覆盖存档快照 | `RngNode.IsOptionalEventCombat`、`OptionalEventOptionKey`、`RegularRewardsCancelled`、`CardSequenceIndex` / `PotionSequenceIndex`、`Events[].HasOptionalCombat`；`card_reward` / `event_extra_*` 日志与磁盘 `Assignments` |
| 随机数覆写模式奖励与原局不同 | 白名单随机流不足，或恢复时机不对 | `RngOverrides`、`floors.jsonl` 的 `random` 快照 |
| 序列耗尽后奖励仍等于原局更靠后的节点 | 随机流停留在录制区间内，或检查点被录制节点恢复倒回 | `save-XXX.json` 是否有 `sequence_end` / `sequence_end_capture` / `sequence_end_hold`；`random` 中 `Rewards` 的 `counter` 是否单调 |
| 遗物直接奖励与原局不同（含小邮箱/捕梦网） | 记录缺少 `RelicTriggers`，或奖励来源没有被标记 | 详细记录的节点 `RelicTriggers`；`overrides` 中是否有 `card_reward` / `potion_reward`；`godot.log` 的 `relic reward trigger` |
| 问号节点类型与原局不同 | 记录缺少 `UnknownRoomTypes`，或 `UnknownMapPointOdds.Roll` 补丁未命中 | 详细记录 `UnknownRoomTypes`；`review-start.json` 的 `UnknownRooms`；`overrides` 中 `unknown_room_type` / `sequence_end_room_type` |
| 问号节点出现了被遗物/卡牌禁止的类型 | 合法类型过滤没有生效，或读取了错误的权重/黑名单 | `overrides` 中是否有 `unknown_room_type_skip`；当前遗物（`JUZU_BRACELET` / `GOLDEN_COMPASS`）和卡牌（`DOWSING`）；`godot.log` 的 `skipping recorded question-mark type` |
| 宝箱遗物稀有度与原局不同 | 宝箱没有独立 `Treasure` RNG 序列，或 `TreasureRoomRelics` 恢复时机晚于 roll | `review-start.json` 的 `RngSequences` 是否有 `Treasure`；`save-XXX.json` 的 `rng` 进度和 `random` 中 `TreasureRoomRelics` 的 `counter` |
| 详细记录列表分页/状态不对 | 旧记录缺少 `ProfileId` / 胜负字段 | 记录 JSON 中的 `ProfileId`、`Victory`、`Abandoned`；历史文件名 `StartTime` 是否可匹配 |
| 设置页不出现 / Mod 未加载 | manifest、RitsuLib 版本、`PatchAll` 异常 | `godot.log` 中的 `SeedReview` / `Failed to load` |

---

## 3. 标准定位流程

### 步骤 1：把现象翻译成可验证的断言

不要停留在“奖励不对”。写成：

- 原局第 14 层精英卡牌奖励记录为 4 张：`FOOTWORK / STRANGLE / SIDESTEP / ACCURACY`。
- 原局在第 10 层获得 `LASTING_CANDY`。
- 复盘在第 7 层提前进入精英，此时没有该遗物。
- 实际出现 4 张，预期 3 张基础牌。

这样可以直接把问题拆成“计划生成”和“运行时覆写”两个检查点。

### 步骤 2：确认入口和运行模式

先区分：

- `VanillaRewards`：历史记录生成序列，生成后覆写。
- `DetailedRandom`：详细记录恢复随机数，自然生成。

模式决定应该查 `PlanBuilder` / `RewardOverrides`，还是 `RngOverrides`。`review-start.json` 的 `plan.Mode` 是权威值。

### 步骤 3：对照日志时间线

从 `floors.jsonl` 和 `save-XXX.json` 还原：

- 进入房间的顺序和楼层。
- 当时持有的遗物、药水、牌组。
- 奖励序列推进到哪一项。
- 有没有 `overrides` 记录，前后值分别是什么。

如果日志缺少关键字段，先补日志再继续，不要靠猜。

### 步骤 4：对照游戏源码

对每个可疑运行时对象，去 `sts2_src` 找真实行为，而不是凭记忆：

- 奖励生成：`RewardsSet`、`CardReward`、`PotionReward`、`RelicReward`。
- 遗物钩子：`RelicModel.TryModifyCardRewardOptions`、`TryModifyCardRewardOptionsLate`、`TryModifyRewards`、`BeforeCombatRewardOffered`。
- 历史记录写入：`CardChoiceHistoryEntry`、`CardReward.OnSelect` / `OnSkipped`。
- UI/过渡：`NGame`、`NTransition`、RitsuLib `RitsuOverlayHost` / `NSubmenuStack`。

### 步骤 5：建立最小假设并反证

优先验证能同时解释所有现象的最小假设。例如：

- “黑屏是 NTransition 没 FadeIn” 无法解释“按 Esc 会消失”，应改为检查模态遮罩。
- “奖励组就是 4 张基础牌” 无法解释“原局后来才拿到糖”，应改为检查遗物钩子。

### 步骤 6：修复时同时处理兼容和日志

- 持久化模型字段只增不删，新增字段给默认值并复制到所有 `CopyForNewRun()`。
- 旧计划/旧记录要能降级处理，不能直接崩溃。
- 修复点附近补结构化日志，记录“输入、当前状态、判断结果、输出”。

### 步骤 7：构建与游戏内验证

```powershell
Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build SeedReview.csproj -c Release
```

构建通过只是最低要求。必须按 [开发文档的验证清单](development.md#55-自动测试建议) 在游戏内验证，并在 `docs/bugfixes.md` 记录问题、根因、修复和验证结果。

---

## 4. 典型问题模式

### 4.1 原版基础数量与遗物追加

- 战斗卡牌奖励的基础候选固定为 3 张（`RewardsSet.GenerateRewardsFor` 传入 3）。
- `LastingCandy` 在 `TryModifyCardRewardOptions` 中向列表末尾追加一张 `CardType.Power`。
- 历史记录中“已选牌”会先写入，再写入剩余牌，所以追加牌在记录里不一定位于末尾：
  - 未选追加牌：顺序为 `base0, base1, base2, added`。
  - 选中追加牌：顺序为 `added, base0, base1, base2`。
- 因此不能只看“第 4 张”判断来源；拆分时结合 `was_picked` 和牌类型。

### 4.2 覆写发生在生成之后

- 卡牌：`CardReward.Populate` Postfix 替换 `_cards`。
- 药水身份：`PotionReward.Populate` Postfix 替换 `Potion`。
- 药水有/无：`RewardsSet.WithRewardsFromRoom` Postfix 增删。
- 覆写前不要额外消耗或回退 RNG；需要判断当前遗物效果时，优先使用 `Populate()` 已经生成的结果。

### 4.3 UI 残留

- `Hide()` 一个 RitsuLib `NSubmenu` 不会隐藏它的独立背景 `_fixedBackdrop`。
- 正确做法是 `NSubmenuStack.Pop()`，让 `StackModified` 触发宿主清理。
- 新增任何“从设置页启动对局”的入口时，都要复用 `UiHelpers.CloseRitsuSettingsOverlay()`。

### 4.4 存读档

- 所有序列消费必须使用 `roomKey:kind:ordinal` 分配键。
- 覆写只更新内存；`RunManager.ToSave` Prefix 统一调用 `ReviewRuntime.CaptureForSave`，与原版存档快照同边界。
- 原版读档先执行 `IncrementNumReloads`，再执行 `InitializeSavedRun`；前一阶段不得把上一 `RunState` 的 `Active` / `RunRecorder.Current` 写回新对局。
- 读档后先恢复 `ReviewRunState`，再处理奖励；不要重新从头消费序列。

---

## 5. 常用命令

### 5.1 构建与日志

```powershell
Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build SeedReview.csproj -c Release
Select-String -Path "$env:APPDATA\SlayTheSpire2\logs\godot.log" -Pattern "SeedReview|Exception|ERROR" -CaseSensitive:$false
```

### 5.2 解析复盘日志

可以在 `tmp_scripts/` 写一次性 Python 脚本，例如统计历史中每次战斗的卡牌候选数量和 `was_picked`：

```python
import json
from pathlib import Path

root = Path(r"...\复盘记录\<目录>")
data = json.loads((root / "review-start.json").read_text(encoding="utf-8"))
floor = 0
for act, points in enumerate(data["history"]["map_point_history"], 1):
    for point in points:
        floor += 1
        stats = point["player_stats"][0]
        choices = stats.get("card_choices", [])
        if choices:
            picked = [c["card"]["id"] for c in choices if c.get("was_picked")]
            print(act, floor, len(choices), picked)
```

### 5.3 检查存档中的复盘状态

在 `current_run.save` 中搜索：

```text
_ritsulib → SeedReview → review
```

重点看 `Active`、`Plan.Mode`、各序列的 `Next` / `Assignments`。

---

## 6. 修复完成检查表

- [ ] 已复现或能用日志证明问题。
- [ ] 已找到根因，而不是只修表象。
- [ ] 持久化字段兼容旧计划/旧记录。
- [ ] 没有破坏 RNG 时序或战斗随机流。
- [ ] `dotnet build -c Release` 通过且 0 警告。
- [ ] 游戏内验证了正向和反向场景。
- [ ] 日志已补充足够的上下文。
- [ ] 已更新 `docs/bugfixes.md`。
- [ ] 已同步 `README.md`、`docs/development.md`、`docs/code-structure.md`、`AGENTS.md` 中受影响的内容。
