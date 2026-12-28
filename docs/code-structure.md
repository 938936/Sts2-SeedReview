# 代码结构

本文说明 SeedReview 的目录划分、模块职责、核心数据模型、数据流和补丁位置。

---

## 1. 项目概览

- 项目类型：纯 DLL Mod，无 PCK、无自定义美术资源。
- 目标框架：`.NET 9`
- 入口：`Code/ModEntry.cs`
- 模组声明：`SeedReview.json`
- 主要依赖：
  - `sts2.dll`：游戏程序集
  - `0Harmony.dll`：Harmony 补丁
  - `GodotSharp.dll`：Godot UI
  - `STS2-RitsuLib*.dll`：设置页、持久化、文件对话框、Toast

---

## 2. 目录结构

```text
SeedReview/
├── SeedReview.csproj
├── SeedReview.json                 # Mod manifest
├── Sts2PathDiscovery.props         # 自动发现游戏安装路径
├── README.md                       # 用户说明
├── AGENTS.md                       # 项目协作约定
├── .opencode/
│   └── skills/
│       └── problem-diagnosis-and-fix/SKILL.md  # 问题定位与修复 skill
├── docs/
│   ├── code-structure.md           # 本文
│   ├── development.md              # 构建与开发说明
│   ├── troubleshooting.md          # 问题定位手册
│   ├── development-experience.md   # 开发经验
│   └── bugfixes.md                 # 问题修复记录
└── Code/
    ├── ModEntry.cs                 # Mod 初始化入口
    ├── Commands/
    │   └── SeedReviewConsoleCmd.cs # 开发控制台命令
    ├── Config/
    │   ├── ConfigStore.cs          # 设置读取
    │   ├── SeedReviewSettings.cs   # 设置数据模型
    │   └── SettingsPage.cs         # RitsuLib 设置页
    ├── Models/
    │   └── ReviewModels.cs         # 复盘/记录 JSON 模型
    ├── Patches/
    │   └── GamePatches.cs          # 全部 Harmony 补丁
    ├── Records/
    │   ├── GameHistory.cs          # 通过游戏存档 API 读取历史记录
    │   ├── RecordStore.cs          # 详细记录存储（ModStorage）
    │   └── RunRecorder.cs          # 正常/复盘对局自动记录
    ├── Review/
    │   ├── PlanBuilder.cs          # 历史记录/详细记录 -> 复盘计划
    │   ├── ReviewRuntime.cs        # 当前复盘运行状态
    │   ├── ReviewStarter.cs        # 启动复盘对局
    │   ├── RewardOverrides.cs      # 奖励覆写
    │   ├── RngOverrides.cs         # 随机数覆写
    │   └── ReviewLog.cs            # 复盘日志（ModStorage）
    ├── Storage/
    │   └── ModData.cs              # ModStorage 封装（日志/记录/导出都在模组存储目录）
    └── UI/
        ├── HistoryPicker.cs        # 存档 1/2/3 历史选择器（分页 + 单条导出）
        ├── RecordPicker.cs         # 详细记录浏览器
        ├── LogPicker.cs            # 历史复盘日志浏览器（分页 + 单条导出/删除）
        ├── ImportDialog.cs         # 导入/导出文件对话框与共享 JSON 导入校验
        ├── ClipboardImportDialog.cs # 剪贴板/手动粘贴导入窗口
        ├── MainMenuReviewButton.cs # 主菜单 RitsuLib 图标下方的复盘快捷按钮
        ├── WindowKit.cs            # Godot 窗口辅助
        └── UiHelpers.cs            # 关闭 RitsuLib 设置工作区（弹出子菜单栈）
```

---

## 3. 模块职责

### 3.1 `ModEntry`

- 创建 RitsuLib 日志器。
- 注册当前程序集，供 RitsuLib 发现。
- 注册全局设置数据 `settings`。
- 注册 RunSavedData 槽位 `review`。
- 注册 RitsuLib 设置页。
- 执行 `Harmony.PatchAll()`。

### 3.2 `Review` 目录

#### `PlanBuilder`

把输入转换为 `ReviewPlan`：

- `FromHistory(RunHistory, DetailedRunRecord?, ReviewMode? modeOverride = null)`
  - 如果存在详细记录，默认生成随机数覆写模式计划。
  - 否则生成奖励序列覆写模式计划。
  - `modeOverride` 用于版本提示后强制改用奖励序列覆写。
- `FromDetailedRecord(DetailedRunRecord, RunHistory?, ReviewMode? modeOverride = null)`
  - 从导入的详细记录生成随机数覆写模式计划。
