# 问题修复记录

本文按时间记录已定位并修复的问题、根因分析和修复方案，便于后续回归与排查。
定位方法见 [问题定位手册](troubleshooting.md)，可复用经验见 [开发经验](development-experience.md)。

---

## 2026-12-08 随机数覆写模式下连续问号节点全部变成战斗

### 现象

- 使用「随机数覆写」模式复盘时，连续进入多个问号节点，全部判定为战斗房间；被复盘的原始对局中这些问号节点是事件。
- 问题日志：`1796730639_1ZQG6S6BVHFN_1796732739`；原局（`1796730639...bf5bdf...`）1 层 4 楼问号节点为 `EVENT.WUPPY_IN_TROUBLE`，复盘对局 4/5/6 楼问号节点依次变成 `SLUDGE_SPINNER_WEAK`、`CORPSE_SLUGS_NORMAL`、`SEAPUNK_NORMAL`。

### 根因

- 问号节点的房间类型在 `RunManager.EnterMapPointInternal` 中、`EnterRoomInternal` 之前由 `RunRng.UnknownMapPoint` 判定（`UnknownMapPointOdds.Roll`）。
- 本 Mod 的随机数快照在 `EnterRoomInternal` Prefix 记录，即**判定之后**的状态；`RngOverrides` 又把 `UnknownMapPoint` 列入白名单，在每个房间入口恢复。
- 复盘时玩家走了与原局不同的路线：3 楼在原局是商店，复盘时选了战斗节点。战斗节点不在原局序列中，于是按顺序消费到了原局 5 楼的快照（`UnknownMapPoint` 仍停在判定后的 `counter=1` 状态）。
- 之后每个战斗房间都恢复同一个 `UnknownMapPoint` 状态，问号节点用同一状态反复掷出同一个随机数；该随机数刚好落在怪物区间，于是一连串问号节点全部变成战斗。

### 修复

- `RewardRngPolicy.RunRngKeys` 移除 `RunRngType.UnknownMapPoint`，不再记录/恢复问号节点房间类型随机流（其唯一消费者就是房间类型判定，与奖励无关）。
- `RngOverrides.Apply` 按白名单过滤快照中的随机流，旧记录里已经保存的 `UnknownMapPoint` 也不会被恢复。
- 问号节点的房间类型恢复为由当前随机数与进度自然判定；路线与原局一致时结果仍与原局相同，路线变化时则可能不同，但不会再被反复倒回同一个随机数。

### 验证要点

1. 用包含 `UnknownMapPoint` 快照的旧详细记录开始随机数覆写复盘，`floors.jsonl` / `save-XXX.json` 中不再出现 `UnknownMapPoint` 的恢复。
2. 复盘时走与原局不同的路线，进入问号节点应正常出现事件/商店/宝箱等，不再连续判定为战斗。
3. 按原局路线复盘时，问号节点结果与 `review-start.json` 中记录一致。
4. 奖励（卡牌/药水/商店/遗物）仍与原局一致，`godot.log` 无 SeedReview 异常。

---

## 2026-12-08 主菜单快捷入口、历史记录分页/导出与列表布局

### 现象

- 主菜单只能通过 RitsuLib 设置图标进入种子复盘页面，缺少直接入口。
- 详细记录列表把整条描述塞进一个 `Button`，文本过长时按钮最小宽度撑大整行，右侧「复盘 / 导出 / 删除」被挤出窗口。
- 原版历史记录选择列表没有分页，记录较多时会一次性创建大量 UI 节点造成卡顿；每条记录也不能单独导出分享。

### 根因

- `Button.Text` 的最小宽度等于完整文本宽度，`HBoxContainer` 会优先满足子节点最小宽度，超出窗口后不会自动换行或压缩。
- `HistoryPicker` 一次性为所有历史记录创建行；同时历史目录只按 `StartTime` 排序读取，没有分页。
- 历史记录导出入口只存在于日志/详细记录，没有暴露原始 `.run` 内容。

### 修复

