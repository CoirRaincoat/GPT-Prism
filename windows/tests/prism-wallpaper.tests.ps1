# Run workbench control flow against synthetic inventory only. No desktop,
# app activation, process access, profile, state file, or CDP server is needed.
$ErrorActionPreference = 'Stop'
$scripts = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\scripts'))
$fixtureRoot = 'C:\Prism Fixture'
$profileDir = Join-Path $fixtureRoot 'GPT-Prism\native-glass-profile'
$store = Join-Path $fixtureRoot 'CodexDreamSkin'
$paths = @{ Root = $store; Active = Join-Path $store 'active'; PauseFile = Join-Path $store 'paused' }
$stateFile = Join-Path $store 'state.json'
$package = 'OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0'
$packageRoot = Join-Path $fixtureRoot $package
$app = @{
  PackageRoot = $packageRoot; Executable = Join-Path $packageRoot 'app\ChatGPT.exe'
  PackageFullName = $package; PackageFamilyName = 'OpenAI.Codex_2p2nqsd0c76g0'
  SignatureKind = 'Store'; ApplicationId = 'App'; AppUserModelId = 'OpenAI.Codex_2p2nqsd0c76g0!App'
}
$runtime = Join-Path $fixtureRoot 'runtime\node.exe'
$record = @{
  schemaVersion = 3; platform = 'windows'; port = 9336; browserId = 'fixture-browser'
  injectorPid = 3456; injectorStartedAt = '2026-01-02T00:00:00.0000000Z'
  injectorPath = Join-Path $scripts 'injector.mjs'; nodePath = $runtime
  themeDir = $paths.Active; pauseFile = $paths.PauseFile; profilePath = $profileDir
  codexExe = $app.Executable; codexPackageRoot = $packageRoot
  codexPackageFullName = $package; codexPackageFamilyName = $app.PackageFamilyName
}
$frame = @{ Owner = 222; Started = 999; Handle = 444 }
$flags = '--remote-debugging-address=127.0.0.1 --remote-debugging-port=9336 "--user-data-dir=' + $profileDir + '"'
$expectedLine = '"' + $app.Executable + '" ' + $flags
$client = @{ ProcessId = 222; ExecutablePath = $app.Executable; CommandLine = $expectedLine }
$ordinary = @{ ProcessId = 111; ExecutablePath = $app.Executable; CommandLine = '"' + $app.Executable + '"' }
$primary = @{ id='main'; type='page'; url='app://-/index.html'; webSocketDebuggerUrl='ws://127.0.0.1:9336/devtools/page/main' }
$second = @{ id='other'; type='page'; url='app://-/index.html'; webSocketDebuggerUrl='ws://127.0.0.1:9336/devtools/page/other' }

# Import only pure helpers, not the real launcher, process or filesystem functions.
foreach ($file in 'common-windows.ps1', 'glass-wallpaper.ps1') {
  $parseErrors = $null
  $tree = [Management.Automation.Language.Parser]::ParseFile((Join-Path $scripts $file), [ref]$null, [ref]$parseErrors)
  if ($parseErrors.Count) { throw "Syntax error in $file." }
  foreach ($item in $tree.FindAll({ param($n)
    $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in @(
      'Assert-DreamSkinPort','Test-DreamSkinPathEqual','Test-DreamSkinCommandLineToken',
      'ConvertTo-DreamSkinProcessArgument','ConvertTo-DreamSkinArgumentLine','Test-DreamSkinBrowserId',
      'Test-DreamSkinWebSocketUrl','Test-DreamSkinCdpPageTarget','Resolve-DreamSkinCodexInstallFromState',
      'Get-DreamSkinCodexStatePathCandidate','Get-PrismSinglePage','Test-PrismProfileAvailable')
  }, $false)) { . ([scriptblock]::Create($item.Extent.Text)) }
}

