# 问题修复记录

本文按时间记录已定位并修复的问题、根因分析和修复方案，便于后续回归与排查。
定位方法见 [问题定位手册](troubleshooting.md)，可复用经验见 [开发经验](development-experience.md)。

---

## 2026-12-28 历史复盘日志可选择导出并与详细记录联动清理

### 现象

- 设置页只能导出最近一份复盘日志，无法选择历史对局，也不能单独删除日志。
- 删除复盘对局的详细记录后，对应日志仍永久保留；日志目录只有时间/哈希样式标识，不便辨认种子和开始时间。

### 修复

- 新增 `LogPicker`：沿用详细记录窗口的「全部 / 存档 1·2·3 / 未指定存档」分类和 30 条分页，仅枚举实际存在的日志，每条提供「导出 / 删除」。
- `ReviewLog.Start` 将目录改为 `yyyyMMdd-HHmmss_<清理并截断的种子>_<CreatedAt>`；`RunRecorder` 创建复盘记录后写入 `review-record.json`，用不可变记录 ID 关联日志。
- 旧日志没有记录 ID 时，按计划种子、角色和 `CreatedAt` 匹配仍存在的详细记录；没有对应记录的日志仍可导出，归入「未指定存档」。
- `RecordStore.Delete` / `DeleteAll` 同步调用日志清理；直接删除当前仍在写入的日志时同时停止后续写入，避免目录被重新创建。
- 设置页文件目录选择框沿用记录导出的窗口隐藏/恢复逻辑；控制台 `seedreview export` 同样打开历史日志窗口，不再绕过选择直接导出最近日志。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误），DLL 与说明文档已复制到游戏 Mod 目录。
- 用现有存储离线校验旧日志匹配：14 份日志中 11 份匹配到仍存在的详细记录并归入存档 1；其余 3 份没有对应记录，归入「未指定存档」，不会从列表消失。

---

## 2026-12-28 可选事件战斗奖励界面反复 SL 时奖励逐组变化

### 现象

- `DetailedRandom` 复盘中进入可选事件战斗，战斗结束后在奖励界面反复 SL，每次候选都会变成下一组。
- 问题包 `1798370892_1798423229`：同一第 3 层事件战斗依次被覆写为「切断 / 守墓人 / 玷污」→「玷污 / 重压 / 榨取」→「CAPTURE_SPIRIT / SNAP / DEFY」；自然奖励 RNG 每次都回到 `counter = 11`，说明变化来自复盘奖励进度而非原版随机流。

### 根因

- 原版读档的顺序是 `RunState.FromSerializable` 导入 RitsuLib 数据 → `IncrementNumReloads` 重存同一个 `SerializableRun` → `InitializeSavedRun`。
- 旧的 `RunSaveManager.SaveRun` Postfix 在 `IncrementNumReloads` 阶段调用 `ReviewRuntime.Persist(run)`，此时 `ReviewRuntime.Active` 仍属于上一个内存中的 `RunState`，于是把 SL 前已经生成的奖励分配覆盖到刚导入的新 `RunState`。
- 后续 `InitializeSavedRun` 读到的已经不是磁盘快照，而是上一份实时内存进度；同一房间的 `card:ordinal` 因而每次加一。此前的 `RollbackOptionalEventCombat` 只是在补偿这个错误的持久化时序，不能修正奖励界面反复 SL。

### 修复

- `ReviewRuntime` 记录当前 `RunState` 所有者；只有所属对局才能把内存进度附着到 RitsuLib，避免加载期间跨对局覆盖。
- 删除奖励/RNG 覆写后的实时 `Persist`：这些分配只推进当前内存状态。
- 新增 `RunManager.ToSave` Prefix，在原版真正构建存档快照时调用 `ReviewRuntime.CaptureForSave`；RitsuLib 随后在自身 `ToSave` Postfix 序列化该快照。最后一次原版存档之后的进度不会混入旧存档。
- `RunSaveManager.SaveRun` Postfix 不再写复盘状态；读档重存编号时，存档日志与详细记录也只接受当前 `RunState` 所有者的数据，防止旧的 `RunRecorder.Current` 污染待恢复记录。
- 删除 `RollbackOptionalEventCombat`、三个 `ReleaseAt` 及对应回滚路径。改选分支和反复 SL 都直接以原版存档中的分配为准，不再实时保存后逆向撤销。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误）。
- 在同一问题对局中进入「茂密的植被」可选战斗，首次候选「玷污 / 守墓人 / 死亡使者」，连续两次「保存并退出 → 继续对局」后均完全一致。
- 在实际 `Unknown` 地图点再次进入该可选战斗，首次候选「玷污 / 重压 / 榨取」，连续两次 SL 后仍完全一致；不再出现逐组后移。
- 检查第二次 SL 后的 `current_run.save`：磁盘仍保存战斗结束、奖励生成前的分配，没有把奖励界面里的新分配写回旧存档。
- `godot.log` 中每次均出现 `review state restored`，无 SeedReview 异常。

---

## 2026-12-28 事件战斗后 SL 改选不战斗时回滚可选战斗分配

> 历史记录：本节所述回滚方案已被上面的“原版存档边界”方案取代；不再保留 `RollbackOptionalEventCombat` / `ReleaseAt`。

### 现象

- 玩家先进入可选事件战斗，再 SL 回到事件并改选不进入战斗，后续普通战斗仍直接消费下一项 RNG，事件战斗节点被永久跳过。
- 问题日志 `1798370892_1798399448`：`1798399470` 进入事件战斗后 Monster RNG `Next = 2`，SL 重进事件并选择不战斗，后续普通战斗直接分配到第 2 项 `Monster@6`。

### 根因

