# 开发经验

本文记录 SeedReview 开发中可复用的经验、约束和检查清单。排障流程见 [问题定位手册](troubleshooting.md)，具体修复案例见 [问题修复记录](bugfixes.md)。

---

## 1. 先建立三层模型

定位任何奖励/随机数问题时，先把它拆成三层：

```text
计划生成 PlanBuilder
    ↓
运行时状态 ReviewRuntime（活动计划、分配键、持久化）
    ↓
游戏内生效 RewardOverrides / RngOverrides + GamePatches
```

常见错误是只检查其中一层：

- 计划里记录了遗物追加牌，但运行时没有遗物 → 覆写层要负责去除。
- 运行时遗物存在，但计划里没有对应项 → 计划层/记录层要负责补全。
- 两层看起来都对，但分配键或 `Persist` 有问题 → 存读档后错位。

---

## 2. 奖励系统的时序约束

### 2.1 必须发生在原生成之后

- 卡牌：`CardReward.Populate` Postfix 替换 `_cards`。
- 药水身份：`PotionReward.Populate` Postfix 替换 `Potion`。
- 药水有/无：`RewardsSet.WithRewardsFromRoom` Postfix 增删。
- 商店：`MerchantInventory.Setup` Postfix 替换条目。
- 遗物：`RelicCmd.Obtain` Prefix 记录/恢复随机数，`RelicReward.Populate` Postfix 标记奖励表。

不要在生成前“预填”结果，也不要为了得到期望结果额外消耗或回退 RNG。

### 2.2 判断“当前遗物是否生效”时，优先看生成结果

`CardReward.Populate()` 已经用当前玩家和当前遗物执行过钩子。它生成的候选数量与基础数量之差，就是当前遗物实际追加的候选数。

这比手动判断某个遗物是否在 `player.Relics` 中更通用，也能覆盖其他 Mod 通过 `TryModifyCardRewardOptions` 追加候选的情况。

### 2.3 原版卡牌奖励的基础数量

- 战斗（普通/精英/Boss）基础候选固定为 3。
- 事件和“直接给卡牌”的遗物可能不是 3，不能盲目按 3 拆分。
- 历史记录中的候选顺序：
  - `OnSelect` 先写已选牌，再写剩余牌。
  - `OnSkipped` 按原顺序写全部牌。
  - 因此“追加牌”不一定在末尾，需要在拆分时结合 `was_picked` 和牌类型。

### 2.4 不要重复执行会追加候选的钩子

`Hook.TryModifyCardRewardOptions()` 可能追加候选（例如 `LastingCandy`）。如果当前奖励已经通过 `Populate()` 追加过一次，再对完整候选列表执行一次会重复追加。

推荐策略：

1. 先按记录生成基础候选。
2. 用 `Populate()` 的实际候选数量决定追加几张。
3. 只有在最终候选数不超过基础数量时，才重新执行钩子做“修饰类”效果（升级蛋等）。

---

## 3. 持久化模型兼容

- `ReviewPlan`、`ReviewRunState`、`DetailedRunRecord` 都是持久化 JSON 模型。
- 字段只增不删；改名必须加兼容读取或迁移。
- 新增字段给默认值，并在所有克隆/复制路径同步：
  - `ReviewPlan.CloneForNewRun()`
  - `CardSequence.CopyForNewRun()`
  - `EventRewardRecord.CopyForNewRun()`
  - `RelicRewardRecord.CopyForNewRun()`
  - `RewardGroup.Copy()`
- 旧计划缺少新字段时，覆写层必须能降级处理，例如旧计划把遗物追加牌放在 `Cards` 中，则按战斗 4 张做兜底拆分。
- 复盘进度只在 `RunManager.ToSave` 构建原版存档快照时附着到 RitsuLib；奖励/RNG 覆写中的分配停留在内存。不要在每次覆写后实时 `Persist` 再为 SL 做补偿回滚。
- 原版读档会在 `InitializeSavedRun` 之前执行 `IncrementNumReloads`。此时静态 `Active` / `RunRecorder.Current` 仍属于上一对局，必须用 `RunState` 所有者检查阻止写回，否则会覆盖刚导入的存档快照。

---

## 4. 日志设计

日志不是“出问题时再加”，而是修复的一部分。好的日志应包含：