- 负责：
  - 卡牌奖励分组
  - 药水奖励序列（含“未掉落”项）
  - 原版历史商店初始库存（未持有送货员/星系仪时，由“剩余商品 + 已购买商品”重建）
  - 详细记录商店初始库存、送货员补货、星系仪卡牌奖励
  - 事件奖励表
  - 可直接给奖励的遗物表
  - 详细记录中的节点随机数序列
  - 复盘对局记录中的原复盘方式（`IsReview` / `ReviewMode`），再次复盘时沿用
  - `VanillaRewards` 复盘对局再次复盘时，从详细记录补齐卡牌/药水序列与事件奖励表

#### `ReviewStarter`

- 校验模式、是否已有对局等前置条件。
- 处理历史记录 / 详细记录。
- 随机数覆写前检查记录版本：`ReviewVersionGate.IsOutdated` 发现游戏或 Mod 版本不一致时，通过 `VersionWarningDialog` 让玩家选择奖励序列覆写或继续随机数覆写；选择结果作为 `PlanBuilder` 的 `modeOverride` 重新构建计划。
- 构造 `Player`、`ActModel`、`ModifierModel`。
- 调用 `NGame.Instance.StartNewSingleplayerRun(...)`。
- 以 `isCustomGame: true` 启动对局。

#### `ReviewVersionGate`

- 读取当前游戏版本（`ReleaseInfoManager`）和本 Mod 清单版本（`ModHelper.GetLoadedMods`，回退到程序集版本）。
- 规范化 `v0.1.5` / `0.1.5.0` 后与记录中的 `BuildId` / `ModVersion` 比较。
- 旧记录没有 `ModVersion` 时视为旧版本；只有默认进入 `DetailedRandom` 模式时才提示，奖励序列覆写和原版历史记录复盘不受影响。旧记录被读档续写时会写入 `legacy` 标记，避免下一次存档把它误标成当前版本。

#### `ReviewRuntime`

- 保存当前复盘计划 `Active.Plan`。
- 保存待启动计划 `PendingPlan`。
- 通过 RitsuLib `RunSavedData<ReviewRunState>` 持久化。
- 记录当前 `RunState` 所有者；奖励/RNG 分配只修改内存，`CaptureForSave` 仅在 `RunManager.ToSave` Prefix 附着当前快照，避免读档重存编号时把旧对局进度覆盖到新对局。
- 提供房间键：

```text
{act}:{totalFloor}:{mapPointType}:{roomType}:{modelId}
```

- 提供奖励序号计算，保证存读档后不会重复消费序列。

#### `RewardOverrides`

奖励序列覆写模式的核心：

- `ApplyCardReward(CardReward)`
- `ApplyPotionReward(PotionReward)`
- `ApplyPotionPresence(RewardsSet)`
- `ApplyRelicReward(RelicReward)`
- `ApplyMerchant(MerchantInventory)`

商店处理：

- `ReviewPlan.Merchants` 按商店访问顺序消费（`MerchantAssignments` / `NextMerchant`），不按楼层匹配，以兼容复盘时走不同路线。
- 原版历史在未持有「送货员」/「星系仪」的商店，重建并覆盖角色卡（5 张）、无色卡（2 张）、药水（3 瓶）、遗物（3 个）；`Skip=true` 的占位商店只消费不覆写。
- 详细记录覆盖初始库存，并按 `MerchantRestockRecord` 的槽位 `EntryId` + `Ordinal` 覆写「送货员」补货。
- 购买「星系仪」后产生的卡牌奖励从 `CardRewards` 转入 `ORRERY` 遗物奖励表，购买后按记录覆写。
- 覆写后调用 `CalcCost()`，让价格跟随新卡牌/药水/遗物稀有度，并保存/恢复 `PlayerRng.Shops` 快照。
- 旧计划没有 `Merchants` 时，仍使用历史已购买序列做兼容覆写。

关键原则：

- 卡牌覆写发生在 `CardReward.Populate` 之后，原生成过程已经完成。
- 战斗奖励记录会区分基础 3 张与遗物追加牌（`RewardGroup.AddedCards`）。
- 覆写时以当前对局实际存在的遗物追加数量为准：没有对应遗物就去除原局追加牌，有则复用/补入。
- 药水身份覆写发生在 `PotionReward.Populate` 之后。
- 药水“有/无”通过 `RewardsSet.WithRewardsFromRoom` 后处理增删。
- 卡牌覆写后按需重新执行 `Hook.TryModifyCardRewardOptions`，让升级蛋等修饰继续生效；是否会追加卡牌以当前奖励 `Populate()` 的结果为准，避免重复追加。
- 记录每次覆写的前后值，写入 `ReviewLog`；卡牌覆写额外记录基础/附加候选数量与当前遗物。

#### `RngOverrides`

随机数覆写模式的核心：

- `ApplyForRoom(RunState, AbstractRoom, bool restoring)`
- `ApplyForRelic(RunState, Player, relicId)`

只恢复以下随机流：

- `PlayerRngType.Rewards`
- `PlayerRngType.Shops`
- `PlayerRngType.NonCombatGeneration`
- `RunRngType.UpFront`
- `RunRngType.Niche`
- `RunRngType.TreasureRoomRelics`
- 卡牌稀有度与药水掉率进度

