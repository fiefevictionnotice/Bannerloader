<#
Opens the launcher against a local copy of the feed, with no Cloudflare account needed.

  .\tools\Test-Launcher.ps1             Sandbox: a fake Steam folder, so your real game is never touched.
                                        Download works. Play can't start a game here.
  .\tools\Test-Launcher.ps1 -RealGame   Your real Steam folder. Moves Modules\BHMod and BH.Armory aside first. See the README.

The feed stops when you close the launcher. Settings live in %LOCALAPPDATA%\BannerloaderModManager.
#>
param([switch]$RealGame, [string]$Feed = "$PSScriptRoot\..\feed-out", [int]$Port = 8765)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..").Path
$exe = "$repo\CILauncher\bin\Release\net48\BannerloaderModManager.exe"
if (-not (Test-Path $exe)) { throw "Build it first: $exe not found." }
if (-not (Test-Path "$Feed\manifest.json")) { throw "No feed at $Feed. Run CILauncher.Pack first." }

if ($RealGame) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath -replace '/', '\'
    $game = Join-Path $steam 'steamapps\common\Mount & Blade II Bannerlord'
    if (-not (Test-Path -LiteralPath "$game\Modules\Native\SubModule.xml")) { throw "Bannerlord not found under $steam." }
    $backup = "$repo\test-sandbox\modules-backup-$(Get-Date -Format yyyyMMdd-HHmmss)"
    foreach ($id in 'BHMod', 'BH.Armory') {
        if (Test-Path -LiteralPath "$game\Modules\$id") {
            New-Item -ItemType Directory -Force $backup | Out-Null
            Move-Item -LiteralPath "$game\Modules\$id" "$backup\$id"
            Write-Host "Moved Modules\$id to $backup"
        }
    }
} else {
    $steam = "$repo\test-sandbox\Steam"
    $game = "$steam\steamapps\common\Mount & Blade II Bannerlord"
    New-Item -ItemType Directory -Force "$game\bin\Win64_Shipping_Client", "$game\Modules\Native" | Out-Null
    if (-not (Test-Path -LiteralPath "$steam\steam.exe")) { Set-Content -LiteralPath "$steam\steam.exe" '' }
    if (-not (Test-Path -LiteralPath "$game\bin\Win64_Shipping_Client\Bannerlord.exe")) { Set-Content -LiteralPath "$game\bin\Win64_Shipping_Client\Bannerlord.exe" '' }
    Set-Content -LiteralPath "$game\Modules\Native\SubModule.xml" '<?xml version="1.0"?><Module><Name value="Native"/><Id value="Native"/><Version value="v1.0.0"/></Module>'
}

$data = "$env:LOCALAPPDATA\BannerloaderModManager"
New-Item -ItemType Directory -Force $data | Out-Null
@{
    manifestUrl = "http://127.0.0.1:$Port/manifest.json"
    steamPath = $steam
    gamePath = $game
    downloadConcurrency = 8
    requireOnlineCheck = $true
    language = 'en'
} | ConvertTo-Json | Set-Content "$data\settings.json" -Encoding utf8

$server = Start-Process node -ArgumentList "`"$repo\tools\serve-feed.js`"", "`"$((Resolve-Path $Feed).Path)`"", $Port -NoNewWindow -PassThru
try {
    Start-Sleep -Milliseconds 500
    Write-Host "Feed running. Opening the launcher against: $game"
    $app = Start-Process $exe -PassThru
    $app.WaitForExit()
} finally {
    Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
}