- 事件战斗在 `EnterRoomInternal` 已写入 RNG 分配，并可能在战斗结束写入常规卡牌/药水分配。
- 游戏的战斗后存档可以让玩家重新回到事件选项，但复盘状态中的这些分配仍然保留；仅恢复事件 RNG 快照不会撤销序列游标。

### 修复

- `RngOverrides.RollbackOptionalEventCombat` 在重新进入有记录的事件时，撤销同幕同层可选战斗的 RNG 分配及对应常规奖励区间。
- `RngNodeSequence` / `CardSequence` / `PotionSequence` 新增 `ReleaseAt`，只删除指定索引的分配，并按剩余分配重建 `Next`，不会撤销此前的普通战斗。
- 玩家改选不战斗时，下一场战斗重新使用该可选事件战斗节点；再次选择战斗则重新分配同一节点。
- 恢复已完成战斗的房间栈基座时 `isRestoringRoomStackBase = true`，不会触发回滚；事件战斗后正常 Resume 也不经过此入口。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误）。
- 模拟普通战斗、可选战斗及其常规奖励均已分配后执行回滚：普通战斗分配保留，可选 RNG/卡牌/药水分配全部撤销。
- 回滚后下一场重新取得可选事件战斗节点和「切断」，诊断通过；临时代码已移除。

---

## 2026-12-28 可选事件战斗常规奖励按 RNG 节点索引对齐

### 现象

- 可选事件战斗的自然奖励正确，但新增常规奖励覆写把它替换成上一场普通战斗的奖励。
- 问题日志 `1798370892_1798398551`：第 3 层事件战斗自然结果为「切断 / 守墓人 / 玷污」，随后被错误覆写为「收割 / 吸引仇恨 / 重压」。

### 根因

- `RngOverrides` 已按当前节点取到 Monster RNG 第 1 项，但 `RewardOverrides` 仍从卡牌/药水序列 `Next = 0` 取第 0 项。
- 普通战斗在 `DetailedRandom` 下只恢复 RNG、不会消费常规奖励序列，因此奖励序列与 RNG 序列不能继续只按各自的 `Next` 独立推进。
- 简单使用 RNG 序号也不能兼容同一房间多组卡牌奖励，因为扁平化后奖励条目数可能多于 RNG 节点数。

### 修复

- `RngNode` 新增 `CardSequenceIndex` / `PotionSequenceIndex`，在 `PlanBuilder` 生成扁平化奖励表时记录该节点的奖励起始位置。
- `CardSequence` / `PotionSequence` 新增 `TakeAt`：按指定索引取奖励、将 `Next` 推进到至少 `index + 1`，相同分配键重复读取保持幂等。
- `DetailedRandom` 的常规覆写使用“当前 RNG 节点奖励起始索引 + 房间内奖励组序号”；旧计划缺少索引时回退到 RNG 节点序号。
- 白兽雕像仍可按原规则跳过空药水项，但不会回退到更早节点。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误）。
- 主菜单真实计划诊断确认第 2/3/6 层节点的卡牌起始索引依次为 0/1/2。
- 对第 3 层执行 `TakeAt(..., 1)` 返回「切断」而非上一场的「收割」；重复读取不推进 `Next`。
- 诊断代码已移除，最终 DLL 不包含诊断入口。

---

## 2026-12-28 可选事件战斗拆分常规/额外奖励并修复 SL 分支错位

### 现象

- 原局在「茂密的植被」等事件中进入可选战斗，复盘选择不进入时，后续战斗会落到该事件战斗的 RNG 节点；是否曾在事件内 SL，会改变后续发牌。
- 修复前按原记录 `1798370892_1798385031` 做无 SL 对照：直接选择「坚持跋涉」后，第 6 层错误出现原局事件战斗的「切断 / 守墓人 / 玷污」，而不是按统一规则同时覆写该场战斗的常规奖励。
- 事件附赠的药水、遗物、特殊卡牌没有独立的来源和选项记录；「伤痕累累的训练假人」这类没有常规奖励的事件战斗还会污染常规序列。

### 根因

- 详细记录只用同层节点隐式表示“事件 -> 战斗”，没有保存可选战斗标记和实际选项，无法在运行时可靠区分普通房间与可选事件战斗。
- `DetailedRandom` 只恢复 RNG，不在事件战斗结束时使用常规奖励表；当复盘分支与原局不同，普通 RNG 序列和实际奖励处理不一致。
- `CombatRoom.ExtraRewards` 与战斗自身的卡牌/药水混在同一记录列表，战斗结束返回事件后产生的额外遗物也没有进入事件奖励表。
- `Encounter.ShouldGiveRewards = false` 的可选战斗仍占用常规 RNG/空奖励序列项。

### 修复

1. **记录来源**：
   - `DetailedNodeRecord` 新增 `IsOptionalEventCombat`、`OptionalEventOptionKey`、`RegularRewardsCancelled`；`RngNode` 同步保存可选战斗标记和选项。
   - 只有实际进入事件战斗才产生战斗节点；旧记录没有字段时，按同幕同层、同地图点类型的事件 + 战斗节点推导。
   - 额外卡牌、药水、遗物写入战斗节点对应 `EventOptionRecord`，普通战斗奖励仍写 `CardRewards` / `PotionRewards`。`EventOptionRecord` 新增 `Relics`，特殊卡牌通过 `SpecialCardReward.Populate` 记录。
2. **计划分离**：
   - 常规 RNG、卡牌、药水序列排除 `ShouldGiveRewards = false` 的可选战斗；旧记录通过模型 ID 识别，新记录直接保存该标记。
   - `EventRewardRecord` 新增 `HasOptionalCombat`，即使某分支没有额外奖励，也能区分“原局没有进入战斗”和“进入战斗但没有额外奖励”。
   - `DetailedRandom` 同样构建常规奖励表，但只在本条规则要求的场景消费。
