# 构建与开发

本文说明 SeedReview 的开发环境、构建部署、调试方法、编码约定和测试流程。

---

## 1. 开发环境

### 1.1 必需

- Windows
- .NET 9 SDK
- Slay the Spire 2（Steam 版）
- RitsuLib 创意工坊版本或本地构建版本
- 可选：Visual Studio 2022 / Rider / VS Code

### 1.2 参考代码

本项目开发时可参考：

```text
C:\Users\joyce\Documents\sts_mods\sts2_src
    游戏反编译源码

C:\Users\joyce\Documents\sts_mods\STS2-RitsuLib
    RitsuLib 源码

C:\Users\joyce\Documents\sts_mods\seedline
    随机数/奖励/存档相关实现参考

C:\Users\joyce\Documents\sts_mods\StS2.RandomForeseer
    事件奖励预测参考
```

### 1.3 模组工具

可选：

```text
C:\Users\joyce\Documents\sts_mods\ai_modding_env
```

其中包含：

- `sts2-modding-mcp`：构建、部署、游戏数据查询、GodotExplorer
- `STS2-Agent`：游戏自动化 / 状态读取

---

## 2. 项目引用

### 2.1 `SeedReview.csproj` 默认路径

项目通过 `Sts2PathDiscovery.props` 自动寻找游戏目录：

- 优先使用注册表/Steam 安装路径
- 默认游戏目录：`<Steam>/steamapps/common/Slay the Spire 2`
- 默认游戏程序集：`data_sts2_windows_x86_64`
- 默认 RitsuLib 创意工坊目录：

```text
<Steam>/steamapps/workshop/content/2868840/3747602295
```

### 2.2 覆盖路径

如果游戏或 RitsuLib 不在默认位置：

```powershell
dotnet build SeedReview.csproj -c Release `
  -p:SteamLibraryPath="D:/Steam/steamapps" `
  -p:RitsuWorkshopRoot="D:/Steam/steamapps/workshop/content/2868840/3747602295"
```

也可以修改项目文件中的默认值。

### 2.3 关键引用

- `sts2.dll`
- `0Harmony.dll`
- `GodotSharp.dll`
- `SmartFormat.dll`（如果存在）
- `STS2-RitsuLib.dll`
- `STS2-RitsuLib.Runtime.dll`
- `STS2-RitsuLib.Shared.dll`
- `STS2-RitsuLib.Ui.dll`
- `STS2-RitsuLib.Settings.dll`

RitsuLib 引用通过 `RitsuLib.References.props` 导入。

---

## 3. 构建

### 3.1 标准构建

```powershell
dotnet build SeedReview.csproj -c Release
```

构建成功后会自动执行 `CopySeedReviewToMods`：

```text
<游戏目录>/mods/SeedReview/SeedReview.dll
<游戏目录>/mods/SeedReview/SeedReview.json
<游戏目录>/mods/SeedReview/README.md
```

`README.md` 是给玩家看的使用说明，会随构建和创意工坊发布一起分发。

### 3.2 不自动部署

```powershell
dotnet build SeedReview.csproj -c Release -p:CopyModOnBuild=false
```

然后手动复制：

- `bin/Release/net9.0/SeedReview.dll`
- `SeedReview.json`
- `README.md`

到游戏 `mods/SeedReview/`。

### 3.3 构建失败：DLL 被占用

游戏运行时 `SeedReview.dll` 会被锁定。构建前请关闭游戏：

```powershell
Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force
```

### 3.4 版本号

需要发布新版本时同步修改：

- `SeedReview.csproj` 的 `<Version>`
- `SeedReview.json` 的 `"version"`
- 可选：`README.md` 中的版本说明

---

## 4. 模组 manifest

`SeedReview.json` 示例：

```json
{
  "id": "SeedReview",
  "name": "种子复盘 SeedReview",
  "version": "0.1.0",
  "has_pck": false,
  "has_dll": true,
  "affects_gameplay": false,
  "min_game_version": "0.114.0",
  "dependencies": [
    {
      "id": "STS2-RitsuLib",
      "min_version": "0.6.16"
    }
  ]
}
```

