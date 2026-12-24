<#
.SYNOPSIS
  以真正的 WiFiAutoRenew.exe 對本機模擬入口驗證：首次登入、到期、自動重新登入。
.DESCRIPTION
  使用暫存資料夾與示範帳密，不讀寫正式設定，也不更動開機啟動。約需 1 分鐘。
  執行前請先結束正在執行的 WiFiAutoRenew。
#>
param([int]$SessionSeconds = 20, [int]$Port = 18080, [switch]$KeepRunning)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'publish\WiFiAutoRenew.exe'
$simulator = Join-Path $root 'src\WiFiAutoRenew.PortalSimulator\bin\Release\net10.0\WiFiAutoRenew.PortalSimulator.dll'
foreach ($file in $exe, $simulator) { if (-not (Test-Path $file)) { throw "找不到 $file，請先執行 scripts\Publish.ps1" } }
if (Get-Process WiFiAutoRenew -ErrorAction Ignore) { throw 'WiFiAutoRenew 正在執行，請先從系統列結束。' }

$dotnet = (Get-Command dotnet -ErrorAction Ignore)?.Source ?? (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
$data = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "WiFiAutoRenew-e2e-$([guid]::NewGuid().ToString('N'))")).FullName

@{
    PortalHost = "127.0.0.1:$Port"; ProbeIntervalSeconds = 10; ExpiryCheckSeconds = 0; RequireWifiAdapter = $false
    NotificationEnabled = $false; VerboseErrors = $true
    ProbeEndpoints = @(@{ Url = "http://localhost:$Port/connecttest.txt"; ExpectedBody = 'Microsoft Connect Test' })
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $data 'settings.json')

Add-Type -AssemblyName System.Security
$plain = [Text.Encoding]::UTF8.GetBytes('{"Username":"demo","Password":"demo-pass"}')
$entropy = [Text.Encoding]::UTF8.GetBytes('WiFiAutoRenew.credentials.v1')
[IO.File]::WriteAllBytes((Join-Path $data 'credentials.dat'), [Security.Cryptography.ProtectedData]::Protect($plain, $entropy, 'CurrentUser'))

$portal = Start-Process $dotnet -ArgumentList "`"$simulator`"", $Port, $SessionSeconds -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $data 'portal.txt')
$env:WIFIAUTORENEW_DATA_DIR = $data
$app = $null
try {
    Start-Sleep -Seconds 2
    $app = Start-Process $exe -PassThru
    $deadline = (Get-Date).AddSeconds($SessionSeconds + 45)
    do {
        Start-Sleep -Seconds 1
        $log = (Get-ChildItem (Join-Path $data 'logs') -Filter *.log -ErrorAction Ignore | Get-Content) -join "`n"
        $logins = [regex]::Matches($log, 'Authentication Successful').Count
        if ($app.HasExited) { throw "WiFiAutoRenew.exe 提早結束，結束代碼 $($app.ExitCode)" }
    } until ($logins -ge 2 -or (Get-Date) -gt $deadline)

    $log
    '--- portal'; Get-Content (Join-Path $data 'portal.txt')
    $second = Start-Process $exe -PassThru
    $secondExited = $second.WaitForExit(10000)

    $leaks = 'demo-pass', 'se_enc', 'loginvalue', 'umac', 'portal_sid' | Where-Object { $log.Contains($_) }
    $results = [ordered]@{
        '首次登入與到期後自動重新登入' = $logins -ge 2
        '第二個執行個體自動結束'       = $secondExited -and -not $app.HasExited
        'Log 不含敏感資料'             = -not $leaks
    }
    '--- result'
    $results.GetEnumerator() | ForEach-Object { '{0}  {1}' -f ($_.Value ? 'PASS' : 'FAIL'), $_.Key }
    if ($KeepRunning) { "app=$($app.Id) portal=$($portal.Id) data=$data" }
    if ($results.Values -contains $false) { exit 1 }
}
finally {
    $env:WIFIAUTORENEW_DATA_DIR = $null
    if (-not $KeepRunning) {
        foreach ($process in $app, $portal) { if ($process -and -not $process.HasExited) { $process.Kill(); $process.WaitForExit() } }
        Remove-Item -Recurse -Force $data
    }
}
