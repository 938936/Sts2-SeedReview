#requires -Version 5.1
<#
.SYNOPSIS
    构建 SeedReview 并把二进制文件拷贝到上传工作区，然后调用 ModUploader 上传到创意工坊。

.DESCRIPTION
    - 默认会先关闭游戏（否则 SeedReview.dll 被占用无法构建），再执行 Release 构建。
    - 校验 SeedReview.csproj 与 SeedReview.json 的版本号一致。
    - 把 bin/Release/net9.0/SeedReview.dll、SeedReview.json 和用户说明 README.md 拷贝到 upload/SeedReview/content。
    - 如果仓库根目录存在 image.png，则拷贝为工坊封面。
    - 用 upload/ModUploader.exe 上传 upload/SeedReview 工作区。
    - 首次上传会在工作区生成 mod_id.txt；之后再次运行会更新同一个创意工坊物品。

.PARAMETER SkipBuild
    跳过构建，直接上传 content 中已有的文件。

.PARAMETER ChangeNote
    本次上传的更新说明，会写入 workshop.json 的 changeNote。

.PARAMETER Visibility
    覆盖 workshop.json 中的可见性：private / public / unlisted / friends_only。

.PARAMETER NoUpload
    只构建并拷贝文件，不调用 ModUploader。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File upload\Upload-SeedReview.ps1
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [string]$ChangeNote,
    [ValidateSet('private', 'public', 'unlisted', 'friends_only')]
    [string]$Visibility,
    [switch]$NoUpload
)

$ErrorActionPreference = 'Stop'

$uploadRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $uploadRoot
$workspace = Join-Path $uploadRoot 'SeedReview'
$contentDir = Join-Path $workspace 'content'
$workshopJsonPath = Join-Path $workspace 'workshop.json'
$previewImage = Join-Path $workspace 'image.png'
$uploader = Join-Path $uploadRoot 'ModUploader.exe'

$projectPath = Join-Path $repoRoot 'SeedReview.csproj'
$manifestPath = Join-Path $repoRoot 'SeedReview.json'
$readmePath = Join-Path $repoRoot 'README.md'
$builtDll = Join-Path $repoRoot 'bin\Release\net9.0\SeedReview.dll'

function Write-Step([string]$message) {
    Write-Host "==> $message" -ForegroundColor Cyan
}

# 1. 构建
if (-not $SkipBuild) {
    Write-Step '关闭正在运行的游戏'
    Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue | Stop-Process -Force

    Write-Step '构建 SeedReview (Release)'
    dotnet build $projectPath -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "构建失败（exit code $LASTEXITCODE），未执行上传。"
    }
}
else {
    Write-Step '跳过构建（-SkipBuild）'
}

if (-not (Test-Path $builtDll)) {
    throw "找不到 $builtDll，请先构建或去掉 -SkipBuild 参数。"
}

if (-not (Test-Path $manifestPath)) {
    throw "找不到模组清单 $manifestPath。"
}

if (-not (Test-Path $readmePath)) {
    throw "找不到用户说明 $readmePath。"
}

# 版本号必须与清单一致，避免上传了 DLL 与 manifest 版本不匹配的包
$csprojRaw = Get-Content -LiteralPath $projectPath -Raw -Encoding UTF8
if ($csprojRaw -notmatch '<Version>\s*([^<]+?)\s*</Version>') {
    throw "在 $projectPath 中找不到 <Version> 节点。"
}
$projectVersion = $Matches[1]
$manifestVersion = (Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json).version

if ($projectVersion -ne $manifestVersion) {
    throw "版本号不一致：SeedReview.csproj=$projectVersion，SeedReview.json=$manifestVersion，请先同步后再上传。"
}

Write-Step "版本号：$projectVersion"

# 2. 拷贝二进制与封面到工作区
Write-Step "拷贝文件到 $contentDir"
New-Item -ItemType Directory -Force -Path $contentDir | Out-Null
Copy-Item -LiteralPath $builtDll -Destination $contentDir -Force
Copy-Item -LiteralPath $manifestPath -Destination $contentDir -Force
Copy-Item -LiteralPath $readmePath -Destination $contentDir -Force

$repoImage = Join-Path $repoRoot 'image.png'
if (Test-Path $repoImage) {
    Copy-Item -LiteralPath $repoImage -Destination $previewImage -Force
    Write-Step "封面图：$repoImage"
}

Get-ChildItem -LiteralPath $contentDir |
    Select-Object Name, Length, LastWriteTime |
    Format-Table -AutoSize |
    Out-String |
    Write-Host

# 3. 校验上传工作区
if (-not (Test-Path $workshopJsonPath)) {
    throw "找不到 $workshopJsonPath。"
}

if (-not (Test-Path $previewImage)) {
    throw "找不到封面图 $previewImage（必须存在且小于 1MB）。"
}

if ((Get-Item -LiteralPath $previewImage).Length -ge 1MB) {
    throw "封面图 $previewImage 超过 1MB，Steam 会拒绝上传。"
}

# 4. 可选：覆盖上传配置
if ($ChangeNote -or $Visibility) {
    Write-Step '更新 workshop.json'
    $config = Get-Content -LiteralPath $workshopJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json

    if ($ChangeNote) {
        $config.changeNote = $ChangeNote
    }
    if ($Visibility) {
        $config.visibility = $Visibility
    }

    $json = $config | ConvertTo-Json -Depth 10
    [System.IO.File]::WriteAllText($workshopJsonPath, $json, [System.Text.UTF8Encoding]::new($false))
}

if ($NoUpload) {
    Write-Step '已指定 -NoUpload，跳过上传'
    Write-Host "工作区已就绪：$workspace" -ForegroundColor Green
    exit 0
}

if (-not (Test-Path $uploader)) {
    throw "找不到 ModUploader：$uploader。"
}

# 5. 上传（在工作区所在目录运行，保证 steam_api64.dll 与日志可被找到）
Write-Step "上传到创意工坊：$workspace"
Push-Location $uploadRoot
try {
    & $uploader upload -w $workspace
    $exitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($exitCode -ne 0) {
    Write-Host "上传失败（exit code $exitCode），详情见 $uploadRoot\mod-uploader.log" -ForegroundColor Red
    exit $exitCode
}

$modIdPath = Join-Path $workspace 'mod_id.txt'
if (Test-Path $modIdPath) {
    $modId = (Get-Content -LiteralPath $modIdPath -Raw).Trim()
    Write-Host "上传成功，创意工坊物品 ID：$modId" -ForegroundColor Green
    Write-Host "https://steamcommunity.com/sharedfiles/filedetails/?id=$modId"
}
else {
    Write-Host '上传成功。' -ForegroundColor Green
}
