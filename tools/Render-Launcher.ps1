<#
Draws the launcher's pages to PNG files without ever showing a window, so the layout can be checked
without taking the mouse or focus. Run with Windows PowerShell (powershell.exe), which is .NET Framework,
the same runtime players use:

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\Render-Launcher.ps1 -Out C:\temp\shots

It points the launcher at the local signed feed-out and a fake Steam folder under test-sandbox, then
puts back whatever settings.json was there before.
#>
param([Parameter(Mandatory)][string]$Out, [switch]$OldArmory, [switch]$Installed, [switch]$Install, [string]$Feed, [string]$FeedUrl, [string]$Language = 'en', [int]$WaitSeconds = 6)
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
if ($Installed) {
    # Lay the feed's files down the way an install would, so the page shows the up-to-date state.
    $manifest = Get-Content "$repo\feed-out\manifest.json" -Raw | ConvertFrom-Json
    foreach ($file in $manifest.files) {
        $dest = Join-Path $game $file.path
        New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
        Copy-Item -LiteralPath "$repo\feed-out\blobs\$($file.sha256)" -Destination $dest
    }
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

    $null = $vm.GetType().GetMethod('StartAsync', $flags).Invoke($vm, @())
    Wait-Ui $WaitSeconds
    Save-Shot 'main'

    if ($Install) {
        # Presses the main button (Download / Update / Repair) for real, into the fake Steam folder.
        $vm.PrimaryCommand.Execute($null)
        Wait-Ui $WaitSeconds
        Save-Shot 'after-install'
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
    if ($null -ne $saved) { [IO.File]::WriteAllBytes($settingsPath, $saved) } else { Remove-Item $settingsPath -ErrorAction SilentlyContinue }
    if ($null -ne $savedState) { [IO.File]::WriteAllBytes($statePath, $savedState) } else { Remove-Item $statePath -ErrorAction SilentlyContinue }
}