function Get-WorkbenchFixtureScript([string]$File) {
  $source = [IO.File]::ReadAllText((Join-Path $script:scripts $File))
  if ($File -ne 'prism-wallpaper.ps1' -and $source -notmatch '(?m)^\s*\. \(Join-Path .*''prism-wallpaper\.ps1''\)') {
    throw "Missing workbench dependency in $File."
  }
  $source = $source -replace '(?m)^[ \t]*\. \(Join-Path .*?\.ps1''\).*$',''
  $source = $source -replace '(?m)^  \[Console\]::OutputEncoding = .*$',''
  $source = $source.Replace('$PSScriptRoot','$script:scripts').Replace('$env:LOCALAPPDATA','$script:fixtureRoot')
  $source = $source.Replace('[CodexDreamSkin.PackageLauncher]::Launch(', '$script:activate.InvokeReturnAsIs(')
  $source = $source.Replace('[Prism.Glass.ClientWindows]::CanCloseSeparateFrame(', '$script:canClose.InvokeReturnAsIs(')
  $source = $source.Replace('[Prism.Glass.ClientWindows]::TryExitWindow(', '$script:requestClose.InvokeReturnAsIs(')
  if ($source -match '(?m)^\s*\. |(\[Prism\.Glass\.|\[CodexDreamSkin\.)') { throw "Unexpected native dependency in $File." }
  return [scriptblock]::Create($source)
}
. (Get-WorkbenchFixtureScript 'prism-wallpaper.ps1')
$launch = Get-WorkbenchFixtureScript 'start-dream-skin.ps1'
$restore = Get-WorkbenchFixtureScript 'restore-dream-skin.ps1'