不会恢复：

- 洗牌
- 战斗抽牌
- 战斗卡牌生成
- 战斗药水生成
- 战斗目标选择
- 战斗能量费用
- 怪物 AI
- `RunRngType.UnknownMapPoint` 不在房间入口恢复：问号节点的房间类型在 `EnterRoomInternal` 之前就已判定，快照是判定后的状态；在房间入口恢复它会在走不同路线时把随机流倒回去，导致后续问号节点反复判定成同一种房间。
  - 问号节点类型由 `ReviewPlan.UnknownRooms`（`DetailedRunRecord.UnknownRoomTypes`）按访问顺序覆写，在 `UnknownMapPointOdds.Roll` 的 Postfix 修改结果，保证第 x 个问号与原局第 x 个一致；序列耗尽后不再强制类型，使用序列结束检查点里的 `UnknownMapPoint` 流在 roll 之前恢复。
  - 覆写前按 `Hook.ModifyUnknownMapPointRoomTypes`、当前 `UnknownMapPointOdds` 权重和地图黑名单计算合法类型；被遗物/卡牌移除或权重 <= 0 的类型会被跳过，顺延到序列中下一个合法类型。
  - `RngSnapshot` 仍会捕获 `UnknownMapPoint`，让序列结束检查点也能延续节点类型随机流；`RngOverrides.ApplyRoomType` 只应用这一条流。

这样可以保证奖励相关随机数被复现，同时不破坏战斗内随机性。

#### `ReviewLog`

- `Start(plan, history, sourceJson)`：创建 `日期时间_种子_Unix时间` 目录并写 `review-start.json`。
- `AttachRecord(record)`：写 `review-record.json`，用记录 ID 关联复盘对局自身的详细记录。
- `Floor(run, room)`：追加 `floors.jsonl`。
- `SaveRun(run, save)`：每次存档写 `save-XXX.json`。
- `Override(...)`：记录覆写前后值。
- `ListLogs()`：列出所有非空日志并关联仍存在的详细记录；旧日志按种子、角色和创建时间兼容匹配。
- `ExportLogs(entry, dir)`：把指定的历史日志打包为 ZIP。
- `DeleteLogs(folder)` / `DeleteForRecord(record)`：单独删除日志或随详细记录联动删除。
- `ExportAllRecords(dir)`：把全部详细记录打包为 ZIP。

### 3.3 `Records` 目录

#### `RunRecorder`

正常对局和复盘对局的自动记录器：

- `Start(RunState)`：新对局开始时创建记录；复盘对局同样记录，方便之后再次复盘。同时记录来源存档 `ProfileId`。
- `Resume(RunState)`：读档时按种子恢复未完成记录。
- `EnterRoom(...)`：记录节点入口随机数、卡牌、遗物。
- `UnknownRoomType(...)`：记录问号节点 roll 出的房间类型。
- `CardReward(...)` / `PotionReward(...)` / `RelicReward(...)`：记录奖励（复盘对局记录覆写后的最终结果）。
- `Merchant(...)`：记录商店初始卡牌、药水、遗物库存。
- `MerchantRestock(...)`：记录送货员补货（槽位、序号、补货后的商品）。
- `ChooseOption(...)`：记录事件选项。
- `OnSave(...)`：原版存档时持久化；通过 `RunState` 所有者检查跳过读档早期 `IncrementNumReloads` 的旧内存记录。
- `Finish(SerializableRun, ...)`：对局结束时写入完整记录，并写入胜利 / 放弃结果。主菜单「放弃」时没有存活的 `RunState`，`Finish` 会按 `seed + StartTime` 从磁盘找回最后一份未完成记录再收尾。

#### `RecordStore`

- 详细记录保存、读取、删除、导入；删除单条或全部复盘记录时，通过 `ReviewLog.DeleteForRecord` 同步删除对应日志。
- 导入的外部记录写入 `records` 目录，`ProfileId = 0`、`Imported = true`，在记录浏览器中固定归入「未指定存档」；已存在的同 `Id` 记录不会被重复导入覆盖。
- 记录位置（ModStorage，模组专属存储目录，不再使用 `%APPDATA%\SlayTheSpire2\SeedReview`）：

```text
%APPDATA%\SlayTheSpire2\steam\<SteamID>\mod_data\seedreview-c56c29b6d81d9eba\data\records
```

- 文件名格式为 `{StartTime}_{Id}.json`。**不把种子写进文件名**：ModStorage 的名称上限是 72 个字符（含 `/`），长自定义种子加 32 位记录 Id 会超限被拒绝。
- 通过 `StartTime + Seed + Id` 关联历史记录。
- `FindCurrent(seed)`：读档时找最新的未完成记录。
- `FindOpen(seed, startTime)`：进程重启后从磁盘找回未完成记录（主菜单放弃场景）。
- 保存新数据时清理同一 `Id` 的旧文件，避免 `StartTime` 修正后留下重复文件。

