# Hexa のリリースを作る。
#   1. Hexa.csproj の <Version> を上げる (例 1.0.1)
#   2. .\tools\publish-release.ps1            … ZIP を作るだけ (artifacts\Hexa-1.0.1-win-x64.zip)
#      .\tools\publish-release.ps1 -Upload    … ZIP を作って GitHub Releases に v1.0.1 として上げる (gh CLI を使う)
# アプリの「更新を確認」は、Releases の最新版のタグ (v1.0.1) と ZIP を見る。
param(
    [switch]$Upload,
    [string]$Notes = ""
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\Hexa\Hexa.csproj'

[xml]$xml = Get-Content -LiteralPath $project -Encoding UTF8
$version = ($xml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Hexa.csproj に <Version> がありません。' }
$tag = "v$version"
Write-Host "Hexa $version"

$out = Join-Path $repo "artifacts\publish\$version"
$zip = Join-Path $repo "artifacts\Hexa-$version-win-x64.zip"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
if (Test-Path $zip) { Remove-Item -Force $zip }

dotnet publish $project -c Release -r win-x64 -p:Platform=x64 --self-contained true -o $out
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish に失敗しました。' }
if (-not (Test-Path (Join-Path $out 'Hexa.exe'))) { throw "$out に Hexa.exe がありません。" }
# デバッグ用の .pdb は配らない
Get-ChildItem -LiteralPath $out -Recurse -Filter *.pdb | Remove-Item -Force

Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Write-Host "作成: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"

if ($Upload) {
    if (-not $Notes) { $Notes = "Hexa $version" }
    gh release create $tag $zip --title "Hexa $version" --notes $Notes
    if ($LASTEXITCODE -ne 0) { throw 'gh release create に失敗しました。' }
    Write-Host "アップロード: $tag"
}
