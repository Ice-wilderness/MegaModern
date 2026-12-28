[CmdletBinding()]
param([string]$FFmpegPath)
$ErrorActionPreference = 'Stop'
if (-not $FFmpegPath) {
    $mediaCommand = Get-Command ffmpeg -ErrorAction Stop
    $mediaItem = Get-Item -LiteralPath $mediaCommand.Source
    $FFmpegPath = if ($mediaItem.Target) { [string]$mediaItem.Target } else { $mediaItem.FullName }
}
$mediaHash = (Get-FileHash -LiteralPath $FFmpegPath -Algorithm SHA256).Hash
if ($mediaHash -ne 'D1E2A156261ECC675081943197A85F08F2868784A0AF499171EDE89353EDAD31') {
    throw '视频组件与已验证版本不一致。需要 Gyan FFmpeg 8.1 full build；请按 third-party/FFmpeg.md 核对来源，升级需重新验证并更新哈希。'
}
$mediaRoot = Split-Path (Split-Path $FFmpegPath)
$licensePath = Join-Path $mediaRoot 'LICENSE'
$readmePath = Join-Path $mediaRoot 'README.txt'
if (-not (Test-Path -LiteralPath $licensePath) -or -not (Test-Path -LiteralPath $readmePath)) { throw '视频组件缺少许可证或来源说明，请使用完整的官方链接构建包。' }
$mediaOutput = Join-Path $PSScriptRoot '../artifacts/media-runtime'
New-Item -ItemType Directory -Path $mediaOutput -Force | Out-Null
Copy-Item -LiteralPath $FFmpegPath -Destination (Join-Path $mediaOutput 'ffmpeg.exe') -Force
Copy-Item -LiteralPath $licensePath -Destination (Join-Path $mediaOutput 'FFmpeg-LICENSE.txt') -Force
Copy-Item -LiteralPath $readmePath -Destination (Join-Path $mediaOutput 'FFmpeg-build.txt') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../third-party/FFmpeg.md') -Destination (Join-Path $mediaOutput '组件说明.md') -Force
Write-Output '已准备并校验 FFmpeg 8.1 视频预览组件。'