### 3.4 `UI` 目录

- `HistoryPicker`：存档 1/2/3 历史记录选择器。
  - 通过 `GameHistory`（游戏公开的 `RunHistorySaveManager` / `GodotFileIo` / `MigrationManager`）列出并读取历史，包含 modded 与未开 mod 两套存档目录；不再直接读 `*.run` 文件。
  - 按历史文件名中的 `StartTime` 排序，每页只解析当前页的 30 条记录。
  - 左右两侧分别是可自动换行的信息块和「复盘」「导出」按钮。
  - 「导出」把 `RunHistory` 重新序列化为 JSON 写出（内容等价，可再次导入或分享）。
- `RecordPicker`：详细记录浏览器，每页 30 条，并提供「全部 / 存档 1·2·3 / 未指定存档」分页，与原版历史选择页一致地区分记录来源。新记录直接保存 `ProfileId`，旧记录按 `StartTime` 匹配各存档历史文件。信息使用自动换行的 `Label` 面板，避免长文本把「复盘 / 导出 / 删除」按钮挤出窗口。对局状态显示为「进行中 / 胜利 / 失败 / 放弃」，旧记录缺少胜负字段时回退为「已结束」。
- `LogPicker`：历史复盘日志浏览器，复用详细记录的来源存档分类、描述和 30 条分页，只列出实际存在的日志；每条提供「导出 / 删除」，没有对应详细记录的日志使用 `review-start.json` 中的计划信息显示。
- `VersionWarningDialog`：旧版本记录在随机数覆写前显示的版本提醒，绿色按钮为「使用奖励序列覆写模式复盘」，另一个按钮为「继续使用随机数覆盖复盘」；通过 `WindowKit.CreateDialog` 和 `WindowKit.ApplyRecommendedTone` 构建。
- 导出时先隐藏承载列表的 `Window`：嵌入式 Godot `Window` 始终位于普通 `CanvasLayer` 之上，若不隐藏会遮住 `RitsuFileDialog`；确认、取消或异常后恢复。
- `MainMenuReviewButton`：在主菜单 RitsuLib 设置图标下方添加「复盘」按钮，点击后通过 `ModSettingsNavigator.RequestOpenByIds` 打开本 Mod 设置页。
- `WindowKit.AddInfoBlock` / `AddActionButton`：列表行的换行信息块和固定宽度操作按钮。

### 3.5 `Patches` 目录

全部补丁集中在 `GamePatches.cs`，便于审查。

| # | 目标 | 类型 | 作用 |
|---|------|------|------|
| 1 | `RunManager.InitializeNewRun` | Postfix | 激活复盘、启动自动记录、订阅房间退出 |
| 2 | `RunManager.InitializeSavedRun` | Postfix | 恢复复盘状态、恢复自动记录 |
| 3 | `RunManager.EnterRoomInternal` | Prefix | 随机数覆写 / 记录节点 / 写楼层日志 |
| 4 | `UnknownMapPointOdds.Roll` | Prefix + Postfix | 复盘问号节点类型覆写；按 Hook/权重/黑名单过滤非法类型并顺延；序列耗尽时恢复节点类型随机流；记录原局问号类型 |
| 4 | `CardReward.Populate` | Postfix | 覆写或记录卡牌奖励 |
| 5 | `PotionReward.Populate` | Postfix | 覆写或记录药水奖励 |
| 6 | `RelicReward.Populate` | Postfix | 标记可直接给奖励的遗物 |
| 7 | `RewardsSet.WithRewardsFromRoom` | Postfix | 增删战斗药水奖励 |
| 8 | `MerchantInventory.Setup` | Postfix | 覆写或记录商店初始库存 |
| 9 | `MerchantCardEntry.RestockAfterPurchase` | Postfix | 覆写或记录送货员卡牌补货 |
| 10 | `MerchantPotionEntry.RestockAfterPurchase` | Postfix | 覆写或记录送货员药水补货 |
| 11 | `MerchantRelicEntry.RestockAfterPurchase` | Postfix | 覆写或记录送货员遗物补货 |
| 12 | `EventOption.Chosen` | Prefix | 记录玩家选择的事件选项 |
| 13 | `EventSynchronizer.BeginEvent` | Postfix | 事件 mutable 实例创建后记录可见选项（不能在建房 Prefix 访问 `LocalMutableEvent`） |
| 14 | `RunManager.ToSave` | Prefix | 在原版构建存档快照时附着当前复盘进度，随后由 RitsuLib 序列化 |
| 15 | `RunSaveManager.SaveRun(SerializableRun,bool)` | Postfix | 写存档日志、持久化详细记录；不再回写复盘状态，读档重存编号时跳过旧所有者数据 |
| 16 | `RunHistoryUtilities.CreateRunHistoryEntry` | Postfix | 结束复盘/记录并写最终日志（含主菜单放弃） |
| 17 | `RelicCmd.Obtain(RelicModel,Player,int)` | Prefix | 遗物获取前随机数覆写 / 记录遗物 |
| 18 | `NRunHistory.DisplayRun` | Postfix | 历史记录页面添加“复盘此局”按钮 |
| 19 | `NMainMenu._Ready` | Postfix | 主菜单 RitsuLib 图标下方添加「复盘」快捷按钮 |

