[CmdletBinding()]
param(
    [switch]$BlankPage,
    [switch]$Motion,
    [switch]$ObserveApplied,
    [hashtable]$PageBinding,
    [ValidateRange(0,60)][int]$WaitSeconds = 15
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\scripts\common-windows.ps1')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase,System.Windows.Forms
$references = @('System.Drawing', [Windows.Automation.AutomationElement].Assembly.Location,
    [Windows.Automation.AutomationProperty].Assembly.Location, [Windows.Rect].Assembly.Location)
Add-Type -Path @((Join-Path $PSScriptRoot '..\..\scripts\GlassWindow.cs'), (Join-Path $PSScriptRoot 'Desktop.cs')) -ReferencedAssemblies $references
Add-Type -Path (Join-Path $PSScriptRoot 'Pattern.cs') -ReferencedAssemblies System.Drawing,System.Windows.Forms

. (Join-Path $PSScriptRoot '..\..\scripts\glass-install.ps1')

function Test-PrismShell([IntPtr]$Window) {
    $root = [Windows.Automation.AutomationElement]::FromHandle($Window)
    foreach ($kind in 'MenuBar','Edit') {
        $condition = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::$kind)
        $item = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        if (!$item -or $item.Current.IsOffscreen) { return $false }
    }
    # Require a visible expanded sidebar. Inspect only fixed chrome labels.
    foreach ($label in @('Hide sidebar','Close sidebar',([string]::Concat([char[]]@(0x9690,0x85cf,0x4fa7,0x8fb9,0x680f))))) {
        $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$label)
        $button = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        if ($button -and !$button.Current.IsOffscreen -and $button.Current.ControlType -eq [Windows.Automation.ControlType]::Button) {
            return $true
        }
    }
    return $false
}

function Invoke-PrismSurface([string]$Step) {
    $binding = $PageBinding
    if ($Step -ne 'restore') { $window.Check() }
    $live = @(Get-DreamSkinPortListeners $binding.port)
    if ($live.Count -ne 1 -or $live[0].LocalAddress -ne '127.0.0.1' -or
        $live[0].OwningProcess -ne $window.Owner) { throw 'Page owner changed.' }
    $request = @{ action=$Step; run=$run; port=$binding.port; browser=$binding.browser; page=$binding.page }
    $result = $request | ConvertTo-Json -Compress | & $nodePath (Join-Path $PSScriptRoot 'measure-surface.mjs')
    if ($LASTEXITCODE) { throw "Page step failed: $Step" }
    return ($result | ConvertFrom-Json)
}

function Measure-PrismChrome {
    $root = [Windows.Automation.AutomationElement]::FromHandle($window.Handle)
    $edges = [ordered]@{}
    foreach ($entry in @(@('text', 'File', 0x6587,0x4ef6), @('icon', 'Hide sidebar', 0x9690,0x85cf,0x4fa7,0x8fb9,0x680f))) {
        foreach ($label in @($entry[1], (-join [char[]]$entry[2..($entry.Length-1)]))) {
            $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$label)
            $control = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
            if (!$control -or $control.Current.IsOffscreen) { continue }
            $rect = $control.Current.BoundingRectangle
            $edges[$entry[0]] = $window.Edge([Drawing.Rectangle]::new($rect.X,$rect.Y,$rect.Width,$rect.Height))
            break
        }
    }
    return $edges
}

function Measure-PrismPhase([int]$Expected) {
    $samples = [ordered]@{}
    $zones = 'main','upper','lower','title','sidebar'
    foreach ($frame in 'Red','Green','Blue','Stripes','Gray','Removed') {
        $window.Check()
        if ($frame -eq 'Removed') { $pattern.Hide() } else { $pattern.SetFrame($frame) }
        Start-Sleep -Milliseconds 400
        if ($window.Read() -ne $Expected) { throw 'Client changed material.' }
        $samples[$frame] = [ordered]@{}
        foreach ($zone in $zones) {
            $samples[$frame][$zone] = @($window.Patch($zone) | ForEach-Object { [math]::Round($_,3) })
        }
        if ($frame -ne 'Removed' -and $pattern.CurrentFrame -ne $frame) { throw 'Pattern moved.' }
        if (($Motion -or $ObserveApplied) -and $frame -eq 'Gray') { $samples.Gray.edges = Measure-PrismChrome }
    }
    $signals = [ordered]@{}
    foreach ($zone in $zones) {
        $rgb = foreach ($color in 'Red','Green','Blue') { $samples[$color][$zone][0..2] }
        $signals[$zone] = [Prism.Glass.Signal]::Measure($rgb, $samples.Stripes[$zone][3])
    }
    return [ordered]@{ backdrop = $Expected; signals = $signals; samples = $samples }
}

