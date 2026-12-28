---
name: 问题定位与修复
description: SeedReview（杀戮尖塔 2 复盘 Mod）的问题定位、根因分析、修复、验证和文档同步流程。适用于奖励覆写差异、遗物追加牌、RNG 覆写、存读档序列错位、RitsuLib UI 残留、日志证据不足等问题。
---

# 问题定位与修复

## 何时使用

当用户报告以下问题时使用本 skill：

- 复盘奖励与原局不一致（多牌、少牌、卡牌/药水/商店/事件奖励错误）。
- 遗物效果被错误复现（例如“吃不完的糖”在复盘对局中仍然追加卡牌）。
- 进入复盘后黑屏、遮罩、界面卡住，需要按 Esc 或其他按键恢复。
- 随机数覆写模式奖励偏差、战斗随机性异常。
- 存读档后序列重复推进、跳过或错位。
- 日志信息不足，需要补充可用于后续定位的字段。
- Mod 未加载、设置页不出现、构建/部署异常。

## 必读参考

开始定位前按需阅读：

- [问题定位手册](../../../docs/troubleshooting.md)
- [开发经验](../../../docs/development-experience.md)
- [问题修复记录](../../../docs/bugfixes.md)
- [代码结构](../../../docs/code-structure.md)
- [构建与开发](../../../docs/development.md)
- [项目协作约定](../../../AGENTS.md)
- [用户说明](../../../README.md)

游戏与依赖源码：

```text
C:\Users\joyce\Documents\sts_mods\sts2_src
C:\Users\joyce\Documents\sts_mods\STS2-RitsuLib
```

## 工作流

### 1. 复述并量化问题

把用户描述改写成可验证的句子，至少包含：

- 入口：设置页 / 历史页面 / 控制台 / 导入。
- 模式：`VanillaRewards` 还是 `DetailedRandom`。
- 位置：幕、楼层、房间类型、模型 ID。
- 预期：应该出现什么。
- 实际：实际出现了什么。
- 关键状态：当时有哪些遗物、药水、牌组、事件选项。

不要直接开始改代码；先确认问题发生在计划生成、运行时覆写，还是 UI/存档层。

### 2. 收集证据

优先使用用户提供的日志目录：

```text
review-start.json   # 计划 + 原历史 + 导入源
floors.jsonl        # 每层随机数、牌组、遗物
save-XXX.json       # 存档、序列进度、覆写记录
```

再检查：

```text
%APPDATA%\SlayTheSpire2\logs\godot.log
current_run.save 中的 _ritsulib → SeedReview → review
```

证据不足时，先补日志再继续，不要靠猜。

### 3. 分诊

| 现象 | 优先检查 |
|------|----------|
| 黑屏/遮罩，按 Esc 才消失 | RitsuLib `RitsuOverlayHost` 的 `_fixedBackdrop` 与 `NSubmenuStack`；`UiHelpers.CloseRitsuSettingsOverlay` |
| 卡牌多/少 | `RewardGroup.Cards` / `AddedCards`；当前遗物；`CardReward.OptionCount`；`Populate()` 实际候选 |
| 奖励整体偏移 | `PlanBuilder` 的 3/4 张分组；同房间多次卡牌奖励 |
| 商店/事件奖励错 | `Events` / `Relics` 记录；事件选项键；`MerchantInventory.Setup` |
| 读档后错位 | 分配键 `roomKey:kind:ordinal`；`Assignments` / `Next`；`RunManager.ToSave` / `CaptureForSave`；读档早期是否回写旧 `RunState` |
| 随机数模式偏差 | `RewardRngPolicy` 白名单；`RngOverrides.ApplyForRoom`；`floors.jsonl` 快照 |
| Mod/设置页缺失 | `SeedReview.json`、RitsuLib 版本、`PatchAll` 异常 |

### 4. 对照源码建立假设

必须去反编译源码确认行为，不要凭记忆。高频检查点：

- `RewardsSet.GenerateRewardsFor`：战斗卡牌奖励基础数量是 3。
- `CardReward.Populate` / `CardFactory.CreateForReward`：遗物钩子在何时执行。
- `RelicModel.TryModifyCardRewardOptions` / `TryModifyCardRewardOptionsLate`：谁追加、谁修饰。
- `LastingCandy`：追加一张 `CardType.Power`，位置在列表末尾。
- `CardReward.OnSelect` / `OnSkipped`：历史记录中的候选顺序。
- `NTransition` / `NGame`：过渡动画与黑屏的关系。
- RitsuLib `RitsuOverlayHostService`：设置工作区的背景与子菜单栈。