---

## 4. 核心数据模型

所有模型位于 `Code/Models/ReviewModels.cs`，使用普通公共属性，便于 System.Text.Json / RitsuLib 序列化。

### 4.1 卡牌与奖励

- `CardRef`
  - `Id`：完整 ModelId 字符串，如 `CARD.PARRY`
  - `Upgrades`
  - `EnchantmentId`
  - `EnchantmentAmount`
- `RewardGroup`
  - 一组卡牌奖励
  - `Cards`：基础候选（战斗奖励固定为 3 张）
  - `AddedCards`：原局由遗物钩子追加的候选（如吃不完的糖附加的能力牌），复盘时按当前遗物状态保留或去除
- `PotionSlot`
  - `PotionId == null` 表示“未掉落药水”
- `MerchantRewardRecord`
  - 商店卡牌/药水库存

### 4.2 随机数

- `RngStateDto`
  - 保存 `SerializableRng` 的 `counter / s0 / s1 / s2 / s3`
- `RngSnapshot`
  - 保存奖励相关 RNG 流
  - 额外捕获 `RunRngType.UnknownMapPoint`，用于问号节点类型序列耗尽后的序列结束检查点
  - 保存卡牌稀有度和药水掉率进度
- `RewardRngPolicy`
  - `RunRngKeys`：房间入口恢复的随机流（不含 `UnknownMapPoint`）
  - `SnapshotRunRngKeys`：快照捕获的全部运行随机流（含 `UnknownMapPoint`）
  - `RoomTypeRngKeys`：只在问号类型 roll 前恢复的随机流

### 4.3 序列

- `CardSequence`
  - `Entries`：卡牌奖励组
  - `Assignments`：房间键 -> 序列下标
  - `Next`：下一次可取的下标
- `PotionSequence`
  - 与卡牌序列相同，但项可以为 null
- `RngNodeSequence`
  - 按普通/精英/Boss/商店/宝箱分类的节点随机数序列
- `UnknownRoomSequence`
  - 问号节点房间类型序列（`UnknownRoomEntry`：幕、楼层、房间类型）
  - 按访问顺序消费，保证第 x 个问号对应原局第 x 个
  - 消费时按当前规则过滤非法类型：不合法项永久跳过并记录 `unknown_room_type_skip`
- `EventRewardRecord`
  - 按事件 ID + 选项键匹配
- `RelicRewardRecord`
  - 按遗物 ID 匹配
  - `CardGroups` / `PotionSlots` 是**队列**：可重复触发的遗物（小邮箱、捕梦网）每次触发消费下一项
- `RelicRewardTrigger`（详细记录中）
  - 单个节点上某遗物直接给出的奖励（`RelicId` + 卡牌组 + 药水槽）

### 4.4 复盘计划

`ReviewPlan` 是对局启动时使用的完整计划，包含：

- 模式：`VanillaRewards` / `DetailedRandom`
- 种子、角色、进阶、模式、自定义标记
- 来源游戏版本 `BuildId` 与 Mod 版本 `ModVersion`（用于复盘日志和版本排查）
- 幕列表
- 修正项 JSON
- 卡牌序列
- 药水序列
- 事件奖励表
- 遗物奖励表
- 详细随机数序列
- 事件/遗物随机数节点
- 序列分配进度

`ReviewRunState` 是写入 RunSavedData 的外层对象：

```csharp
public sealed class ReviewRunState
{
    public bool Active { get; set; }
    public ReviewPlan Plan { get; set; }
    public bool Completed { get; set; }
}
```

---

## 5. 数据流

### 5.1 从历史记录启动复盘

```text
历史记录页面 / 设置页 / 控制台
        │
        ▼
HistoryPicker / ImportDialog / SeedReviewConsoleCmd
        │
        ▼
ReviewStarter.StartFromHistory
        │
        ├── RecordStore.FindForHistory
        ├── ReviewVersionGate.IsOutdated → VersionWarningDialog（随机数覆写且版本不同）
        ├── PlanBuilder.FromHistory
        ├── ReviewLog.Start
        └── ReviewRuntime.Pending(plan)
        │
        ▼
NGame.StartNewSingleplayerRun(...)
        │
        ▼
RunManager.SetUpNewSingleplayer
        │
        ▼
RunManager.InitializeNewRun Postfix
        │
        ├── ReviewRuntime.Activate(run)
        └── RunRecorder.Start(run)（复盘对局同样记录）
```