- 新增 `MainMenuReviewButton`：在 RitsuLib 主菜单图标下方添加「复盘」按钮，按 RitsuLib 图标位置动态对齐；点击调用 `ModSettingsNavigator.RequestOpenByIds("SeedReview", ...)` 打开本 Mod 设置页。
- `WindowKit` 新增 `AddInfoBlock` 与 `AddActionButton`：
  - 信息块使用自动换行的 `Label` + `PanelContainer`，最小宽度很小，长文本自动换行。
  - 操作按钮固定宽度并保持 `ShrinkEnd`，不会被挤出窗口。
- `RecordPicker` 改用上述信息块；`HistoryPicker` 每行改为信息块 + 「复盘」+「导出」。
- `HistoryPicker` 每页 30 条：
  - 利用游戏历史文件名即 `StartTime` 的特点，只解析当前页的记录。
  - 添加「上一页 / 下一页」和页码/总数提示。
- `RecordPicker` 同样每页 30 条，记录列表只在内存中加载一次，翻页只重建当前页的行。
- `ExportDialogs.ExportHistory` 把历史记录原始 JSON 原样写出为 `.run`/`.json`，可被现有导入流程识别。
- 导出文件选择框遮挡修复：Godot 的嵌入式 `Window` 总是绘制在所有 `CanvasLayer` 之上，而 `RitsuFileDialog` 挂在普通 `CanvasLayer`，因此列表 `Window` 会盖住文件选择框。导出前隐藏列表窗口，文件框确认/取消/异常时再恢复。

### 验证要点

1. 主菜单 RitsuLib 图标下方出现「复盘」按钮，位置为 RitsuLib 组 `offsetBottom + 8`；点击打开 `SeedReview` 设置页。
2. 详细记录列表信息较长时高度自动增加，右侧「复盘 / 导出 / 删除」始终在 940px 窗口内可见。
3. 历史记录列表显示 `第 1 / 16 页（共 467 条）` 一类分页信息；上一页/下一页可正常切换。
4. 详细记录列表显示 `第 1 / 1 页（共 2 条）` 一类分页信息；记录超过 30 条时可正常翻页，删除后页码自动收敛。
5. 历史记录每条都有「导出」按钮；导出文件内容与 `saves/history/*.run` 原始内容一致。
6. 点击历史记录或详细记录的「导出」时，列表窗口隐藏，文件选择框完整显示在最上层；按 Esc 取消后列表窗口恢复。
7. 关闭窗口或切换存档后不残留额外节点，`godot.log` 无 SeedReview 异常。

---

## 2026-12-08 奖励序列覆写模式下商店商品从第三个商店开始不一致

### 现象

- 从历史记录以「奖励序列覆写」模式复盘时，前两个商店商品正常，第三个商店开始卡牌/药水库存与地图上的原局不同。
- 问题日志：`1796555409_USV87GY1FA2Q_1796664080`；原局在第二个商店前已获得「送货员」（`THE_COURIER`）。

### 根因

- `THE_COURIER` 在每次购买后调用 `MerchantEntry.RestockAfterPurchase`，用 `PlayerRng.Shops` 重新生成该格商品。
- 「奖励序列覆写」模式不会恢复随机数，因此复盘时购买的物品/顺序与原局不完全相同，送货员触发的补货次数和消耗的随机数也会不同。
- 商店随机流从第二个商店后开始偏移，第三个商店的初始商品自然生成结果就与原局完全不一致。
- 原版历史中的商店节点同时混有“剩余商品”和“已购买商品”，而 `ORRERY`（星系仪）购买时产生的卡牌奖励也会写入同一节点；`THE_COURIER` 补货后则无法再区分初始货架与补货商品。
- 详细记录虽然通过 `MerchantInventory.Setup` 保存了商店初始库存，但 `PlanBuilder` 没有把它写入计划；送货员补货和星系仪奖励也没有独立记录。

### 修复

