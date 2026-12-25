# Fixture only. No real process, Store registration, CDP endpoint or theme store.
$ErrorActionPreference = 'Stop'
$scripts = Join-Path $PSScriptRoot '..\scripts'
. (Join-Path $scripts 'common-windows.ps1')
. (Join-Path $scripts 'theme-windows.ps1')
. (Join-Path $scripts 'glass-wallpaper.ps1')

$fixture = Join-Path ([IO.Path]::GetTempPath()) ("prism wallpaper " + [guid]::NewGuid().ToString('N'))
$originalLocal = $env:LOCALAPPDATA
$env:LOCALAPPDATA = $fixture
$paths = Get-DreamSkinThemePaths
$nodePath = Join-Path $fixture 'runtime\node.exe'
$package = Join-Path $fixture 'OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0'
$install = [pscustomobject]@{
  PackageRoot = $package; Executable = Join-Path $package 'app\ChatGPT.exe'
  PackageFullName = Split-Path -Leaf $package; PackageFamilyName = 'OpenAI.Codex_2p2nqsd0c76g0'
  SignatureKind = 'Store'; ApplicationId = 'App'; AppUserModelId = 'OpenAI.Codex_2p2nqsd0c76g0!App'
}
$injector = [IO.Path]::GetFullPath((Join-Path $scripts 'injector.mjs'))
$record = [pscustomobject]@{
  schemaVersion = 3; platform = 'windows'; port = 9335; browserId = 'fixture-browser'
  injectorPid = 3456; injectorStartedAt = '2026-01-02T00:00:00.0000000Z'
  nodePath = $nodePath; injectorPath = $injector
  codexExe = $install.Executable; codexPackageRoot = $install.PackageRoot
  codexPackageFullName = $install.PackageFullName; codexPackageFamilyName = $install.PackageFamilyName
  themeDir = $paths.Active; pauseFile = $paths.PauseFile
}
$command = ConvertTo-DreamSkinArgumentLine @($nodePath, $injector, '--watch', '--port', '9335',
  '--browser-id', 'fixture-browser', '--theme-dir', $paths.Active, '--pause-file', $paths.PauseFile)
$watcher = [pscustomobject]@{ ProcessId = 3456; ExecutablePath = $nodePath; CommandLine = $command }
$listener = [pscustomobject]@{ LocalAddress = '127.0.0.1'; OwningProcess = 5678 }
$liveId = 'fixture-browser'
$terminated = $false
$restarted = $false
function Get-CimInstance {
  param($ClassName, $Filter)
  if ($ClassName -ne 'Win32_Process') { throw 'Unexpected process request.' }
  if ($Filter -eq 'ProcessId = 3456') {
    if (!$script:terminated) { return $script:watcher }
    return $null
  }
  if ($Filter -eq 'ProcessId = 5678') { return @{ ExecutablePath = $script:install.Executable } }
  throw 'Unexpected PID.'
}
function Get-DreamSkinProcessStartedAt {
  param([int]$ProcessId)
  if ($ProcessId -ne 3456 -or $script:restarted) { return $null }
  return '2026-01-02T00:00:00.0000000Z'
}
function Get-DreamSkinPortListeners { param([int]$Port) if ($Port -eq 9335) { $script:listener } }
function Get-DreamSkinCdpBrowserIdentity { param($Port) return @{ BrowserId = $script:liveId } }
function Get-DreamSkinCdpTargets { param($Port) return [pscustomobject]@{ id = 'fixture' } }
$primary = @{id='fixture';type='page';url='app://-/index.html';webSocketDebuggerUrl='ws://127.0.0.1:9335/devtools/page/fixture'}
$other = @{id='second';type='page';url='app://-/index.html';webSocketDebuggerUrl='ws://127.0.0.1:9335/devtools/page/second'}
$pages = @($primary)
$validWindow = $true
function Get-PrismSessionWindow {
  param($Port, $Registered)
  if ($script:validWindow) { return @{Owner = 5678; Started = 1; Handle = 123} }
}
function Read-DreamSkinCdpResponse {
  param($Port, $Resource)
  if ($Port -ne 9335 -or $Resource -cne 'list') { throw 'Unexpected resource.' }
  return ConvertTo-Json -InputObject $script:pages -Depth 4 -Compress
}
function Invoke-RestMethod { throw 'Network use is forbidden in this fixture.' }
function Start-PauseFixture { Enter-PrismWallpaperPause -Install $script:install -NodePath $script:nodePath }
function Assert-PauseRefused([string]$Case) {
  $denied = $false
  try { $null = Start-PauseFixture } catch { $denied = $true }
  if (!$denied -or (Test-Path -LiteralPath $script:paths.PauseFile)) { throw "Unexpected pause for $Case." }
}