注意：

- `id` 必须与 RitsuLib 数据存储使用的 `ModEntry.Id` 一致。
- 本项目没有 PCK 资源，`has_pck` 保持 `false`。
- 不要随意修改 `id`，否则已有设置、复盘存档会无法读取。

---

## 5. 调试

### 5.1 游戏日志

```text
%APPDATA%\SlayTheSpire2\logs\godot.log
```

常用过滤：

```powershell
Select-String -Path "$env:APPDATA\SlayTheSpire2\logs\godot.log" -Pattern "SeedReview|Exception|ERROR" -CaseSensitive:$false
```

本项目日志前缀：

```text
SeedReview: ...
SeedReview debug: ...
```

### 5.2 开发控制台

游戏内打开控制台后执行：

```text
seedreview latest      # 用当前存档最新历史开始复盘
seedreview history     # 打开历史记录选择器
seedreview record      # 打开详细记录浏览器
seedreview export      # 打开历史复盘日志选择窗口，可单独导出或删除
```

控制台命令实现：`Code/Commands/SeedReviewConsoleCmd.cs`。

### 5.3 文件位置

日志、详细记录和导出包都写在游戏的 ModStorage（模组专属存储目录）里，代码统一走 `Code/Storage/ModData.cs`，不直接使用 `OS.GetUserDataDir()`：

```text
%APPDATA%\SlayTheSpire2\steam\<SteamID>\mod_data\seedreview-c56c29b6d81d9eba\data\logs
%APPDATA%\SlayTheSpire2\steam\<SteamID>\mod_data\seedreview-c56c29b6d81d9eba\data\records
%APPDATA%\SlayTheSpire2\steam\<SteamID>\mod_data\seedreview-c56c29b6d81d9eba\data\exports
```

ModStorage 的数据名（含 `/`）最长 72 个字符，且不能包含 `< > : " \ | ? *` 等字符；新增文件名时注意长度。日志目录会包含种子，但必须清理非法字符并限制种子段长度（当前最多 20 字符），完整种子仍保存在 `review-start.json`。设置页「打开记录目录」可直接打开该目录；控制台执行 `seedreview export` 会打开历史日志选择窗口。

对局存档中的 RitsuLib 数据：

```text
%APPDATA%\SlayTheSpire2\steam\<SteamID>\modded\profile<N>\saves\current_run.save
```

搜索 `_ritsulib` -> `SeedReview` -> `review` 可检查复盘状态是否写入。

### 5.4 GodotExplorer

如果使用 `sts2-modding` MCP，可以通过 GodotExplorer 检查：

- 当前场景树
- 设置页节点
- 奖励界面
- 控制台节点

注意：`explorer_call_method` 当前只支持无参数方法调用。

### 5.5 自动测试建议

推荐至少手工验证：

