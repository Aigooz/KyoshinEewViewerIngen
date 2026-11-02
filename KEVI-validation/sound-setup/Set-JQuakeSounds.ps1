[CmdletBinding()]
param(
    [string] $SourceDirectory = 'D:\JQuake_1.8.4\sounds',
    [string] $ProjectDirectory = 'D:\1Project\KyoshinEewViewerIngen',
    [switch] $EewIntensityVoiceOnly
)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath (Join-Path $ProjectDirectory 'sounds\JQuake\jp\EEW1_地震检出.wav')) {
    throw 'The annotated sound preset is now applied automatically by the root KyoshinEewViewer.exe on its next startup. This legacy installer must not restore old filenames.'
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$destination = Join-Path $ProjectDirectory 'sounds\JQuake'
$configPath = Join-Path $env:APPDATA 'KyoshinEewViewer\config.json'
$before = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
$backupDirectory = Join-Path $PSScriptRoot ('Backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$null = New-Item -ItemType Directory -Path $backupDirectory
Copy-Item -LiteralPath $configPath -Destination (Join-Path $backupDirectory 'config.json')

$sourceFiles = @()
if (-not $EewIntensityVoiceOnly) {
    $sourceFiles = @(Get-ChildItem -LiteralPath $SourceDirectory -Recurse -File)
}
foreach ($file in $sourceFiles) {
    $relativePath = [IO.Path]::GetRelativePath($SourceDirectory, $file.FullName)
    $target = Join-Path $destination $relativePath
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            throw "An existing sound differs from its source: $relativePath"
        }
    }
    else {
        Copy-Item -LiteralPath $file.FullName -Destination $target
    }
}

$aliases = @{
    'jp\info\female\0.wav' = 'jp\Shindo0.wav'
    'jp\info\female\？.wav' = 'jp\Shindo0.wav'
    'jp\info\female\-.wav' = 'jp\Shindo0.wav'
    'jp\Tsunami_fore.wav' = 'jp\Shindo0.wav'
    'jp\Tsunami_adv.wav' = 'jp\Tsunami_1.wav'
    'jp\Tsunami_warn.wav' = 'jp\Tsunami_2.wav'
    'jp\Tsunami_major.wav' = 'jp\Tsunami_3.wav'
    'jp\Tsunami_none.wav' = 'jp\Tsunami_lifted.wav'
}
foreach ($alias in $aliases.GetEnumerator()) {
    $target = Join-Path $destination $alias.Key
    $source = Join-Path $destination $alias.Value
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $source).Hash) {
            throw "An existing sound alias differs: $($alias.Key)"
        }
    }
    else {
        Copy-Item -LiteralPath $source -Destination $target
    }
}

$mapping = @(
    @{ Category = 'KyoshinMonitor'; Event = 'WeakShakeDetected'; Label = '检测到震动（低于震度1）'; Path = 'jp\Shindo0.wav' }
    @{ Category = 'KyoshinMonitor'; Event = 'MediumShakeDetected'; Label = '检测到震动（震度1以上、低于3）'; Path = 'jp\Shindo1.wav' }
    @{ Category = 'KyoshinMonitor'; Event = 'StrongShakeDetected'; Label = '检测到震动（震度3以上、低于5弱）'; Path = 'jp\Shindo2.wav' }
    @{ Category = 'KyoshinMonitor'; Event = 'StrongerShakeDetected'; Label = '检测到震动（震度5弱以上）'; Path = 'jp\Shindo2.wav' }
    @{ Category = 'Eew'; Event = 'EewReceived'; Label = '收到紧急地震速报'; Path = 'jp\info\female\{int}.wav' }
    @{ Category = 'Eew'; Event = 'EewBeginReceived'; Label = '收到紧急地震速报（第1报）'; Path = 'jp\info\female\{int}.wav' }
    @{ Category = 'Eew'; Event = 'EewFinalReceived'; Label = '收到紧急地震速报（最终报）'; Path = 'jp\info\female\{int}.wav' }
    @{ Category = 'Eew'; Event = 'EewCanceled'; Label = '收到紧急地震速报（取消）'; Path = 'jp\EEW_canceled.wav' }
    @{ Category = 'Eew'; Event = 'EewWarningAnnounced'; Label = '发布紧急地震速报（警报）或达到级别时'; Path = 'jp\EEW2.wav' }
    @{ Category = 'Earthquake'; Event = 'Updated'; Label = '地震信息更新'; Path = 'jp\info\female\{int}.wav' }
    @{ Category = 'Earthquake'; Event = 'IntensityUpdated'; Label = '震度更新'; Path = 'jp\info\female\{int}.wav' }
    @{ Category = 'Tsunami'; Event = 'New'; Label = '发布海啸信息'; Path = 'jp\Tsunami_{lv}.wav' }
    @{ Category = 'Tsunami'; Event = 'Upgrade'; Label = '更新海啸警报／注意报'; Path = 'jp\Tsunami_{lv}.wav' }
    @{ Category = 'Tsunami'; Event = 'Downgrade'; Label = '解除海啸警报／注意报'; Path = 'jp\Tsunami_{lv}.wav' }
    @{ Category = 'Tsunami'; Event = 'Updated'; Label = '海啸信息更新'; Path = 'jp\Tsunami_{lv}.wav' }
)
if ($EewIntensityVoiceOnly) {
    $mapping = @($mapping | Where-Object {
        $_.Category -eq 'Eew' -and $_.Event -in @('EewReceived', 'EewBeginReceived', 'EewFinalReceived')
    })
}