$events = @()
$activate = { param($Id,$Line)
  $script:events += 'activate'
  if ($Id -cne $script:app.AppUserModelId -or $Line -cne $script:flags) { throw 'Wrong activation arguments.' }
  return $script:activationOwner
}
$canClose = { param($Handle,$Owner)
  return ($Handle -eq 444 -and $Owner -eq 222 -and !$script:ambiguous)
}
$requestClose = { param($Owner,$Started,$Package,$Exe,$Handle)
  $script:events += 'close'
  return ($Owner -eq 222 -and $Started -eq 999 -and $Package -ceq $script:package -and
    $Exe -ceq $script:app.Executable -and $Handle -eq 444)
}
function Initialize-PrismWallpaperWindow {}
function Initialize-DreamSkinPackageLauncher {}
function Test-DreamSkinRemoteSession { return $false }
function Enter-DreamSkinOperationLock { $script:events += 'lock'; return 'lock' }
function Exit-DreamSkinOperationLock { $script:events += 'unlock' }
function Resolve-DreamSkinLanguage { return 'en-US' }
function Get-DreamSkinThemePaths { return $script:paths }
function Initialize-DreamSkinThemeStore { return $script:paths }
function Ensure-DreamSkinManagedDirectory {}
function Assert-DreamSkinNoReparseComponents {}
function Test-DreamSkinPaused { return $script:paused }
function Set-DreamSkinPaused {
  param([bool]$Paused)
  if ($Paused) { $script:events += 'restore-pause' } else { $script:events += 'pause' }
  if ($script:failPause) { throw 'Simulated state write failure.' }
}
function Get-DreamSkinNodeRuntime { return @{Path=$script:runtime} }
function Get-DreamSkinCodexInstall { $script:events += 'install'; return $script:app }
function Test-Path { param($LiteralPath) return $LiteralPath -eq $script:stateFile -and $null -ne $script:saved }
function Get-Item { return @{Length=$script:stateLength} }
function Read-DreamSkinState { $script:events += 'read'; return $script:saved }
function Remove-Item {
  param($LiteralPath)
  if ($LiteralPath -ceq $script:stateFile) { $script:events += 'delete' }
  elseif ($LiteralPath -cne 'Env:CODEX_DREAM_SKIN_POSTER') { throw 'Unexpected deletion.' }
}
function Get-CimInstance {
  param($ClassName,$Filter)
  if ($ClassName -cne 'Win32_Process') { throw 'Unexpected query.' }
  if ($Filter -ceq "Name = 'ChatGPT.exe'") { return $script:inventory }
  if ($Filter -ceq 'ProcessId = 222') { return $script:client }
  throw 'Unexpected PID.'
}
function Get-Process {
  param($Id)
  if ($Id -eq 222 -or ($Id -eq 3456 -and $script:watchAlive)) { return @{ Id = $Id } }
}
function Start-Sleep { if (++$script:sleeps -gt 3) { throw 'Unexpected polling loop.' } }
function Select-DreamSkinPort { return 9336 }
function Test-DreamSkinPortAvailable { return $script:free }
function Wait-DreamSkinPortAvailable { $script:events += 'wait'; return $script:released }
function Get-PrismSessionWindow {
  if ($script:multiFrame) { return $null }
  if (++$script:probes -ge $script:changeAt) { return $script:changed }
  return $script:frame
}
function Enter-PrismWallpaperPause {
  param($Install,$NodePath,[switch]$CheckOnly)
  if (!$CheckOnly -or $NodePath -cne $script:runtime) { throw 'Unexpected pause.' }
  if ($script:watchAlive -and !$script:free) {
    return @{Port=9336; BrowserId='fixture-browser'; Page='main'; Window=$script:frame}
  }
}
function Get-DreamSkinVerifiedCdpIdentity { return @{BrowserId=$script:browser} }
function Get-DreamSkinCdpBrowserIdentity { return @{BrowserId=$script:confirmedBrowser} }
function Read-DreamSkinCdpResponse {
  param($Port,$Resource)
  if ($Port -ne 9336 -or $Resource -cne 'list') { throw 'Unexpected endpoint.' }
  return ConvertTo-Json -InputObject $script:pages -Compress
}
function Stop-DreamSkinRecordedInjector {
  param($State)
  if ($State) { $script:events += 'stop-watcher' }
  return $true
}
function Start-DreamSkinDetachedNodeDaemon {
  param($NodePath,$ArgumentList)
  $script:events += 'watch'
  if ($NodePath -cne $script:runtime -or $ArgumentList[3] -ne '9336' -or
      $ArgumentList[5] -cne 'fixture-browser') { throw 'Wrong watcher binding.' }
  return @{Id=4567; HasExited=$false}
}
function Get-DreamSkinProcessStartedAt { return '2026-01-02T00:00:00.0000000Z' }
function Write-DreamSkinState {
  param($Path,$State)
  $script:events += 'write'
  if ($Path -cne $script:stateFile -or $State.profilePath -cne $script:profileDir -or
    $State.port -ne 9336 -or $State.browserId -cne 'fixture-browser') { throw 'Incorrect saved state.' }
}
function Invoke-DreamSkinNative {
  param($FilePath,$ArgumentList)
  $expected = if ($script:events -contains 'watch') { '--verify' } else { '--once' }
  if ($FilePath -cne $script:runtime -or $ArgumentList[0] -cne $script:record.injectorPath -or
    $ArgumentList[1] -cne $expected -or $ArgumentList[3] -cne '9336' -or $ArgumentList[5] -cne 'fixture-browser') {
    throw 'Wrong renderer command or identity.'
  }
  $script:events += 'verify'
  return @{ExitCode=$script:verifyExit; Output=@(); ErrorOutput=@()}
}
function Write-DreamSkinUtf8FileAtomically {}
function Write-Host {}
foreach ($name in 'Start-Process','Stop-Process','Add-Type','Get-DreamSkinCodexProcesses','Stop-DreamSkinCodex',
  'Start-DreamSkinCodex','Start-DreamSkinCodexForDebugging','Stop-DreamSkinTrayProcess',
  'Resolve-DreamSkinConfigPaths','Invoke-DreamSkinCodexWindowActivation','Install-DreamSkinBaseTheme') {
  Set-Item "function:local:$name" -Value { $script:events += 'forbidden'; throw "Forbidden operation $($MyInvocation.MyCommand.Name)." }
}

