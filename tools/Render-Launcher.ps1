<#
Draws the launcher's pages to PNG files without ever showing a window, so the layout can be checked
without taking the mouse or focus. Run with Windows PowerShell (powershell.exe), which is .NET Framework,
the same runtime players use:

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\Render-Launcher.ps1 -Out C:\temp\shots

It points the launcher at the local signed feed-out and a fake Steam folder under test-sandbox, then
puts back whatever settings.json was there before.

Switching to the Steam Workshop copy:
  -Installed         the launcher's copy is in Modules (hard links to the feed's files, no extra disk space)
  -Workshop          both Workshop items are downloaded and hold the live release
  -WorkshopPartial   with -Workshop: Steam is still downloading (the Event mod's DLLs are missing)
  -Switch            presses USE WORKSHOP VERSION on the banner
  -Keep              presses KEEP LAUNCHER COPY on the banner
  -GameOpen          the launcher is told Bannerlord is running (otherwise it is told it is not)

The launcher never looks at the real process list here, so a game that is open on this PC is neither seen
nor closed by a test.
#>
param([Parameter(Mandatory)][string]$Out, [switch]$OldArmory, [switch]$Installed, [switch]$Install, [switch]$Workshop, [switch]$WorkshopPartial, [switch]$Switch, [switch]$Keep, [switch]$GameOpen, [string]$Feed, [string]$FeedUrl, [string]$Language = 'en', [int]$WaitSeconds = 6)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..").Path
$exe = "$repo\CILauncher\bin\Release\net48\BannerloaderModManager.exe"
New-Item -ItemType Directory -Force $Out | Out-Null

$steam = "$repo\test-sandbox\RenderSteam"
$game = "$steam\steamapps\common\Mount & Blade II Bannerlord"
if (Test-Path $steam) { Remove-Item -LiteralPath $steam -Recurse -Force }
New-Item -ItemType Directory -Force "$game\bin\Win64_Shipping_Client", "$game\Modules\Native" | Out-Null
Set-Content -LiteralPath "$steam\steam.exe" ''
Set-Content -LiteralPath "$game\bin\Win64_Shipping_Client\Bannerlord.exe" ''
Set-Content -LiteralPath "$game\Modules\Native\SubModule.xml" '<?xml version="1.0"?><Module><Name value="Native"/><Id value="Native"/><Version value="v1.0.0"/></Module>'
if ($OldArmory) {
    $armory = "$steam\steamapps\workshop\content\261550\3745005399"
    New-Item -ItemType Directory -Force $armory | Out-Null
    Set-Content -LiteralPath "$armory\SubModule.xml" '<?xml version="1.0"?><Module><Name value="Event Armory"/><Id value="HCAMod.Armory"/><Version value="v1.0.6"/></Module>'
}
$workshopItems = @{ 'BHMod' = '3856008777'; 'BH.Armory' = '3856008327' }
$workshopRoot = "$steam\steamapps\workshop\content\261550"
if ($Installed -or $Workshop) {
    # Lay the feed's files down the way an install (Modules) or Steam (Workshop) would. Hard links, so the
    # 8 GB is not copied; deleting a link later leaves the feed's own file alone.
    $manifest = Get-Content "$repo\feed-out\manifest.json" -Raw | ConvertFrom-Json
    $made = @{}
    foreach ($file in $manifest.files) {
        $source = "$repo\feed-out\blobs\$($file.sha256)"
        $parts = $file.path -split '[\\/]', 3
        $targets = @()
        if ($Installed) { $targets += (Join-Path $game $file.path) }
        if ($Workshop -and $workshopItems.ContainsKey($parts[1])) {
            if (-not ($WorkshopPartial -and $parts[1] -eq 'BHMod' -and $parts[2] -match '^bin[\\/]')) {
                $targets += (Join-Path "$workshopRoot\$($workshopItems[$parts[1]])" $parts[2])
            }
        }
        foreach ($dest in $targets) {
            $folder = Split-Path $dest
            if (-not $made.ContainsKey($folder)) { [IO.Directory]::CreateDirectory($folder) | Out-Null; $made[$folder] = 1 }
            New-Item -ItemType HardLink -Path $dest -Value $source | Out-Null
        }
    }
}
function Count-Files([string]$path) { if (Test-Path -LiteralPath $path) { (Get-ChildItem -LiteralPath $path -Recurse -File | Measure-Object).Count } else { 'absent' } }
function Show-Folders([string]$when) {
    "$when : Modules\BHMod=$(Count-Files "$game\Modules\BHMod") Modules\BH.Armory=$(Count-Files "$game\Modules\BH.Armory") Workshop Event=$(Count-Files "$workshopRoot\3856008777") Workshop Armory=$(Count-Files "$workshopRoot\3856008327") feed blobs=$(Count-Files "$repo\feed-out\blobs")"
}

$data = "$env:LOCALAPPDATA\BannerloaderModManager"
New-Item -ItemType Directory -Force $data | Out-Null
$settingsPath = "$data\settings.json"
$saved = if (Test-Path $settingsPath) { [IO.File]::ReadAllBytes($settingsPath) } else { $null }
$statePath = "$data\feed-state.json"
$savedState = if (Test-Path $statePath) { [IO.File]::ReadAllBytes($statePath) } else { $null }
if (-not $Feed) { $Feed = "$repo\feed-out" }
if (-not $FeedUrl) { $FeedUrl = ([Uri]"$((Resolve-Path $Feed).Path)\manifest.json").AbsoluteUri }
@{ manifestUrl = $feedUrl; steamPath = $steam; gamePath = $game; downloadConcurrency = 8; requireOnlineCheck = $true; language = $Language } |
    ConvertTo-Json | Set-Content $settingsPath -Encoding utf8

try {
    Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml
    # A real app gets this from Application.Run; without it, awaits resume off the UI thread.
    [Threading.SynchronizationContext]::SetSynchronizationContext((New-Object System.Windows.Threading.DispatcherSynchronizationContext))
    $asm = [Reflection.Assembly]::LoadFrom($exe)
    [System.Windows.Application]::ResourceAssembly = $asm
    $app = $asm.CreateInstance('CILauncher.App')
    $app.InitializeComponent()
    $window = $asm.CreateInstance('CILauncher.MainWindow')
    $flags = [Reflection.BindingFlags]'Instance,NonPublic,Public'
    $vm = $window.GetType().GetField('_viewModel', $flags).GetValue($window)

    function Wait-Ui([double]$seconds) {
        $frame = New-Object System.Windows.Threading.DispatcherFrame
        $timer = New-Object System.Windows.Threading.DispatcherTimer
        $timer.Interval = [TimeSpan]::FromSeconds($seconds)
        $timer.Add_Tick({ $frame.Continue = $false }.GetNewClosure())
        $timer.Start()
        [System.Windows.Threading.Dispatcher]::PushFrame($frame)
        $timer.Stop()
    }

    function Save-Shot([string]$name) {
        $size = New-Object System.Windows.Size 1120, 760
        $root = $window.Content
        $root.Measure($size)
        $root.Arrange((New-Object System.Windows.Rect $size))
        $root.UpdateLayout()
        Wait-Ui 0.3
        $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap 1120, 760, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
        $visual = New-Object System.Windows.Media.DrawingVisual
        $context = $visual.RenderOpen()
        $context.DrawRectangle([System.Windows.Media.Brushes]::Black, $null, (New-Object System.Windows.Rect $size))
        $context.DrawRectangle((New-Object System.Windows.Media.VisualBrush $root), $null, (New-Object System.Windows.Rect $size))
        $context.Close()
        $bitmap.Render($visual)
        $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
        $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream = [IO.File]::Create("$Out\$name.png")
        $encoder.Save($stream)
        $stream.Close()
        "saved $Out\$name.png"
    }

    # The install record of this fake game folder, left by an earlier run, would change what the page shows.
    $core = [AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq 'CILauncher.Core' } | Select-Object -First 1
    if (-not $core) { $core = [Reflection.Assembly]::Load('CILauncher.Core') }
    $recordPath = $core.GetType('CILauncher.Core.InstallRecordStore').GetMethod('PathFor').Invoke($null, @($game))
    Remove-Item -LiteralPath $recordPath -ErrorAction SilentlyContinue
    if ($Installed) {
        # What the launcher writes after its own install. Without it the page first hashes all 8 GB.
        $record = @{ version = $manifest.version; manifestUrl = $FeedUrl; gamePath = $game; files = @($manifest.files | ForEach-Object { @{ path = $_.path; size = $_.size; sha256 = $_.sha256 } }) }
        New-Item -ItemType Directory -Force (Split-Path $recordPath) | Out-Null
        $record | ConvertTo-Json -Depth 4 -Compress | Set-Content -LiteralPath $recordPath -Encoding utf8
    }
    $open = [bool]$GameOpen
    $probe = [Func[bool]] { $open }.GetNewClosure()
    $core.GetType('CILauncher.Core.GameLauncher').GetField('RunningProbe', [Reflection.BindingFlags]'Static,NonPublic').SetValue($null, $probe)

    # Waits until the launcher has finished what it is doing (a check, an install, a removal).
    function Wait-Idle([int]$maxSeconds = 600) {
        $running = $vm.GetType().GetField('_running', $flags)
        $deadline = (Get-Date).AddSeconds($maxSeconds)
        Wait-Ui 0.5
        while ($running.GetValue($vm) -ne 0 -and (Get-Date) -lt $deadline) { Wait-Ui 0.5 }
        Wait-Ui 0.5
    }
    function Show-State([string]$when) {
        "$when : " + (('Headline', 'Detail', 'StatusLabel', 'PrimaryLabel', 'InstalledVersionText', 'RemoteVersionText', 'FoundText', 'ShowWorkshopOffer', 'Error') | ForEach-Object { "$_=[$($vm.GetType().GetProperty($_).GetValue($vm))]" }) -join ' '
    }

    $null = $vm.GetType().GetMethod('StartAsync', $flags).Invoke($vm, @())
    Wait-Ui $WaitSeconds
    Wait-Idle
    Save-Shot 'main'
    Show-State 'start'
    Show-Folders 'start'

    if ($Switch) {
        # Presses USE WORKSHOP VERSION. No dialog: the banner is the question.
        $vm.UseWorkshopCommand.Execute($null)
        Wait-Idle
        Save-Shot 'after-switch'
        Show-State 'after switch'
        Show-Folders 'after switch'
        "install record still there: $(Test-Path -LiteralPath $recordPath)"
    }
    if ($Keep) {
        $vm.KeepLauncherCopyCommand.Execute($null)
        Wait-Ui 0.5
        Save-Shot 'after-keep'
        Show-State 'after keep'
        Show-Folders 'after keep'
        "settings.json: " + ((Get-Content $settingsPath -Raw) -replace '\s+', ' ')
    }

    if ($Install) {
        # Presses the main button (Download / Update / Repair) for real, into the fake Steam folder.
        $vm.PrimaryCommand.Execute($null)
        Wait-Ui $WaitSeconds
        Wait-Idle 1800
        Save-Shot 'after-install'
        Show-State 'after install'
        Show-Folders 'after install'
        foreach ($id in 'BHMod', 'BH.Armory') { "installed files in ${id}: " + (Get-ChildItem -LiteralPath "$game\Modules\$id" -Recurse -File -ErrorAction SilentlyContinue | Measure-Object).Count }
    }

    $null = $window.GetType().GetMethod('EditSettingsAsync', $flags).Invoke($window, @())
    Wait-Ui 0.5
    Save-Shot 'settings'
    $vm.HideSettingsPage()

    $tab = $vm.GetType().GetProperties($flags) | Where-Object { $_.Name -match 'Server' -and $_.PropertyType -eq [bool] -and $_.CanWrite }
    "bool server properties: " + (($tab | ForEach-Object Name) -join ', ')
    "view model state: " + (($vm.GetType().GetProperties($flags) | Where-Object { $_.PropertyType -in [string], [bool] -and $_.GetIndexParameters().Count -eq 0 } | ForEach-Object { "$($_.Name)=$($_.GetValue($vm))" }) -join '; ')
}
finally {
    if ($recordPath) { Remove-Item -LiteralPath $recordPath -ErrorAction SilentlyContinue }
    if ($null -ne $saved) { [IO.File]::WriteAllBytes($settingsPath, $saved) } else { Remove-Item $settingsPath -ErrorAction SilentlyContinue }
    if ($null -ne $savedState) { [IO.File]::WriteAllBytes($statePath, $savedState) } else { Remove-Item $statePath -ErrorAction SilentlyContinue }
}
