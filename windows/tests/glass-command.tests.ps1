# In-process pipes and mocked window/renderer only. Never launch the worker.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') {
    # Compile against the same .NET Framework/UIAutomation assemblies as the manager.
    $powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    & $powershell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File $PSCommandPath
    if ($LASTEXITCODE -ne 0) { throw 'Windows PowerShell command tests failed.' }
    return
}

$scripts = Join-Path $PSScriptRoot '..\scripts'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase,System.Windows.Forms
$references = @('System.Drawing', [Windows.Automation.AutomationElement].Assembly.Location,
    [Windows.Automation.AutomationProperty].Assembly.Location, [Windows.Rect].Assembly.Location)
Add-Type -Path @((Join-Path $scripts 'GlassWindow.cs'), (Join-Path $scripts 'ClientWindows.cs')) -ReferencedAssemblies $references

# Display-only native frame signature. Both variants appeared on the same
# verified Store window. No process, live user window or UIA text is queried.
$class = 'Chrome_WidgetWin_1'
foreach ($style in 0x14C70000,0x15070000,0x15C70000) {
    if (![Prism.Glass.ClientWindows]::AppFrame($class, $style, 0x00240100, $false)) {
        throw 'An ordinary, fullscreen or maximized app frame was missed.'
    }
}
foreach ($case in @(
    @('Other', 0x14C70000, 0x00240100, $false),
    @($class, 0x14C70000, 0x00240100, $true),
    @($class, 0x14C70000, 0x00240180, $false),
    @($class, 0x14C70000, 0x08240100, $false),
    @($class, 0x14C70000, 0x00200100, $false),
    @($class, 0x54C70000, 0x00240100, $false),
    @($class, 0x94C70000L, 0x00240100, $false),
    @($class, 0x14000000, 0x00240100, $false)
)) {
    if ([Prism.Glass.ClientWindows]::AppFrame($case[0], $case[1], $case[2], $case[3])) {
        throw 'An unrelated class, child or auxiliary window matched.'
    }
}
. (Join-Path $scripts 'glass-wallpaper.ps1')
$parseErrors = $null
$worker = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $scripts 'native-glass.ps1'), [ref]$null, [ref]$parseErrors)
if ($parseErrors.Count) { throw 'Worker syntax error.' }
foreach ($name in 'Select-PrismWindowMode','Complete-PrismWorker','Enter-PrismRenderer','Wait-PrismRenderer',
    'Stop-PrismRenderer','Start-PrismPageWatch','Receive-PrismPageEvent','Assert-PrismBinding','Wait-PrismResume','Invoke-PrismSession',
    'Get-PrismBackgroundOwner','Close-PrismBackground','Test-PrismReleased',
    'Request-PrismBackgroundExit') {
    $monitor = $worker.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    . ([scriptblock]::Create($monitor.Extent.Text))
}

# A real pipe delivered a fresh DWM stamp two milliseconds ahead of Node.
# Stub the clock and scheduler, and verify both the wait and the exact wire
# value. A stale stamp must never be "fixed" by substituting the current time.
& {
    $watchBody = (Get-Command Start-PrismPageWatch).ScriptBlock.ToString()
    $watchBody = $watchBody.Replace('[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()', '$now')
    $watchBody = $watchBody.Replace('[Threading.Thread]::Sleep([int](4 - $age))', '$waited = [int](4 - $age)')
    $arm = [scriptblock]::Create($watchBody)
    $now = 1800000009000L
    foreach ($elapsed in 0,1,2,3,4,50,7001,-2) {
        $waited = 0
        $stamp = $now - $elapsed
        $expected = if ($elapsed -ge 0 -and $elapsed -lt 4) { 4 - $elapsed } else { 0 }
        $output = [IO.StringWriter]::new()
        $r = @{}
        try {
            . $arm @{ StandardInput = $output } $r $stamp
            if (!$r.Watching -or $waited -ne $expected -or $output.ToString().Trim() -cne "watch $stamp") {
                throw "Incorrect readback handoff at age $elapsed."
            }
        } finally { $output.Dispose() }
    }
}