function Assert-WorkbenchRun([string]$Case, [scriptblock]$Entry, [string]$Expected, [switch]$Refused, $Options=@{}) {
  $script:events = @()
  $script:sleeps = $script:probes = 0
  $problem = $null
  try { $null = & $Entry -PrismWindow @Options } catch { $problem = $_ }
  if ([bool]$problem -ne [bool]$Refused -or ($script:events -join ',') -cne $Expected) {
    throw "Unexpected workbench result for $Case ($($script:events -join ',')) $problem"
  }
}
$saved = $null
$stateLength = 1024
$activationOwner = 222
$inventory = @($ordinary)
$watchAlive = $released = $true
$free = $multiFrame = $ambiguous = $failPause = $paused = $false
$verifyExit = 0
$changeAt = 99
$browser = $confirmedBrowser = 'fixture-browser'
$pages = @($primary)
Assert-WorkbenchRun 'absent state' $restore 'lock,unlock'
foreach ($options in @{Port=9335}, @{PromptRestart=$true}, @{ForceRestart=$true}, @{NoRelaunch=$true},
  @{RestoreBaseTheme=$true}, @{RecoverConfigBackup=$true}, @{Uninstall=$true}) {
  Assert-WorkbenchRun "restore with $($options.Keys)" $restore 'lock,unlock' -Refused -Options $options
}
foreach ($options in @{Port=9335}, @{PromptRestart=$true}, @{RestartExisting=$true}, @{ForegroundInjector=$true},
  @{ProfilePath='C:\Other'}, @{SavedThemeDirectory='C:\Other'}) {
  Assert-WorkbenchRun "launch with $($options.Keys)" $launch 'lock,unlock' -Refused -Options $options
}
Assert-WorkbenchRun 'separate client' $launch 'lock,install,read,activate,pause,watch,write,verify,unlock'
$failPause = $true
Assert-WorkbenchRun 'rollback of newly launched window' $launch 'lock,install,read,activate,pause,close,wait,unlock' -Refused
$failPause = $false
$activationOwner = 111
Assert-WorkbenchRun 'activation returned ordinary client' $launch 'lock,install,read,activate,unlock' -Refused
$activationOwner = 222
$inventory = @($ordinary,$client)
Assert-WorkbenchRun 'occupied profile' $launch 'lock,install,read,unlock' -Refused
$saved = $record.Clone()
$stateLength = 65537
Assert-WorkbenchRun 'oversized restore state' $restore 'lock,unlock' -Refused
Assert-WorkbenchRun 'oversized launch state' $launch 'lock,install,unlock' -Refused
$stateLength = 1024
Assert-WorkbenchRun 'existing watcher' $launch 'lock,install,read,pause,verify,unlock'
$failPause = $true
Assert-WorkbenchRun 'never close a reused window on rollback' $launch 'lock,install,read,pause,unlock' -Refused
$failPause = $false
$verifyExit = 1
$paused = $true
Assert-WorkbenchRun 'failed reapply keeps watcher and pause' $launch 'lock,install,read,pause,verify,restore-pause,unlock' -Refused
$verifyExit = 0
$paused = $false
Assert-WorkbenchRun 'owned window' $restore 'lock,read,install,close,wait,stop-watcher,delete,pause,unlock'
$denied = 'lock,read,install,unlock'
foreach ($key in 'profilePath','themeDir','nodePath','pauseFile','injectorPath','codexExe','codexPackageFamilyName','browserId') {
  $saved[$key] = 'other'
  Assert-WorkbenchRun "foreign $key" $restore $denied -Refused
  Assert-WorkbenchRun "foreign $key" $launch 'lock,install,read,unlock' -Refused
  $saved[$key] = $record[$key]
}
foreach ($line in $ordinary.CommandLine, ($expectedLine + ' --open-skydive'), ($expectedLine + ' --remote-debugging-port=9336'),
  $expectedLine.Replace('9336','9335'), $expectedLine.Replace('Prism Fixture', ('Prism' + [char]173 + ' Fixture'))) {
  $client.CommandLine = $line
  Assert-WorkbenchRun 'unexpected command line' $restore $denied -Refused
}
$client.CommandLine = $expectedLine
$client.ExecutablePath = 'C:\Other\ChatGPT.exe'
Assert-WorkbenchRun 'other executable' $restore $denied -Refused
$client.ExecutablePath = $app.Executable
$client.ProcessId = 111
Assert-WorkbenchRun 'wrong PID' $restore $denied -Refused
$client.ProcessId = 222
$confirmedBrowser = 'replacement'
Assert-WorkbenchRun 'different browser on recheck' $restore $denied -Refused
$confirmedBrowser = $browser
$multiFrame = $true
Assert-WorkbenchRun 'second native window' $restore $denied -Refused
$multiFrame = $false
$pages = @($primary,$second)
Assert-WorkbenchRun 'two work pages' $restore $denied -Refused
$pages = @($primary)
foreach ($key in 'Owner','Started','Handle') {
  $changed = $frame.Clone()
  $changed[$key]++
  foreach ($changeAt in 2,3) { Assert-WorkbenchRun "replaced $key" $restore $denied -Refused }
}
$changeAt = 99
$ambiguous = $true
Assert-WorkbenchRun 'new dialog before close' $restore $denied -Refused
$ambiguous = $false
$released = $false
Assert-WorkbenchRun 'listener not released' $restore 'lock,read,install,close,wait,unlock' -Refused
$released = $true
$free = $true
Assert-WorkbenchRun 'watcher live without listener' $restore $denied -Refused
$free = $false
$watchAlive = $false
Assert-WorkbenchRun 'missing watcher, port in use' $restore $denied -Refused
$free = $true
Assert-WorkbenchRun 'expired session' $restore 'lock,read,install,delete,pause,unlock'
Assert-WorkbenchRun 'expired session, profile occupied' $launch 'lock,install,read,unlock' -Refused
$inventory = @($ordinary)
Assert-WorkbenchRun 'expired watcher PID is never stopped on relaunch' $launch 'lock,install,read,activate,pause,watch,write,verify,unlock'
foreach ($key in 'schemaVersion','port','injectorPid','platform','codexPackageFullName') {
  $saved[$key] = if ($record[$key] -is [int]) { [string]$record[$key] } else { 'other' }
  Assert-WorkbenchRun "expired session with invalid $key" $restore $denied -Refused
  $saved[$key] = $record[$key]
}