- `ReviewPlan` 新增按商店访问顺序消费的 `Merchants`（含 `MerchantAssignments` / `NextMerchant`）：
  - 原版历史在未持有送货员/星系仪的商店，用“剩余商品（`was_picked=false`）+ 购买记录”重建初始卡牌、药水、遗物。
  - 持有送货员/星系仪之后（以及购买星系仪的当次商店），写入 `Skip=true` 的占位记录；复盘时消费占位但完全不覆写该商店。
  - 复盘路线与原局不同时，按“第几个商店”对齐，而不是按楼层对齐。
- `MerchantRewardRecord` 增加 `Relics`、`Restocks`、`Skip`：
  - 详细记录在 `MerchantInventory.Setup` 保存角色卡、无色卡、药水、遗物初始库存。
  - 送货员每次补货记录 `MerchantRestockRecord`（槽位 `EntryId` + 该槽位第几次补货 + 新商品）。
  - 复盘时按槽位和补货序号覆写补货结果；购买顺序不同也能对到同一格。
- 星系仪奖励：
  - 详细记录中它产生的 5 次卡牌奖励保存在商店节点的 `CardRewards`，与 `Merchant` 初始库存分开。
  - `PlanBuilder` 在发现节点 `RelicRewards` 含 `ORRERY` 时，把这些卡牌奖励放入 `ORRERY` 遗物奖励表；复盘购买星系仪后按记录覆写其卡牌奖励。
- 覆写卡牌/药水/遗物后调用 `CalcCost()`，价格按覆写后的稀有度重新计算，并通过保存/恢复 `PlayerRng.Shops` 快照避免价格随机数影响后续商店。
- 旧计划没有 `Merchants` 时保留原历史购买序列兼容逻辑。

### 验证要点

1. 未持有送货员/星系仪的原版历史商店：复盘时初始卡牌 7 张、药水 3 瓶、遗物 3 个与原局一致。
2. 持有送货员/星系仪之后的原版历史商店：复盘不覆写，商品按当前随机数自然生成；README 已标注该限制。
3. 详细记录商店：初始货架与记录一致；购买后的送货员补货按槽位复现。
4. 购买星系仪后，其 5 次卡牌奖励与记录一致，且不会污染商店初始库存。
5. `review-start.json` 的 `plan.Merchants` 包含每个商店的 `Act` / `Floor` / `Skip` / `Cards` / `Potions` / `Relics` / `Restocks`。
6. `save-XXX.json` 的 `overrides` 中出现 `shop_card` / `shop_potion` / `shop_relic`（补货为 `shop_restock_*`）。

---

## 2026-12-08 再次复盘“复盘对局”时奖励不一致；记录浏览缺少模式与单条导出

### 现象

- 从 RitsuLib 设置页使用「本 Mod 对局记录」再次复盘一局对局时，战斗卡牌奖励与药水奖励和该对局不同。
- 示例：被复盘的对局 1 幕 2 层卡牌为 `BACKSTAB / DEFLECT / BOUNCING_FLASK`、药水为 `DEXTERITY_POTION`，再次复盘生成的是 `BACKFLIP / SKEWER / PRECISE_CUT`、`FORTIFIER`。
- 记录浏览器列表不显示游戏模式；每条记录只能复盘/删除，不能单独导出。

### 根因

- 被复盘的那局对局实际上也是一个复盘对局，而且使用「奖励序列覆写」（`VanillaRewards`）生成奖励。
- 详细记录只保存了运行结果，没有记录“本局是否复盘对局”以及“使用了哪种复盘方式”。
- `PlanBuilder.FromDetailedRecord` 对所有详细记录一律生成 `DetailedRandom` 计划，因此再次复盘时会从「奖励序列覆写」切换成「随机数覆写」。
- 原对局的卡牌/药水是覆写结果，不一定与当时随机数自然生成的结果一致；再按随机数自然生成自然会出现偏差。
- 另外，`FromDetailedRecord` 只写 RNG 快照，不写卡牌/药水序列，导致即使强制回 `VanillaRewards` 也没有可用的奖励表。