### 5.2 奖励序列覆写模式

```text
进入房间
  │
  ▼
RewardsSet.WithRewardsFromRoom
  │
  ├── PotionPresence：按序列决定是否加入/移除药水奖励
  │
  ▼
CardReward.Populate
  │
  └── ApplyCardReward：用序列中的基础卡牌替换 _cards
        │
        ├── 按当前 Populate() 结果决定保留/去除遗物追加牌
        └── 必要时重新执行遗物卡牌修饰钩子

PotionReward.Populate
  │
  └── ApplyPotionReward：替换 Potion

MerchantInventory.Setup
  │
  └── ApplyMerchant：替换商店卡牌/药水
```

### 5.3 随机数覆写模式

```text
RunManager.EnterMapPointInternal
  │
  └── UnknownMapPointOdds.Roll
        ├── 有可用录制类型：按当前 Hook/权重/黑名单过滤后，取 UnknownRooms 下一项，Postfix 覆写 RoomType
        ├── 录制类型被规则禁止：记录 unknown_room_type_skip 并顺延
        └── 没有可用类型：Prefix 用 SequenceEndRng 恢复 UnknownMapPoint 流后自然 roll

RunManager.EnterRoomInternal Prefix
  │
  ├── 战斗/精英/Boss/商店/宝箱：取对应 RngNodeSequence 首项
  ├── 事件：按事件 ID 取 EventRngNodes
  ├── 取不到节点（序列耗尽 / 原记录没有该事件 / 休息处等）
  │     └── ApplySequenceEnd：用 SequenceEndRng 覆写随机数，并标记 SequenceEndActive
  └── 取到节点：清空 SequenceEndActive，恢复 PlayerRng / RunRng / PlayerOdds
        │
        ▼
房间内容自然生成

RunManager.RoomExited
  │
  └── OnRoomExit：SequenceEndActive 为真时，把当前随机数并入检查点
        （逐流只前进不回退；在下一个房间进入覆写之前完成，形成首尾相接的检查点）

任意录制节点恢复之前（事件 / 战斗 / 商店 / 遗物）
  │
  └── RememberSequenceEndBeforeReplay：房间正在使用检查点时，先把倒回前的状态
        写回检查点并停止本房间的回填（日志 sequence_end_hold）

RelicCmd.Obtain Prefix
  │
  └── 按遗物 ID 取 RelicRngNodes 并恢复随机数；
      遗物如果有记录的直接奖励序列，同时激活奖励覆写
```

> 随机数覆写依赖录制时的随机状态。若被复盘的对局本身是“奖励序列覆写”复盘，
> 其奖励可能并非当时随机数自然生成的结果；因此详细记录会保存 `IsReview` /
> `ReviewMode`，再次复盘时强制沿用原复盘方式，而不是改换模式。

> 恢复快照只是把随机流放回原局的某个位置，之后奖励生成会照常向后消费，因此
> 随机流会“路过”原局后续节点。检查点 `SequenceEndRng` 以录制对局最后一个节点
> 为基准、每条流各抽取 64 次，专门用于“没有录制数据”的房间：进入时覆写、
> 离开时回填（逐流只前进不回退），未覆写节点之间因此首尾相接，不会复现原局
> 尾部奖励，也不会因为反复从同一起点生成而重复。房间内部如果又发生了录制节点
> 恢复（典型是宝箱/精英遗物的 `ApplyForRelic`），会在倒回前先用
> `sequence_end_hold` 把状态写回检查点，避免把倒回后的状态带回链上。日志中的
> `sequence_end` / `sequence_end_hold` / `sequence_end_capture` 记录了每次覆写、
> 保留和回填的 counter。

> 遗物直接奖励（古代遗物、星系仪、小邮箱、捕梦网等）在两种模式下都优先使用
> 奖励序列：`DetailedNodeRecord.RelicTriggers` 记录每个节点上某遗物给出的卡牌/
> 药水，`PlanBuilder.PopulateRelicTriggers` 汇总成 `ReviewPlan.Relics`（可重复
> 触发的遗物按顺序排队）。随机数覆写模式下只覆写“被标记来源”的遗物奖励，
> 房间自身的奖励仍然交给随机数。

#### 5.3.1 可选事件战斗

