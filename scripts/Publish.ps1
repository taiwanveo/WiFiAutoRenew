<#
.SYNOPSIS
  執行測試並產生單一 EXE：publish\WiFiAutoRenew.exe
.PARAMETER SkipTests
  只編譯，不執行測試。正式發佈請勿使用。
#>
param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = Join-Path $root 'publish'

# PATH 沒有 dotnet 時，使用官方安裝腳本的使用者目錄。
$dotnet = (Get-Command dotnet -ErrorAction Ignore)?.Source ?? (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
if (-not (Test-Path $dotnet)) { throw '找不到 .NET 10 SDK，請先安裝：https://dotnet.microsoft.com/download/dotnet/10.0' }
$env:DOTNET_ROOT = Split-Path $dotnet -Parent
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

function Invoke-Dotnet {
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) 失敗，結束代碼 $LASTEXITCODE" }
}

Push-Location $root
try {
    if (-not $SkipTests) {
        Invoke-Dotnet run --project src/WiFiAutoRenew.Tests -c Release
    }

    Invoke-Dotnet publish src/WiFiAutoRenew.App/WiFiAutoRenew.App.csproj -c Release -r win-x64 --self-contained true `
        /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true -o $output --nologo
}
finally { Pop-Location }

$exe = Get-Item (Join-Path $output 'WiFiAutoRenew.exe')
$extra = Get-ChildItem $output -File | Where-Object Name -ne $exe.Name
if ($extra) { throw "發佈目錄出現額外檔案：$($extra.Name -join ', ')" }
'{0}  {1:N1} MB  SHA256 {2}' -f $exe.FullName, ($exe.Length / 1MB), (Get-FileHash $exe).Hash