3. **常规奖励覆写**：当前是可选事件战斗，或当前战斗分配到的 RNG 节点来自可选事件战斗时，在战斗奖励生成后使用常规卡牌/药水序列覆写；未选择事件战斗时序列保持不动，下一场战斗再使用该节点。
4. **额外奖励覆写**：按“事件 ID + 当前实际战斗选项 + 原局确实进入该战斗”匹配，覆写事件额外卡牌、药水、遗物和特殊卡牌；选项不同或原局未进入战斗时保持自然生成。
5. **无常规奖励**：训练假人等 `ShouldGiveRewards = false` 的战斗不消费常规 RNG/奖励序列，但事件额外奖励仍按事件表处理。
6. **存读档**：额外遗物/特殊卡牌即使自然结果已一致，也在游标前进后立即 `Persist`；常规药水有/无序列入队后立即持久化。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误）。
- 修复前实机完成无 SL 对照，确认第 6 层错误复现事件战斗的三张牌。
- 在主菜单内容注册完成后执行真实 `PlanBuilder` 诊断：
  - 原记录 Monster RNG 前三项依次为普通战斗、带可选标记的事件战斗、普通战斗。
  - `DENSE_VEGETATION...FIGHT` 事件项 `HasOptionalCombat = true`；常规卡牌序列保持原顺序。
  - 合成旧版训练假人节点能解析 `ShouldGiveRewards = false`，且未进入常规 RNG 序列。
- 诊断代码与临时记录已移除，最终 DLL 不含诊断入口。

### 已知限制

- 旧详细记录可以恢复可选战斗、常规 RNG 和常规奖励；普通可选战斗的旧节点 `RelicRewards` 也作为额外遗物回退。旧版本没有独立记录的特殊卡牌，以及混在常规列表中的额外卡牌/药水来源，无法可靠拆分；新记录会完整保存这些来源。
- 最终版本仍需在游戏内分别回归：不进入/进入事件战斗、战斗后 SL、训练假人无常规奖励、不同战斗选项，以及附赠药水/遗物/特殊卡牌。

---

## 2026-12-14 版本差异时提示选择复盘模式，导入记录归档与复盘入口调整（0.1.5）

### 现象

- 游戏或 SeedReview 更新后，旧详细记录仍可直接进入「随机数覆写」复盘；若随机数机制已经变化，记录中的快照无法再复现原局奖励，玩家没有任何提示。
- 导入的外部详细记录只用于立即开始复盘，没有保存到 `records` 目录，关闭后无法再次选择；记录浏览器也没有明确的「未指定存档」分类。
- 复盘入口中「使用详细对局记录复盘」排在历史记录之后，按钮为普通样式，与高频使用顺序不符。

### 根因

- `DetailedRunRecord` 只保存游戏版本 `BuildId`，没有保存本 Mod 版本，复盘启动路径也没有版本检查。
- `ImportDialog` 反序列化详细记录后直接调用 `ReviewStarter.StartFromRecord`，没有经过 `RecordStore`。
- 设置页按钮顺序和 tone 是固定写死的。

### 修复

- `Code/Models/ReviewModels.cs`：`DetailedRunRecord` 新增 `ModVersion`（旧记录为空，视为旧版本）与 `Imported`（导入记录固定归入未指定存档）；`ReviewPlan` 新增 `ModVersion` 供日志记录来源版本。
- 新增 `Code/Review/ReviewVersionGate.cs`：读取当前游戏版本（`ReleaseInfoManager`）与 Mod 清单版本（`ModHelper.GetLoadedMods`，回退程序集版本），规范化后比较；只有默认进入 `DetailedRandom` 且版本不一致时判定需要提示。
- 新增 `Code/UI/VersionWarningDialog.cs`：显示提示文字、记录/当前版本，以及绿色「使用奖励序列覆写模式复盘」和普通「继续使用随机数覆盖复盘」两个按钮。
- `Code/Review/ReviewStarter.cs`：开始复盘前检查版本；玩家选择结果作为 `PlanBuilder` 的 `modeOverride` 重新构建计划。历史和详细记录两条入口都覆盖。
- `Code/Review/PlanBuilder.cs`：新增 `DefaultMode(record)`，`FromHistory` / `FromDetailedRecord` 接受可选 `modeOverride`，并写入 `ModVersion`。
- `Code/Records/RunRecorder.cs`：创建、自动存档、结束时都写入当前游戏与 Mod 版本（只补齐空字段）；旧记录被读档续写时写入 `legacy`，不会把旧快照误标成当前版本。
- `Code/UI/ImportDialog.cs` + `Code/Records/RecordStore.cs`：导入的详细记录保存到 `records`，`ProfileId = 0`、`Imported = true`；同 `Id` 已存在时不再重复写入，避免把本地记录改成未指定存档。
- `Code/UI/RecordPicker.cs`：「未标记存档」改为「未指定存档」，导入记录强制归入该分类并显示「导入」。
- `Code/UI/WindowKit.cs`：新增 `CreateDialog` 与 `ApplyRecommendedTone`（绿色按钮样式）。
- `Code/Config/SettingsPage.cs`：复盘入口顺序改为详细记录 → 历史记录 → 导入；详细记录按钮改为蓝色并使用「选择详细记录」。
- 版本号升级到 0.1.5（`SeedReview.csproj` / `SeedReview.json`）。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误）。
- 使用没有 `ModVersion` 的旧记录开始复盘，弹出提示；选择奖励序列覆写后 `plan.Mode = VanillaRewards`，选择继续后 `plan.Mode = DetailedRandom`。
- 版本一致的记录直接进入复盘，不弹提示。
- 导入外部详细记录后，`records` 目录出现对应文件，记录浏览器「未指定存档」分页显示且带「导入」；导入后开始复盘，新对局记录出现在当前存档分页。
- 设置页顺序和按钮颜色符合要求。