```text
记录（RunRecorder.EnterRoom / 奖励 Populate）
  │
  ├── 事件节点：EventRngNodes + 事件选项
  └── CombatRoom.ParentEventId != null 的战斗节点
        ├── IsOptionalEventCombat + OptionalEventOptionKey
        ├── RegularRewardsCancelled = !Encounter.ShouldGiveRewards
        ├── 常规奖励：CardRewards / PotionRewards
        └── 额外奖励：EventOptions 中的卡牌 / 药水 / 遗物

计划（PlanBuilder）
  │
  ├── 常规 RNG / 卡牌 / 药水序列：保留可选战斗标记；无常规奖励的可选战斗不占位
  └── 事件奖励表：HasOptionalCombat + 实际战斗选项 + 额外奖励

复盘（DetailedRandom）
  │
  ├── 未进入事件战斗：常规战斗序列不前进
  ├── 当前为可选事件战斗，或当前 RNG 节点来自可选事件战斗
  │     └── 战斗结束后按常规卡牌 / 药水序列覆写
  ├── 可选战斗无常规奖励：不消费常规 RNG / 奖励序列
  └── 额外奖励：仅在“事件 + 当前选项 + 原局进入战斗”一致时覆写
```

- 常规覆写按 `RngNode.CardSequenceIndex` / `PotionSequenceIndex` 对齐当前 RNG 节点，并加房间内奖励组序号；不能再用 RNG 与奖励各自独立的 `Next`，否则会重复上一场奖励。旧计划缺少索引时回退到 RNG 节点序号。
- 先进入可选战斗再 SL 时，直接恢复原版存档里的 RNG 与常规奖励分配；最后一次原版存档之后的内存进度不会写回旧存档，因此不再使用 `RollbackOptionalEventCombat` / `ReleaseAt` 做事后回滚。改选不战斗时该节点自然留给下一场，反复读取已完成战斗的奖励也始终使用同一分配。
- 旧记录没有来源字段时，`PlanBuilder.IsOptionalEventCombat` 通过同幕同层、同地图点类型的事件与战斗节点推导；旧版训练假人通过模型 `ShouldGiveRewards` 排除。普通可选战斗的旧节点 `RelicRewards` 作为额外遗物回退，旧卡牌/药水不做这种混合来源猜测。
- `CombatRoom.ExtraRewards` 按奖励实例识别；训练假人战斗结束返回事件后产生的额外奖励，通过同一地图点的双房间历史识别。
- 额外遗物在 `RelicReward.Populate` 时记录最终模型与来源，`RelicCmd.Obtain` 再写入对应事件选项；特殊卡牌只记录事件额外来源，不混入普通战斗特殊奖励。

### 5.4 自动记录

正常对局和复盘对局使用同一套记录器：

```text
InitializeNewRun / InitializeSavedRun
  │
  └── RunRecorder.Start / Resume

EnterRoomInternal Prefix
  │
  ├── 复盘对局：RngOverrides.ApplyForRoom + ReviewLog.Floor
  └── RunRecorder.EnterRoom：快照随机数、卡牌、遗物

CardReward.Populate / PotionReward.Populate / RelicCmd.Obtain
  │
  └── 记录奖励（复盘对局在覆写之后记录最终结果）

MerchantInventory.Setup
  │
  └── 记录商店库存

EventOption.Chosen
  │
  └── 记录事件选项

EventSynchronizer.BeginEvent Postfix
  │
  └── RunRecorder.EnterEvent：记录事件创建后的可见选项

RunManager.ToSave Prefix
  │
  └── ReviewRuntime.CaptureForSave：以原版存档边界附着当前复盘进度

RunSaveManager.SaveRun Postfix
  │
  ├── ReviewLog.SaveRun：复盘日志（仅当前 RunState 所有者）
  └── RunRecorder.OnSave：写磁盘（跳过读档早期的旧内存记录）

CreateRunHistoryEntry Postfix
  │
  ├── RunRecorder.Finish：完成记录（主菜单放弃时从磁盘兜底）
  ├── ReviewLog.Finish：写 run-end.json
  └── ReviewRuntime.Finish：清理复盘状态
```

---

## 6. 存读档与序列状态

### 6.1 复盘状态

通过：

```csharp
RitsuLibFramework.GetRunSavedDataStore("SeedReview")
    .Register<ReviewRunState>("review", ...)
```

写入对局存档。SeedReview 在 `RunManager.ToSave` Prefix 调用 `CaptureForSave` 附着当前内存状态，RitsuLib 随后在 `ToSave` Postfix 捕获，并在 `RunState.FromSerializable` 后恢复。覆写发生时不再实时持久化；`IncrementNumReloads` 也不再把上一对局的 `Active` 写入新 `RunState`。

### 6.2 序列分配键

为避免读档后重复消费序列，所有奖励使用“分配键”定位：

- 卡牌：`{roomKey}:card:{ordinal}`
- 药水：`{roomKey}:potion:{ordinal}`
- 商店初始库存：`{roomKey}`（按访问顺序取 `Merchants`）
- 商店补货：`{roomKey}:restock:{kind}:{entryId}:{ordinal}`
- 旧版商店卡牌/药水：`{roomKey}:shop_card:{i}` / `{roomKey}:shop_potion:{i}`
- 节点随机数：`{roomKey}`
- 问号类型：`unknown:{actIndex}:{upcomingFloor}`