### 修复

- `DetailedRunRecord` 新增 `IsReview`、`ReviewMode`：
  - `RunRecorder.Start` 在启动对局时记录本局是否为复盘对局及复盘方式。
  - `RunRecorder.Resume` 对旧记录做防御性补写。
- `PlanBuilder` 选择模式时优先使用记录中的复盘方式：
  - 普通对局仍使用 `DetailedRandom`。
  - 复盘对局再次复盘时强制使用相同模式（`VanillaRewards` 或 `DetailedRandom`）。
- `PlanBuilder.PopulateRecordedRewards` 在 `VanillaRewards` 计划中从详细记录补齐战斗卡牌/药水序列与事件奖励表，保证“奖励序列覆写”再次复盘有数据可用。
- `RunRecorder.CardReward` 写入记录时按 `CardReward.OptionCount` 把基础候选与遗物追加候选拆到 `Cards` / `AddedCards`，后续复盘可按当前遗物状态正确去留。
- 记录浏览器：
  - 列表显示游戏模式（标准/每日/恐惧/速攻）、「自定义」标记，以及该记录是否为复盘对局及其复盘方式。
  - 每条记录新增「导出」按钮，通过保存文件对话框导出单条 JSON 到指定位置（默认 `SeedReview/exports`）。

### 验证要点

1. 以 `VanillaRewards` 完成一局复盘后，再次复盘该局记录时应自动继续使用 `VanillaRewards`，1 幕 2 层仍为 `BACKSTAB / DEFLECT / BOUNCING_FLASK` + `DEXTERITY_POTION`。
2. `review-start.json` 的 `plan.Mode` 与被复盘记录相同；`CardSequences` / `PotionSequences` 在 `VanillaRewards` 下不再为空。
3. `save-XXX.json` 的 `overrides` 中有 `card_reward` / `potion_reward` / `potion_presence`。
4. 普通对局再次复盘仍使用 `DetailedRandom`。
5. 记录浏览器能看到模式、复盘方式，单条导出得到可被「导入记录复盘」重新导入的 JSON。

### 已知限制

- 旧版本写出的详细记录没有 `IsReview` / `ReviewMode`，无法自动判断来源方式；需要重新产生记录才能获得正确行为。
- 商店奖励未纳入这次详细记录回放，仍保持原有处理方式。

---

## 2026-12-08 启动复盘时 IndexOutOfRange（EventRoom.LocalMutableEvent）

### 现象

- 启动复盘对局时报错：
  `复盘对局启动失败：Index was out of range. Must be non-negative and less than the size of the collection. (Parameter 'index')`
- 通常发生在开局第一个房间为先古事件（如涅奥）时，复盘对局无法继续。

### 根因

- 为了让复盘对局也生成详细记录，`RunRecorder.EnterRoom` 开始参与复盘对局的记录。
- `EnterRoom` 在 `RunManager.EnterRoomInternal` 的 Prefix 执行，此时房间还没有调用 `EventRoom.EnterInternal`，`EventSynchronizer.BeginEvent` 尚未创建 mutable 事件，`_events` 列表为空。
- `RunRecorder.EnterRoom` 访问 `EventRoom.LocalMutableEvent`，其内部调用 `GetEventForPlayer` → `_events[playerSlotIndex]`，于是抛出 `ArgumentOutOfRangeException`。
- 普通对局如果第一个房间也是事件，同样会触发；只是之前没有在复盘启动路径上暴露出来。

### 修复

- `RunRecorder.EnterRoom` 不再访问 `LocalMutableEvent`，只记录事件 ID 和事件 RNG 快照。
- 新增 `RunRecorder.EnterEvent(EventModel)`，在 `EventSynchronizer.BeginEvent` Postfix 中记录当前可见事件选项。
- 新增 `EventBeginPatch`，并用 `try/catch` 包裹，避免记录失败中断对局。
- `EventOption.Chosen` 仍然记录实际选择，未选择选项由 `BeginEvent` 记录。