1. 主菜单 → RitsuLib 设置 → 种子复盘页面能打开。
2. 历史记录选择器能列出存档 1/2/3。
3. 用历史记录开始复盘，种子/角色/进阶/模式正确。
4. 第一场普通战斗后，卡牌基础候选与原历史记录一致；遗物追加牌按当前遗物状态出现或消失。
5. 进入商店后，商店卡牌/药水/遗物按记录覆写；持有送货员时补货也按记录覆写；购买星系仪后其卡牌奖励按记录覆写。
6. 触发事件并选择已记录选项，奖励被覆写。
7. 存档/读档后，奖励序列不会从头开始。
8. 复盘日志目录以 `日期时间_种子_Unix时间` 命名，生成 `review-start.json`、`review-record.json`、`save-XXX.json`、`floors.jsonl`，且最长路径不超过 ModStorage 限制。
9. 正常开启一局标准对局，确认 `records` 目录生成详细记录。
10. 使用详细记录复盘，确认进入房间时随机数被恢复，奖励自然生成。
11. 复盘对局生成自己的详细记录；结束或从主菜单放弃后，该记录标记为已结束，并能在历史页面再次复盘。
12. 对局进行中退回主菜单后选择「放弃」，`records` 中对应记录应收尾；重启游戏后再放弃同一局也应能收尾。
13. 复盘对局从主菜单放弃后直接开普通对局，不应再触发旧复盘计划。
14. 导出日志/记录 ZIP 能正常打开。
15. 原版历史记录页面「复盘此局」按钮可点击。
16. 从 RitsuLib 设置页启动复盘后不残留黑屏遮罩（无需按 Esc）。
17. 用带「吃不完的糖」等附加奖励遗物的历史记录复盘时，未持有该遗物的战斗奖励不会多出附加牌。
18. 主菜单 RitsuLib 设置图标下方出现「复盘」按钮，点击后直接打开种子复盘设置页。
19. 历史记录选择器每页 30 条，点击「下一页 / 上一页」页码和内容正确变化。
20. 历史记录每条的「导出」按钮可见；导出文件可被「导入记录复盘」识别。
21. 详细记录列表中信息超长时自动换行，「复盘 / 导出 / 删除」按钮始终在窗口内。
22. 详细记录列表每页 30 条，超过一页时可翻页；删除记录后页码正确。
23. 点击历史/详细记录的「导出」时，文件选择框显示在列表窗口之上；取消后列表恢复。
24. 窗口缩小时，历史记录和详细记录右侧操作按钮仍保持可见（不出现横向滚动）。
25. 随机数覆写复盘连续打到计划节点耗尽之后：`save-XXX.json` 出现 `sequence_end` / `sequence_end_capture`，后续战斗奖励不再复现原局更靠后的节点，且下一房间的起始计数器等于上一房间回填值。
26. 拥有「捕梦网」「小邮箱」时在休息处休息：详细记录的休息节点出现 `RelicTriggers`；用该记录开随机数覆写复盘并同样休息，卡牌奖励与两瓶药水按记录覆写（`overrides` 中可见 `card_reward` / `potion_reward`）。
27. 用随机数覆写复盘连续进入多个问号节点：第 x 个问号的房间类型与原局第 x 个一致（原局出怪则出怪、宝箱则宝箱），`save-XXX.json` 的 `overrides` 中可见 `unknown_room_type`。
28. 问号类型序列耗尽后继续进入问号：不再出现 `unknown_room_type` 覆写，改为 `sequence_end_room_type`；连续问号不会反复判定成同一房间类型。
29. 持有「佛珠手链」「探寻」或有效的「黄金罗盘」进入问号：被当前规则禁止的记录类型出现 `unknown_room_type_skip` 并被顺延，不会出现非法房间类型。
30. 随机数覆写复盘进入宝箱（含问号开出的宝箱）：宝箱遗物稀有度与原局对应宝箱一致，`save-XXX.json` 的 `rng` 分类包含 `Treasure` 且进度推进。
31. 详细记录选择页面出现「全部 / 存档 1·2·3 / 未指定存档」分页；每条记录显示来源存档和「进行中 / 胜利 / 失败 / 放弃」；正常结束或放弃后重新打开页面，状态正确。
32. 设置页复盘入口顺序为「使用详细对局记录复盘（蓝色，选择详细记录）→ 历史记录复盘（蓝色）→ 导入记录复盘」。
33. 用旧版本记录的详细记录（没有 `ModVersion`，或手动改掉版本）开始复盘：先弹出绿色「使用奖励序列覆写模式复盘」和「继续使用随机数覆盖复盘」按钮；分别选择后按对应模式启动，`review-start.json` 的 `plan.Mode` 正确。
34. 导入外部详细记录 JSON：记录被写入 `records` 目录，在「未指定存档」分页可见并标记「导入」；导入后开启的复盘对局仍记录在当前存档分页下。
35. 版本相同的详细记录不会弹出版本提示。
36. `DetailedRandom` 可选事件战斗结束后，在奖励界面连续两次以上「保存并退出 → 继续对局」：候选始终相同，`current_run.save` 中仍是战斗结束时的分配，不出现 `card:0 / card:1 / card:2` 随 SL 逐次增加；先战斗再 SL 改选不战斗时，下一场战斗使用该可选节点。
37. 设置页「导出复盘日志」打开历史日志窗口：旧日志和按记录 ID 关联的新日志均归入正确存档，只有日志而没有详细记录的条目归入「未指定存档」；单条导出 ZIP 内容属于所选对局，删除后列表立即移除，取消目录选择后列表窗口恢复。
38. 删除一条复盘对局详细记录后，其对应日志目录同时删除，其他种子/对局日志不受影响；「删除全部记录」也清理所有已关联日志，但没有详细记录的孤儿日志保留并仍可单独导出/删除。

