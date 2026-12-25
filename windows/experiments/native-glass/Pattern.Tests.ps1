# -HiddenControl tests lifecycle without focus. -ShowControl also needs an interactive desktop.
param([switch]$HiddenControl, [switch]$ShowControl)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'Pattern.cs') -ReferencedAssemblies System.Drawing,System.Windows.Forms

function Assert-Pattern([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Assert-PatternRejected([scriptblock]$Action) {
    try { & $Action } catch { return }
    throw "Unexpected success for $Action"
}

# Simulate a static tinted foreground with some transmitted background color.
$rgb = [double[]](90,35,44, 41,75,44, 41,35,100)
$blur = [Prism.Glass.Signal]::Measure($rgb, 1)
$plain = [Prism.Glass.Signal]::Measure($rgb, 44)
$still = [Prism.Glass.Signal]::Measure([double[]](41,35,44, 41,35,44, 41,35,44), 0)
$weak = [Prism.Glass.Signal]::Measure([double[]](90,35,44, 41,75,44, 41,35,47), 0)
$wrong = [Prism.Glass.Signal]::Measure([double[]](41,35,100, 41,75,44, 90,35,44), 0)
Assert-Pattern ($blur.Response -eq 40 -and $blur.ConsistentWithBlur) 'Blurred reference rejected'
Assert-Pattern (-not $plain.ConsistentWithBlur) 'Sharp stripes accepted'
Assert-Pattern (-not $still.ConsistentWithBlur) 'Static sample accepted'
Assert-Pattern (-not $weak.ConsistentWithBlur) 'Weak blue response accepted'
Assert-Pattern (-not $wrong.ConsistentWithBlur) 'Wrong frame order accepted'
Assert-Pattern ([Prism.Glass.Signal]::AcrossWindow($blur,$blur,$blur)) 'Three-zone control rejected'
Assert-Pattern (-not [Prism.Glass.Signal]::AcrossWindow($still,$blur,$still)) 'Title only accepted'
Assert-Pattern (-not [Prism.Glass.Signal]::AcrossWindow($plain,$blur,$blur)) 'Sharp main accepted'
Assert-Pattern (-not [Prism.Glass.Signal]::AcrossWindow($blur,$null,$blur)) 'Missing title accepted'
Assert-Pattern (-not [Prism.Glass.Signal]::AcrossWindow($blur,$blur,$still)) 'Opaque sidebar accepted'
Assert-PatternRejected { [Prism.Glass.Signal]::Measure([double[]](1,2,3), 0) }
Assert-PatternRejected { [Prism.Glass.Signal]::Measure($rgb, [double]::NaN) }
Assert-PatternRejected { [Prism.Glass.Signal]::Measure($rgb, -1) }
Assert-PatternRejected { [Prism.Glass.Signal]::Measure([double[]](256,35,44, 41,75,44, 41,35,100), 1) }
'PASS synthetic RGB, stripe contrast, three regions and invalid input'

# No desktop pixels are read. Include an incomplete stripe period at the right edge.
Add-Type -AssemblyName System.Drawing
$bitmap = [System.Drawing.Bitmap]::new(23,3)
$canvas = [System.Drawing.Graphics]::FromImage($bitmap)
try {
    $colors = @{ Red = 0xff0000; Green = 0x00ff00; Blue = 0x0000ff; Gray = 0x808080 }
    foreach ($name in 'Red','Green','Blue','Stripes','Gray') {
        [Prism.Glass.Pattern]::Draw($canvas,$bitmap.Size,$name)
        for ($x = 0; $x -lt $bitmap.Width; $x++) {
            $expected = if ($name -eq 'Stripes') {
                if ($x % 4 -lt 2) { 0xffffff } else { 0 }
            } else { $colors[$name] }
            for ($y = 0; $y -lt $bitmap.Height; $y++) {
                $pixel = $bitmap.GetPixel($x,$y)
                Assert-Pattern ($pixel.A -eq 255 -and ($pixel.ToArgb() -band 0xffffff) -eq $expected) "Wrong $name pixel ($x,$y)"
            }
        }
    }
} finally {
    $canvas.Dispose()
    $bitmap.Dispose()
}
$split = [Drawing.Bitmap]::new(1200,2)
$drawing = [Drawing.Graphics]::FromImage($split)
try {
    [Prism.Glass.Pattern]::Draw($drawing,$split.Size,'Split')
    Assert-Pattern ($split.GetPixel(983,0).ToArgb() -eq [Drawing.Color]::Red.ToArgb()) 'Left of split'
    Assert-Pattern ($split.GetPixel(984,0).ToArgb() -eq [Drawing.Color]::Blue.ToArgb()) 'Right of split'
} finally { $drawing.Dispose(); $split.Dispose() }
'PASS 345 synthetic pixels, RGB, two-pixel stripes and gray'

if (-not ($HiddenControl -or $ShowControl)) { return }
Add-Type -AssemblyName System.Windows.Forms
for ($i = 0; $i -lt 5; $i++) {
    $pattern = [Prism.Glass.Pattern]::new()
    try {
        Assert-PatternRejected { $pattern.ShowBehind([IntPtr]::Zero) }
        Assert-PatternRejected { $pattern.StartCycle(500) }
        Assert-PatternRejected { $pattern.SetFrame('Red') }
        Assert-PatternRejected { $pattern.SetFrame('Orange') }
        Assert-Pattern (-not $pattern.CurrentFrame) 'Hidden pattern reports a visible frame'
        $pattern.Hide()
    } finally { $pattern.Dispose() }
    $pattern.Dispose()
    Assert-PatternRejected { $pattern.SetFrame('Gray') }
}
'PASS five hidden control lifecycles and 25 invalid requests'

if (-not $ShowControl) { return }
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PatternTestNative {
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@

function New-ControlWindow {
    $form = [System.Windows.Forms.Form]::new()
    $form.Text = 'Prism control - click here to focus'
    $form.Width = 360
    $form.Height = 220
    $form.StartPosition = 'CenterScreen'
    $form.Show()
    $form.Activate()
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($deadline.ElapsedMilliseconds -lt 10000 -and -not $form.IsDisposed) {
        [System.Windows.Forms.Application]::DoEvents()
        if ([PatternTestNative]::GetForegroundWindow() -eq $form.Handle) { break }
        Start-Sleep -Milliseconds 50
    }
    return $form
}

$front = $null
$pattern = [Prism.Glass.Pattern]::new()
try {
    $front = New-ControlWindow
    Assert-Pattern ([PatternTestNative]::GetForegroundWindow() -eq $front.Handle) 'Control lacks foreground'
    $pattern.ShowBehind($front.Handle)
    $back = [PatternTestNative]::GetWindow($front.Handle, 2) # GW_HWNDNEXT
    while ($back -ne [IntPtr]::Zero -and ![PatternTestNative]::IsWindowVisible($back)) {
      $back = [PatternTestNative]::GetWindow($back, 2)
    }
    Assert-Pattern ($pattern.CurrentFrame -eq 'Gray') 'Missing initial paint'
    foreach ($frame in 'Red','Green','Blue','Stripes','Gray','Split') {
        $pattern.SetFrame($frame)
        Assert-Pattern ($pattern.CurrentFrame -eq $frame) "Missing $frame paint"
    }
    Assert-PatternRejected { $pattern.SetFrame('Orange') }
    Assert-PatternRejected { $pattern.StartCycle(0) }
    $pattern.StartCycle(200)
    $observed = @{}
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($observed.Count -lt 5 -and $watch.ElapsedMilliseconds -lt 3000) {
        [System.Windows.Forms.Application]::DoEvents()
        $frame = $pattern.CurrentFrame
        if ($frame) { $observed[$frame] = $true }
        Start-Sleep -Milliseconds 40
    }
    Assert-Pattern ($observed.Count -eq 5) 'Cycle did not paint all five frames'
    $pattern.SetFrame('Gray')
    Start-Sleep -Milliseconds 300
    Assert-Pattern ($pattern.CurrentFrame -eq 'Gray') 'Manual selection did not stop cycle'
    Assert-Pattern ([PatternTestNative]::GetForegroundWindow() -eq $front.Handle) 'Foreground changed'
    $pattern.Hide()
    Assert-Pattern (-not [PatternTestNative]::IsWindowVisible($back)) 'Hide left control visible'
    $pattern.ShowBehind($front.Handle)
    $front.Dispose()
    Start-Sleep -Milliseconds 750
    Assert-Pattern (-not [PatternTestNative]::IsWindowVisible($back)) 'Target loss left control visible'
    $front = New-ControlWindow
    $pattern.ShowBehind($front.Handle)
    Assert-Pattern ($pattern.CurrentFrame -eq 'Gray') 'Failed to bind replacement window'
} finally {
    try { $pattern.Dispose() } finally { if ($front) { $front.Dispose() } }
}
$pattern.Dispose()
Assert-Pattern (-not [PatternTestNative]::IsWindow($back)) 'Pattern handle leaked'
Assert-PatternRejected { $pattern.SetFrame('Gray') }
'PASS synthetic foreground, five paints, cycle, no activation, hide, target loss, rebind and disposal'