### 验证要点

1. 从历史或详细记录启动一局复盘，第一个房间为先古事件时不再报 `IndexOutOfRange`。
2. 复盘日志与详细记录中能看到 `EVENT.NEOW` 节点及三个初始选项。
3. 选择事件选项后，`EventOptions` 中对应项 `WasChosen = true`。
4. 普通对局第一个房间为事件时同样不报错。
5. 事件 RNG 节点仍正常写入详细记录，供随机数覆写模式再次复盘。

---

## 2026-12-07 主菜单放弃对局不写记录 / 复盘对局无法再次复盘

### 现象

- 对局进行中退回主菜单，再选择「放弃」后，本 Mod 的详细对局记录没有收尾，记录永远停留在「进行中」。
- 复盘对局本身不会生成详细记录，因此历史记录页面虽然能看到该复盘对局，却只能退回奖励序列覆写模式，无法基于该对局再次使用随机数覆写复盘。
- 若一局复盘对局从主菜单放弃，内存中的复盘状态也没有被清理，之后新开的普通对局可能被误判为仍在复盘。

### 根因

- `RunHistoryUtilities.CreateRunHistoryEntry` 的 Postfix 直接从 `RunManager.Instance.DebugOnlyGetState()` 取 `RunState`，取不到就 `return`。主菜单「放弃」读取的是磁盘上的 `SerializableRun`，此时 `RunManager.State` 已经为 `null`，所以 `RunRecorder.Finish`、`ReviewLog.SaveRun` 和 `ReviewRuntime.Finish` 全部被跳过。
- `RunRecorder.Recording` 显式排除 `ReviewRuntime.IsActive`，`Start` / `Resume` 也直接跳过复盘对局；奖励、商店、事件、遗物补丁在复盘状态下只执行覆写，不执行记录。
- 进程重启后再从主菜单放弃时，内存中已经没有 `RunRecorder.Current`，只靠内存对象无法收尾磁盘上的未完成记录。

### 修复

- `CreateRunHistoryPatch` 不再要求存活的 `RunState`：
  - 始终调用 `RunRecorder.Finish(SerializableRun, ...)`。
  - `RunRecorder` 优先使用内存中的 `Current`；没有时通过 `RecordStore.FindOpen(seed, startTime)` 从磁盘找回最后一次自动存档写入的未完成记录并标记完成。
  - 有 `RunState` 时继续写最终复盘日志；无论是否有 `RunState`，都调用 `ReviewLog.Finish` 写入 `run-end.json`，并调用 `ReviewRuntime.Finish()` 清理复盘状态。
- 允许复盘对局参与自动记录：
  - `RunRecorder.Recording` 只看 `Current != null`，`Start` / `Resume` 不再因 `ReviewRuntime.IsActive` 提前返回。
  - `EnterRoomInternal`、`EventOption.Chosen`、`RelicCmd.Obtain` 在复盘状态下也会记录。
  - 卡牌、药水、商店补丁先执行覆写，再记录覆写后的最终结果，保证再次复盘时复现的是这次复盘对局本身。
- `RecordStore.FindOpen(seed, startTime)` 要求种子和开始时间都匹配，避免误收尾同种子的其他对局。

### 验证要点

1. 正常开局并产生至少一次自动存档，退回主菜单后选择「放弃」，`SeedReview/records` 中对应记录应变为「已结束」。
2. 放弃前重启游戏，再从主菜单放弃同一局，记录仍能按种子+开始时间正确收尾。
3. 开始一局复盘，完成若干房间后结束或从主菜单放弃，应生成一条新的详细记录；在历史记录页对该复盘对局再次点击「复盘此局」时，应使用随机数覆写模式。
4. 复盘对局从主菜单放弃后直接开一局普通对局，不应再触发旧复盘计划的奖励覆写。
5. 复盘对局在同一进程内结束或从主菜单放弃时，复盘日志目录应出现 `run-end.json`，其中包含 `victory` / `abandoned` / `seed` / `floor`。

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
