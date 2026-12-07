# 问题修复记录

本文按时间记录已定位并修复的问题、根因分析和修复方案，便于后续回归与排查。
定位方法见 [问题定位手册](troubleshooting.md)，可复用经验见 [开发经验](development-experience.md)。

---

## 2026-12-07 复盘启动黑屏遮罩 / 遗物附加奖励被错误复现

问题日志：`1796555409_USV87GY1FA2Q_1796640484`

### 问题 1：进入复盘对局后出现黑屏遮罩，按 Esc 才消失

#### 现象

- 从 RitsuLib 设置页（`种子复盘` 页面）选择历史/记录开始复盘。
- 对局正常进入，但画面覆盖一层深色遮罩，鼠标/界面被挡住。
- 按 `Esc` 后遮罩消失，游戏恢复。

#### 根因

RitsuLib 的设置界面运行在独立的 `RitsuOverlayHost` 工作区中：

- `RitsuOverlayHostService` 打开设置时会同时显示 `_fixedBackdrop`（全屏深色 `ColorRect`）和 `_fixedStack`（`NSubmenuStack`）。
- 只有从 `NSubmenuStack` 中 `Pop()` 掉 `RitsuModSettingsSubmenu` 时，`StackModified` 信号才会触发 `OnFixedStackModified()`，进而隐藏 `_fixedBackdrop`。
- SeedReview 原来的 `UiHelpers.CloseRitsuSettingsOverlay()` 只是直接 `Hide()` 了 `RitsuModSettingsSubmenu` 及其父节点，没有弹出子菜单栈，所以背景遮罩仍然可见。
- 按 `Esc` 会进入 `RitsuOverlayHost._UnhandledInput()`，它调用 `_fixedStack.Pop()`，遮罩才被隐藏，因此表现为“按 Esc 才能关闭”。

#### 修复

`Code/UI/UiHelpers.cs`：

- 找到 `RitsuModSettingsSubmenu`。
- 沿父节点向上找到 `NSubmenuStack`。
- 在 `SubmenusOpen` 为真时循环调用 `Pop()`，让 RitsuLib 自己完成 `OnSubmenuClosed()`、焦点恢复和背景遮罩隐藏。
- 保留兜底逻辑：宿主结构变化时隐藏 Workspace 下的全屏 `ColorRect` 遮罩。

### 问题 2：复盘存档没有“吃不完的糖”，却仍获得其附加卡牌

#### 现象

- 被复盘的历史对局在前期获得了 `RELIC.LASTING_CANDY`（吃不完的糖）。
- 该遗物会让战斗卡牌奖励额外追加一张能力牌（`CardType.Power`）。
- 历史记录中的对应卡牌奖励因此有 4 张候选牌。
- 复盘对局走不同路线，在尚未获得该遗物时提前进入精英，卡牌奖励仍然出现 4 张，多出的正是原局由遗物附加的能力牌。
- 同理适用于后续任何“当前对局并不存在、但原局存在”的奖励附加遗物。

#### 根因

- `PlanBuilder.ExtractCardGroups()` 只按 `CardChoices` 的数量把历史记录切成 3/4 张一组，没有区分“基础 3 张”和“遗物附加牌”。
- `RewardOverrides.ApplyCardReward()` 直接把记录组整体替换进 `CardReward._cards`。
- 原逻辑只在组长度 `<= 3` 时重新执行 `Hook.TryModifyCardRewardOptions()`，长度为 4 时直接跳过。因此：
  - 原局的遗物附加牌被当成固定序列的一部分；
  - 复盘对局没有该遗物时也不会被移除；
  - 当前对局新增的遗物附加牌在记录组为 3 时又会被钩子补入，两个方向的状态没有统一。

#### 修复

1. `Code/Models/ReviewModels.cs`
   - `RewardGroup` 新增 `AddedCards` 字段，保存“由遗物钩子追加、不属于基础 3 张”的卡牌。
   - 所有 `CopyForNewRun()` 同步复制该字段；字段为新增字段，旧计划/旧记录缺少时默认为空，保持兼容。

2. `Code/Review/PlanBuilder.cs`
   - 对战斗卡牌奖励按基础 3 张拆分：`Cards` 保存基础候选，`AddedCards` 保存附加候选。
   - 拆分依据：
     - 战斗卡牌奖励的基础数量固定为 3（`RewardsSet.GenerateRewardsFor` 与 `CardReward` 构造参数一致）。
     - `LastingCandy` 通过 `TryModifyCardRewardOptions` 在列表末尾追加一张能力牌。
     - 若玩家恰好选中了这张附加牌，`CardReward.OnSelect` 会先写入已选牌再写入剩余牌，因此附加牌会出现在记录组第一位；拆分逻辑对此做了识别。
   - 事件奖励、遗物直接奖励不做该拆分（其基础数量并非固定 3）。

3. `Code/Review/RewardOverrides.cs`
   - 在覆盖前读取当前 `CardReward.OptionCount`（基础候选数量）和当前 `Populate()` 已生成的实际候选。
   - 当前奖励的候选数量减去基础数量，就是“当前对局遗物实际追加了几张”，以此为准：
     - 当前没有遗物附加：丢弃记录组中的 `AddedCards`，只保留基础牌。
     - 当前有遗物附加：优先复用记录组中的附加牌；数量不足时使用当前 `Populate()` 生成的多余候选补齐。
     - 当前遗物比原局多：自动补入当前实际生成的多余候选。
   - 只有最终候选数不超过基础数量时，才重新执行 `Hook.TryModifyCardRewardOptions()`（升级蛋等修饰仍会生效，且不会再次追加同类附加牌）。
   - 兼容旧计划：旧计划的 `AddedCards` 为空且战斗奖励为 4 张时，按末尾一张视为遗物附加做兜底拆分。

4. 日志增强
   - `ReviewLog.Override` 新增 `Details` 字段，卡牌覆写会记录：
     - `option_count`、`vanilla_extra`；
     - `recorded_base`、`recorded_added`；
     - `kept_recorded_added`、`trimmed_added`；
     - 当前遗物列表、房间键与分类。
   - `PlanBuilder` 在拆分遗物附加牌时输出基础牌/附加牌列表，便于后续从 `review-start.json` 和 `godot.log` 直接定位。
   - 兼容性：`Details` 为新增字段，旧日志读取不受影响。

### 验证要点

- 从 RitsuLib 设置页启动复盘：进入对局后不应再出现需要按 `Esc` 关闭的黑屏遮罩。
- 用包含 `LastingCandy` 的历史记录复盘，并在拿到该遗物前提前进入精英：
  - 精英卡牌奖励应为 3 张基础牌，不再是 4 张。
  - `review-start.json` 中该 `RewardGroup` 的 `Cards` 为 3 张，`AddedCards` 记录原局的附加能力牌。
- 在复盘对局中正常获得 `LastingCandy` 后，后续对应战斗奖励仍应出现附加能力牌。
- `save-XXX.json` 的 `overrides` 中 `card_reward` 条目应包含 `Details`，可核对去除/保留的附加牌数量。

### 已知限制

- 原版历史记录只保存候选牌，不保存每张牌的来源。若玩家选中的附加能力牌恰好位于记录组首位，且基础牌最后一张也是能力牌，拆分只能按“末尾为附加牌”处理，极端情况下仍可能把一张基础牌误判为附加牌。事件奖励与遗物直接奖励不参与该拆分。