用最小假设解释所有现象，并主动寻找反证。例如：

- “过渡动画没 FadeIn”无法解释“按 Esc 会消失”。
- “奖励组就是 4 张基础牌”无法解释“原局后来才获得追加遗物”。

### 5. 修复

SeedReview 的修复优先级：

1. 先修根因，不修表象。
2. 保持 RNG 时序：覆写发生在原生成之后，不额外消耗或回退随机数。
3. 持久化字段只增不删，新增字段给默认值。
4. 所有克隆/复制路径同步新字段：`CloneForNewRun()`、`CopyForNewRun()`、`RewardGroup.Copy()`。
5. 旧计划/旧记录必须能降级处理，不能因缺字段崩溃。
6. UI 清理、日志、Toast 用 `try/catch` 包裹，不能阻塞对局启动。
7. 在关键判断点补充结构化日志（`ReviewLog.Override` 的 `Details`）。

### 6. 验证

构建前关闭游戏：

```powershell
Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force
dotnet build SeedReview.csproj -c Release
```

构建通过后必须在游戏内验证：

- 入口路径（设置页 / 历史页面 / 控制台）。
- 正向场景：条件满足时遗物效果正常生效。
- 反向场景：条件不满足时原局遗物追加牌被去除。
- 存读档后序列不重复推进。
- 日志中能直接看到本次判断的依据和结果。
- 没有新的黑屏、遮罩、报错或战斗随机性异常。

### 7. 文档同步

修复完成后：

1. 在 `docs/bugfixes.md` 记录现象、根因、修复、验证要点和已知限制。
2. 更新 `docs/code-structure.md`（模型/流程/日志结构变化）。
3. 更新 `docs/development.md`（构建、验证清单、已知限制）。
4. 更新 `README.md`（用户可见行为）。
5. 必要时更新 `AGENTS.md`（代码地图、关键约束、开发技巧）。
6. 检查旧文档是否与新行为矛盾，例如“历史记录不保存未选择卡牌”这类过时描述。

## 常用工具

```powershell
python .opencode/skills/problem-diagnosis-and-fix/scripts/inspect_review_log.py "<复盘日志目录>"
```

脚本会输出：

- `plan.Mode`、种子、角色、序列进度。
- 每条卡牌序列的基础牌（`Cards`）和遗物追加牌（`AddedCards`）。
- 原历史记录中每次战斗的候选数量、已选牌和完整候选顺序。
- `floors.jsonl` 的楼层、房间和遗物时间线。

用它先确认“计划里到底是什么”，再决定查 `PlanBuilder` 还是 `RewardOverrides`。

## SeedReview 特有检查清单

- [ ] 卡牌覆写发生在 `CardReward.Populate` Postfix。
- [ ] 药水身份覆写在 `PotionReward.Populate` Postfix。
- [ ] 药水有/无在 `RewardsSet.WithRewardsFromRoom` Postfix。
- [ ] 随机数只恢复 `RewardRngPolicy` 白名单，不碰战斗随机流。
- [ ] 序列耗尽 / 原记录外的事件 / 休息处等无奖励序列房间会使用“序列结束随机数”检查点（`ApplySequenceEnd` + `RoomExited` 回填）。
- [ ] 遗物直接奖励记录了 `RelicTriggers`，随机数覆写模式也按 `RelicRewardRecord` 覆写；重复触发的遗物按顺序消费。
- [ ] 序列使用分配键；覆写只更新内存，存档统一走 `RunManager.ToSave` / `CaptureForSave`，不在读档重存编号时回写旧状态。
- [ ] 水晶球占卜（`CRYSTAL_SPHERE`）仍然跳过。
- [ ] 修改行为后同步 `README.md` / `docs/` / `AGENTS.md`。

## 常见反模式

- 直接 `Hide()` RitsuLib 子菜单而不 `Pop()` 子菜单栈。
- 把历史记录中的 4 张候选都当成基础牌。
- 用“最后一张就是遗物追加牌”处理所有情况，忽略“玩家选中追加牌”时它在首位。
- 在 `Populate` 之后再次执行会追加候选的钩子，导致重复追加。
- 为了修奖励差异而恢复或回退 RNG。
- 认为“序列耗尽后不再恢复随机数”就等于不再复用原局奖励：随机流会顺着原局后续位置前进，必须主动跳过录制区间。
- 新增持久化字段后忘记同步 `CloneForNewRun()` / `CopyForNewRun()`。
- 只构建不进入游戏验证。