### 5.6 排障

遇到问题时先按 [问题定位手册](troubleshooting.md) 收集 `review-start.json`、`floors.jsonl`、`save-XXX.json` 和 `godot.log`，再对照 [开发经验](development-experience.md) 检查计划、运行时状态和覆写层。

---

## 6. 编码约定

### 6.1 基本

- 目标框架 `net9.0`
- 启用 nullable
- 使用文件内 namespace（file-scoped namespace），与现有代码保持一致
- 使用 `System.Text.Json` 的简单 DTO，不使用多态序列化
- 不在模型中使用 Godot 类型，保证存档 JSON 稳定

### 6.2 日志

- Mod 内部日志统一带 `SeedReview:` 前缀
- 关键流程记录：
  - 复盘计划创建
  - 复盘激活/恢复
  - 记录开始/结束
  - 覆写前后值
- 不要在高频循环里打印大量日志

### 6.3 补丁

所有补丁集中在 `Code/Patches/GamePatches.cs`。

新增补丁时：

1. 使用 `[HarmonyPatch]` 标记。
2. 尽量使用 Postfix 在原有逻辑之后处理。
3. 不要替换整个游戏方法，除非必要。
4. 异步方法优先寻找同步子方法；必须补丁异步状态机时要特别谨慎。
5. 补丁中抛出的异常可能中断游戏流程，所有非关键逻辑应 `try/catch` 并记录警告。

### 6.4 随机数

- 奖励覆写模式：不要提前消耗或回退随机数，只在生成完成后替换结果。
- 随机数覆写模式：只恢复白名单中的奖励相关 RNG。
- 序列耗尽或遇到原记录之外的事件时，必须让随机流离开录制区间：改用 `ReviewPlan.SequenceEndRng` 检查点（`RngOverrides.ApplySequenceEnd` / `OnRoomExit`），进入时覆写、离开时回填，否则会依次复现原局更靠后的奖励。
- 遗物直接奖励（`DirectRewardRelics`）要记录来源（`RelicRewardSource`），详细记录写入 `RelicTriggers`；随机数覆写模式下也要用奖励序列覆写它们的奖励。
- 复盘对局记录必须保存原复盘方式；再次复盘时沿用相同方式，不能在 `VanillaRewards` 与 `DetailedRandom` 之间切换。
- 问号节点类型必须按 `ReviewPlan.UnknownRooms` 的顺序覆写（在 `UnknownMapPointOdds.Roll` 的 Postfix），不能在房间入口恢复 `UnknownMapPoint`；覆写前必须用 `Hook.ModifyUnknownMapPointRoomTypes` + 当前权重 + 黑名单计算合法类型，非法类型顺延，序列耗尽后不再强制类型。
- 宝箱节点（含问号开出的宝箱）按 `Treasure` 序列恢复 `RunRngType.TreasureRoomRelics`，保证遗物稀有度一致。
- 可选事件战斗必须区分常规与事件额外奖励：未进入战斗时常规序列不动；当前是事件战斗或使用其 RNG 节点时，战斗结束后覆写常规奖励；额外奖励按事件 + 实际选项匹配，原局未进入战斗则自然生成。
- 常规覆写按 `RngNode.CardSequenceIndex` / `PotionSequenceIndex` 加房间内奖励组序号取项；同一房间多组奖励会使 RNG 与扁平奖励条目不满足 1:1，禁止简单用 RNG 序号替代全部奖励索引。
- 先进入可选战斗再 SL 时必须以原版存档快照恢复 RNG/常规奖励分配，不要在覆写时实时持久化后再用 `ReleaseAt` 回滚。原版在 `InitializeSavedRun` 之前会执行 `IncrementNumReloads`，此阶段绝不能用上一 `RunState` 的 `Active` / `Current` 覆盖新对局。
- `Encounter.ShouldGiveRewards = false` 的可选战斗（如训练假人）不占常规 RNG/奖励序列；不要为它补空项，否则后续战斗会错位。
- 不要恢复 `Shuffle`、`CombatCardGeneration`、`CombatPotionGeneration`、`CombatCardSelection`、`CombatEnergyCosts`、`CombatTargets`、`MonsterAi` 等战斗随机流。
- 修改 `RewardRngPolicy` 前必须确认不会影响战斗。

