[CmdletBinding()]
param(
    [ValidateSet('Build','Verify','Publish')][string]$Target = 'Verify',
    [string]$FFmpegPath = ''
)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if ($FFmpegPath) {
        & (Join-Path $PSScriptRoot 'tools/Prepare-Media.ps1') -FFmpegPath $FFmpegPath
    } else {
        & (Join-Path $PSScriptRoot 'tools/Prepare-Media.ps1')
    }
    [xml]$projectXml = Get-Content -LiteralPath 'src/MegaModern.App/MegaModern.App.csproj' -Raw
    $releaseVersion = [string]$projectXml.Project.PropertyGroup.Version
    if ($releaseVersion -notmatch '^\d+\.\d+\.\d+$') { throw '发布版本号无效。' }
    $releaseRelative = "artifacts/releases/$releaseVersion/win-x64"
    & node 'tools/create-icon.mjs'
    if ($LASTEXITCODE -ne 0) { throw '图标生成失败。' }
    & dotnet build 'MegaModern.slnx' -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw '构建失败。' }
    if ($Target -ne 'Build') {
        & node 'tests/generate-fixtures.mjs' 'artifacts/tests'
        if ($LASTEXITCODE -ne 0) { throw '测试材料生成失败。' }
        & dotnet run --project 'tests/MegaModern.Tests/MegaModern.Tests.csproj' -c Release --no-build -- 'artifacts/tests'
        if ($LASTEXITCODE -ne 0) { throw '下载内核验证失败。' }
        $previewPath = Join-Path $PSScriptRoot "artifacts/preview-$releaseVersion"
        & dotnet 'src/MegaModern.App/bin/Release/net10.0-windows/MegaModern.dll' --render-preview $previewPath
        if ($LASTEXITCODE -ne 0) { throw '桌面界面验证失败。' }
    }
    if ($Target -eq 'Publish') {
        & dotnet publish 'src/MegaModern.App/MegaModern.App.csproj' -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=false' '-p:DebugType=None' '-p:DebugSymbols=false' -o $releaseRelative --nologo
        if ($LASTEXITCODE -ne 0) { throw '打包失败。' }
        foreach ($symbolName in @('MegaModern.pdb','MegaModern.Core.pdb')) {
            $symbolPath = Join-Path $PSScriptRoot "$releaseRelative/$symbolName"
            if (Test-Path -LiteralPath $symbolPath) { Remove-Item -LiteralPath $symbolPath }
        }
        Copy-Item -LiteralPath '使用说明.md' -Destination "$releaseRelative/使用说明.md"
        if (Test-Path -LiteralPath 'LICENSE') {
            Copy-Item -LiteralPath 'LICENSE' -Destination "$releaseRelative/LICENSE"
        }
        $releaseRoot = Join-Path $PSScriptRoot $releaseRelative
        $hashLines = foreach ($releaseFile in (Get-ChildItem -LiteralPath $releaseRoot -File -Recurse | Where-Object Name -ne 'SHA256.txt' | Sort-Object FullName)) {
            $hash = Get-FileHash -LiteralPath $releaseFile.FullName -Algorithm SHA256
            "$($hash.Hash)  $([System.IO.Path]::GetRelativePath($releaseRoot, $releaseFile.FullName))"
        }
        $hashLines | Set-Content -LiteralPath (Join-Path $releaseRoot 'SHA256.txt') -Encoding utf8
        $archivePath = Join-Path $PSScriptRoot "artifacts/MegaModern-$releaseVersion-win-x64.zip"
        if (Test-Path -LiteralPath $archivePath) { Remove-Item -LiteralPath $archivePath }
        & 7z a -tzip $archivePath "./$releaseRelative/*"
        if ($LASTEXITCODE -ne 0) { throw '便携压缩包生成失败。' }
    }
}
finally { Pop-Location }
