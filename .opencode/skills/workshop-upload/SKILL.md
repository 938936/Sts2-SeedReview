---
name: 创意工坊发布
description: 把 SeedReview 构建、打包并发布到 Steam 创意工坊的完整流程：同步版本号、生成 changeNote 更新日志、构建与拷贝二进制、执行 ModUploader 上传、上传后验证与失败排查。适用于发布新版本、更新工坊简介/封面、上传工作区损坏或 ModUploader 报错等情况。
---

# 创意工坊发布

## 何时使用

- 用户要求把当前改动发布/上传到 Steam 创意工坊。
- 需要为新版本编写工坊更新日志（`changeNote`）。
- 更新工坊标题、简介、封面、可见性或依赖。
- `ModUploader` 上传失败、`mod_id.txt` 丢失、上传工作区需要重建。

本 skill 只负责“发布”，不替代游戏内验证。发布前应确认改动已经在游戏里正常运转。

## 关键路径

| 内容 | 路径 |
|------|------|
| 上传脚本 | `upload/Upload-SeedReview.ps1` |
| 上传工作区 | `upload/SeedReview/` |
| 实际上传内容 | `upload/SeedReview/content/`（`SeedReview.dll` + `SeedReview.json` + `README.md`） |
| 工坊配置 | `upload/SeedReview/workshop.json` |
| 封面源图 | 仓库根目录 `image.png`（脚本会拷贝到工作区） |
| 上传器 | `upload/ModUploader.exe`，同目录必须有 `steam_api64.dll`、`steam_appid.txt` |
| 上传日志 | `upload/mod-uploader.log` |
| 工坊物品 ID | `upload/SeedReview/mod_id.txt`（首次成功上传后生成） |

`upload/` 中的上传器、工作区与二进制被 `.gitignore` 忽略；只有 `upload/Upload-SeedReview.ps1` 纳入版本库，换机器或清理后按文末步骤重建工作区。

## 发布前检查

1. **版本号同步**：`SeedReview.csproj` 的 `<Version>` 与 `SeedReview.json` 的 `"version"` 必须一致并已递增。
   脚本会校验，不一致直接失败。不要修改 `SeedReview.json` 的 `"id"`。
2. **封面图**：仓库根目录 `image.png`，必须小于 1MB。建议 16:9 或 1:1、宽度 ≥ 512px。
   不修改时脚本会沿用工作区里已有的 `image.png`。
3. **依赖**：`workshop.json` 的 `dependencies` 是数字形式的工坊物品 ID 数组。
   RitsuLib 的工坊 ID 是 `3747602295`，不要填成 mod id 字符串 `STS2-RitsuLib`。
4. **Steam**：客户端已启动并登录拥有《杀戮尖塔 2》的账号；上传器依赖 Steam 客户端。
5. **游戏**：构建前必须关闭游戏，否则 `SeedReview.dll` 被占用。脚本会自动结束 `SlayTheSpire2` 进程。

### 工坊配置要点

`upload/SeedReview/workshop.json`：

| 字段 | 说明 |
|------|------|
| `title` | 工坊标题，可与 `SeedReview.json` 的 `name` 不同；修改后只在工坊页面生效。 |
| `description` | 工坊简介，纯文本，`\n` 换行；面向玩家，不写内部实现。 |
| `changeNote` | 本次更新说明，每次上传覆盖；Steam 只保留最新一条。 |
| `visibility` | 不传 `-Visibility` 时沿用此值；当前为 `public`，首次上传即公开。 |
| `tags` | 整体覆盖工坊标签，例如 `["QoL", "Utility"]`；不确定就保持不变。 |
| `dependencies` | 数字工坊物品 ID；RitsuLib 为 `3747602295`，删掉会导致玩家不会自动下载依赖。 |
| `contentDescriptors` | 没有成人内容时保持空数组。 |

只有传 `-ChangeNote` 或 `-Visibility` 时脚本才重写该文件（JSON 往返，会重排格式）；手动修改的标题、标签会保留。

## 工作流

### 1. 确定版本号

- 修 bug / 小改动：`0.1.x` +1。
- 新增功能：`0.x.0` +1。
- 已经上传过的版本号不要重复使用。

同步修改：

```text
SeedReview.csproj   <Version>
SeedReview.json     "version"
```

### 2. 编写更新日志（changeNote）

先确认本次改动范围：

```powershell
git status --short
git diff --stat
git log --oneline -10
```

写法要求：

- 中文、面向玩家，一条描述一个玩家可感知的变化。
- 不写文件名、类名、补丁点、RNG 实现等内部信息。
- 用 `新增：` / `修复：` / `调整：` 开头；存读档、旧记录兼容等迁移问题单独一条。
- 纯文本即可，Steam 不会渲染 Markdown；用 `\n` 分行，1~6 条，每条一行。
- 首次上传写 `首次上传。`；不要保留模板里的 `None`，也不要留空。

示例：

```json
"changeNote": "新增：支持从详细记录再次复盘复盘对局。\n修复：从主菜单放弃时未收尾的记录。\n修复：导出日志在没有记录时提示错误。"
```

直接编辑 `upload/SeedReview/workshop.json` 的 `changeNote`，或上传时用 `-ChangeNote "..."` 覆盖。
`-ChangeNote` 会把内容写回 `workshop.json`，之后的发布可以在此基础上继续修改。
不确定哪些改动对玩家可见时，先向用户确认更新日志摘要。

### 3. 构建、拷贝并上传

> 上传是真实的外部操作；首次上传还会创建新的工坊物品。执行前确认用户确实要发布，不要用上传做测试。

```powershell
# 完整流程：关游戏 -> 构建 -> 校验版本 -> 拷贝 DLL/JSON/README/封面 -> 上传
powershell -ExecutionPolicy Bypass -File upload\Upload-SeedReview.ps1
```