### 6.5 存档兼容

- `ReviewPlan` / `ReviewRunState` 字段只增不删；需要改结构时增加 `SchemaVersion` 并做兼容读取。
- 不要修改已有字段名。
- 不要依赖运行时对象引用，所有持久化数据必须是可 JSON 序列化的简单类型。
- 记录和日志目录中的字段名尽量稳定，方便后续分析脚本。

---

## 7. 常见开发任务

### 7.1 新增一个补丁

1. 在 `GamePatches.cs` 增加补丁类。
2. 在 `ModEntry.Initialize` 中确认 `harmony.PatchAll()` 会扫描到。
3. 构建并在日志中确认无 Harmony 错误。
4. 在游戏内触发对应流程验证。

### 7.2 新增一种奖励覆写

1. 找到奖励最终生成的方法。
2. 在 Postfix 中调用 `RewardOverrides` 的序列选择逻辑。
3. 记录原始值和替换值到 `ReviewLog.Override`。
4. 只更新当前内存中的序列分配；`RunManager.ToSave` Prefix 会统一调用 `ReviewRuntime.CaptureForSave`，不要在覆写点额外实时持久化。
5. 在 `PlanBuilder` 中补充对应的序列来源。

### 7.3 新增详细记录字段

1. 在 `DetailedNodeRecord` / `DetailedRunRecord` 增加属性。
2. 在 `RunRecorder` 对应入口赋值。
3. 确保字段可以为空或有默认值，旧记录仍可读取。
4. 更新 `docs/code-structure.md`。

### 7.4 新增设置项

1. 在 `SeedReviewSettings` 增加属性。
2. 在 `SettingsPage` 增加控件绑定。
3. 如果影响自动记录，更新 `RunRecorder.Start` / `Resume` 判断。

### 7.5 新增 UI 入口

- 历史记录：`HistoryPicker`
- 记录浏览：`RecordPicker`
- 文件导入：`ImportDialog`
- 通用窗口：`WindowKit`

RitsuLib 设置页按钮使用 `AddButton`，文件选择使用 `RitsuFileDialog`。

---

## 8. 发布

### 8.1 构建发布 DLL

```powershell
dotnet build SeedReview.csproj -c Release
```

### 8.2 发布包内容

```text
SeedReview/
├── SeedReview.dll
├── SeedReview.json
└── README.md
```

`README.md` 是给玩家看的使用说明，创意工坊 `content/` 中也要保留。
本项目没有 PCK，因此不需要 `SeedReview.pck`。

### 8.3 版本检查

发布前确认：

- `SeedReview.json` 的 `version` 已更新
- `SeedReview.csproj` 的 `Version` 已更新
- `README.md` 和文档中的功能描述与实际一致
- 已在干净存档/新对局中验证核心流程

### 8.4 发布到创意工坊

发布脚本：`upload/Upload-SeedReview.ps1`（`upload/` 被 git 忽略，首次使用需按 skill 重建工作区）。

