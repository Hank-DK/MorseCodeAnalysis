# 產生免安裝版：單一執行檔，內含 .NET 執行環境，複製到沒有網路、沒有安裝 .NET 的 Windows 電腦也能執行。
# 用法：在專案根目錄執行 .\publish.ps1
$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot 'publish'
dotnet publish (Join-Path $PSScriptRoot 'src/MorseCodeAnalysis.App') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o $output
if ($LASTEXITCODE -ne 0) { throw '發佈失敗' }
Write-Host "完成：$(Join-Path $output 'MorseCodeAnalysis.App.exe')"