- 输入：原历史记录、计划项、当前实际生成结果。
- 当前状态：当前遗物、房间键、模式。
- 判断过程：基础数量、当前追加数量、记录追加数量、保留/去除了多少。
- 输出：最终候选列表、序列进度。

`ReviewLog.Override` 的 `Details` 字段用于结构化上下文。新增覆写类型时，至少记录：

```text
option_count / vanilla_extra / recorded_base / recorded_added
kept_recorded_added / trimmed_added / relics / room_key
```

避免在高频循环里打印大量日志；只在关键判断点输出。

---

## 5. RitsuLib / Godot UI 经验

### 5.1 关闭设置工作区要 `Pop`，不要只 `Hide`

RitsuLib 设置页运行在独立的 `RitsuOverlayHost` 中：

- `_fixedBackdrop` 是全屏背景。
- `_fixedStack` 是 `NSubmenuStack`。
- 只有 `Pop()` 子菜单时才会触发 `OnFixedStackModified()` 隐藏背景。

从设置页启动对局、切换场景或打开其他全屏界面前，调用 `UiHelpers.CloseRitsuSettingsOverlay()`。

### 5.2 UI 清理不能阻塞核心流程

UI 清理、Toast、日志写入都要 `try/catch`。失败时最多记录警告，不能让复盘无法启动。

### 5.3 Godot 窗口与模态

- `WindowKit.CreateListWindow()` 创建的是 `Window` 节点，选择后要 `QueueFree()`。
- 模态窗口关闭后，检查是否还有独立背景层（RitsuLib 的 `_fixedBackdrop` 是典型例子）。

---

## 6. 游戏源码查询

优先查反编译源码，不凭记忆：

```text
C:\Users\joyce\Documents\sts_mods\sts2_src
C:\Users\joyce\Documents\sts_mods\STS2-RitsuLib
```

高频入口：

- `src/Core/Rewards/RewardsSet.cs`
- `src/Core/Rewards/CardReward.cs`
- `src/Core/Factories/CardFactory.cs`
- `src/Core/Hooks/Hook.cs`
- `src/Core/Models/Relics/LastingCandy.cs`
- `src/Core/Models/Relics/WhiteStar.cs`
- `src/Core/Runs/History/CardChoiceHistoryEntry.cs`
- `src/Core/Nodes/NGame.cs`
- `src/Core/Nodes/NTransition.cs`
- `STS2-RitsuLib/src/Ui/Overlay/RitsuOverlayHostService.cs`

---

## 7. 代码风格与补丁约定

- 使用文件内 namespace（`namespace SeedReview.Review;`）。
- 补丁集中在 `Code/Patches/GamePatches.cs`，优先 Postfix。
- 非关键逻辑全部 `try/catch` 并记录警告，避免中断游戏流程。
- 不在模型中使用 Godot 类型，保证 JSON 稳定。
- 新增/修改行为时同步更新：
  - `README.md`
  - `docs/code-structure.md`
  - `docs/development.md`
  - `docs/bugfixes.md`
  - 必要时 `AGENTS.md`

---

## 8. 验证清单

构建前：

- [ ] 游戏已关闭。
- [ ] 没有把临时脚本或调试文件放进运行时目录。
- [ ] 新增字段已加入所有复制路径。

构建：

```powershell
Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build SeedReview.csproj -c Release
```

游戏内至少验证：

- [ ] 设置页 / 历史页面 / 控制台入口都能启动复盘。
- [ ] 从设置页启动后没有残留遮罩。
- [ ] `VanillaRewards`：基础奖励与历史一致，遗物追加牌按当前遗物状态出现/消失。
- [ ] `DetailedRandom`：随机数恢复后奖励自然生成，战斗随机性正常。
- [ ] 存读档后序列不重复推进。
- [ ] 导出日志/记录可用，`Details` 信息足够定位问题。

---

## 9. 本次修复沉淀的可复用结论

- “按 Esc 才能关闭”通常意味着某个模态/子菜单栈仍在接管输入，不要先怀疑过渡动画。
- 历史记录能保存完整卡牌候选（含未选择项），但不会保存每张候选的来源；“第 4 张就是遗物追加”只在未选中追加牌时成立。
- 奖励覆写的正确输入不只是计划，还包括“当前 `Populate()` 已经生成了什么”。
- 修复奖励差异时，先区分“计划错误”和“运行时没有去除原局遗物效果”，再决定改 `PlanBuilder` 还是 `RewardOverrides`。