try {
  if ($null -ne (Start-PauseFixture) -or (Test-Path -LiteralPath $fixture)) { throw 'Created a fresh store.' }
  New-Item -ItemType Directory -Path $paths.Root | Out-Null
  Write-DreamSkinState -Path $paths.State -State $record
  $terminated = $true
  if ($null -ne (Start-PauseFixture) -or (Test-DreamSkinPaused)) { throw 'Paused an absent watcher.' }
  $terminated = $false

  $validWindow = $false
  Assert-PauseRefused 'ambiguous native window'
  $validWindow = $true
  $pages = @()
  Assert-PauseRefused 'missing page'
  $pages = @($primary,$other)
  Assert-PauseRefused 'second main page'
  $other.url = 'app://-/index.html?other=avatar-overlay'
  Assert-PauseRefused 'misleading auxiliary label'
  $other.url = 'https://example.invalid/'
  Assert-PauseRefused 'other work page'
  $other.type = 'webview'
  if ((Get-PrismSinglePage 9335) -cne 'fixture') { throw 'Nested webview mistaken for another window.' }
  $pages = @($other)
  Assert-PauseRefused 'embedded webview without main page'
  $other.type = 'page'
  $pages = @($primary,$other)
  $other.url = 'app://-/index.html?initialRoute=%2Favatar-overlay'
  if ((Get-PrismSinglePage 9335) -cne 'fixture') { throw 'Recognized avatar blocked the main page.' }
  $pages = @($primary)
  $probe = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -CheckOnly
  if ($probe.Page -cne 'fixture' -or $probe.Token -or (Test-Path -LiteralPath $paths.PauseFile)) {
    throw 'The connection probe must verify the target without pausing wallpaper.'
  }
  $lease = Start-PauseFixture
  if ($lease.Page -cne 'fixture' -or $lease.Window.Handle -ne 123 -or
      $lease.Token -cnotmatch '^[0-9a-f]{32}$' -or $lease.Port -ne 9335 -or
      $lease.BrowserId -cne $liveId -or !(Test-DreamSkinPaused)) { throw 'Invalid lease.' }
  Exit-PrismWallpaperPause -Lease $lease
  Exit-PrismWallpaperPause -Lease $lease
  if (Test-DreamSkinPaused) { throw 'Restore left the owned marker behind.' }

  $journalToken = [guid]::NewGuid().ToString('N')
  $interrupted = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -Token $journalToken
  if ($interrupted.Token -cne $journalToken) { throw 'Lost pre-recorded token.' }
  Exit-PrismWallpaperPause -Lease @{ Token = $journalToken }
  if (Test-DreamSkinPaused) { throw 'Failed to release after interrupted entry.' }

  # A user pauses just after the initial presence check.
  & {
    function Test-DreamSkinPaused {
      param($StateRoot)
      $null = Set-DreamSkinPaused -StateRoot $StateRoot -Paused $true
      return $false
    }
    $denied = $false
    try { $null = Start-PauseFixture } catch { $denied = $true }
    if (!$denied -or [IO.File]::ReadAllText($paths.PauseFile) -cne "paused`r`n") {
      throw 'Concurrent user pause overwritten.'
    }
  }
  $null = Set-DreamSkinPaused -Paused $true
  $before = [IO.File]::ReadAllText($paths.PauseFile)
  $existing = Start-PauseFixture
  Exit-PrismWallpaperPause -Lease $existing
  if ($null -ne $existing.Token -or $existing.Port -ne 9335 -or
      [IO.File]::ReadAllText($paths.PauseFile) -cne $before) { throw 'Existing pause was changed.' }
  $null = Set-DreamSkinPaused -Paused $false
  $new = Start-PauseFixture
  Exit-PrismWallpaperPause -Lease $lease
  if ($lease.Token -ceq $new.Token -or !(Test-DreamSkinPaused)) { throw 'Old lease released new pause.' }
  $null = Set-DreamSkinPaused -Paused $true
  Exit-PrismWallpaperPause -Lease $new
  if ([IO.File]::ReadAllText($paths.PauseFile) -cne $before) { throw 'User pause lost.' }
  $null = Set-DreamSkinPaused -Paused $false
  $lease = Start-PauseFixture
  $null = Set-DreamSkinPaused -Paused $false
  Exit-PrismWallpaperPause -Lease $lease
  if (Test-DreamSkinPaused) { throw 'User resume was undone.' }

  # Simulate worker loss after a pause, before a pause, and after a user edit.
  $journal = Join-Path $fixture 'wallpaper-lease'
  foreach ($mode in 'owned','unwritten','edited') {
    $next = Start-PauseFixture
    Write-DreamSkinUtf8FileAtomically -Path $journal -ExpectedBytes $null -Content $next.Token
    if ($mode -eq 'unwritten') { Exit-PrismWallpaperPause $next }
    if ($mode -eq 'edited') { $null = Set-DreamSkinPaused -Paused $true }
    Repair-PrismPause $fixture
    if ((Test-Path -LiteralPath $journal) -or (Test-DreamSkinPaused) -ne ($mode -eq 'edited')) {
      throw "Incorrect recovery for $mode"
    }
    $null = Set-DreamSkinPaused -Paused $false
  }
  foreach ($bad in 'bad', ('Z' * 32), ('f' * 33)) {
    [IO.File]::WriteAllText($journal, $bad)
    $denied = $false
    try { Repair-PrismPause $fixture } catch { $denied = $true }
    if (!$denied -or [IO.File]::ReadAllText($journal) -cne $bad) { throw 'Invalid pause journal trusted.' }
  }

  $invalid = @{
    schemaVersion = 2; port = 9336; injectorPid = 789; browserId = 'other-id'
    injectorStartedAt = '2026-01-02T00:00:01.0000000Z'; nodePath = 'C:\elsewhere\node.exe'
    injectorPath = 'C:\elsewhere\injector.mjs'; codexPackageFullName = 'Other'
    codexPackageFamilyName = 'Other'; codexExe = 'C:\elsewhere\ChatGPT.exe'
    pauseFile = 'C:\elsewhere\paused'; themeDir = 'C:\elsewhere\active-theme'
  }
  foreach ($key in $invalid.Keys) {
    $copy = $record.PSObject.Copy()
    $copy.$key = $invalid.$key
    Write-DreamSkinState -Path $paths.State -State $copy
    Assert-PauseRefused $key
  }
  [IO.File]::WriteAllText($paths.State, ' ' * 65537)
  Assert-PauseRefused 'oversized state'
  Write-DreamSkinState -Path $paths.State -State $record
  $watcher.CommandLine = $command + ' --port 9335'
  Assert-PauseRefused 'extra watcher arguments'
  $watcher.CommandLine = $command
  $restarted = $true
  Assert-PauseRefused 'process replaced'
  $restarted = $false
  $listener.LocalAddress = '0.0.0.0'
  Assert-PauseRefused 'non-loopback listener'
  $listener.LocalAddress = '127.0.0.1'
  $liveId = 'other-browser'
  Assert-PauseRefused 'changed browser'
  $liveId = 'fixture-browser'
  $redirect = Join-Path $fixture 'redirected'
  New-Item -ItemType Junction -Path $redirect -Target $paths.Root | Out-Null
  try {
    $denied = $false
    try { $null = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -StateRoot $redirect }
    catch { $denied = $true }
    if (!$denied -or (Test-DreamSkinPaused)) { throw 'Redirected root accepted.' }
  } finally { [IO.Directory]::Delete($redirect) }
  Write-Host 'PASS: identity-bound wallpaper pause, restore, preserved user edits, and invalid sessions.'
} finally {
  $env:LOCALAPPDATA = $originalLocal
  $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
  if ([IO.Path]::GetFullPath($fixture).StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
      [IO.Path]::GetFileName($fixture) -cmatch '^prism wallpaper [a-f0-9]{32}$' -and
      (Test-Path -LiteralPath $fixture)) {
    Assert-DreamSkinNoReparseComponents -Path $fixture
    Remove-Item -LiteralPath $fixture -Force -Recurse
  }
}