$install = Get-PrismInstall
if ($ObserveApplied -and $BlankPage -and !$PageBinding) {
    # The normal on-state probe needs no debugging identifiers on the command
    # line. Only discover the dedicated Prism profile, never an ordinary app.
    . (Join-Path $PSScriptRoot '..\..\scripts\glass-wallpaper.ps1')
    $profilePath = Join-Path $env:LOCALAPPDATA 'GPT-Prism\native-glass-profile'
    $clients = @(Get-DreamSkinCodexProcesses -Codex $install | Where-Object {
        $_.CommandLine -notmatch '--type=' -and
        (Test-DreamSkinCommandLineToken $_.CommandLine "--user-data-dir=$profilePath") -and
        (Test-DreamSkinCommandLineToken $_.CommandLine '--remote-debugging-address=127.0.0.1')
    })
    if ($clients.Count -ne 1 -or $clients[0].CommandLine -notmatch '--remote-debugging-port=(\d+)') {
        throw 'Expected one dedicated test instance.'
    }
    $port = [int]$Matches[1]
    if ($port -lt 19335 -or $port -gt 19435) { throw 'Unexpected profile port.' }
    $sockets = @(Get-DreamSkinPortListeners $port)
    if ($sockets.Count -ne 1 -or $sockets[0].OwningProcess -ne $clients[0].ProcessId -or
        $sockets[0].LocalAddress -ne '127.0.0.1') { throw 'Unexpected listener.' }
    $identity = Get-DreamSkinVerifiedCdpIdentity -Port $port -Codex $install
    $page = Get-PrismSinglePage $port
    if (!$identity -or !$page) { throw 'Expected one verified test page.' }
    $PageBinding = @{port = $port; browser = $identity.BrowserId; page = $page}
}
if (($Motion -or $ObserveApplied) -and !$PageBinding) { throw 'A verified test page is required.' }
$build = [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild
$transparent = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize').EnableTransparency
if ($build -lt 22621 -or $transparent -ne 1 -or [Windows.Forms.SystemInformation]::HighContrast) {
    throw 'Requires Windows 11 22H2+, transparency enabled and high contrast off.'
}
$report = [ordered]@{ build = $build; packageVersion = $install.Version; confirmedBlankByOperator = [bool]$BlankPage }
$window = $null
$pattern = $null
$run = [guid]::NewGuid().ToString()
try {
    if ($PageBinding) {
        if (!$BlankPage) { throw 'A blank test session is required.' }
        $nodePath = (Get-DreamSkinNodeRuntime).Path
        $port = [int]$PageBinding.port
        Assert-DreamSkinPort $port
        $identity = Get-DreamSkinVerifiedCdpIdentity -Port $port -Codex $install
        if (!$identity -or $identity.BrowserId -cne $PageBinding.browser) { throw 'Browser identity changed.' }
        $listeners = @(Get-DreamSkinPortListeners $port)
        $pages = @(Get-DreamSkinCdpTargets $port | Where-Object {
            $_.url -cmatch '^app://-/index\.html(\?|$)' -and
            [uri]::UnescapeDataString($_.url) -notmatch 'avatar-overlay'
        })
        if ($pages.Count -ne 1 -or
            $pages[0].id -cne $PageBinding.page -or $listeners.Count -ne 1 -or
            $listeners[0].LocalAddress -ne '127.0.0.1') { throw 'Unverified page binding.' }
    }
    $limit = [DateTime]::UtcNow.AddSeconds($WaitSeconds)
    do {
        try { $window = [Prism.Glass.Desktop]::new($install.PackageFullName, $install.Executable) }
        catch {
            if ([DateTime]::UtcNow -ge $limit) { throw 'Focus the registered official main window.' }
            Start-Sleep -Milliseconds 400
        }
    } until ($window)
    if (!(Test-PrismShell $window.Handle)) { throw 'Open main shell with sidebar, menu and composer.' }
    $window.Check()
    $report.dpi = $window.Dpi
    $report.original = $window.Original
    if ($BlankPage) {
        if ($PageBinding) {
            if ($listeners[0].OwningProcess -ne $window.Owner) { throw 'Wrong instance.' }
            $report.baseline = Invoke-PrismSurface 'measure'
        }
        $pattern = [Prism.Glass.Pattern]::new()
        $pattern.ShowBehind($window.Handle)
        if ($ObserveApplied) {
            if ($window.Original -ne 3) { throw 'Requires an already active glass session.' }
            $report.applied = Measure-PrismPhase 3
            return
        }
        if ($window.Original -eq 3) { throw 'No safe off baseline.' }
        $report.before = Measure-PrismPhase $window.Original
        $pattern.ShowBehind($window.Handle)
        try {
            $report.setHR = $window.Apply()
            if ($report.setHR -ne 0 -or $window.Read() -ne 3) { throw 'Acrylic request not accepted.' }
            Start-Sleep -Milliseconds 500
            $report.requested = Measure-PrismPhase 3
            if ($PageBinding) {
                try {
                    foreach ($step in 'root','panels','backing') {
                        $report[$step + 'Style'] = Invoke-PrismSurface $step
                        $pattern.ShowBehind($window.Handle)
                        $report[$step] = Measure-PrismPhase 3
                    }
                    if ($Motion) {
                        $pattern.ShowBehind($window.Handle)
                        $pattern.SetFrame('Split')
                        Start-Sleep -Milliseconds 500
                        $report.motion = $window.TestMotion()
                        if ($pattern.CurrentFrame -ne 'Split') { throw 'Lost fixed split background.' }
                        $pattern.Hide()
                    }
                } finally { $report.restoredStyle = Invoke-PrismSurface 'restore' }
            }
        } finally {
            $report.restore = $window.Restore()
            $report.final = $window.Read()
        }
        if ($report.final -ne $window.Original) { throw 'Conflicting material preserved.' }
        $pattern.ShowBehind($window.Handle)
        Start-Sleep -Milliseconds 500
        $report.after = Measure-PrismPhase $window.Original
    }
} finally {
    try { if ($window) { $window.Dispose() } } finally { if ($pattern) { $pattern.Dispose() } }
    $report | ConvertTo-Json -Depth 8
}