# An old Store registration can be forgotten only when its complete paths
# are consistent and neither its PID nor its endpoint is active.
$saved.codexPackageFullName = 'OpenAI.Codex_0.9.0.0_x64__2p2nqsd0c76g0'
$saved.codexPackageRoot = Join-Path $fixtureRoot $saved.codexPackageFullName
$saved.codexExe = Join-Path $saved.codexPackageRoot 'app\ChatGPT.exe'
Assert-WorkbenchRun 'expired previous Store version' $restore 'lock,read,install,delete,pause,unlock'
$watchAlive = $true
Assert-WorkbenchRun 'previous version PID occupied' $restore $denied -Refused
$watchAlive = $false
$free = $false
Assert-WorkbenchRun 'previous version port occupied' $restore $denied -Refused
$free = $true
$saved.injectorPath = Join-Path $fixtureRoot 'GPT-Prism\manager-runtime\1.0.0\payload\scripts\injector.mjs'
$saved.nodePath = Join-Path $fixtureRoot 'GPT-Prism\manager-runtime\1.0.0\node\node.exe'
Assert-WorkbenchRun 'expired previous runtime' $restore 'lock,read,install,delete,pause,unlock'
foreach ($key in 'codexPackageRoot','codexExe','nodePath','injectorPath') {
  $old = $saved[$key]
  $saved[$key] = 'C:\Other\' + [IO.Path]::GetFileName($old)
  Assert-WorkbenchRun "unrelated retired $key" $restore $denied -Refused
  $saved[$key] = $old
}
foreach ($key in 'codexPackageRoot','codexExe','codexPackageFamilyName','platform','profilePath') {
  $old = $saved[$key]
  $saved[$key] = @($old,$old)
  Assert-WorkbenchRun "array in retired $key" $restore $denied -Refused
  $saved[$key] = $old.Insert(1,[char]173)
  Assert-WorkbenchRun "invisible character in retired $key" $restore $denied -Refused
  $saved[$key] = $old
}
Write-Output 'Workbench wallpaper binding, isolated launch, and restore tests passed.'
