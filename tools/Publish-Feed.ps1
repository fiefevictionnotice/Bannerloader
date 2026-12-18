<#
Packs, signs and (with -TokenFile) uploads a release of both Bloodhold mods.

  .\tools\Publish-Feed.ps1 -Source D:\clean                       # pack + sign only, into feed-out
  .\tools\Publish-Feed.ps1 -Source D:\clean -TokenFile <token>    # and upload to R2

-Source is a folder that holds clean copies named BHMod and BH.Armory, not folders Vortex manages.
Raise <Version> in BHMod\SubModule.xml for every release.

-AccountId and -Key default to the environment variables BANNERLOADER_CF_ACCOUNT (Cloudflare account id)
and BANNERLOADER_FEED_KEY (path of the private feed signing key). The upload finishes by downloading the public
manifest and signature and comparing them with the local ones, and fails loudly if they differ.
Upload order is blobs, then the signature, then the manifest, so players never see a manifest
that points at files that aren't there yet.
#>
param(
    [Parameter(Mandatory)][string]$Source,
    [string]$Notes,
    [string]$TokenFile,
    [string]$AccountId = $env:BANNERLOADER_CF_ACCOUNT,
    [string]$Key = $env:BANNERLOADER_FEED_KEY,
    [string]$Bucket = 'bloodhold',
    [string]$Prefix = 'bloodhold',
    [string]$Zone,
    [string]$PublicBase = 'https://pub-4311a9e777e54f76b3cf147522a9d6e7.r2.dev'
)
$ErrorActionPreference = 'Stop'
if (-not $Key) { throw 'Pass -Key or set BANNERLOADER_FEED_KEY to the private feed signing key file.' }
$repo = (Resolve-Path "$PSScriptRoot\..").Path
$out = "$repo\feed-out"
$dotnet9 = "$env:LOCALAPPDATA\Microsoft\dotnet9"
if (Test-Path $dotnet9) { $env:PATH = "$dotnet9;$env:PATH" }

$packArgs = @('run', '--project', "$repo\CILauncher.Pack", '-c', 'Release', '--', '--output', $out, '--key', $Key, '--map', "Modules/BHMod=$Source\BHMod", '--map', "Modules/BH.Armory=$Source\BH.Armory")
if ($Notes) { $packArgs += @('--notes', $Notes) }
dotnet @packArgs
if ($LASTEXITCODE -ne 0) { throw 'Pack failed. Nothing was uploaded.' }
if (-not $TokenFile) { Write-Host "Packed and signed into $out. Pass -TokenFile to upload."; return }

$account = $AccountId
if (-not $account) {
    # Only works when the token can also read the zone. An R2-only token needs -AccountId.
    $headers = @{ Authorization = "Bearer $((Get-Content -LiteralPath $TokenFile -Raw).Trim())" }
    $account = ((Invoke-RestMethod "https://api.cloudflare.com/client/v4/zones?name=$Zone" -Headers $headers).result | Select-Object -First 1).account.id
}
if (-not $account) { throw "Pass -AccountId (shown on the R2 overview page under Account Details)." }
dotnet run --project "$repo\CILauncher.Pack" -c Release -- upload --feed $out --token-file $TokenFile --account $account --bucket $Bucket --prefix $Prefix
if ($LASTEXITCODE -ne 0) { throw 'Upload failed. Players still see the previous release.' }

# Read it back the way a player's launcher will.
$bust = [guid]::NewGuid().ToString('N')
$liveManifest = (Invoke-WebRequest "$PublicBase/$Prefix/manifest.json?$bust").Content
$liveSig = (Invoke-WebRequest "$PublicBase/$Prefix/manifest.json.sig?$bust").Content
if ($liveManifest -is [byte[]]) { $liveManifest = [Text.Encoding]::UTF8.GetString($liveManifest) }
if ($liveSig -is [byte[]]) { $liveSig = [Text.Encoding]::ASCII.GetString($liveSig) }
if ($liveManifest -ne [IO.File]::ReadAllText("$out\manifest.json") -or $liveSig.Trim() -ne [IO.File]::ReadAllText("$out\manifest.json.sig").Trim()) {
    throw "The public feed at $PublicBase/$Prefix does not match what was just uploaded. Check caching on the domain."
}
Write-Host "Live: $PublicBase/$Prefix/manifest.json matches the signed local copy."