# No real process activation. Test the same command-line token matcher.
$commonTree = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $scripts 'common-windows.ps1'), [ref]$null, [ref]$parseErrors)
foreach ($name in 'Test-DreamSkinCommandLineToken','ConvertTo-DreamSkinArgumentLine','ConvertTo-DreamSkinProcessArgument') {
    $matcher = $commonTree.Find({param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    . ([scriptblock]::Create($matcher.Extent.Text))
}
$base = Join-Path $env:TEMP 'Prism test'
$primary = Join-Path $base 'native-glass-profile'
$first = @{ ProcessId=301; ExecutablePath='app'; CreationDate=1; CommandLine="ChatGPT.exe `"--user-data-dir=$primary`"" }
$other = @{ ProcessId=302; CommandLine='ChatGPT.exe' }
$child = @{ ProcessId=303; ParentProcessId=301; ExecutablePath='app'; CreationDate=2
            CommandLine="ChatGPT.exe --type=renderer --user-data-dir=`"$primary`"" }
$grandchild = $child.Clone()
$grandchild.ProcessId = 304
$grandchild.ParentProcessId = 303
if (!(Test-PrismProfileAvailable $primary @()) -or
    !(Test-PrismProfileAvailable $primary @($other) 302 -BeforeClose) -or
    !(Test-PrismProfileAvailable $primary @($first,$child,$grandchild,$other) 301 -BeforeClose) -or
    !(Test-PrismProfileAvailable $primary @($other) 301)) { throw 'Failed to recognize a valid restart.' }
if ((Test-PrismProfileAvailable $primary @($first)) -or
    (Test-PrismProfileAvailable $primary @($other) 301 -BeforeClose) -or
    (Test-PrismProfileAvailable $primary @($first,$other) 302 -BeforeClose) -or
    (Test-PrismProfileAvailable $primary @($other) 302) -or
    (Test-PrismProfileAvailable $primary @($child) 301) -or
    (Test-PrismProfileAvailable $primary @($first) 301) -or
    (Test-PrismProfileAvailable $primary @(@{ProcessId=302;CommandLine=''}))) {
    throw 'Ignored a missing restart target, live original, occupied profile or incomplete inventory.'
}
foreach ($conflict in @(
    @{ParentProcessId=302}, @{ParentProcessId=303}, @{CreationDate=-1}, @{ExecutablePath='unrelated'},
    @{CommandLine=$first.CommandLine}, @{CommandLine="ChatGPT.exe --user-data-dir=`"$primary\`""}
)) {
    $unrelated = $child.Clone()
    foreach ($key in $conflict.Keys) { $unrelated[$key] = $conflict[$key] }
    if (Test-PrismProfileAvailable $primary @($first,$unrelated) 301 -BeforeClose) {
        throw 'An unrelated or ambiguous profile owner was exempted.'
    }
}
$registered = @{ Executable='app'; PackageFullName='official' }
$launchRow = $first.Clone()
$launchRow.CommandLine = '"app" ' + (ConvertTo-DreamSkinArgumentLine @('--remote-debugging-address=127.0.0.1',
    '--remote-debugging-port=19335', "--user-data-dir=$primary"))
if (!(Get-PrismBackgroundOwner $primary @($launchRow,$child,$grandchild,$other) 302 $registered) -or
    (Get-PrismBackgroundOwner $primary @($launchRow) 301 $registered) -or
    (Get-PrismBackgroundOwner $primary @($launchRow) 302 $registered) -or
    (Get-PrismBackgroundOwner $primary @($launchRow,$first) 0 $registered) -or
    (Get-PrismBackgroundOwner $primary @($launchRow,$child) 0 @{Executable='wrong';PackageFullName='official'})) {
    throw 'Background release did not require a unique matching launch unrelated to the restart target.'
}
foreach ($bad in @(
    ($launchRow.CommandLine + ' --open-skydive'), ($launchRow.CommandLine + ' --type=utility'),
    ($launchRow.CommandLine + ' --user-data-dir=other'), $launchRow.CommandLine.Replace('127.0.0.1','0.0.0.0'),
    $launchRow.CommandLine.Replace('19335','9335'), $launchRow.CommandLine.Replace('19335','19436'),
    $launchRow.CommandLine.Replace($primary,'other'), $launchRow.CommandLine.Replace('"app"','"other"'), $first.CommandLine
)) {
    $changed = $launchRow.Clone()
    $changed.CommandLine = $bad
    if (Get-PrismBackgroundOwner $primary @($changed) 0 $registered) { throw 'Unrecognized launch became a background target.' }
}
function Test-BackgroundRelease([string]$Scenario, [int]$ExpectedRequests, [bool]$Expected) {
    $pending = @{ IsCompleted = $Scenario -eq 'cancel' }
    $handle = [pscustomobject]@{ Handle=9; Id=301; HasExited=($Scenario -eq 'gone'); Disposed=$false; Requests=0 }
    $handle | Add-Member ScriptMethod Dispose { $this.Disposed = $true }
    function Get-Process { return $handle }
    function Get-DreamSkinPortListeners([int]$Port) {
        if ($Port -ne 19335 -or $Scenario -eq 'missing') { return }
        $socket = @{ OwningProcess=301; LocalAddress='127.0.0.1' }
        if ($Scenario -eq 'remote') { $socket.LocalAddress = '0.0.0.0' }
        if ($Scenario -eq 'wrong') { $socket.OwningProcess = 77 }
        if ($Scenario -eq 'multiple') { $socket }
        return $socket
    }
    function Get-CimInstance {
        $current = $launchRow.Clone()
        if ($Scenario -eq 'recycled') { $current.CreationDate++ }
        if ($Scenario -eq 'cancel-late') { $pending.IsCompleted = $true }
        if ($Scenario -eq 'changed') { $current.CommandLine += ' --open-skydive' }
        if ($Scenario -eq 'other') { $first }
        return $current
    }
    function Request-PrismBackgroundExit($Background, $Registered, $Cancel) {
        if ($Background.Id -ne 301 -or $Registered.Executable -ne 'app' -or
            ![object]::ReferenceEquals($Cancel,$pending)) { throw 'Wrong target or missing cancellation.' }
        $handle.Requests++
        return $Scenario -ne 'rejected'
    }
    function Test-PrismReleased { return $Scenario -ne 'linger' }
    $result = Close-PrismBackground $primary @($launchRow,$child) 0 $registered $pending
    if ($result -ne $Expected -or $handle.Requests -ne $ExpectedRequests -or
        $handle.Disposed -ne ($Scenario -ne 'cancel')) { throw "Invalid background release decision for $Scenario." }
}
foreach ($case in 'cancel','gone','missing','remote','wrong','multiple','recycled','cancel-late','changed','other') {
    Test-BackgroundRelease $case 0 $false
}
Test-BackgroundRelease 'rejected' 1 $false
Test-BackgroundRelease 'linger' 1 $false
Test-BackgroundRelease 'verified' 1 $true
if (Request-PrismBackgroundExit $null $null ([Threading.Tasks.Task]::FromResult($true))) {
    throw 'A pending stop reached the native background shutdown.'
}

# Exact empty-list evidence and native ownership are both required.
$emptyCheck = $worker.Find({param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Test-PrismEmptyOwner'
}, $true).Extent.Text
$emptyCheck = $emptyCheck.Substring(0, $emptyCheck.IndexOf('return [Prism.Glass.ClientWindows]::IsIdleBackground')) +
    'return $Scenario -ne "window" }'
. ([scriptblock]::Create($emptyCheck))
function Test-EmptyProof([string]$Scenario, [bool]$Expected) {
    function Get-CimInstance {
        if ($Scenario -eq 'claim') { $first }
        $launchRow
    }
    function Get-DreamSkinPortListeners {
        $row = @{LocalAddress='127.0.0.1';OwningProcess=301}
        if ($Scenario -eq 'other') { $row.OwningProcess = 302 }
        if ($Scenario -eq 'extra') { $row }
        if ($Scenario -eq 'remote') { $row.LocalAddress = '0.0.0.0' }
        $row
    }
    function Get-DreamSkinCdpBrowserIdentity {
        if ($Scenario -eq 'browser') { return @{BrowserId='other'} }
        return @{BrowserId='same'}
    }
    function Read-DreamSkinCdpResponse {
        switch ($Scenario) {
            'page' { return '[{"type":"page"}]' }
            'incomplete' { return '[' }
            'missing' { return $null }
            'worker' { return '[{"type":"worker"}]' }
            default { return ' [ ] ' }
        }
    }
    $owner = @{Id=301;HasExited=$Scenario -eq 'gone'}
    $pending = @{IsCompleted=$Scenario -eq 'stop'}
    if ((Test-PrismEmptyOwner $owner $registered $pending 19335 'same' $primary $launchRow.CreationDate) -ne $Expected) {
        throw "Wrong orphan decision for $Scenario"
    }
}
foreach ($case in 'gone','stop','window','page','worker','incomplete','missing','browser','other','remote','extra','claim') {
    Test-EmptyProof $case $false
}
Test-EmptyProof 'empty' $true

$emptyStop = $worker.Find({param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Stop-PrismEmptyOwner'
}, $true).Extent.Text.Replace('Stop-Process -InputObject', 'Send-FakeExit -InputObject')
if ($emptyStop.Contains('Stop-Process')) { throw 'Unsafe process call in test.' }
. ([scriptblock]::Create($emptyStop))
function Test-OrphanExit([string]$Scenario, [int]$Proofs, [int]$Requests) {
    $fake = [pscustomobject]@{HasExited=$false; Checks=0; Requests=0}
    $fake | Add-Member ScriptMethod WaitForExit { param($ms) return $ms -eq 2500 }
    $pending = [pscustomobject]@{IsCompleted=$Scenario -eq 'stop'}
    $pending | Add-Member ScriptMethod Wait {
        param($ms)
        if ($ms -ne 400 -or $fake.Checks -ne 1) { throw 'Missing verification delay.' }
        return $Scenario -eq 'cancel'
    }
    function Test-PrismEmptyOwner {
        $fake.Checks++
        if ($Scenario -eq 'late' -and $fake.Checks -eq 2) { $pending.IsCompleted=$true }
        return $Scenario -ne 'occupied' -and ($Scenario -ne 'changed' -or $fake.Checks -eq 1)
    }
    function Send-FakeExit($InputObject) {
        if (![object]::ReferenceEquals($InputObject,$fake)) { throw 'Wrong process.' }
        $fake.Requests++
    }
    $result = Stop-PrismEmptyOwner $fake @{} $pending @{} 'verified' $primary ($Scenario -eq 'frame')
    if ($fake.Checks -ne $Proofs -or $fake.Requests -ne $Requests -or $result -ne [bool]$Requests) {
        throw "Unexpected orphan exit for $Scenario."
    }
}
Test-OrphanExit 'frame' 0 0
Test-OrphanExit 'stop' 0 0
Test-OrphanExit 'occupied' 1 0
Test-OrphanExit 'cancel' 1 0
Test-OrphanExit 'changed' 2 0
Test-OrphanExit 'late' 2 0
Test-OrphanExit 'verified' 2 1

# An application exit requires the same verified binding through the last
# query. Replace only system calls, keep the production decision logic.
$shutdownBody = $worker.Find({param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Close-PrismClient'
}, $true).Extent.Text
$shutdownBody = $shutdownBody.Replace('[Prism.Glass.ClientWindows]::CanCloseSeparateFrame($handle,$client.Id)', '(Test-FakeFrame)')
$shutdownBody = $shutdownBody.Replace('[Prism.Glass.ClientWindows]::TryExitWindow(', '[PrismTestExit]::Request(')
if ($shutdownBody -match 'ClientWindows|Browser\.close|Stop-Process') { throw 'Unexpected shutdown mechanism.' }
Add-Type -TypeDefinition @'
public static class PrismTestExit {
    public static int Count;
    public static bool Allow;
    public static bool Request(int pid, long stamp, string package, string path, System.IntPtr window, object cancel) {
        if(pid!=301 || stamp!=123 || package!="pkg" || path!="app" || window.ToInt64()!=555 || cancel!=null)
            throw new System.Exception("Unexpected exit arguments");
        Count++;
        return Allow;
    }
}
'@
. ([scriptblock]::Create($shutdownBody))
function Test-VisibleExit([string]$Scenario, [int]$Requests, [bool]$Expected) {
    $client = @{ Id=301; HasExited=$false }
    $started = 123
    $install = @{ PackageFullName='pkg'; Executable='app' }
    $isolated = $Scenario -ne 'unmanaged'
    $port = 19335
    $browser = 'verified'
    $binding = @{ page='page' }
    $session = @{ Connected=$true; WindowLost=($Scenario -eq 'lost') }
    $handle = [IntPtr]555
    $window = [pscustomobject]@{ Released=$false; Checks=0 }
    $window | Add-Member ScriptMethod IsBound { return $Scenario -ne 'pin' -and !$this.Released }
    $window | Add-Member ScriptMethod Dispose { $this.Released=$true }
    function Test-PrismOwner { return $Scenario -ne 'wrong-owner' }
    function Get-PrismPage($listener,$identity) {
        if ($listener -ne 19335 -or $identity -ne 'verified') { throw 'Incorrect browser' }
        $window.Checks++
        if ($Scenario -eq 'page' -or ($Scenario -eq 'changed' -and $window.Checks -gt 1)) {return @{page='replacement'}}
        return @{page='page'}
    }
    function Get-PrismMain { if ($Scenario -eq 'wrong-window') {return [IntPtr]556};return $handle }
    function Test-FakeFrame {return $Scenario -ne 'dialog'}
    function Test-PrismReleased {return $Scenario -ne 'listen'}
    [PrismTestExit]::Count=0
    [PrismTestExit]::Allow=$Scenario -ne 'declined'
    $result = Close-PrismClient
    if ($result -ne $Expected -or [PrismTestExit]::Count -ne $Requests -or
        $window.Released -ne ($Requests -gt 0)) { throw "Unexpected visible exit result for $Scenario" }
}
foreach ($case in 'wrong-owner','unmanaged','page','changed','wrong-window','dialog','pin','lost') {
    Test-VisibleExit $case 0 $false
}
Test-VisibleExit 'declined' 1 $false
Test-VisibleExit 'listen' 1 $false
Test-VisibleExit 'verified' 1 $true
$fakeProcess = [pscustomobject]@{ Finished = $false }
$fakeProcess | Add-Member ScriptMethod WaitForExit { param($timeout) return $this.Finished }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
try {
    $listener.Start()
    $boundPort = $listener.LocalEndpoint.Port
    $fakeProcess.Finished = $true
    if (Test-PrismReleased $fakeProcess $boundPort) { throw 'Accepted a live port.' }
} finally { $listener.Stop() }
$fakeProcess.Finished = $false
if (Test-PrismReleased $fakeProcess $boundPort) { throw 'Accepted a live process.' }
$fakeProcess.Finished = $true
if (!(Test-PrismReleased $fakeProcess $boundPort)) { throw 'Missed process and port release.' }
if ([Prism.Glass.ClientWindows]::CanCloseSeparateFrame([IntPtr]::Zero,0)) { throw 'Accepted an invalid close.' }
$parsePercent = [scriptblock]::Create($worker.ParamBlock.Extent.Text + "`n" + '[int]$Transparency')
if ((& $parsePercent) -ne 75) { throw 'The default transparency changed.' }
foreach ($n in 0..100) {
    if ((& $parsePercent -Transparency "$n") -ne $n) { throw 'Wrong initial transparency.' }
}
foreach ($invalid in '01','101','-1','+1','1.1',' 5','5 ',"5`n",[string][char]0xff11) {
    try { & $parsePercent -Transparency $invalid; throw 'Bad initial percentage accepted.' }
    catch [Management.Automation.ParameterBindingException] { }
}

# Exercise the worker's actual switch binding and mode selection without
# loading any process, launcher, wallpaper or client discovery helpers.
$select = $worker.Find({ param($node)
    $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Select-PrismWindowMode'
}, $true)
$choose = [scriptblock]::Create($worker.ParamBlock.Extent.Text + "`n" + $select.Extent.Text)
$lease = $null
if ((& $choose) -cne 'no-window' -or (& $choose -AllowSeparateWindow:$false) -cne 'no-window' -or
    (& $choose -AllowSeparateWindow) -cne 'isolated') { throw 'Separate window must require explicit opt-in.' }
if ((& $choose -AllowSeparateWindow -ConnectOnly) -cne 'isolated') { throw 'Missing explicit connection path.' }
try { & $choose -ConnectOnly; throw 'ConnectOnly authorized an implicit launch.' }
catch { if ($_.Exception.Message -cne 'separate window required') { throw } }
$lease = [pscustomobject]@{ Window = @{ Owner = 1 }; Page = 'a'; BrowserId = 'b'; Port = 49333; Token = $null }
if ((& $choose) -cne 'managed' -or (& $choose -AllowSeparateWindow) -cne 'managed') {
    throw 'A verified session must take priority even with opt-in.'
}
foreach ($token in $null,('a' * 32)) {
    $lease.Token = $token
    try { & $choose -AllowSeparateWindow -ConnectOnly; throw 'ConnectOnly reused a wallpaper session.' }
    catch { if ($_.Exception.Message -cne 'existing wallpaper session') { throw } }
}
foreach ($lease in $false, '', ([pscustomobject]@{ Window = $null })) {
    foreach ($allow in $false,$true) {
        try { & $choose -AllowSeparateWindow:$allow; throw 'Invalid session was downgraded to a retry.' }
        catch { if ($_.Exception.Message -cne 'invalid lease') { throw } }
    }
}
$launches = @($worker.FindAll({ param($node)
    $node -is [Management.Automation.Language.InvokeMemberExpressionAst] -and $node.Member.Value -eq 'Launch'
}, $true))
$gate = $launches[0].Parent
while ($gate -and $gate -isnot [Management.Automation.Language.IfStatementAst]) { $gate = $gate.Parent }
if ($launches.Count -ne 1 -or !$gate -or !($gate.Clauses | Where-Object {
    $_.Item1.Extent.Text -ceq '$mode -ceq ''isolated''' -and
    $_.Item2.Extent.Text.Contains($launches[0].Extent.Text)
})) { throw 'Application launch escaped the explicit isolated branch.' }

# Exercise the real isolated branch only up to the launch boundary. All
# inventory and process handles are synthetic. No native call is evaluated.
$isolatedBody = ($gate.Clauses | Where-Object { $_.Item1.Extent.Text -ceq '$mode -ceq ''isolated''' }).Item2
$activation = @($isolatedBody.Statements | Where-Object { $_.Extent.Text.StartsWith('$activate = {') })
$startup = @($isolatedBody.Statements | Where-Object { $_.Extent.Text -ceq '$newId = & $activate $arguments' })
if ($activation.Count -ne 1 -or $startup.Count -ne 1 -or
    !$activation[0].Extent.Text.Contains($launches[0].Extent.Text) -or
    ([regex]::Matches($worker.Extent.Text,'& \$activate\b')).Count -ne 2 -or
    !$isolatedBody.Extent.Text.Contains('$wake = { & $activate @("--user-data-dir=$profilePath") }')) {
    throw 'Only explicit fixed-profile reactivation and verified startup may invoke the launcher.'
}
$preLaunch = [scriptblock]::Create(($isolatedBody.Statements | Where-Object {
    $_.Extent.EndOffset -lt $startup[0].Extent.StartOffset -and $_ -ne $activation[0]
} | ForEach-Object { $_.Extent.Text }) -join "`n")
if ($preLaunch.ToString().Contains('::Launch(') -or !$preLaunch.ToString().Contains("Send-PrismStatus 'isolated'")) {
    throw 'Could not isolate pre-launch logic.'
}
function Test-ProfileHandshake([int]$RestartOwner, [object[]]$Before, [object[]]$After, [bool]$Exited, [string]$Expected,
    [string]$Consent = '') {
    $published = [Collections.Generic.List[string]]::new()
    $root = $base
    $failure = 'failed'
    $ReleaseBackground = $Consent -ne ''
    $ConnectOnly = $Consent -ne 'no-connect'
    $AllowSeparateWindow = $Consent -ne 'no-allow'
    $release = @{ Requests = 0 }
    $command = [pscustomobject]@{ IsCompleted=$false }
    $command | Add-Member ScriptMethod Wait { param($ms) return $ms -eq 50000 }
    $commands = [pscustomobject]@{ Available=$command }
    $commands | Add-Member ScriptMethod Take { $original.HasExited = $Exited; return 'continue' }
    function Get-CimInstance {
        if ($published.Count) { return $After }
        if ($release.Requests -and $Consent -eq 'verified') { return $other }
        return $Before
    }
    function Close-PrismBackground { $release.Requests++; return $Consent -ne 'denied' }
    function Get-Process { return [pscustomobject]@{ Handle=1; HasExited=$false } }
    function Initialize-DreamSkinPackageLauncher { }
    function Select-DreamSkinPort { return 19335 }
    function Send-PrismStatus([string]$Status) { $published.Add($Status) }
    function Ensure-DreamSkinManagedDirectory([string]$Path) { if ($Path -ne $primary) { throw 'Wrong profile.' } }
    try { . $preLaunch }
    catch {
        if ($failure -cne 'profile-busy') { throw }
        Send-PrismStatus $failure
        if ((Complete-PrismWorker $true $false $false $false) -ne 1) { throw 'Expected connection refusal.' }
    }
    if (($published -join ',') -cne $Expected) { throw "Unexpected profile handshake [$published] vs [$Expected]." }
    if ($release.Requests -ne [int]($Consent -in 'verified','denied','occupied')) { throw 'Unexpected background request.' }
    if ($Expected.EndsWith('isolated') -and $arguments -notcontains "--user-data-dir=$primary") {
        throw 'Did not reuse the fixed argument.'
    }
}
Test-ProfileHandshake 0 @() @() $false 'isolated'
Test-ProfileHandshake 0 @($first) @() $false 'profile-busy,restored'
Test-ProfileHandshake 302 @($first,$other) @() $false 'profile-busy,restored'
Test-ProfileHandshake 301 @($first,$child) @() $true 'restart-ready,isolated'
Test-ProfileHandshake 301 @($first) @() $false 'restart-ready,profile-busy,restored'
Test-ProfileHandshake 302 @($other) @($other) $true 'restart-ready,profile-busy,restored'
Test-ProfileHandshake 302 @($other) @($first) $true 'restart-ready,profile-busy,restored'
foreach ($case in 'no-connect','no-allow','denied','occupied') {
    Test-ProfileHandshake 302 @($other,$launchRow) @() $true 'profile-busy,restored' $case
}
Test-ProfileHandshake 302 @($other,$launchRow) @() $true 'restart-ready,isolated' 'verified'

function Invoke-PipeFixture([scriptblock]$Body) {
    $manager = [IO.Pipes.AnonymousPipeServerStream]::new([IO.Pipes.PipeDirection]::Out)
    $reader = [IO.Pipes.AnonymousPipeClientStream]::new([IO.Pipes.PipeDirection]::In, $manager.ClientSafePipeHandle)
    $pipe = [Prism.Glass.CommandPipe]::new($reader)
    try { & $Body }
    finally {
        $manager.Dispose()
        if (!$pipe.Stopped.Wait(2000)) { throw 'Reader did not stop on EOF.' }
        $reader.Dispose()
    }
}
function Send-Frame([string]$Text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Text)
    $manager.Write($bytes, 0, $bytes.Length)
}
function Assert-Command([string]$Expected) {
    if (!$pipe.Available.Wait(2000) -or $pipe.Take() -cne $Expected) { throw "Expected $Expected." }
}
function Start-Preview {
    if (!$pipe.MarkReady({})) { throw 'Unexpected cancellation.' }
}

Invoke-PipeFixture {
    Send-Frame "continue`r`n"
    Assert-Command 'continue'
    Start-Preview
    foreach ($n in 0..100) {
        Send-Frame "reveal $n`n"
        Assert-Command "reveal $n"
    }
    Send-Frame "reveal 100`r"
    if ($pipe.Available.Wait(50)) { throw 'Partial frame accepted.' }
    Send-Frame "`n"
    Assert-Command 'reveal 100'
    Send-Frame "stop`r`n"
    if (!$pipe.Stopped.Wait(2000)) { throw 'Explicit stop was ignored.' }
}
Invoke-PipeFixture {
    Send-Frame "reveal 75`n"
    Assert-Command 'invalid'
}
# Mixed frames are accepted only after the worker verifies a managed
# wallpaper. A pending drag must not block a page repair or suppress stop.
Invoke-PipeFixture {
    if (!$pipe.MarkMixing({})) { throw 'Cancelled mix.' }
    foreach ($line in 'reveal 0','reveal 100 100 100','reveal 75 0 0','reveal 22 - -',
        'reveal 4 25 -','reveal 0 - 99','reveal 75 60 25') {
        Send-Frame "$line`r`n"
        if (!$pipe.Available.Wait(2000) -or !$pipe.CanRepairPage) { throw 'Invalid mix preview.' }
        Assert-Command $line
    }
    Send-Frame (("reveal 75 100 0`n" * 200) + "stop`n")
    if (!$pipe.Stopped.Wait(2000) -or $pipe.CanRepairPage) { throw 'Mix drag swallowed stop.' }
    Assert-Command 'stop'
}
foreach ($bad in 'reveal - 10 20','reveal 20 -','reveal 1 101 2','reveal 9 - 101','reveal 0 -1 2',
    'reveal 00 0 -','reveal 10 01 30','reveal 0 20 +1','reveal 1 2 3 4','reveal 100 100 1000',
    'reveal 75 -- -','reveal 50 0.5 20','reveal 100 100 100stop','suspend','continue') {
    Invoke-PipeFixture {
        [void]$pipe.MarkMixing({})
        Send-Frame "$bad`n"
        Assert-Command 'invalid'
        if ($pipe.CanRepairPage -or $pipe.Stopped.IsCompleted) { throw 'Invalid mix frame accepted.' }
    }
}
foreach ($isolated in $true,$false) {
    Invoke-PipeFixture {
        [void]$pipe.MarkReady($isolated, {})
        Send-Frame "reveal 75 60 25`n"
        Assert-Command 'invalid'
    }
}
foreach ($bad in @('', 'continue', 'suspend', 'resume 75', 'watch', 'pulse', 'page', 'moved', 'settle', 'settled',
    'REVEAL 75', 'reveal', 'reveal -1', 'reveal +1', 'reveal 00',
    'reveal 01', 'reveal 101', 'reveal 999', 'reveal 1.0', ' reveal 1', 'reveal 1 ', 'reveal  1',
    "reveal`t1", "reveal 1`r`r", "reveal $([char]0xff11)", "stop`0", 'reveal 1000')) {
    Invoke-PipeFixture {
        Start-Preview
        Send-Frame "$bad`n"
        Assert-Command 'invalid'
        if ($pipe.Stopped.IsCompleted) { throw 'Malformed input was treated as stop.' }
    }
}
Invoke-PipeFixture {
    if (!$pipe.MarkStandby({})) { throw 'Initial connection failed.' }
    foreach ($n in 0..100) {
        Send-Frame "resume $n`r`n"
        if (!$pipe.Available.Wait(2000) -or (Wait-PrismResume $pipe $null $null) -ne $n) { throw 'Resume value changed.' }
        if (!$pipe.MarkReady($true, {})) { throw 'Cancelled resume.' }
        Send-Frame "suspend`n"
        Assert-Command 'suspend'
        if (!$pipe.MarkStandby({})) { throw 'Cancelled suspend.' }
    }
    Send-Frame "stop`n"
    if (!$pipe.Stopped.Wait(2000) -or $null -ne (Wait-PrismResume $pipe $null $null)) { throw 'Missed standby stop.' }
}
foreach ($bad in @('', 'continue', 'suspend', 'reveal 1', 'RESUME 1', 'resume', 'resume -1', 'resume +1',
    'resume 00', 'resume 01', 'resume 101', 'resume 1.0', ' resume 1', 'resume 0 ', 'resume  1', 'resume 1000',
    "resume`t1", "resume 1`r`r", "resume $([char]0xff11)")) {
    Invoke-PipeFixture {
        if (!$pipe.MarkStandby({})) { throw 'Unexpected cancellation.' }
        Send-Frame "$bad`n"
        Assert-Command 'invalid'
    }
}
Invoke-PipeFixture {
    [void]$pipe.MarkStandby({})
    Send-Frame "resume 100`n"
    Assert-Command 'resume 100'
    Send-Frame "resume 0`n"
    Assert-Command 'invalid'
}
Invoke-PipeFixture {
    [void]$pipe.MarkReady($true, {})
    Send-Frame "suspend`n"
    Assert-Command 'suspend'
    Send-Frame "reveal 22`n"
    Assert-Command 'invalid'
}
Invoke-PipeFixture {
    [void]$pipe.MarkReady($true, {})
    Send-Frame "suspend`n"
    Assert-Command 'suspend'
    $manager.Dispose()
    if (!$pipe.Stopped.Wait(2000) -or $pipe.MarkStandby({ throw 'Acknowledged after EOF.' })) {
        throw 'Missed cancellation during suspend.'
    }
}
Invoke-PipeFixture {
    Start-Preview
    Send-Frame ('x' * 512)
    Assert-Command 'invalid' # Reject without waiting for a newline.
    Send-Frame "stop`nreveal 75`n"
    if ($pipe.Stopped.Wait(100)) { throw 'Oversize suffix was interpreted as a new command.' }
    Send-Frame "stop`n"
    if (!$pipe.Stopped.Wait(2000)) { throw 'Lost explicit stop after a malformed command.' }
}

$pending = [Threading.Tasks.TaskCompletionSource[bool]]::new().Task
$complete = [Threading.Tasks.Task]::FromResult($true)
function Test-PrismSystem { return $supported }
Invoke-PipeFixture {
    [void]$pipe.MarkReady($true, {})
    $writer = [pscustomobject]@{}
    $writer | Add-Member ScriptMethod WriteLineAsync {
        param($line)
        if ($line -cne 'reveal 25') { throw 'Control command leaked to renderer.' }
        return $complete
    }
    Send-Frame (("reveal 25`n" * 1000) + "suspend`r`n")
    $deadline = [Threading.Tasks.Task]::Delay(3000)
    $action = Wait-PrismRenderer $pipe @{ StandardInput = $writer } @{ End = $deadline } $null $pending
    if ($action -cne 'suspend' -or !$pipe.MarkStandby({})) { throw 'Lost suspend after preview burst.' }
}
Invoke-PipeFixture {
    Start-Preview
    Send-Frame "reveal 75`n"
    if (!$pipe.Available.Wait(2000)) { throw 'No pending preview.' }
    $supported = $false
    if ((Wait-PrismRenderer $pipe $null @{ End = $pending } $null $complete) -cne 'unsupported') { throw 'Missed policy change.' }
    try { Wait-PrismRenderer $pipe $null @{ End = $complete } $null $pending; throw 'Missed renderer loss.' }
    catch { if ($_.Exception.Message -cne 'lost') { throw } }
    Send-Frame ("reveal 25`n" * 1000)
    if ($pipe.Stopped.Wait(100)) { throw 'Queued previews closed a degraded session.' }
    $manager.Dispose()
    if (!$pipe.Stopped.Wait(2000)) { throw 'EOF behind a preview burst was missed.' }
}
Invoke-PipeFixture {
    Start-Preview
    $supported = $true
    $window = [pscustomobject]@{ Checks = 0 }
    $window | Add-Member ScriptMethod CheckMaterial { $this.Checks++; return $pending }
    $writer = [pscustomobject]@{ Sent = @() }
    $writer | Add-Member ScriptMethod WriteLineAsync {
        param($line)
        $this.Sent += $line
        if ($this.Sent.Count -eq 1) { Send-Frame "reveal 0`r`n" }
        else { Send-Frame "stop`n" }
        return $complete
    }
    Send-Frame "reveal 100`n"
    $deadline = [Threading.Tasks.Task]::Delay(3000)
    $ok = Wait-PrismRenderer $pipe @{ StandardInput = $writer } @{ End = $deadline } $window $complete
    if ($ok -cne 'stop' -or $window.Checks -ne 1 -or ($writer.Sent -join ',') -cne 'reveal 100,reveal 0') {
        throw 'Expected one geometry check, two previews and clean stop.'
    }
}

function Send-PrismStatus([string]$Status) { $published.Add($Status) }
$published = [Collections.Generic.List[string]]::new()
Send-PrismStatus 'requested'
if ((Complete-PrismWorker $true $true $false $false) -ne 0 -or
    ($published -join ',') -cne 'requested,no-window,restored') { throw 'Unexpected no-window handshake.' }
foreach ($n in 1,2,5) {
    $published.Clear()
    Send-PrismStatus 'requested'
    $status = if ($n -eq 1) { 'unmanaged' } else { 'multiple-windows' }
    if ((Complete-PrismWorker $true $true $false $false $n) -ne 0 -or
        ($published -join ',') -cne "requested,$status,restored") { throw 'Incorrect detected-window response.' }
    $published.Clear()
    if ((Complete-PrismWorker $false $true $false $false $n) -ne 1 -or $published.Count) {
        throw 'A cleanup failure advertised window discovery.'
    }
}
$published.Clear()
if ((Complete-PrismWorker $true $true $false $false -1) -ne 1 -or $published.Count) {
    throw 'Failed enumeration became a no-window response.'
}
$published.Clear()
if ((Complete-PrismWorker $false $true $false $false) -ne 1 -or $published.Count) {
    throw 'A cleanup failure must not permit a retry or advertise restoration.'
}
$published.Clear()
Send-PrismStatus 'failed'
if ((Complete-PrismWorker $true $false $false $false) -ne 1 -or
    ($published -join ',') -cne 'failed,restored') { throw 'An ordinary failure became a no-window retry.' }
function Test-RendererHandshake([string]$Transcript, [string]$Mode, [bool]$Clean, [int]$ExitCode = 0) {
    Invoke-PipeFixture {
        $published = [Collections.Generic.List[string]]::new()
        $binding = @{ browser = 'fixture'; port = 49333; page = 'target' }
        $receipt = @{}
        $writer = [pscustomobject]@{ Closed = $false; Request = $null }
        $writer | Add-Member ScriptMethod WriteLine { param($line) $this.Request = $line }
        $writer | Add-Member ScriptMethod WriteLineAsync {
            param($line)
            if ($line -cne 'watch 1800000000001' -or !$window.Applied -or $Mode -ne 'normal') { throw 'Unexpected watch.' }
            return $complete
        }
        $writer | Add-Member ScriptMethod Close { $this.Closed = $true }
        $output = [IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes($Transcript))
        $renderer = [pscustomobject]@{
            StandardInput = $writer; StandardOutput = @{ BaseStream = $output }
            HasExited = $false; ExitCode = $ExitCode
        }
        $renderer | Add-Member ScriptMethod WaitForExit { return $this.StandardInput.Closed }
        $renderer | Add-Member ScriptMethod Dispose { $this.StandardOutput.BaseStream.Dispose() }
        $window = [pscustomobject]@{ Mode = $Mode; Applied = 0; AcrylicReadAt = 1800000000001L }
        $window | Add-Member ScriptMethod Apply {
            if ($receipt.Start -cne 'ready' -or !$receipt.End) { throw 'Material before tint.' }
            $this.Applied++
            if ($this.Mode -eq 'material') { return -1 }
            return 0
        }
        $window | Add-Member ScriptMethod Read {
            # Precisely between renderer readiness and publishing manager readiness.
            if (!$receipt.End) { throw 'Missing subscription to the renderer receipt.' }
            if ($this.Mode -eq 'stop') { Send-Frame "stop`n" }
            if ($this.Mode -eq 'eof') { $manager.Dispose() }
            if ($this.Mode -in 'stop','eof' -and !$pipe.Stopped.Wait(2000)) { throw 'Missed cancellation.' }
            return 3
        }
        $rejected = $accepted = $false
        try { $accepted = Enter-PrismRenderer $pipe $renderer $window $binding 0 $receipt }
        catch {
            if ($_.Exception.Message -cne $(if ($Mode -eq 'material') { 'material' } else { 'style' })) { throw }
            $rejected = $true
        } finally { $restored = Stop-PrismRenderer $renderer $receipt }
        $request = $writer.Request | ConvertFrom-Json
        if ($binding.ContainsKey('transparency') -or $request.transparency -is [string] -or
            $request.transparency -ne 0 -or $request.page -cne 'target' -or
            $request.browser -cne 'fixture' -or $request.port -ne 49333) { throw 'Invalid initial binding.' }
        if ($window.Applied -ne [int]($Mode -ne 'reject')) { throw 'Wrong number of material changes.' }
        if ($accepted -ne ($Mode -eq 'normal') -or $rejected -ne ($Mode -in 'reject','material') -or
            ($published -join ',') -cne $(if ($accepted) { 'ready' } else { '' })) { throw 'Unexpected startup status.' }
        if ($restored -ne $Clean) { throw "Invalid restoration decision for $Mode / $Transcript." }
    }
}
Test-RendererHandshake "ready`nrestored`n" normal $true
Test-RendererHandshake "ready`nrestored`n" normal $false 1
Test-RendererHandshake "ready`nrestored`nextra`n" normal $false
Test-RendererHandshake "ready`npulse`nrestored`n" normal $true
Test-RendererHandshake "ready`nnav 1800000000001`nrestored`n" normal $true
Test-RendererHandshake "ready`nnav 1800000000001`nnav 1800000000002`nrestored`n" normal $false
Test-RendererHandshake "ready`nnav 1800000000001`n" normal $false
Test-RendererHandshake "ready`nnav `nrestored`n" normal $false
Test-RendererHandshake "ready`npulse`npulse`nrestored`n" normal $false
Test-RendererHandshake "ready`npulse`nmoved`nrestored`n" normal $false
Test-RendererHandshake "ready`nsettled`nrestored`n" normal $false
Test-RendererHandshake "ready`npulse`n" normal $false
Test-RendererHandshake "ready`npulse`nrestored`n" material $false
Test-RendererHandshake "ready`nrestored`n" material $true
Test-RendererHandshake "ready`nlost`n" material $false
Test-RendererHandshake "ready`nrestored`n" stop $true
Test-RendererHandshake "ready`nrestored`n" eof $true
Test-RendererHandshake "ready`nlost`n" stop $false
Test-RendererHandshake "ready`n" eof $false
Test-RendererHandshake "ready`ninactive`n" stop $false
Test-RendererHandshake "inactive`n" reject $true
Test-RendererHandshake "inactive`n" reject $false 1
Test-RendererHandshake "inactive`nx" reject $false
Test-RendererHandshake "inactive`nrestored`n" reject $false
Test-RendererHandshake "failed`n" reject $false
Test-RendererHandshake "" reject $false

# Only the listener lookup changes during a repair. Substitute the native
# call and CDP inventory so neither branch needs access to a live client.
$bindingBody = $worker.Find({param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-PrismPage'
}, $true).Extent.Text.Replace('[Prism.Glass.Desktop]::OwnsOnlyLoopbackListener($Port, $client.Id)', '(Test-LocalListener $Port $client.Id)')
if ($bindingBody.Contains('Prism.Glass.Desktop')) { throw 'Unexpected native call in binding fixture.' }
function Test-PageBinding([bool]$Fast, [string]$Scenario, [string]$Expected) {
    . ([scriptblock]::Create($bindingBody))
    $client = @{ Id = 123 }
    $seen = @{ Fast = 0; Ordinary = 0 }
    function Test-LocalListener($Port, $Owner) {
        $seen.Fast++
        return $Port -eq 49333 -and $Owner -eq 123 -and $Scenario -ne 'listener'
    }
    function Get-DreamSkinPortListeners($Port) {
        $seen.Ordinary++
        if ($Port -eq 49333 -and $Scenario -ne 'listener') { return @{ OwningProcess = 123; LocalAddress = '127.0.0.1' } }
    }
    function Test-PrismOwner { return $Scenario -ne 'package' }
    function Get-DreamSkinCdpBrowserIdentity {
        if ($Scenario -eq 'browser') { return @{ BrowserId = 'OTHER' } }
        return @{ BrowserId = 'browser' }
    }
    function Get-PrismSinglePage { if ($Scenario -ne 'multiple') { return 'target' } }
    try { $result = (Get-PrismPage 49333 'browser' -Repair:$Fast).page }
    catch { $result = $_.Exception.Message }
    if ([string]$result -cne $Expected -or $seen.Fast -ne [int]$Fast -or $seen.Ordinary -ne [int](!$Fast)) {
        throw "Unexpected listener verification for $Scenario (fast=$Fast)."
    }
}
foreach ($fast in $true,$false) {
    Test-PageBinding $fast 'ok' 'target'
    Test-PageBinding $fast 'listener' 'owner'
    Test-PageBinding $fast 'package' 'owner'
    Test-PageBinding $fast 'browser' 'binding'
    Test-PageBinding $fast 'multiple' ''
}

# The native guard must allow even a tiny, high-DPI client area, while still
# rejecting empty bounds and a change since the last baseline.
$tiny = [Drawing.Rectangle]::new(-20, 4, 1, 1)
if (![Prism.Glass.Desktop]::MatchesGeometry($tiny, 192, $tiny, 192) -or
    [Prism.Glass.Desktop]::MatchesGeometry($tiny, 0, $tiny, 0) -or
    [Prism.Glass.Desktop]::MatchesGeometry($tiny, 192, $tiny, 96) -or
    [Prism.Glass.Desktop]::MatchesGeometry($tiny, 192, [Drawing.Rectangle]::new(-21, 4, 1, 1), 192) -or
    [Prism.Glass.Desktop]::MatchesGeometry($tiny, 192, [Drawing.Rectangle]::new(-20, 4, 2, 1), 192)) {
    throw 'Invalid client geometry or DPI check.'
}
foreach ($empty in [Drawing.Rectangle]::new(0, 0, 0, 50), [Drawing.Rectangle]::new(0, 0, 50, 0)) {
    if ([Prism.Glass.Desktop]::MatchesGeometry($empty, 96, $empty, 96)) { throw 'Empty client accepted.' }
}

# Exercise the actual session loop and both pipe parsers. Stand-ins implement
# only process, window and renderer I/O. No application or network is needed.
function Test-PrismSession([string]$Scenario, [string]$Expected, [string]$Values, [string]$Failure = '',
                           [int]$Probes = 0, [int]$Repairs = 0) {
    Invoke-PipeFixture {
        $session = @{ Connected = $false; Clean = $true }
        $binding = @{ browser = 'browser'; port = 49333; page = 'target' }
        $current = $binding.Clone()
        $mixing = $Scenario -like 'mix-*'
        if ($mixing) {
            $binding.mix = if ($Scenario -eq 'mix-image') { 'image' }
              elseif ($Scenario -like 'mix-scene*') { 'scene:52310' } else { 'video' }
            function Test-PrismSceneListener { return $Scenario -eq 'mix-scene' }
            $mixWatcher = @{ HasExited = $Scenario -eq 'mix-exit' }
            function Test-DreamSkinPaused { return $Scenario -eq 'mix-paused' }
        }
        $client = @{ Id = 123; HasExited = $false }
        $handle = [IntPtr]25
        $frame = @{ Main = $handle }
        $supported = $Scenario -ne 'unsupported'
        $navigation = $Scenario -like 'route-*'
        $navRoute = $Scenario -like 'route-nav-*'
        $skipPreview = $Scenario -in 'route-nav-skip','route-nav-skip-recovered'
        $nav = @{ Click = 0L; Preflight = 0; Policy = 0; Preview = 0; Written = $false; Rebound = 0 }
        $pulseDelay = [Diagnostics.Stopwatch]::new()
        $published = [Collections.Generic.List[string]]::new()
        $requests = [Collections.Generic.List[int]]::new()
        $bounds = switch ($Scenario) {
            'half'  { [Drawing.Rectangle]::new(1280, 0, 1280, 1600) }
            'small' { [Drawing.Rectangle]::new(30, 60, 600, 350) }
            default { [Drawing.Rectangle]::new(0, 0, 2560, 1600) }
        }
        $window = [pscustomobject]@{ Owner = $client.Id; Handle = $handle; Pinned = $false; Baselines = 0
            Probes = 0; Repairs = 0; Previews = 0; Watches = 0; Checks = 0; FastReads = 0; AcrylicReadAt = 1800000000002L
            Watching = $false; Applied = $false; Running = $false; Restores = 0; Bounds = $bounds; Dpi = 192 }
        $window | Add-Member ScriptMethod Pin {
            if ($this.Pinned) { throw 'Rebound the window.' }
            $this.Pinned = $true
        }
        $window | Add-Member ScriptMethod IsBound { return $this.Pinned }
        $window | Add-Member ScriptMethod Check {
            $measured = $this.Bounds
            if ($Scenario -eq 'resized') { $measured.Width++ }
            if (![Prism.Glass.Desktop]::MatchesGeometry($this.Bounds, $this.Dpi, $measured, $this.Dpi)) {
                throw 'Window geometry changed.'
            }
        }
        $window | Add-Member ScriptMethod CaptureBaseline {
            if ($Scenario -eq 'minimized') { throw 'Minimized.' }
            if (![Prism.Glass.Desktop]::MatchesGeometry($this.Bounds, $this.Dpi, $this.Bounds, $this.Dpi)) {
                throw 'Window geometry changed.'
            }
            $this.Baselines++
        }
        $window | Add-Member ScriptMethod WatchGeometry {
            if ($this.Watching) { throw 'Leaked a geometry subscription.' }
            $this.Watching = $true
            if ($Scenario -eq 'route-nav-race') { return $complete }
            if ($navigation -and !$navRoute -and $Scenario -notlike 'route-wake*') { return $complete }
            return $pending
        }
        $window | Add-Member ScriptMethod CheckMaterial {
            $this.Checks++
            if ($Scenario -eq 'route-nav-skip-recovered') {
                if ($this.Checks -eq 1) {
                    if ($this.FastReads -ne 1) { throw 'Expected an immediate check of the transient reset.' }
                    # Acrylic has already returned. No page activation was observed.
                    # Leave time for a stray pulse poll after the 350 ms hint ends.
                    $this.AcrylicReadAt++
                    return [Threading.Tasks.Task]::Delay(1200)
                }
                if ($this.Watches -ne 2) { throw 'The hint did not re-arm its watch exactly once.' }
                Send-Frame "stop`n"
                return $pending
            }
            if ($Scenario -eq 'route-wake-260') {
                if ($this.Checks -eq 1) { $pulseDelay.Start() }
                if ($pulseDelay.ElapsedMilliseconds -lt 260) { return $pending }
                $pulseDelay.Stop()
            }
            if ($Scenario -eq 'route-wake-buffered' -and $this.Watches -eq 1) {
                # Simulate a newer activation between the first and last
                # readbacks. Using the last readback would erase its pulse.
                $this.AcrylicReadAt = 1800000000002L + $this.Checks
                return $pending
            }
            if ($Scenario -eq 'route-settle-delayed' -and $this.Checks -in 2,3) { return $pending }
            if ($Scenario -eq 'route-settle-conflict' -and $this.Checks -gt 1) {
                throw [InvalidOperationException]::new('Material changed.')
            }
            if ($Scenario -eq 'route-pulse-before') {
                $renderer.StandardInput.Reply.WriteLine('pulse')
                if (!$receipt.End.Wait(2000)) { throw 'Missing early wake-up.' }
            }
            if ($Scenario -in 'route-wake-delay','route-wake-later','route-wake-solid','route-wake-suspend','route-wake-slider','route-wake-double') {
                if ($this.Checks -eq 1) {
                    if ($Scenario -eq 'route-wake-suspend') { Send-Frame "suspend`n" }
                    if ($Scenario -eq 'route-wake-slider') { Send-Frame "reveal 41`n" }
                    return $pending
                }
                if ($Scenario -eq 'route-wake-solid') { return $pending }
                if ($Scenario -eq 'route-wake-later' -and $this.Checks -lt 4) { return $pending }
                if ($Scenario -eq 'route-wake-slider' -and !$this.Previews) { throw 'Recheck blocked a preview.' }
            }
            if ($Scenario -eq 'route-other') { throw [InvalidOperationException]::new('Material changed.') }
            throw [Prism.Glass.MaterialChangedException]::new()
        }
        $window | Add-Member ScriptMethod BeginNavigation {
            if (!$navRoute -or !$nav.Click -or $nav.Preflight -or $nav.Preview) {
                throw 'Navigation snapshot must precede the binding check.'
            }
            return [pscustomobject]@{ Material = 3; Probing = $null }
        }
        $window | Add-Member ScriptMethod PreviewNavigation {
            param($commands,$child,$end,$port,$click,$initial)
            if ($initial.Material -ne 3 -or !$navRoute -or !$this.Applied -or $this.Probes -or $nav.Preview -or
                $nav.Preflight -ne 1 -or !$nav.Policy -or $click -ne $nav.Click -or $port -ne 49333 -or
                ![object]::ReferenceEquals($commands,$pipe) -or ![object]::ReferenceEquals($child,$renderer) -or
                ![object]::ReferenceEquals($end,$receipt.End) -or $end.IsCompleted -or !$pipe.CanRepairPage) {
                throw 'Unexpected native preview or missing binding, policy or cancellation guard.'
            }
            $nav.Preview++
            if ($skipPreview) { return $false }
            $nav.Written = $true
            if ($Scenario -eq 'route-nav-replay' -or $Scenario -like 'route-nav-cold-*') {
                $initial.Probing = [Diagnostics.Stopwatch]::StartNew()
                if (!$child.StandardInput.WriteLineAsync('confirm-nav').Wait(1000)) { throw 'Missing initial proof.' }
                if ($Scenario -like 'route-nav-cold-*') {
                    if (!$end.Wait(2000)) { throw 'Missing concurrent page receipt.' }
                    if ($Scenario -like '*-stop') { Send-Frame "stop`n" }
                    elseif ($Scenario -like '*-suspend') { Send-Frame "suspend`n" }
                    else { $manager.Dispose() }
                    if (!$pipe.Available.Wait(2000)) { throw 'Missing concurrent cancellation.' }
                }
            }
            if ($Scenario -in 'route-nav-stop','route-nav-suspend','route-nav-eof') {
                if ($Scenario -eq 'route-nav-stop') { Send-Frame "stop`n" }
                elseif ($Scenario -eq 'route-nav-suspend') { Send-Frame "suspend`n" }
                else { $manager.Dispose() }
                if (!$pipe.Available.Wait(2000)) { throw 'Missing cancellation during preview.' }
            }
            return $true
        }
        $window | Add-Member ScriptMethod CanRepairPageMaterial {
            # A successful preview already restored 3. A second observation
            # of 2 is not a prerequisite for validating the new page.
            if ($nav.Written) { return $false }
            if ($Scenario -eq 'route-final-stop' -and $this.Probes) {
                Send-Frame "stop`n"
                if (!$pipe.Stopped.Wait(2000)) { throw 'Stop signal missing.' }
            }
            if ($Scenario -eq 'route-settle-late' -and $this.Probes -eq 2) { return $false }
            return $Scenario -ne 'route-conflict' -and !($Scenario -eq 'route-late' -and $this.Probes)
        }
        $window | Add-Member ScriptMethod RepairPageMaterial {
            param($commands)
            if (![object]::ReferenceEquals($commands,$pipe)) { throw 'Missing native cancellation guard.' }
            if ($navRoute -and ($this.Probes -ne 1 -or $nav.Rebound -ne 1 -or !$commands.CanRepairPage)) {
                throw 'Confirmed a preview without a fresh page and binding check.'
            }
            $this.Repairs++
            if ($this.Repairs -eq 1 -and $Scenario -eq 'route-settle-1800') { $pulseDelay.Start() }
            if ($this.Repairs -gt 3) { throw 'Unbounded repair.' }
            if ($Scenario -eq 'route-native') { throw [InvalidOperationException]::new('Material readback failed.') }
            if ($Scenario -eq 'route-wake-buffered') { $this.AcrylicReadAt = 1800000002000L }
            if ($Scenario -eq 'route-repeat' -and $this.Repairs -lt 3) { return $complete }
            if ($Scenario -eq 'route-consumed' -and $this.Repairs -eq 1) { return $complete }
            if ($Scenario -like 'route-settle-*') {
                if ($this.Repairs -eq 1) { return $pending }
                if ($Scenario -eq 'route-settle-replay' -and $this.Repairs -eq 2) { return $complete }
            }
            if ($Scenario -notlike 'route-wake*' -and $Scenario -ne 'route-nav-replay') { Send-Frame "stop`n" }
            return $pending
        }
        $window | Add-Member ScriptMethod UnwatchGeometry {
            $this.Watching = $false
            if ($Scenario -in 'detach','move-detach') { throw 'Listener removal failed.' }
        }
        $window | Add-Member ScriptMethod Apply {
            if ($Scenario -eq 'other-error') {
                # Identical message, different exception type: never retry it.
                throw [InvalidOperationException]::new('Window geometry changed before material write.')
            }
            if ($Scenario -like 'move-*' -and $requests.Count -eq 1) {
                throw [Prism.Glass.GeometryChangedBeforeWriteException]::new()
            }
            if (!$this.Pinned) { $this.Pin() }
            $this.Applied = $true
            return 0
        }
        $window | Add-Member ScriptMethod Read {
            if (!$navigation -or !$this.Watches) { return 3 }
            $this.FastReads++
            if ($Scenario -eq 'route-nav-skip-recovered') {
                if ($this.Watches -gt 1) { throw 'A transient reset left pulse checks running after the hint.' }
                if ($this.FastReads -eq 1) { return 2 }
                $this.AcrylicReadAt++
                return 3
            }
            if ($Scenario -eq 'route-nav-replay') { return 3 }
            if ($Scenario -eq 'route-settle-other') { return 4 }
            if ($Scenario -eq 'route-settle-1800') {
                if ($pulseDelay.ElapsedMilliseconds -lt 1800) { return 3 }
                $pulseDelay.Stop()
            }
            if ($Scenario -eq 'route-wake-hint-idle') {
                # Re-arm at the original confirmation, not at a later read
                # that could have raced a DOM activation during the hint.
                $this.AcrylicReadAt++
                return 3
            }
            if ($Scenario -eq 'route-wake-hint-suspend') {
                Send-Frame "suspend`n"
                if (!$pipe.Available.Wait(2000)) { throw 'Missing suspend during read.' }
                return 3
            }
            if ($Scenario -eq 'route-wake-solid') { return 3 }
            if ($Scenario -eq 'route-wake-buffered' -and $this.Watches -eq 1) {
                $this.AcrylicReadAt++
                return 3
            }
            if ($Scenario -eq 'route-wake-260' -and $pulseDelay.ElapsedMilliseconds -lt 260) { return 3 }
            return 2
        }
        $window | Add-Member ScriptMethod Restore {
            if ($Scenario -eq 'move-written') { return 'already-restored' }
            if (!$this.Applied) { return 'no-write' }
            $this.Applied = $false
            $this.Restores++
            if ($Scenario -in 'conflict','route-nav-same-conflict') { return 'conflict-preserved' }
            if ($Scenario -eq 'recreated') { $this.Pinned = $false }
            return 'original'
        }
        function Get-PrismMain { return $frame.Main }
        function Get-PrismPage([int]$Port, [string]$Browser, [switch]$Repair) {
            $preflight = $navRoute -and $window.Watches -and $window.Applied -and !$window.Probes
            if ($Repair.IsPresent -ne [bool]($preflight -or ($window.Probes -and $window.Applied))) {
                throw 'Unexpected listener verification mode.'
            }
            if ($preflight) {
                $nav.Preflight++
                if ($Scenario -eq 'route-nav-binding') { $current.browser = 'BROWSER' }
                if ($Scenario -eq 'route-nav-pre-suspend') {
                    Send-Frame "suspend`n"
                    if (!$pipe.Available.Wait(2000)) { throw 'Missing cancellation during preflight.' }
                }
            } elseif ($navRoute -and $Repair) {
                $nav.Rebound++
                if ($Scenario -eq 'route-nav-final-suspend') {
                    Send-Frame "suspend`n"
                    if (!$pipe.Available.Wait(2000)) { throw 'Missing cancellation during postflight.' }
                }
            }
            if ($Scenario -in 'route-terminal','route-duplicate' -and $window.Probes) {
                # Simulate the lease ending, or an unsolicited second reply,
                # while the verified target is being checked before repair.
                $status = if ($Scenario -eq 'route-terminal') { 'lost' } else { 'moved' }
                $renderer.StandardInput.Reply.WriteLine($status)
                if (!$receipt.End.Wait(2000)) { throw 'Lost terminal subscription.' }
            }
            return $current
        }
        function Test-PrismSystem {
            if ($navRoute -and $window.Applied -and $nav.Preflight -and !$window.Probes) {
                $nav.Policy++
                if ($Scenario -eq 'route-nav-policy') { return $false }
            }
            return $supported -and !($Scenario -eq 'route-system' -and $window.Probes)
        }
        function Test-PrismSurface {
            if ($Scenario -eq 'during-probe') { $current.page = 'changed' }
            return $Scenario -in 'eligible','resized','half','small'
        }
        function Start-PrismRenderer {
            if (!$window.Watching -or $window.Running) { throw 'Overlapping renderers.' }
            $window.Running = $true
            $outgoing = [IO.Pipes.AnonymousPipeServerStream]::new([IO.Pipes.PipeDirection]::Out)
            $incoming = [IO.Pipes.AnonymousPipeClientStream]::new([IO.Pipes.PipeDirection]::In, $outgoing.ClientSafePipeHandle)
            $writer = [pscustomobject]@{ Reply = [IO.StreamWriter]::new($outgoing, [Text.Encoding]::ASCII) }
            $writer.Reply.AutoFlush = $true
            $writer | Add-Member ScriptMethod WriteLine {
                param($line)
                $request = $line | ConvertFrom-Json
                if ($request.page -cne 'target' -or $request.browser -cne 'browser' -or $request.port -ne 49333) {
                    throw 'Used another renderer binding.'
                }
                if ($request.mix -cne $binding.mix) { throw 'Wrong mix in renderer binding.' }
                $requests.Add($request.transparency)
                if ($Scenario -eq 'late') { $current.browser = 'another' }
                $this.Reply.WriteLine('ready')
            }
            $writer | Add-Member ScriptMethod WriteLineAsync {
                param($line)
                if ($Scenario -eq 'route-wake-buffered' -and $window.Watches -gt 0 -and $line.StartsWith('watch ')) {
                    $expectedWatch = if ($window.Watches -eq 1) { 'watch 1800000000003' } else { 'watch 1800000002000' }
                    if ($line -cne $expectedWatch) { throw 'A buffered activation would be lost.' }
                    $window.Watches++
                    if ($window.Watches -eq 2) { $this.Reply.WriteLine('pulse') }
                    else { Send-Frame "stop`n" }
                    return $complete
                }
                if ($line -ceq 'watch 1800000000002') {
                    if (!$window.Applied -or !$window.Watching) { throw 'Premature watch.' }
                    $window.Watches++
                    if ($Scenario -eq 'route-settle-wake' -and $window.Watches -eq 2) { $this.Reply.WriteLine('hint') }
                    if ($navRoute -and $Scenario -ne 'route-nav-race') {
                        if ($window.Watches -eq 1) {
                            $nav.Click = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
                            if ($Scenario -eq 'route-nav-old') { $nav.Click -= 30000 }
                            if ($Scenario -eq 'route-nav-future') { $nav.Click += 30000 }
                            $this.Reply.WriteLine("nav $($nav.Click)")
                        } elseif ($Scenario -eq 'route-nav-replay') {
                            if ($window.Watches -eq 2) { $this.Reply.WriteLine("nav $($nav.Click)") }
                            else { Send-Frame "stop`n" }
                        }
                    }
                    if ($Scenario -like 'route-wake*') {
                        if ($window.Watches -eq 1 -or ($Scenario -eq 'route-wake-repeat' -and $window.Watches -le 3)) {
                            if ($Scenario -like 'route-wake-hint*') { $this.Reply.WriteLine('hint') }
                            else { $this.Reply.WriteLine('pulse') }
                            if ($Scenario -eq 'route-wake-hint-double') { $this.Reply.WriteLine('hint') }
                            if ($Scenario -eq 'route-wake-double') { $this.Reply.WriteLine('pulse') }
                        } else { Send-Frame "stop`n" }
                    }
                    return $complete
                }
                if ($Scenario -in 'route-preview','route-wake-slider' -and $line -ceq 'reveal 41') {
                    $window.Previews++
                    if ($Scenario -eq 'route-preview') { $this.Reply.WriteLine('moved') }
                    return $complete
                }
                if ($mixing -and $line -ceq 'reveal 75 60 25') {
                    $window.Previews++
                    Send-Frame "stop`n"
                    return $complete
                }
                $challenge = 'page'
                if ($navRoute -and $nav.Written -and !$window.Probes) { $challenge = 'confirm-nav' }
                if (($Scenario -in 'route-repeat','route-consumed' -and $window.Probes) -or
                    ($Scenario -like 'route-settle-*' -and $window.Probes -eq 1)) { $challenge = 'settle' }
                if (!$navigation -or $line -cne $challenge) { throw "Unexpected renderer request, expected $challenge." }
                $window.Probes++
                $status = 'moved'
                if ($Scenario -like 'route-settle-*' -and $window.Probes -ge 2) {
                    $status = 'settled'
                    switch ($Scenario) {
                        'route-settle-new' { $status = 'moved' }
                        'route-settle-same' { $status = 'same' }
                        'route-settle-stale' { $status = 'SETTLED' }
                        'route-settle-pulse' { $this.Reply.WriteLine('pulse') }
                        'route-settle-hint' { $this.Reply.WriteLine('hint') }
                        'route-settle-race' { $this.Reply.WriteLine('pulse'); $status = 'moved' }
                        'route-settle-binding' { $current.browser = 'BROWSER' }
                        'route-settle-expired' { Start-Sleep -Milliseconds 2520 }
                        'route-settle-stop' { Send-Frame "stop`n" }
                        'route-settle-suspend' { Send-Frame "suspend`n" }
                        'route-settle-eof' { $manager.Dispose() }
                    }
                    if ($Scenario -in 'route-settle-stop','route-settle-suspend','route-settle-eof' -and
                        !$pipe.Available.Wait(2000)) { throw 'Control signal missing during second reset.' }
                }
                switch ($Scenario) {
                    'route-nav-race' {
                        # A wake queued behind an independent geometry check
                        # must not authorize preview during its page proof.
                        $nav.Click = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
                        $this.Reply.WriteLine("nav $($nav.Click)")
                    }
                    { $_ -like 'route-nav-same*' } { $status = 'same' }
                    { $_ -like 'route-nav-cold-same-*' } { $status = 'same' }
                    'route-nav-forged' { $status = 'settled' }
                    'route-nav-changed' { $current.page = 'TARGET' }
                    'route-nav-reply-stop' { Send-Frame "stop`n" }
                    'route-nav-reply-suspend' { Send-Frame "suspend`n" }
                    'route-forged' { $status = 'settled' }
                    'route-same' { $status = 'same' }
                    'route-wake-same' { $status = 'same' }
                    'route-wake-hint-same' { $status = 'same' }
                    'route-wake-hint-forged' { $status = 'settled' }
                    'route-pulse-race' { $this.Reply.WriteLine('pulse') }
                    'route-pulse-stop' { $this.Reply.WriteLine('pulse'); Send-Frame "stop`n" }
                    'route-pulse-double' { $this.Reply.WriteLine('pulse'); $this.Reply.WriteLine('pulse') }
                    'route-consumed' { if ($window.Probes -eq 2) { $status = 'same' } }
                    'route-stale' { $status = 'MOVED' }
                    'route-lost' { $status = 'lost' }
                    'route-silent' { return $complete }
                    'route-page' { $current.page = 'TARGET' }
                    'route-browser' { $current.browser = 'BROWSER' }
                    'route-window' { $frame.Main = [IntPtr]26 }
                    'route-pid' { $window.Owner++ }
                    # Withhold the answer until the preview is forwarded.
                    'route-preview' { Send-Frame "reveal 41`n"; return $complete }
                    'route-suspend' { Send-Frame "suspend`n" }
                    'route-stop' { Send-Frame "stop`n" }
                    'route-eof' { $manager.Dispose() }
                }
                if ($Scenario -in 'route-suspend','route-stop','route-eof','route-pulse-stop',
                    'route-nav-reply-stop','route-nav-reply-suspend' -and
                    !$pipe.Available.Wait(2000)) { throw 'Control signal missing.' }
                $this.Reply.WriteLine($status)
                return $complete
            }
            $writer | Add-Member ScriptMethod Close {
                if ($window.Applied -or $window.Watching) { throw 'Released tint before restoring the window.' }
                if ($Scenario -eq 'move-binding') { $current.page = 'new-page' }
                if ($Scenario -eq 'move-window') { $window.Pinned = $false }
                if ($Scenario -in 'lost','move-lost') { $this.Reply.WriteLine('lost') }
                else { $this.Reply.WriteLine('restored') }
                $this.Reply.Dispose()
            }
            $child = [pscustomobject]@{ StandardInput = $writer; StandardOutput = @{ BaseStream = $incoming }
                HasExited = $false; ExitCode = 0 }
            $child | Add-Member ScriptMethod WaitForExit { return $true }
            $child | Add-Member ScriptMethod Dispose {
                $this.StandardInput.Reply.Dispose()
                $this.StandardOutput.BaseStream.Dispose()
                $window.Running = $false
            }
            return $child
        }
        function Send-PrismStatus([string]$Status) {
            $published.Add($Status)
            if ($published.Count -gt 8) { throw 'Unexpected cycle.' }
            if ($Status -ceq 'ready') {
                if (!$window.Applied -or !$window.Watching -or !$window.Running) { throw 'Premature ready.' }
                if ($navigation) { return }
                if ($mixing) { Send-Frame "reveal 75 60 25`n" }
                elseif ($Scenario -eq 'managed') { Send-Frame "stop`n" }
                else { Send-Frame "suspend`n" }
            } elseif ($Status -ceq 'withdraw') {
                if (!$nav.Written -or $window.Applied -or $window.Watching -or $window.Running -or
                    !$session.Clean -or !$window.Pinned -or $window.Restores -ne 1) {
                    throw 'Withdrawal must follow complete preview restoration.'
                }
                switch ($Scenario) {
                    'route-nav-same' { Send-Frame "suspend`n" }
                    'route-nav-same-preview' { Send-Frame "reveal 95`nsuspend`n" }
                    'route-nav-same-stop' { Send-Frame "stop`n" }
                    'route-nav-same-eof' { $manager.Dispose() }
                    default { throw 'Unexpected withdrawal.' }
                }
            } elseif ($Status -ceq 'retry') {
                if ($window.Applied -or $window.Watching -or $window.Running) { throw 'Premature retry.' }
                if ($Scenario -eq 'move-recover') { Send-Frame "resume 100`n" }
                else { Send-Frame "stop`n" }
            } elseif ($Status -ceq 'standby') {
                if ($window.Applied -or $window.Watching -or $window.Running) { throw 'Premature standby.' }
                switch ($Scenario) {
                    'page' { $current.page = 'TARGET' }
                    'browser' { $current.browser = 'BROWSER' }
                    'window' { $frame.Main = [IntPtr]26 }
                    'pid' { $window.Owner++ }
                    'exit' { $client.HasExited = $true }
                }
                if ($Scenario -eq 'idle' -or $requests.Count -ge 2 -or ($navigation -and $requests.Count)) { $manager.Dispose() }
                elseif ($requests.Count -eq 0) { Send-Frame "resume 0`n" }
                else { Send-Frame "resume 100`n" }
            }
        }
        $standalone = !$mixing -and $Scenario -notin 'managed','route-managed','route-nav-same-managed'
        $connect = $standalone -and $Scenario -ne 'legacy'
        $errorMessage = ''
        try { Invoke-PrismSession $pipe $window $binding 38 $session -Isolated:$standalone -ConnectOnly:$connect }
        catch { $errorMessage = $_.Exception.GetBaseException().Message }
        if ($errorMessage -cne $Failure -or ($published -join ',') -cne $Expected -or ($requests -join ',') -cne $Values) {
            throw "Unexpected $Scenario session ($errorMessage), messages [$published], values [$requests]."
        }
        $clean = $Failure -cne 'restore failed' -and $Scenario -notin 'route-lost','route-stale','route-terminal',
            'route-duplicate','route-wake-double','route-wake-hint-double','route-wake-hint-forged','route-pulse-double','route-forged',
            'route-settle-replay','route-settle-stale','route-settle-pulse','route-nav-forged'
        if ($navRoute) {
            $expectedPreflight = [int]($Scenario -notin 'route-nav-old','route-nav-future','route-nav-race')
            $expectedPreview = [int]($expectedPreflight -and $Scenario -notin 'route-nav-policy',
                'route-nav-binding','route-nav-pre-suspend')
            if ($nav.Preflight -ne $expectedPreflight -or $nav.Preview -ne $expectedPreview -or
                $nav.Written -ne [bool]($expectedPreview -and !$skipPreview)) {
                throw "Unexpected $Scenario preflight or preview."
            }
            if ($Scenario -eq 'route-nav-replay' -and ($window.Watches -ne 3 -or !$window.FastReads)) {
                throw 'Replayed navigation did not fall back to a read-only hint.'
            }
            if ($Scenario -eq 'route-nav-skip' -and $window.FastReads -ne 1) {
                throw 'A skipped preview must check the material immediately and consume only one reset.'
            }
            if ($Scenario -eq 'route-nav-skip-recovered' -and ($window.Checks -ne 2 -or $window.Watches -ne 2 -or
                $window.FastReads -lt 2 -or $window.FastReads -gt 10)) {
                throw 'Expected one reset read, bounded hint reads and one re-arm before the deadline.'
            }
        }
        if ($window.Probes -ne $Probes -or $window.Repairs -ne $Repairs -or
            $window.Previews -ne [int]($Scenario -in 'route-preview','route-wake-slider','mix-image','mix-video','mix-scene')) {
            throw "Unexpected $Scenario activity ($($window.Probes) probes, $($window.Repairs) repairs)."
        }
        if ($Scenario -like 'route-wake*') {
            $checks = if ($Scenario -in 'route-wake-hint-idle','route-wake-hint-double','route-wake-hint-suspend') { 0 }
                elseif ($Scenario -eq 'route-wake-repeat') { 3 }
                elseif ($Scenario -eq 'route-wake-solid') { 1 }
                elseif ($Scenario -eq 'route-wake-buffered') { 2 }
                elseif ($Scenario -eq 'route-wake-260') {
                    if ($pulseDelay.IsRunning -or $pulseDelay.ElapsedMilliseconds -lt 260 -or
                        $pulseDelay.ElapsedMilliseconds -gt 1550 -or $window.FastReads -lt 1 -or $window.FastReads -gt 25) {
                        throw 'A delayed first reset escaped the bounded checks.'
                    }
                    2
                }
                elseif ($Scenario -eq 'route-wake-later') { 4 }
                elseif ($Scenario -in 'route-wake-delay','route-wake-slider') { 2 } else { 1 }
            $watches = 1 + $Repairs + [int]($Scenario -in 'route-wake-solid','route-wake-buffered','route-wake-hint-idle')
            if ($Scenario -eq 'route-wake-hint-idle' -and ($window.FastReads -lt 1 -or $window.FastReads -gt 9)) {
                throw 'A click without activation should only trigger bounded fast reads.'
            }
            if ($window.Watches -ne $watches -or $window.Checks -ne $checks) { throw "Unexpected $Scenario wake-up cycle." }
            if ($Scenario -in 'route-wake-solid','route-wake-buffered' -and $window.FastReads -ne 25) {
                throw "Unexpected $Scenario follow-up count ($($window.FastReads))."
            }
        }
        if ($Scenario -eq 'route-settle-1800' -and ($pulseDelay.IsRunning -or
            $pulseDelay.ElapsedMilliseconds -lt 1800 -or $pulseDelay.ElapsedMilliseconds -gt 2500 -or
            $window.Checks -ne 2 -or $window.FastReads -lt 1 -or $window.FastReads -gt 23)) {
            throw 'Late second reset was not handled by bounded native reads.'
        }
        if ($session.Connected -ne ($Scenario -notin 'during-probe','mix-exit','mix-paused','mix-scene-lost') -or $session.Clean -ne $clean -or
            $window.Restores -ne @($published | Where-Object { $_ -ceq 'ready' }).Count -or
            $window.Baselines -ne ($requests.Count - [int]!$connect) -or
            $window.Watching -or $window.Applied -or $window.Running) { throw "Invalid $Scenario recovery." }
    }
}
Test-PrismSession 'managed' 'ready' '38'
Test-PrismSession 'mix-image' 'ready' '38'
Test-PrismSession 'mix-video' 'ready' '38'
Test-PrismSession 'mix-scene' 'ready' '38'
Test-PrismSession 'mix-scene-lost' '' '38' 'wallpaper changed'
Test-PrismSession 'mix-exit' '' '38' 'wallpaper changed'
Test-PrismSession 'mix-paused' '' '38' 'wallpaper changed'
Test-PrismSession 'legacy' 'ready,standby,ready,standby' '38,100'
Test-PrismSession 'idle' 'owner 123,standby' ''
Test-PrismSession 'cycle' 'owner 123,standby,ready,standby,ready,standby' '0,100'
Test-PrismSession 'eligible' 'eligible,owner 123,standby,ready,standby,ready,standby' '0,100'
Test-PrismSession 'during-probe' '' '' 'binding changed'
Test-PrismSession 'unsupported' 'owner 123,standby,retry' ''
Test-PrismSession 'minimized' 'owner 123,standby,retry' ''
foreach ($size in 'half','small') {
    Test-PrismSession $size 'eligible,owner 123,standby,ready,standby,ready,standby' '0,100'
}
Test-PrismSession 'resized' 'owner 123,standby,ready,standby,ready,standby' '0,100'
Test-PrismSession 'move-recover' 'owner 123,standby,retry,ready,standby' '0,100'
Test-PrismSession 'move-binding' 'owner 123,standby' '0' 'binding changed'
Test-PrismSession 'move-window' 'owner 123,standby' '0' 'window changed'
Test-PrismSession 'other-error' 'owner 123,standby' '0' 'Window geometry changed before material write.'
foreach ($case in 'move-lost','move-detach','move-written') {
    Test-PrismSession $case 'owner 123,standby' '0' 'restore failed'
}
foreach ($case in 'pid','exit') { Test-PrismSession $case 'owner 123,standby' '' 'window changed' }
foreach ($case in 'page','browser','window') { Test-PrismSession $case 'owner 123,standby' '' 'binding changed' }
Test-PrismSession 'late' 'owner 123,standby' '0' 'binding changed'
Test-PrismSession 'recreated' 'owner 123,standby,ready' '0' 'window changed'
foreach ($case in 'lost','detach','conflict') { Test-PrismSession $case 'owner 123,standby,ready' '0' 'restore failed' }

# One launch and one ready across repeated in-document navigation. A consumed
# transition cannot justify another write, even on the same pipe and HWND.
$active = 'owner 123,standby,ready'
Test-PrismSession 'route-repeat' $active '0' '' 3 3
Test-PrismSession 'route-preview' $active '0' '' 1 1
Test-PrismSession 'route-managed' 'ready' '38' '' 1 1
Test-PrismSession 'route-native' $active '0' 'Material readback failed.' 1 1
Test-PrismSession 'route-consumed' $active '0' 'material' 2 1
Test-PrismSession 'route-same' $active '0' 'material' 1
Test-PrismSession 'route-silent' $active '0' 'stalled' 1
Test-PrismSession 'route-other' $active '0' 'Material changed.'
Test-PrismSession 'route-conflict' $active '0' 'Material changed.'
Test-PrismSession 'route-system' $active '0' 'degraded' 1
Test-PrismSession 'route-pid' $active '0' 'window changed' 1
foreach ($case in 'route-page','route-browser','route-window') { Test-PrismSession $case $active '0' 'binding changed' 1 }
foreach ($case in 'route-late','route-lost','route-stale','route-terminal','route-duplicate') {
    Test-PrismSession $case $active '0' 'lost' 1
}
foreach ($case in 'route-stop','route-eof','route-final-stop') { Test-PrismSession $case $active '0' '' 1 }
Test-PrismSession 'route-suspend' "$active,standby" '0' '' 1

# Previewing cannot replace the post-navigation page challenge. Both commands
# and renderer status frames use real byte streams, including teardown races.
foreach ($case in 'route-nav-moved','route-nav-skip','route-nav-old','route-nav-future','route-nav-replay','route-nav-race') {
    Test-PrismSession $case $active '0' '' 1 1
}
Test-PrismSession 'route-nav-skip-recovered' $active '0' '' 0 0
Test-PrismSession 'route-nav-policy' $active '0' 'degraded'
Test-PrismSession 'route-nav-binding' $active '0' 'binding changed'
Test-PrismSession 'route-nav-changed' $active '0' 'binding changed' 1
foreach ($case in 'route-nav-same','route-nav-same-preview') {
    Test-PrismSession $case "$active,withdraw,standby" '0' '' 1
}
foreach ($case in 'route-nav-same-stop','route-nav-same-eof') {
    Test-PrismSession $case "$active,withdraw" '0' '' 1
}
Test-PrismSession 'route-nav-same-managed' 'ready' '38' 'material' 1
Test-PrismSession 'route-nav-same-conflict' $active '0' 'restore failed' 1
Test-PrismSession 'route-nav-forged' $active '0' 'lost' 1
Test-PrismSession 'route-nav-stop' $active '0'
Test-PrismSession 'route-nav-eof' $active '0'
Test-PrismSession 'route-nav-reply-stop' $active '0' '' 1
Test-PrismSession 'route-nav-pre-suspend' "$active,standby" '0'
Test-PrismSession 'route-nav-suspend' "$active,standby" '0'
Test-PrismSession 'route-nav-reply-suspend' "$active,standby" '0' '' 1
foreach ($reply in 'moved','same') {
    Test-PrismSession "route-nav-cold-$reply-suspend" "$active,standby" '0' '' 1
    Test-PrismSession "route-nav-cold-$reply-stop" $active '0' '' 1
    Test-PrismSession "route-nav-cold-$reply-eof" $active '0' '' 1
}
Test-PrismSession 'route-nav-final-suspend' "$active,standby" '0' '' 1

# A pulse requests a read, never a write. Cover both orders relative to the
# native notification, DWM lag, a stable window and cancellation in flight.
Test-PrismSession 'route-wake-repeat' $active '0' '' 3 3
Test-PrismSession 'route-wake-delay' $active '0' '' 1 1
Test-PrismSession 'route-wake-later' $active '0' '' 1 1
Test-PrismSession 'route-wake-260' $active '0' '' 1 1
Test-PrismSession 'route-wake-buffered' $active '0' '' 1 1
Test-PrismSession 'route-wake-slider' $active '0' '' 1 1
Test-PrismSession 'route-wake-solid' $active '0'
Test-PrismSession 'route-wake-same' $active '0' 'material' 1
Test-PrismSession 'route-wake-suspend' "$active,standby" '0'
Test-PrismSession 'route-wake-double' $active '0' 'lost'
Test-PrismSession 'route-wake-hint' $active '0' '' 1 1
Test-PrismSession 'route-wake-hint-idle' $active '0'
Test-PrismSession 'route-wake-hint-same' $active '0' 'material' 1
Test-PrismSession 'route-wake-hint-forged' $active '0' 'lost' 1
Test-PrismSession 'route-wake-hint-double' $active '0' 'lost'
Test-PrismSession 'route-wake-hint-suspend' "$active,standby" '0'
Test-PrismSession 'route-pulse-before' $active '0' '' 1 1
Test-PrismSession 'route-pulse-race' $active '0' '' 1 1
Test-PrismSession 'route-pulse-stop' $active '0' '' 1
Test-PrismSession 'route-pulse-double' $active '0' 'lost' 1

# The native material can reset twice on a cold page. The second challenge
# cannot grant any further write, or override the binding or cancellation.
foreach ($case in 'route-settle-delayed','route-settle-new','route-settle-race','route-settle-1800','route-settle-hint','route-settle-wake') {
    Test-PrismSession $case $active '0' '' 2 2
}
Test-PrismSession 'route-forged' $active '0' 'lost' 1
Test-PrismSession 'route-settle-replay' $active '0' 'lost' 3 2
Test-PrismSession 'route-settle-conflict' $active '0' 'Material changed.' 1 1
Test-PrismSession 'route-settle-other' $active '0' 'material' 1 1
Test-PrismSession 'route-settle-binding' $active '0' 'binding changed' 2 1
foreach ($case in 'route-settle-stale','route-settle-pulse','route-settle-late') {
    Test-PrismSession $case $active '0' 'lost' 2 1
}
foreach ($case in 'route-settle-same','route-settle-expired') {
    Test-PrismSession $case $active '0' 'material' 2 1
}
foreach ($case in 'route-settle-stop','route-settle-eof') {
    Test-PrismSession $case $active '0' '' 2 1
}
Test-PrismSession 'route-settle-suspend' "$active,standby" '0' '' 2 1

$reply = [IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes("ready`nrestored`r`n"))
foreach ($status in 'ready','restored') {
    $task = [Prism.Glass.CommandPipe]::ReadStatusAsync($reply)
    if (!$task.Wait(2000) -or $task.Result -cne $status) { throw 'Renderer status framing changed.' }
}
$oversize = [IO.MemoryStream]::new([byte[]](65..90))
$task = [Prism.Glass.CommandPipe]::ReadStatusAsync($oversize)
try { $null = $task.Wait(2000) } catch { if (!$task.IsFaulted) { throw } }
if (!$task.IsFaulted -or $oversize.Position -ne 11) { throw 'Renderer status read was unbounded.' }

# Only renderer status may use the longer frame, and only with a canonical
# thirteen-digit timestamp. Retain all existing size limits on other lines.
Invoke-PipeFixture {
    Start-Preview
    Send-Frame "nav 1800000000001`n"
    Assert-Command 'invalid'
}
foreach ($line in "nav 1000000000000`n","nav 9999999999999`r`n") {
    $stream = [IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes($line))
    $task = [Prism.Glass.CommandPipe]::ReadStatusAsync($stream)
    if (!$task.Wait(2000) -or $task.Result -cne $line.TrimEnd()) { throw 'Navigation framing changed.' }
}
foreach ($line in "NAV 1800000000001`n","nav 0800000000001`n","nav 180000000000`n",
    "nav 18000000000011`n","nav 18000000000x1`n","nav 1800000000001","nav 1800000000001`rX`n") {
    $stream = [IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes($line))
    $task = [Prism.Glass.CommandPipe]::ReadStatusAsync($stream)
    try { $null = $task.Wait(2000) } catch { if (!$task.IsFaulted) { throw } }
    if (!$task.IsFaulted -or $stream.Position -gt 19) { throw 'Accepted malformed navigation status.' }
}
Write-Host 'Native glass preview command tests passed.'