```powershell
# 构建 + 校验版本号 + 拷贝 DLL/JSON/README + 上传
powershell -ExecutionPolicy Bypass -File upload\Upload-SeedReview.ps1

# 只构建和准备文件，不上传
... -NoUpload

# 附带本次更新说明
... -ChangeNote "修复：事件奖励覆写顺序"
```

- 版本号不一致时脚本会直接失败；请先同步 `SeedReview.csproj` 与 `SeedReview.json`。
- 封面来自仓库根目录 `image.png`，必须小于 1MB。
- 用户说明来自仓库根目录 `README.md`，会拷贝进 `upload/SeedReview/content/` 一起上传。
- 首次上传会生成 `upload/SeedReview/mod_id.txt`，之后上传都更新同一个物品；不要随意删除。
- 当前上传配置为 `public`，上传后立即公开；如需先内部检查，可传 `-Visibility private`。
- 完整流程、更新日志写法和失败排查见 `.opencode/skills/workshop-upload/SKILL.md`。

---

## 9. 故障排查

### Mod 没有加载

检查：

- `SeedReview.dll` 和 `SeedReview.json` 是否在同一个 `mods/SeedReview/` 目录。
- `SeedReview.json` 是否是合法 JSON。
- RitsuLib 是否已加载。
- `godot.log` 中是否有 `Failed to load`、`Assembly`、`manifest` 相关错误。

### 设置页没有出现

检查：

- `ModEntry.Initialize` 是否执行。
- RitsuLib 版本是否满足 `0.6.16`。
- `RegisterModSettings` 是否抛异常。
- `godot.log` 中搜索 `SeedReview`。

### 复盘启动失败

检查：

- 是否已有对局在进行。
- 历史记录模式是否为标准/恐惧。
- 历史记录是否是单人。
- `godot.log` 中是否有 `review run start failed`。
- 角色/幕/修正项 ID 是否仍存在于当前游戏版本。

### 覆写没有生效

检查：

- 是否处于奖励序列覆写模式。
- 对应序列是否还有剩余项。
- 当前房间类型是否与序列分类匹配。
- `save-XXX.json` 中的 `Assignments` / `Next` 是否推进。
- 日志中是否有 `card_reward` / `potion_reward` / `shop_card` 等覆写记录。
- 卡牌覆写记录中的 `Details`：`recorded_added`、`kept_recorded_added`、`trimmed_added` 是否符合当前遗物状态。

### 卡牌奖励多出/缺少遗物追加牌

检查：

- 历史记录中该奖励是否为 4 张（或更多），当前对局是否持有对应遗物（如 `LASTING_CANDY`）。
- `review-start.json` 中该 `RewardGroup` 的 `Cards` 与 `AddedCards` 是否拆分正确。
- 当前 `RewardGroup` 是否来自旧版本计划（没有 `AddedCards`）。
- `save-XXX.json` 的 `card_reward` 覆写记录中 `vanilla_extra` 与 `trimmed_added` 是否合理。

### 启动复盘后黑屏/遮罩

检查：

- 是否从 RitsuLib 设置页启动；`UiHelpers.CloseRitsuSettingsOverlay()` 是否被调用。
- RitsuLib 子菜单栈是否真正 `Pop()`（只 `Hide()` 会留下 `_fixedBackdrop`）。
- 是否还有 `RitsuFileDialog`、历史选择窗口等模态节点未关闭。

### 读档后序列重复或错位

检查：

- `current_run.save` 中 `_ritsulib` 下是否存在 `SeedReview.review`。
- `RunManager.ToSave` Prefix 是否调用 `ReviewRuntime.CaptureForSave`；覆写点不应再实时 `Persist`。
- 是否在读档早期 `IncrementNumReloads` 把上一 `RunState` 的复盘状态或详细记录写回新对局。
- RitsuLib 版本是否与游戏版本匹配。

---

## 10. 相关文档

- [代码结构](code-structure.md)
- [问题定位手册](troubleshooting.md)
- [开发经验](development-experience.md)
- [问题修复记录](bugfixes.md)
- [用户说明](../README.md)
- 项目 skill：`.opencode/skills/problem-diagnosis-and-fix/SKILL.md`