其中 `roomKey` 包含幕、总楼层、地图点类型、房间类型和模型 ID。

同一个分配键再次出现时，直接返回已分配的序列项，不再推进 `Next`。

---

## 7. 日志结构

新日志目录为 `logs/yyyyMMdd-HHmmss_<Seed>_<CreatedAt>`；种子段会替换非法字符并截断到 20 字符，完整种子仍在 JSON 中。旧目录 `logs/<StartTime>_<Unix>` 继续支持枚举、导出和记录匹配。

### 7.1 `review-start.json`

- `plan`：完整复盘计划
- `history`：原版历史记录 JSON
- `source_json`：导入时的原始 JSON

### 7.2 `review-record.json`

- `record_id`：本次复盘对局自身详细记录的不可变 ID，由 `RunRecorder.Start` / `Resume` 关联。
- 自动记录关闭或旧版日志可能没有此文件；日志选择器仍通过 `plan` 显示这些日志。

### 7.3 `save-XXX.json`

- 存档序号、时间、种子、幕、楼层
- 当前房间类型和模型
- 奖励相关随机数快照
- 完整玩家 RNG / Run RNG / Odds
- 当前卡牌、遗物、药水
- 各奖励序列进度
- 已发生的覆写记录（含 `Details` 结构化上下文，如卡牌基础/附加候选数量）

### 7.4 `floors.jsonl`

每个房间一行：

- 幕、楼层
- 地图点类型
- 房间类型与模型
- 随机数快照
- 当前卡牌和遗物

---

## 8. 扩展点

### 新增一个会直接给卡牌/药水的遗物

1. 在 `DirectRewardRelics` 的对应集合里加入遗物 ID（`OffersRewards` / `Repeated` / `UponPickup`）。
2. 确认遗物通过 `RelicCmd.Obtain` 获得；如果它用 `RewardsCmd.OfferCustom` 发放奖励，记录和覆写会自动生效。
3. 可重复触发的遗物需要能被来源标记：要么走 `OfferCustom`，要么像休息处遗物一样在对应 Hook 里用 `RelicRewardSource.Tag` 标记新增的奖励实例。
4. 如果遗物走特殊界面而不是 `CardReward` / `PotionReward`，需要额外补丁。

### 新增需要记录的随机流

1. 在 `RewardRngPolicy` 增加 `PlayerRngType` 或 `RunRngType`。
2. 确认该随机流不影响战斗内随机性。
3. 确认 `RngSnapshot.Capture` 和 `RngOverrides.Apply` 都会自动包含。
4. 如果该随机流在进入房间之前就已经被消费（类似 `UnknownMapPoint`），不要加进 `RunRngKeys`；改为在消费点之前单独恢复，并加入 `SnapshotRunRngKeys` 以进入序列结束检查点。

### 新增日志字段

1. 在 `ReviewLog.SaveRun` / `Floor` 的匿名对象中加入字段。
2. 保持字段名稳定，方便后续分析脚本。

### 新增奖励来源

1. 找到该来源最终生成 `CardReward` / `PotionReward` 的位置。
2. 如果是标准奖励，通常已经通过现有补丁覆盖。
3. 如果是自定义 `Reward` 子类，需要新增 Postfix 并复用 `RewardOverrides` 的序列选择逻辑。

---

## 9. 已知限制

- 原版历史记录会保存卡牌奖励的完整候选（含未选择项），但不会保存每张候选的来源；遗物追加牌只能结合数量、类型和 `was_picked` 推断。
- 原版历史记录没有未选择事件选项信息；原版商店可以用“剩余商品 + 已购买商品”重建初始货架，但一旦原局持有「送货员」或「星系仪」，补货/额外卡牌奖励会与商店记录混合，因此这些商店及之后的商店不覆写。
- 原版历史重建只能恢复商品集合，无法完全恢复被购买卡牌原来所在的槽位。
- 详细记录保存商店初始卡牌、药水、遗物库存，以及送货员补货和星系仪卡牌奖励。
- 旧版详细记录没有商店遗物库存、送货员补货和星系仪奖励字段，需要重新记录。
- 事件未选择选项的奖励无法在不重新生成的情况下观测。
- 水晶球占卜事件按要求不覆写。
- 随机数覆写模式下，计划节点按“类别顺序”消费：跨幕仍会消费前一幕剩余的快照，此时稀有度 odds 也按快照恢复。
- 计划节点耗尽或遇到原记录之外的事件/休息处后，随机数改为使用“序列结束随机数”检查点（`sequence_end`），离开该房间时回填（`sequence_end_capture`），后续奖励不再复现原局尾部节点。
- 检查点会覆写白名单里的所有随机流，未覆写房间之后的非奖励内容按检查点推进，可能与种子自然推进不同。
- 详细记录的自动恢复依赖同一 Mod 组合和游戏版本。