---

## 2026-12-11 按官方 Workshop 模组规范改用 ModStorage 与游戏存档 API

### 现象

- Mega Crit 发布 [STS2 Workshop: Rules for Mods](https://www.megacrit.com/sts2-mod-rules/)，新增规则 5「No Global Filesystem Access」，鼓励（后续会强制）模组使用 `ModStorage` 替代直接读写用户目录。原实现把复盘日志、详细记录、导出包写到 `%APPDATA%\SlayTheSpire2\SeedReview\`，并在历史记录选择器里直接用 `Directory.GetFiles` / `File.ReadAllText` 读取 `*.run`，属于全局文件系统访问。

### 根因

- 日志与记录通过 `Godot.OS.GetUserDataDir()` 拼出 OS 路径，再用 `System.IO.File` / `Directory` 读写。
- 历史记录选择器为了同时列出存档 1/2/3 和「未开 mod」目录的历史文件，直接遍历 `saves/history` 并读取原始 JSON。

### 修复

- 新增 `Code/Storage/ModData.cs`：封装 `ModStorage.For("SeedReview")`，提供 `WriteText/AppendText/ReadText/WriteBytes/ReadBytes/Delete/List/ShowFolder`。模组自有数据统一写到账户目录下的 `mod_data/seedreview-*/data/`。
- `Code/Review/ReviewLog.cs`
  - 复盘日志目录改为 `logs/{StartTime}_{Unix}`（不再把种子拼进目录名，因为 ModStorage 名称上限 72 字符）。
  - 导出改为先在内存中打包 ZIP，再写到玩家在文件对话框中选择的目录（导出属于玩家显式选择的路径）。
  - 新增 `ExportLatestLogsToStorage()`，供 `seedreview export` 写入模组存储 `exports/` 并打开目录。
- `Code/Records/RecordStore.cs`：记录的增删改查全部走 `ModData`；文件名改为 `{StartTime}_{Id}.json`，去掉种子以避免超长名称被拒。
- 新增 `Code/Records/GameHistory.cs`：用公开的 `RunHistorySaveManager.GetHistoryPath`、`GodotFileIo`、`MigrationManager.LoadSave<RunHistory>` 列出并读取存档 1/2/3（modded + 未开 mod）的历史，保留多存档浏览能力，同时不再直接读 `*.run`。
- `Code/UI/HistoryPicker.cs` / `Code/UI/RecordPicker.cs`：改用 `GameHistory`；导出历史时用 `JsonSerializationUtility.ToJson(history)` 重新序列化。
- `Code/UI/ImportDialog.cs`：去掉 `OS.GetUserDataDir()` 默认导出目录；导入/导出仍使用玩家在 `RitsuFileDialog` 中选择的路径。
- `Code/Config/SettingsPage.cs`：新增「打开记录目录」按钮。
- 其余规则核查：无原生代码 / `DllImport` / `NativeLibrary`（规则 1）；无启动或停止其他程序（规则 2）；无 `Assembly.Load*`、`ProjectSettings.LoadResourcePack`、`DynamicMethod` / `AssemblyBuilder`（规则 3）；无混淆或加密代码（规则 4）。Harmony 补丁属于规则 3 允许的范围。

### 验证

- `dotnet build SeedReview.csproj -c Release` 通过（0 警告 0 错误）。
- 进入游戏后开启一局正常对局，确认 `mod_data/seedreview-*/data/records/` 生成记录，复盘时 `logs/<StartTime>_<Unix>/` 生成 `review-start.json` / `floors.jsonl` / `save-XXX.json`。
- 设置页「打开记录目录」能打开模组存储目录；`seedreview export` 在 `exports/` 生成 ZIP。
- 历史选择器仍能看到存档 1/2/3 的历史，复盘与导出正常。

### 注意

- 0.1.3 及更早版本写在 `%APPDATA%\SlayTheSpire2\SeedReview\` 的记录不再自动读取；需要时通过「导入记录复盘」逐个导入旧 JSON。

---

## 2026-12-09 问号类型覆写尊重当前遗物/卡牌限制，非法类型顺延

### 现象

- 加入问号类型序列覆写后，如果复盘对局拿到「佛珠手链」`JUZU_BRACELET`、后期「探寻」`DOWSING` 或「黄金罗盘」`GOLDEN_COMPASS` 等限制问号类型的遗物/卡牌，仍可能被强制成原局的战斗/精英/商店等类型，违反当前对局的规则。
- 例：当前持有「佛珠手链」（问号不会再出普通怪/精英），复盘却按原局序列把下一个问号覆写成 `Monster`。

### 根因

- 原实现只按记录顺序覆写 `RoomType`，没有检查 `Hook.ModifyUnknownMapPointRoomTypes` 过滤后的允许集合，也没有检查 `UnknownMapPointOdds` 当前各类型权重。
- `UnknownMapPointOdds.Roll` 本身会先剔除地图黑名单、应用遗物/卡牌/修饰器 Hook，并跳过权重为负的类型；直接覆写结果绕过了这些约束。

### 修复

- `Code/Patches/GamePatches.cs`
  - 新增 `LegalRoomTypes`：按与 `Roll` 相同的规则计算合法集合：
    - 初始 `Monster / Elite / Treasure / Shop / Event`；
    - 剔除 `blacklist`（商店黑名单、路线限制等）；
    - 应用 `Hook.ModifyUnknownMapPointRoomTypes`（黄金罗盘、佛珠手链、探寻等）；
    - 非事件类型权重大于 0 才保留（`MonsterOdds / EliteOdds / TreasureOdds / ShopOdds`）。
  - `UnknownRooms.Take` 改为接受合法性判断：不合法项永久跳过并写入 `unknown_room_type_skip`，继续顺延到下一个合法类型。
  - 若剩余序列中没有合法类型，不再强制覆写，回退到序列结束检查点 + 游戏原版 roll；规则读取失败时完全不动原版结果。
- `Code/Models/ReviewModels.cs`
  - `UnknownRoomSequence.Take` 新增重载，支持跳过非法项和回调记录。

### 验证要点

- 持有「佛珠手链」时进入问号：记录中的 `Monster/Elite` 被跳过，出现 `unknown_room_type_skip`，最终房间不是战斗/精英。
- 持有有效「黄金罗盘」的幕：「Event」以外的记录项被跳过，问号保持事件。
- 「探寻」进入第 4 个问号前：后续 `Monster/Elite` 被跳过。
- 没有规则限制时，问号类型仍与记录第 x 个一致。
- 序列中所有剩余类型都非法时，不出现 `unknown_room_type`，改为原版 roll / `sequence_end_room_type`。

### 已知限制

- 合法集合按 roll **之前**的权重计算，与原版 `Roll` 的判定时机一致；覆写后原版 roll 仍会推进内部赔率和随机流，因此序列耗尽后的分布可能与完全不覆写略有差异。
- 顺延会永久消费被跳过的记录项；若限制只影响当前幕（如黄金罗盘），后续幕不会再用回这些被跳过的项。
- 玩家从未完成过对局时，前两个问号按教学规则固定为事件 / 战斗，不会被记录序列强制改成其它类型。

---

## 2026-12-09 随机数覆写新增问号节点类型与宝箱随机数序列；记录页面按存档分页并显示胜负

### 现象

- 「随机数覆写」复盘时，问号节点按当前随机数和进度重新判定，路线一旦不同，问号可能变成战斗/事件/商店，与原局不一致。
- 宝箱节点没有独立随机数序列，使用序列结束检查点，宝箱遗物稀有度可能与原局宝箱不同。
- 「使用详细记录复盘」页面只显示「已结束 / 进行中」，无法区分胜利、失败和放弃；所有记录混在一起，难以分辨来自哪个存档。

### 根因

- `RewardRngPolicy` 明确排除了 `RunRngType.UnknownMapPoint`，且问号类型在 `EnterRoomInternal` 之前就已判定；仅恢复随机流还会受到 `UnknownMapPointOdds` 内部累计赔率、当前地图黑名单和遗物/卡牌钩子的影响，不能保证同一结果。
- `PlanBuilder.Categories` 只有普通/精英/Boss/商店，宝箱节点没有 `RngNodeSequence`，只能走序列结束检查点。
- `DetailedRunRecord` 没有保存来源存档和胜负；`RunRecorder.Finish` 虽然收到 `victory` / `abandoned`，但没有写入记录。

### 修复

- `Code/Models/ReviewModels.cs`
  - 新增 `UnknownRoomEntry`、`UnknownRoomSequence`，`DetailedRunRecord.UnknownRoomTypes` 记录原局每次问号 roll 的结果，`ReviewPlan.UnknownRooms` 保存消费进度。
  - `RewardRngPolicy` 拆分 `RunRngKeys`（房间入口恢复，不含 `UnknownMapPoint`）、`SnapshotRunRngKeys`（快照捕获，含 `UnknownMapPoint`）、`RoomTypeRngKeys`（只在 roll 前恢复）。
  - `DetailedRunRecord` 新增 `ProfileId`、`Victory`、`Abandoned`。
- `Code/Patches/GamePatches.cs`
  - 新增 `UnknownMapPointOdds.Roll` Prefix/Postfix：
    - 有录制项时按访问顺序消费并在 Postfix 覆写房间类型（第 x 个问号对应原局第 x 个）。
    - 序列耗尽时不再强制类型，Prefix 用序列结束检查点恢复 `UnknownMapPoint` 流后再自然 roll。
    - Postfix 把本次结果写入 `RunRecorder`，复盘对局也能再次复盘。
- `Code/Review/PlanBuilder.cs`
  - 新增 `Treasure` 分类，`CategoryOf` 识别 `MapPointType.Treasure` 和 `RoomType.Treasure`（含问号开出的宝箱）；宝箱进入时恢复 `TreasureRoomRelics`，遗物稀有度与原局一致。
  - `PopulateUnknownRooms`：优先使用新记录的 `UnknownRoomTypes`，旧记录按节点 `MapPointType=Unknown` 去重推导（事件接战斗同层只算一次）。
- `Code/Review/RngOverrides.cs`
  - 新增 `ApplyRoomType`，只恢复 `UnknownMapPoint`，只在 roll 前调用。
- `Code/Records/RunRecorder.cs`
  - `Start` / `Resume` / `OnSave` 写入来源存档；`Finish` 写入胜利/放弃；新增 `UnknownRoomType` 记录问号类型。
- `Code/UI/RecordPicker.cs`
  - 新增「全部 / 存档 1·2·3 / 未标记存档」分页；信息中显示来源存档和「进行中 / 胜利 / 失败 / 放弃」，旧记录回退为「已结束」。

### 验证要点

- 同一份详细记录开随机数覆写复盘，连续进入问号：`overrides` 出现 `unknown_room_type`，第 x 个问号类型与原局第 x 个一致。
- 问号序列耗尽后：`unknown_room_type` 不再出现，改为 `sequence_end_room_type`；连续问号不会反复同一类型。
- 宝箱节点（含问号宝箱）：`RngSequences` 中 `Treasure` 进度推进，宝箱遗物稀有度与原局一致。
- 详细记录页面：分页、来源存档和胜负状态显示正确；进行中、胜利、失败、放弃四种状态都能出现。
- 「奖励序列覆写」模式不受问号类型覆写影响。

### 已知限制

- 问号类型覆写依赖 `UnknownMapPointOdds.Roll`；`RunManager.TryGetRoomTypeForTutorial` 只处理 `Unassigned` 地图点，不影响问号节点。
- 旧详细记录没有 `UnknownRoomTypes` 时，问号类型序列从节点列表推导；若原局问号事件接战斗，只保留第一层房间类型。
- 旧详细记录没有 `ProfileId`：会先用 `StartTime` 匹配各存档历史文件名，匹配不到时归入「未标记存档」；没有胜负字段时显示「已结束」。

---

## 2026-12-09 序列结束检查点被遗物随机数恢复倒回，精英奖励继续复现原局

### 现象

- 同样的原局记录再次复盘：第 3 个精英的卡牌奖励等于原局**第 5 个小怪**，第 4/5 个精英几乎等于原局**第 1/2 个精英**。
- 问题日志：`1796740406_32N8NF5MP4NH_1796749394`。
- `save-016.json`（1 幕 10 楼宝箱）里可以同时看到：
  - `sequence_end` 应用了检查点 `Rewards=150`；
  - 紧接着 `relic_rng WAR_PAINT` 恢复了录制遗物快照；
  - 离开房间时 `sequence_end_capture` 写回 `Rewards=49 / Shops=42 / NonCombatGeneration=3 / UpFront=122 / Niche=7 / TreasureRoomRelics=2`，正好是原局 11 楼小怪进入时的状态。
- 之后所有未覆写房间都从 49 开始：3 个精英依次生成原局 5 楼小怪（49）、1 个精英（61≈60）、2 个精英（74）的奖励。

### 根因

- 检查点只在“进入无录制节点的房间”时应用、在“离开房间”时回填；但房间内部还可能发生**录制节点恢复**：宝箱遗物（`ApplyForRelic`）会把随机数倒回录制对局取遗物时的位置。
- 该倒回发生在检查点应用之后、房间退出之前，于是退出回填把**倒回后的**状态写进了检查点，检查点从此落在录制区间内部，后续房间继续复用原局奖励。
- 同类风险也存在于“无录制节点房间内的录制事件 / 录制遗物”等嵌套场景。

### 修复

- `Code/Review/RngOverrides.cs`
  - 新增 `RememberSequenceEndBeforeReplay`：任何录制节点恢复（事件、战斗/精英/Boss/商店、遗物）之前，如果当前房间正在使用检查点，先把**倒回前**的随机数写回检查点并停止该房间的回填（日志 `sequence_end_hold`）。
  - `OnRoomExit` 的回填改为 `MergeForward`：逐条随机流比较 counter，只允许向前推进；如果房间结束时某条流反而落后于检查点（例如内部又发生了恢复），保留检查点值。稀有度/药水掉率跟随 `Rewards` 的取舍。
- 仍然保持：录制节点恢复只影响“这一次生成”，不会污染检查点链。

### 验证要点

用同一份原局记录开随机数覆写复盘，连续 8 场普通战斗（第 1–5 场复现原局 2/4/8/9/11 楼奖励），在第 6 场（无录制节点）用控制台获得录制过的遗物 `VAMBRACE` 触发倒回：

- `save-008.json`（7 楼）依次出现 `sequence_end`（150）→ `sequence_end_hold RELIC.VAMBRACE`（Rewards 150、Niche 78）→ `relic_rng RELIC.VAMBRACE`；该房间**没有** `sequence_end_capture`。
- 8 楼 `sequence_end` 仍用 150 起算，奖励为 `UNTOUCHABLE / PREDATOR / SLICE`（新内容），退出时回填 161。
- 9 楼 `sequence_end` 从 161 起算，奖励继续为新内容；不再出现“精英复现原局小怪/精英奖励”。

### 已知限制

- 录制节点恢复期间该房间的随机消耗不会进入检查点链（检查点保留倒回前状态），因此未覆写房间之间可能少算这一次恢复相关的抽取；结果仍然确定、可读档延续。
- 同前：检查点会覆写白名单内所有随机流。

---

## 2026-12-09 序列结束随机数改为跨节点回填的检查点，遗物奖励改用奖励序列覆写

### 现象

- 上一版修复（`stream_skip`）只在“当前随机数仍在录制区间内”时一次性跳过录制尾部：每个未覆写节点都从**固定的**末端状态重新开始，节点之间的消耗不连续；读档后也无法区分“本节点是否使用过末端状态”。
- 直接获取奖励的遗物（古代遗物、星系仪等）在「随机数覆写」模式下只依赖随机数复现奖励，遗物获得时点与录制不同就会给出不同的牌/药水；「小邮箱」`TINY_MAILBOX`、「捕梦网`DREAM_CATCHER`」在休息处可以**反复**触发奖励，之前完全没有支持。

### 根因

- 随机数覆写按房间恢复快照，恢复后奖励生成继续向后消费随机流；录制数据用完后如果不显式切换随机流，就会顺着原局后面的位置继续，复现原局更靠后的奖励。
- 单纯“跳过一次”不满足需求：未覆写节点之间需要像正常对局一样**首尾相接**，否则同一个节点反复从同一起点生成，读档后还可能重复。
- 遗物奖励的内容已经在详细记录里（`CardReward.Populate` / `PotionReward.Populate` 会记录），但记录时没有区分“这条奖励来自遗物”，计划里也没有对应序列；休息处遗物的奖励甚至没有进入任何序列（休息处没有 Monster/Elite 等分类）。

### 修复

1. 序列结束随机数（检查点）

   - `Code/Models/ReviewModels.cs`
     - `RngSnapshot.Advance(draws)`：把快照里每条随机流各抽取 `draws` 次。
     - `ReviewPlan.SequenceEndDraws = 64`、`SequenceEndRng`、`SequenceEndActive`。
     - `LastNodeSnapshot()`：旧计划缺少检查点时，取 act/floor 最大的节点快照兜底。
   - `Code/Review/PlanBuilder.cs`
     - `SetSequenceEnd`：以录制对局**最后一个节点**的快照为基础，每条随机流各抽取 64 次，写入 `SequenceEndRng`。
   - `Code/Review/RngOverrides.cs`
     - `ApplySequenceEnd`：进入**没有录制节点**的房间（某类序列耗尽、原记录没有该事件、休息处/宝箱等无奖励序列的房间）时，用 `SequenceEndRng` 覆写随机数，并标记 `SequenceEndActive`。
     - `OnRoomExit`：离开该房间时把当前随机数回填到 `SequenceEndRng`（`RngSnapshot.Capture`），然后清空标记。挂在 `RunManager.RoomExited` 上，保证在下一个房间进入覆写之前完成。
     - 进入有录制节点的房间时清空 `SequenceEndActive`，避免回填覆盖检查点。
   - `Code/Review/ReviewRuntime.cs`：复盘启动/读档时调用 `EnsureSequenceEnd()`，旧计划与读档都能拿到检查点。
   - 日志：`sequence_end`（应用检查点，`Details` 为各流 counter）与 `sequence_end_capture`（回填检查点）。

2. 遗物直接奖励序列

   - `Code/Review/DirectRewardRelics.cs`
     - `OffersRewards`：通过 `RewardsCmd.OfferCustom` 直接给奖励的遗物（玻璃眼、万花筒、失落的箱子、星系仪、坩埚）。
     - `UponPickup`：原版历史复盘用到的“获得时给奖励”遗物。
     - `Repeated`：`TINY_MAILBOX`、`DREAM_CATCHER`——可反复触发，每次触发消费该遗物序列的下一项。
   - `Code/Models/ReviewModels.cs`：`DetailedNodeRecord.RelicTriggers`（`RelicRewardTrigger`：RelicId + 卡牌组 + 药水槽），记录“这个节点上某遗物给出的奖励”。
   - `Code/Records/RunRecorder.cs`
     - `ActiveRelicRewardId`：`RelicCmd.Obtain` 时标记正在给奖励的遗物；`CardReward` / `PotionReward` 记录时把奖励归到 `RelicTriggers`，不再混进房间的卡牌/药水序列。
   - `Code/Review/RelicRewardSource.cs` + `Code/Patches/GamePatches.cs`
     - `RewardsCmd.OfferCustom` Prefix：把它发放的奖励实例标记为当前遗物（一次性，随后清空），避免影响同一房间后续的奖励。
     - `Hook.ModifyRestSiteHealRewards` Postfix：对比调用前后新增的奖励，按类型归给小邮箱（药水）或捕梦网（卡牌）。
   - `Code/Review/PlanBuilder.cs`：`PopulateRelicTriggers` 按节点顺序汇总到 `plan.Relics`；同一遗物的多条记录按触发顺序排队，记录数据优先于原版历史推断。
   - `Code/Review/RewardOverrides.cs`
     - 随机数覆写模式下，只对**被标记来源**的遗物奖励使用奖励序列覆写（`RelicRecordFor`），房间自身的奖励仍交给随机数。
     - 原版奖励覆写模式保持原逻辑（事件 → 遗物 → 战斗）。

### 验证要点

1. 序列结束检查点（同一份原局记录，控制台连续 `fight`）：
   - 前 5 场普通战斗仍逐条复现原局 2/4/8/9/11 楼奖励。
   - 第 6 场（无录制节点）`save-XXX.json` 出现 `sequence_end`，`Rewards` counter = 录制末节点 86 + 64 = 150；离开房间时 `sequence_end_capture` 回填为 161。
   - 第 7 场 `sequence_end` 的起始 counter 正是第 6 场回填的 161，奖励继续是新内容（不再复现原局精英）。
2. 遗物奖励（`TINY_MAILBOX` + `DREAM_CATCHER` 休息处触发）：
   - 录制运行在休息处的 `RelicTriggers` 中记录 `RELIC.DREAM_CATCHER`（1 组卡牌）与 `RELIC.TINY_MAILBOX`（2 瓶药水）。
   - 用该记录开「随机数覆写」复盘，在同样的休息处休息：
     - 随机数实际生成的是 `SPEEDSTER / ANTICIPATE / OUTBREAK`，`overrides` 记录 `card_reward SPEEDSTER,ANTICIPATE,OUTBREAK -> SUCKER_PUNCH,LEG_SWEEP,CALCULATED_GAMBLE`；
     - `potion_reward -> POTION.SKILL_POTION`、`potion_reward -> POTION.POWDERED_DEMISE`；
     - 游戏内奖励界面显示的牌与药水与录制一致。

### 已知限制

- 检查点会同时覆写白名单里的所有随机流（含 `UpFront` / `Niche` / `TreasureRoomRelics`）：未覆写房间之后的非奖励内容按检查点推进，可能与种子自然推进不同，但结果确定且可读档延续。
- 休息处遗物奖励只在玩家**选择休息**时出现；锻造/回忆不触发，记录中也不会有对应 `RelicTriggers`。
- 通过控制台或其它 Mod 直接塞进牌组的奖励不会经过 `CardReward` / `PotionReward`，不在记录范围内。

---

## 2026-12-08 随机数覆写复盘在录制数据耗尽后复用原局尾部奖励

> 该版本用 `stream_skip` 一次性跳过录制尾部；后续版本改为“序列结束随机数”检查点，见上一条。

### 现象

- 用「随机数覆写」模式复盘时，录制数据用完之后，后续房间的奖励与原局**更靠后的节点**完全相同：
  - 复盘对局第 5 个普通战斗的卡牌奖励与被复盘对局的第 1 个精英完全相同。
  - 复盘对局第 4 个精英的卡牌奖励与被复盘对局的第 2 个精英完全相同。
- 问题日志：`1796740406_32N8NF5MP4NH_1796740873`（原局 `12f8cf2d…` 在 1 幕 Boss 后结束，复盘对局一路打到 3 幕）。
- `save-XXX.json` 的 `overrides` 里，2 幕 20 楼之后**没有**任何 `room_rng` 记录，说明序列确实已经耗尽，但奖励仍然重复。

### 根因

- 原局计划的 `Rewards` 流节点计数为：2 楼 0、4 楼事件战斗 13、8 楼 24、9 楼 37、11 楼 49、12 楼精英 60、15 楼精英 74、Boss 86。
- 复盘对局在 2 幕 19 楼（第 5 个普通战斗）消费掉最后一怪物节点 `Monster@11`，快照把 `Rewards` 恢复到 49；奖励生成消耗 11 次抽取后停在 **60**，正好等于原局**第一个精英**进入时的状态。
- 2 幕 20 楼（第 6 个普通战斗）已经没有怪物节点，于是按当前随机流自然生成 —— 起点就是原局第一个精英的位置，奖励因此等于原局精英 1；之后宝箱把计数推到 74（原局第二个精英进入时的状态），2 幕 25 楼精英又复现了原局精英 2 的奖励。
- 换句话：随机数覆写是“恢复快照后让奖励自然消费随机流”，随机流会顺着原局的后续位置前进；序列耗尽只是**停止恢复**，并没有让随机流离开录制区间。

### 修复

1. `Code/Models/ReviewModels.cs`
   - `ReviewPlan.RecordedStreamEnds()`：汇总计划里所有快照（房间、事件、遗物节点）中每条随机流的最高 `counter`，即“录制区间的末端”。结果按 `P:{PlayerRngType}` / `R:{RunRngType}` 缓存，`CloneForNewRun()` 时清空。

2. `Code/Review/RngOverrides.cs`
   - 新增 `SkipRecordedTail`：房间没有可消费的录制节点时（某类序列耗尽，或原记录里没有该事件），把奖励相关玩家随机流（`Rewards` / `Shops` / `NonCombatGeneration`）推进到 `末端 + 64` 次抽取之后再生成奖励。
   - 只有当前计数仍在录制区间内（`current <= end`）时才推进；已经越过录制区间时不做任何事。
   - 64 是余量：原局最后一个节点生成奖励还会消费约 10~20 次抽取，直接跳到末端仍会复用最后一条奖励。
   - 每次推进记录 `stream_skip` 覆写日志，`Details` 保存每条流的前后计数（例如 `Rewards: 60->150`）。
   - 只推进玩家奖励流：运行级随机流（`UpFront`、`Niche`、`TreasureRoomRelics`）与房间类型判定无关奖励复用，保持不动以免影响其他内容。

### 验证要点

用同一份原局记录（`12f8cf2d…`）开随机数覆写复盘，连续用控制台 `fight` 触发 7 场普通战斗：

| 战斗 | 恢复节点 | 卡牌奖励 | 结果 |
|------|----------|----------|------|
| 1 | `Monster@2`（counter 0） | ACCURACY / LEADING_STRIKE / RICOCHET | 与原局一致 |
| 2 | `Monster@4`（counter 13） | SLICE / RICOCHET / STRANGLE | 与原局一致 |
| 3 | `Monster@8`（counter 24） | （未读取，直接进入下一场） | 序列正常推进 |
| 4 | `Monster@9`（counter 37） | RICOCHET / DODGE_AND_ROLL / TACTICIAN | 与原局一致 |
| 5 | `Monster@11`（counter 49） | TACTICIAN / REFLEX / DODGE_AND_ROLL | 与原局一致 |
| 6 | 无（序列耗尽） | UNTOUCHABLE / PREDATOR / SLICE | 不再复现原局精英 1 的 PREDATOR / SKEWER / ANTICIPATE |
| 7 | 无 | SUCKER_PUNCH / DAGGER_SPRAY / INFINITE_BLADES | 继续为新内容 |

- `save-008.json` 的 `overrides` 出现 `stream_skip`，`Details` 为 `Rewards: 60->150`、`Shops: 42->106`、`NonCombatGeneration: 3->67`；第 7 场（`save-009.json`）`Rewards` 已到 161，不再重复跳过。
- 事件路径同样处理：进入原记录里没有的事件时也会跳过录制区间，事件奖励不再复用原局后续战斗奖励。

### 已知限制

- 跨幕继续消费录制条目时（本例第 5 个普通战斗已在 2 幕，却回放 1 幕 11 楼的快照），卡牌稀有度 odds 也会按录制值恢复，因此该房间的奖励质量仍是原局 1 幕的水平。这是“按类别顺序回放”的既有语义，本次不改变。
- 跳过录制区间后使用的是当前随机流：结果确定，但不再对应原局任何节点。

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
- 后续（2026-12-09）改为按记录的问号类型序列覆写房间类型，同时仍不在房间入口恢复 `UnknownMapPoint`；见本页顶部对应记录。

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