常用参数：

```powershell
# 跳过构建，直接上传 content 现有文件（仅确认过构建产物时使用）
... -SkipBuild

# 本次上传附带更新说明（同时写回 workshop.json）
... -ChangeNote "修复：事件奖励覆写顺序"

# 改变可见性：private / public / unlisted / friends_only
... -Visibility public

# 只构建、校验、拷贝，不调用 ModUploader
... -NoUpload
```

脚本做的事，按顺序：

1. 结束 `SlayTheSpire2` 进程（`-SkipBuild` 时跳过）。
2. `dotnet build SeedReview.csproj -c Release`。
3. 校验 `SeedReview.csproj` 与 `SeedReview.json` 版本号一致。
4. 拷贝 `bin/Release/net9.0/SeedReview.dll`、`SeedReview.json` 和仓库根 `README.md` 到 `upload/SeedReview/content/`。
5. 若仓库根有 `image.png`，拷贝为工作区封面。
6. 校验 `workshop.json`、封面存在且 <1MB。
7. 在 `upload/` 目录运行 `ModUploader.exe upload -w upload\SeedReview`。
8. 输出工坊物品 ID 与链接。

当前 `workshop.json` 为 `public`，上传后立即公开。若想先内部检查，改用 `-Visibility private` 上传，确认后再用 `-Visibility public` 更新。

### 4. 上传后验证

- 脚本退出码为 `0`，终端打印“上传成功”和物品 ID。
- `upload/mod-uploader.log` 中没有 `Error`，且末尾出现 `Successfully uploaded`。
- `upload/SeedReview/mod_id.txt` 存在。第一次上传会新建；之后每次更新必须保持同一个 ID。
- 打开工坊页面检查：
  - 标题、简介、封面正确。
  - 更新说明是本次的 `changeNote`，不是 `None`。
  - Required Items 中有 RitsuLib。
  - 可见性符合预期。
- 订阅并启动游戏，确认工坊下载的版本能在 `mods/` 中正常加载，日志显示正确的版本号。
- `mods/SeedReview/` 中有 `README.md`，可作为玩家的使用说明。

## 常见问题

| 现象 | 原因与处理 |
|------|------------|
| `Steam initialization failed` | Steam 未启动/未登录，或 `steam_appid.txt`、`steam_api64.dll` 不在 `upload/`。启动 Steam 后重试。 |
| `Tried to upload to workshop item ... but it doesn't exist` | `mod_id.txt` 指向已删除的物品。确认要新建物品后删除 `upload/SeedReview/mod_id.txt` 再上传。 |
| 误建了新工坊物品 | 上传前 `mod_id.txt` 丢失。到工坊页面删除多余物品，恢复正确的 `mod_id.txt` 后重新上传。 |
| `There is no file named image.png` / 超过 1MB | 把合格封面放到仓库根 `image.png`，或直接放 `upload/SeedReview/image.png`。 |
| 版本号不一致 | 同步 `SeedReview.csproj` 与 `SeedReview.json` 的版本后重跑。 |
| 构建失败、DLL 被占用 | 关闭游戏；脚本会尝试结束进程，仍失败则手动结束 `SlayTheSpire2`。 |
| 上传成功但工坊内容缺失 | 检查 `upload/SeedReview/content/` 是否有 `SeedReview.dll`、`SeedReview.json` 与 `README.md`；不要手动改 `content/`，让脚本重新拷贝。 |
| 工坊页面没有更新说明 | `workshop.json` 的 `changeNote` 为空或被覆盖；用 `-ChangeNote` 明确传入。 |

## 重建上传工作区

`upload/` 中的二进制和工作区不在版本库中，缺失时：

1. 还原上传脚本：`git checkout -- upload/Upload-SeedReview.ps1`（脚本已纳入版本库）。
2. 准备上传器：从 `C:\Users\joyce\Documents\sts_mods\sts2-mod-uploader` 复制/构建 `ModUploader.exe` 到 `upload/`，
   同时确保 `steam_api64.dll` 与内容为 `2868840` 的 `steam_appid.txt` 在同目录。
3. 建工作区目录 `upload/SeedReview/`，放入 `workshop.json`、`image.png`（可从 `upload/template/` 复制后修改）。
4. `workshop.json` 至少包含：`title`、`description`、`visibility`、`changeNote`、`tags`、`dependencies`（`[3747602295]`）、`contentDescriptors`。
5. 不要预先创建 `mod_id.txt`，否则上传器会尝试更新一个不存在的物品；首次上传会自动生成。
6. 重新运行 `upload/Upload-SeedReview.ps1`。

也可以直接运行 `upload/ModUploader.exe new -w upload\SeedReview` 复制模板工作区（要求 exe 旁有 `template/`）；目标目录中已存在同名文件时会报错，建议先备份并保证目录为空。

## 禁止与反模式

- 不要删除或伪造 `mod_id.txt`（除非确实要新建工坊物品）。
- 不要修改 `SeedReview.json` 的 `id`，会导致设置和复盘存档失配。
- 不要只上传 DLL 而漏掉 `SeedReview.json` 和 `README.md`。
- 不要在游戏运行时构建。
- 不要把 `changeNote` 留空、留 `None` 或写成内部术语。
- 不要手动编辑 `upload/SeedReview/content/`，脚本每次都会覆盖。
- 上传前确认可见性；当前配置为 `public`，上传后会直接公开。
- 不要在上传后才补版本号；版本号必须进入本次上传的 DLL 与清单。

## 相关文档

- [构建与开发](../../../docs/development.md)（第 8 节：发布）
- [问题修复记录](../../../docs/bugfixes.md)
- [项目协作约定](../../../AGENTS.md)
- [用户说明](../../../README.md)