$appPath = Join-Path $ProjectDirectory 'KyoshinEewViewer.exe'
$app = Get-Process -Name KyoshinEewViewer | Where-Object { $_.Path -eq $appPath } | Select-Object -First 1
if (-not $app) { throw 'The application is not running from the expected project directory.' }
$processCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
$main = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
    [System.Windows.Automation.TreeScope]::Children, $processCondition)
$settingsCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::NameProperty, '设置 - KyoshinEewViewer for ingen')
$settings = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $settingsCondition)
if (-not $settings) { throw 'The sound settings window must be open.' }
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$editCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Edit)

foreach ($item in $mapping) {
    $labelCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $item.Label)
    $check = $settings.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $labelCondition)
    if (-not $check) { throw "Sound control not found: $($item.Category)/$($item.Event)" }
    $group = $walker.GetParent($walker.GetParent($check))
    $expand = $group.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    Start-Sleep -Milliseconds 80
    $edit = $group.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)
    if (-not $edit) { throw "Sound path control not found: $($item.Event)" }
    $value = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $expectedPath = Join-Path $destination $item.Path
    $value.SetValue($expectedPath)
    $toggle = $check.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
        $toggle.Toggle()
    }
    if ($value.Current.Value -ne $expectedPath -or
        $toggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
        throw "Sound control verification failed: $($item.Event)"
    }
    Write-Output "Configured $($item.Category)/$($item.Event)"
}

# Closing only the settings window lets the application save its in-memory configuration.
$settings.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
Start-Sleep -Milliseconds 800
$after = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
foreach ($item in $mapping) {
    $saved = $after.Sounds.($item.Category).($item.Event)
    $previous = $before.Sounds.($item.Category).($item.Event)
    if (-not $saved.Enabled -or $saved.FilePath -ne (Join-Path $destination $item.Path)) {
        throw "Saved configuration verification failed: $($item.Event)"
    }
    if ($saved.Volume -ne $previous.Volume -or $saved.AllowMultiPlay -ne $previous.AllowMultiPlay) {
        throw "An unrelated sound setting changed: $($item.Event)"
    }
}
if (($after.Audio | ConvertTo-Json -Compress) -ne ($before.Audio | ConvertTo-Json -Compress)) {
    throw 'The master audio settings changed.'
}
foreach ($category in $before.Sounds.PSObject.Properties) {
    foreach ($event in $category.Value.PSObject.Properties) {
        $isMapped = @($mapping | Where-Object { $_.Category -eq $category.Name -and $_.Event -eq $event.Name }).Count -gt 0
        if (-not $isMapped -and
            ($event.Value | ConvertTo-Json -Compress) -ne
            ($after.Sounds.($category.Name).($event.Name) | ConvertTo-Json -Compress)) {
            throw "An unrelated alert changed: $($category.Name)/$($event.Name)"
        }
    }
}
foreach ($file in $sourceFiles) {
    $relativePath = [IO.Path]::GetRelativePath($SourceDirectory, $file.FullName)
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $destination $relativePath)).Hash) {
        throw "Copied file verification failed: $relativePath"
    }
}
foreach ($intensity in @('0', '1', '2', '3', '4', '5-', '5+', '6-', '6+', '7', '？', '-')) {
    if (-not (Test-Path -LiteralPath (Join-Path $destination "jp\info\female\$intensity.wav"))) {
        throw "Missing intensity sound: $intensity"
    }
}
foreach ($level in @('none', 'fore', 'adv', 'warn', 'major')) {
    if (-not (Test-Path -LiteralPath (Join-Path $destination "jp\Tsunami_$level.wav"))) {
        throw "Missing tsunami sound: $level"
    }
}
if (-not (Get-Process -Id $app.Id -ErrorAction SilentlyContinue)) {
    throw 'The application is no longer running.'
}
Write-Output "Verified $($sourceFiles.Count) original files, $($aliases.Count) aliases and $($mapping.Count) enabled sound events."
Write-Output "Configuration backup: $backupDirectory"
