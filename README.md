# Bannerloader Mod Manager

Windows launcher that installs and updates **Bloodhold Event** (`BHMod`) and **Bloodhold Armory** (`BH.Armory`), then starts Bannerlord multiplayer with them. Based on [CI Modpack Launcher](https://github.com/Samblues/CI-Mod-Launcher). See [CREDITS.md](CREDITS.md).

Download the built launcher: https://na-bl.com/launcher

## License

The launcher code in this repository is released under the **GNU General Public License v3.0** ([LICENSE](LICENSE)), on top of the upstream author's permission described in [CREDITS.md](CREDITS.md).

The license covers the launcher only. The mods it downloads (Bloodhold Event, Bloodhold Armory) and their art, maps and other assets are separate works. They are not part of this repository and are not licensed under the GPL by it.

## How it works

The launcher reads `manifest.json` and `manifest.json.sig` from `https://pub-4311a9e777e54f76b3cf147522a9d6e7.r2.dev/bloodhold/` (a Cloudflare R2 bucket), checks the signature, then installs both mods into `Modules\BHMod` and `Modules\BH.Armory` and verifies each file's SHA-256. Play stays blocked until everything matches.

- **No Workshop step.** The game loads the copy in `Modules` even when the player is subscribed, so Workshop folders are only read, never written.
- **Switch to the Workshop copy.** When both Workshop items are downloaded and hold the live release, the launcher offers to remove its own copy from `Modules` so Steam keeps the mods up to date. It checks the Workshop copy again before it deletes anything. Settings has the same removal as a button.
- **Reuses what's there.** Files with the same name, size and hash in a Workshop copy or the old HCA/HRBH mods are copied instead of downloaded.
- **Adopts a manual install.** If the right version is already in `Modules`, the launcher hashes it and keeps it when every file matches.
- **Dropped connections** are retried five times and carry on from the last byte. Stopping and starting again also carries on.
- **The old mods** (`HCAMod`, `HCAMod.Armory`) are never launched or offered. They are not deleted.
- The version shown is BHMod's. If files change without a version change, players are still asked to update.

## Security

- **Signed feed.** The manifest must be signed with the mod team's private key (ECDSA P-256). The matching public key is built into the exe (`FeedTrust.cs`). The manifest lists every file's SHA-256, so the one signature covers the whole mod. Taking over the bucket, the DNS name or the TLS certificate is not enough to push files to players.
- **No rollback.** The launcher remembers the newest release date it has seen (`feed-state.json`) and refuses an older manifest, even a validly signed one.
- **No silent updates.** Nothing downloads until the player clicks Download, Update or Repair.
- **Review before installing (opt-in, in Settings).** Shows the version change, the signing key, file counts and the SHA-256 of every `.dll` and `.exe` that changes, then asks.
- **Narrow reach.** A feed can only change `Modules/BHMod` and `Modules/BH.Armory`, and can only start `Bannerlord.exe` with a module list. The launcher does not update itself and never asks for administrator rights.

Feed signing key fingerprint: `8149a4da3335ab03` (name `2026-12`). The private key is not in this repository.

The released exe is signed with a self-made certificate, `CN=NA Bannerlord Events, O=na-bl.com`, thumbprint `00168FD973D209120C0AA4D05D6F794D27811EAE` (public half: `tools\bannerloader-codesign.cer`). Windows does not trust a self-made certificate, so SmartScreen still warns. The thumbprint only lets you check that a copy is the one published here.

## Build

Needs the .NET 9 SDK. The .NET Framework 4.8 reference files come from NuGet.

```powershell
dotnet test CILauncher.Core.Tests\CILauncher.Core.Tests.csproj -c Release
.\publish.ps1
```

`publish.ps1` signs the exe only when the signing certificate is on the PC. Your own build is unsigned.

Set `BML_E2E_MODULE` to a clean `BHMod` folder to run the end-to-end test on real files.

## Use it for your own mod

Change the feed address in `CILauncher.Core\FeedAddress.cs`, the module names, and the trusted key in `CILauncher.Core\FeedTrust.cs`. Make a key with `CILauncher.Pack keygen`, add the printed line to `FeedTrust.BuiltIn`, and keep the private key offline. If it is lost, players need a new launcher build. If it is stolen, the thief can sign updates.

## Publish a release

Pack from a folder that holds clean copies named `BHMod` and `BH.Armory`, not live folders managed by Vortex. Raise `<Version>` in `BHMod\SubModule.xml` for every release.

```powershell
$env:BANNERLOADER_FEED_KEY = '<private key file>'
$env:BANNERLOADER_CF_ACCOUNT = '<Cloudflare account id>'
.\tools\Publish-Feed.ps1 -Source D:\clean                         # pack + sign into feed-out
.\tools\Publish-Feed.ps1 -Source D:\clean -TokenFile <token file>  # and upload
```

Uploads go through R2's S3 API in 64 MB parts. Only blobs that aren't there yet are sent. Old blobs are not deleted from the bucket.

## Test without Cloudflare

Needs Node.js. `feed-out` must be packed and signed first.

```powershell
.\tools\Test-Launcher.ps1             # fake Steam folder, real game untouched
.\tools\Test-Launcher.ps1 -RealGame   # real game; moves both Bloodhold folders aside first
```

To check the pages without opening a window, draw them to PNG files. `-Install` presses the main button for real, into a fake Steam folder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\Render-Launcher.ps1 -Out C:\temp\shots -Install
```

## Known gaps

- Direct join needs game-side code that isn't written. The Servers tab is hidden until then (`_showServerTab` in `MainWindowViewModel.cs`).
- The internal `CILauncher` namespaces and folder names are unchanged from upstream.
