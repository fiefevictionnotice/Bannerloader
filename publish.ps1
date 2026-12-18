param(
    [ValidateSet("win-x64")]
    [string]$Runtime = "win-x64"
)
$ErrorActionPreference = "Stop"
$dotnet9 = "$env:LOCALAPPDATA\Microsoft\dotnet9"
if (Test-Path $dotnet9) { $env:PATH = "$dotnet9;$env:PATH" }
$project = Join-Path $PSScriptRoot "CILauncher\CILauncher.csproj"
$built = Join-Path $PSScriptRoot "CILauncher\bin\Release\net48\BannerloaderModManager.exe"
$out = Join-Path $PSScriptRoot "CILauncher\bin\publish"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null
dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item $built (Join-Path $out "BannerloaderModManager.exe")
Write-Host "Launcher exe: $out\BannerloaderModManager.exe"
Write-Host "One file. Windows already has .NET Framework 4.8, so players do not need the runtime beside it."

# Sign with the self-made "NA Bannerlord Events" certificate when it is on this PC (public half: tools\bannerloader-codesign.cer).
# Windows does not trust it, so the SmartScreen warning stays; it only lets players compare the signer's thumbprint.
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object Subject -eq 'CN=NA Bannerlord Events, O=na-bl.com' | Select-Object -First 1
if ($cert) {
    Set-AuthenticodeSignature -FilePath (Join-Path $out "BannerloaderModManager.exe") -Certificate $cert -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com' | Out-Null
    Write-Host "Signed as $($cert.Subject), thumbprint $($cert.Thumbprint)."
} else { Write-Warning "Signing certificate not found: the exe is unsigned." }
