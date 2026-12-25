# Dot-source from the test harness only. It must verify the page and supply
# empty client-relative background positions, never DOM text or page URLs.
# Measure each of off/on/off separately. No style, focus or window changes.
function Measure-PrismThreadOptics {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][IntPtr]$Handle,
        [Parameter(Mandatory)][int]$OwnerId,
        [Parameter(Mandatory)][long]$Started,
        [Parameter(Mandatory)][string]$Package,
        [Parameter(Mandatory)][string]$Executable,
        [Parameter(Mandatory)][ValidateRange(0,4)][int]$Expected,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Zones
    )
    $ErrorActionPreference = 'Stop'
    if ($Zones.Count -lt 1 -or $Zones.Count -gt 16) { throw 'Expected 1 to 16 empty background positions.' }
    if (-not ('Prism.Glass.Desktop' -as [type])) {
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
        $refs = @('System.Drawing', [Windows.Automation.AutomationElement].Assembly.Location,
            [Windows.Automation.AutomationProperty].Assembly.Location, [Windows.Rect].Assembly.Location)
        Add-Type -Path (Join-Path $PSScriptRoot '..\..\scripts\GlassWindow.cs') -ReferencedAssemblies $refs
    }
    if (-not ('Prism.Glass.ClientWindows' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot '..\..\scripts\ClientWindows.cs')
    }
    if (-not ('Prism.Glass.Pattern' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'Pattern.cs') -ReferencedAssemblies System.Drawing,System.Windows.Forms
    }
    if (-not ('Prism.Glass.ThreadOptics' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'ThreadOptics.cs') -ReferencedAssemblies System.Drawing
    }
    if (![Prism.Glass.ClientWindows]::IsAppFrame($Handle, $OwnerId) -or
        ![Prism.Glass.Desktop]::IsOriginalProcess($OwnerId, $Started, $Package, $Executable)) {
        throw 'Unverified client frame or process.'
    }
    $window = [Prism.Glass.Desktop]::new($Package, $Executable, $Handle, $true)
    $pattern = $null
    try {
        if ($window.Owner -ne $OwnerId -or $window.Original -ne $Expected -or
            ![Prism.Glass.Desktop]::IsOriginalProcess($OwnerId, $Started, $Package, $Executable)) {
            throw 'Client changed before measurement.'
        }
        $areas = [ordered]@{}
        foreach ($key in $Zones.Keys) {
            $point = $Zones[$key]
            if ($key -isnot [string] -or $key -cnotmatch '\A[A-Za-z][A-Za-z0-9_-]{0,31}\z' -or
                $point -isnot [Array] -or $point.Length -ne 2) { throw 'Invalid background position.' }
            $areas[$key] = [Prism.Glass.ThreadOptics]::Patch($window.Bounds, $point[0], $point[1])
        }
        $samples = [ordered]@{}
        $pattern = [Prism.Glass.Pattern]::new()
        $window.Check()
        $pattern.ShowBehind($Handle)
        foreach ($frame in 'Red','Green','Blue','Stripes','Gray','Removed') {
            $window.Check()
            if ($frame -eq 'Removed') { $pattern.Hide() } else { $pattern.SetFrame($frame) }
            Start-Sleep -Milliseconds 400
            if ($window.Read() -ne $Expected) { throw 'Client changed material.' }
            $samples[$frame] = [ordered]@{}
            foreach ($key in $areas.Keys) {
                $window.Check()
                $samples[$frame][$key] = [Prism.Glass.ThreadOptics]::Measure($Handle, $areas[$key])
            }
            $window.Check()
            if ($window.Read() -ne $Expected -or ![Prism.Glass.ClientWindows]::IsAppFrame($Handle, $OwnerId) -or
                ($frame -ne 'Removed' -and $pattern.CurrentFrame -cne $frame)) {
                throw 'Client frame, material or pattern changed during measurement.'
            }
        }
    } finally {
        try { if ($pattern) { $pattern.Dispose() } } finally { $window.Dispose() }
    }
    $signals = [ordered]@{}
    foreach ($key in $areas.Keys) {
        $rgb = foreach ($color in 'Red','Green','Blue') { $samples[$color][$key][0..2] }
        $signal = [Prism.Glass.Signal]::Measure($rgb, $samples.Stripes[$key][3])
        $delta = 0.0
        foreach ($channel in 0..2) {
            $delta = [Math]::Max($delta, [Math]::Abs($samples.Gray[$key][$channel] - $samples.Removed[$key][$channel]))
        }
        $signals[$key] = [ordered]@{
            Response = $signal.Response
            StripeContrast = $signal.StripeContrast
            ConsistentWithBlur = $signal.ConsistentWithBlur
            RemovedDelta = $delta
        }
    }
    return [ordered]@{ backdrop = $Expected; signals = $signals; samples = $samples }
}
