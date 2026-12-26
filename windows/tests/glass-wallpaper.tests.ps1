# Fixture only. No real process, Store registration, CDP endpoint or theme store.
$ErrorActionPreference = 'Stop'
$scripts = Join-Path $PSScriptRoot '..\scripts'
. (Join-Path $scripts 'common-windows.ps1')
. (Join-Path $scripts 'theme-windows.ps1')
. (Join-Path $scripts 'prism-wallpaper.ps1')

$fixture = Join-Path ([IO.Path]::GetTempPath()) ("prism wallpaper " + [guid]::NewGuid().ToString('N'))
$originalLocal = $env:LOCALAPPDATA
$originalScenePort = $env:GPT_PRISM_SCENE_PORT
$originalSceneFingerprint = $env:GPT_PRISM_SCENE_URL_SHA256
$env:GPT_PRISM_SCENE_PORT = $null
$env:GPT_PRISM_SCENE_URL_SHA256 = $null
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
$profile = Join-Path $fixture 'GPT-Prism\native-glass-profile'
$clientLine = '"' + $install.Executable + '" ' + (ConvertTo-DreamSkinArgumentLine @(
  '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=9335', "--user-data-dir=$profile"))
$client = @{ ProcessId = 5678; ExecutablePath = $install.Executable; CommandLine = $clientLine }
$listener = [pscustomobject]@{ LocalAddress = '127.0.0.1'; OwningProcess = 5678 }
$sceneManager = @{ ProcessId = 7711; SessionId = 1; CreationDate = [datetime]'2026-01-01'
  ExecutablePath = Join-Path $fixture 'CodexDreamSkinManager.exe' }
$sceneListeners = @(@{ LocalAddress = '127.0.0.1'; OwningProcess = $sceneManager.ProcessId })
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
  if ($Filter -eq 'ProcessId = 5678') { return $script:client }
  if ($Filter -eq "ProcessId = $PID") {
    return @{ ProcessId = $PID; SessionId = 1; CreationDate = [datetime]'2026-01-02'; ParentProcessId = 7711 }
  }
  if ($Filter -eq 'ProcessId = 7711') { return $script:sceneManager }
  throw 'Unexpected PID.'
}
function Get-DreamSkinProcessStartedAt {
  param([int]$ProcessId)
  if ($ProcessId -ne 3456 -or $script:restarted) { return $null }
  return '2026-01-02T00:00:00.0000000Z'
}
function Get-DreamSkinPortListeners {
  param([int]$Port)
  if ($Port -eq 9335) { $script:listener }
  if ($Port -eq 52310) { $script:sceneListeners }
}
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
function Test-MixFixture {
  Enter-PrismWallpaperPause -Install $script:install -NodePath $script:nodePath -CheckOnly -DetectMix
}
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
  $other.type = 'other'
  $other.url = 'https://chatgpt.com/'
  Assert-PauseRefused 'non-page helper without main'
  $pages = @($primary,$other)
  if ((Get-PrismSinglePage 9335) -cne 'fixture') { throw 'Official non-page helper blocked the app.' }
  $pages = @($other,$primary)
  if ((Get-PrismSinglePage 9335) -cne 'fixture') { throw 'Auxiliary target was selected instead of the app.' }
  $other.webSocketDebuggerUrl = 'ws://127.0.0.1:9336/devtools/page/second'
  Assert-PauseRefused 'auxiliary target on wrong listener'
  $other.webSocketDebuggerUrl = $primary.webSocketDebuggerUrl
  Assert-PauseRefused 'auxiliary target with mismatched id'
  $other.id = $primary.id
  Assert-PauseRefused 'auxiliary target reused main id'
  $other.id = 'second'
  $other.webSocketDebuggerUrl = 'ws://127.0.0.1:9335/devtools/page/second'
  $other.url = 'https://chatgpt.com.invalid/'
  Assert-PauseRefused 'lookalike non-page origin'
  $other.url = 'https://chatgpt.com/'
  $other.type = 'page'
  Assert-PauseRefused 'additional page on the helper origin'
  $pages = @($primary,$other)
  $other.url = 'app://-/index.html?initialRoute=%2Favatar-overlay'
  if ((Get-PrismSinglePage 9335) -cne 'fixture') { throw 'Recognized avatar blocked the main page.' }
  $pages = @($primary)
  $probe = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -CheckOnly
  if ($probe.Page -cne 'fixture' -or $probe.Token -or (Test-Path -LiteralPath $paths.PauseFile)) {
    throw 'The connection probe must verify the target without pausing wallpaper.'
  }
  if ((Test-MixFixture).Mix) { throw 'An unrecognized profile authorized mixing.' }
  & {
    # Only the normal metadata helper and RDP query are stubbed. Exercise the
    # actual parser, exact owner command line, media kind and pause checks.
    function Get-DreamSkinValidatedImageMetadata { param($Path) if (!$Path) { throw 'Expected a path.' } }
    function Test-DreamSkinRemoteSession { return $remote }
    $remote = $false
    $prism = $record.PSObject.Copy()
    $prism | Add-Member NoteProperty profilePath $profile
    Write-DreamSkinState -Path $paths.State -State $prism
    $null = New-Item -ItemType Directory -Path $paths.Active
    $metadata = Join-Path $paths.Active 'theme.json'
    Copy-Item -LiteralPath (Join-Path $scripts '..\assets\blank.png') -Destination (Join-Path $paths.Active 'blank.png')
    Copy-Item -LiteralPath (Join-Path $scripts '..\assets\blank.png') -Destination (Join-Path $paths.Active 'renamed.png')
    [IO.File]::WriteAllBytes((Join-Path $paths.Active 'photo.png'), [byte[]](0x89,0x50,0x4e,0x47))
    [IO.File]::WriteAllBytes((Join-Path $paths.Active 'clip.webm'), [byte[]](0x1a,0x45,0xdf,0xa3))
    foreach ($sample in @(
        @{ Json='{"schemaVersion":1,"image":"photo.png"}'; Kind='image' },
        @{ Json='{"schemaVersion":1,"image":"blank.png"}' },
        @{ Json='{"schemaVersion":1,"image":"renamed.png"}' },
        @{ Json='{"schemaVersion":1,"image":"photo.png","id":"preset-arina-hashimoto"}'; Kind='image' },
        @{ Json='{"schemaVersion":1,"image":"photo.png","ui":"full"}' },
        @{ Json='{"schemaVersion":1,"image":"photo.png","media":{"type":"scene"}}' },
        @{ Json='{"schemaVersion":1,"image":"clip.webm","ui":"wallpaper-only","media":{"type":"video","opacity":0}}'; Kind='video' }
    )) {
      [IO.File]::WriteAllText($metadata, $sample.Json)
      $mixed = Test-MixFixture
      if (!$mixed -or $mixed.Mix -cne $sample.Kind -or $mixed.Token -or (Test-DreamSkinPaused)) {
        throw 'Incorrect wallpaper mix classification.'
      }
      if ($sample.Kind -and ($mixed.WatcherPid -ne 3456 -or $mixed.WatcherStarted -cne $record.injectorStartedAt)) {
        throw 'Original watcher identity was lost.'
      }
    }
    $remote = $true
    if ((Test-MixFixture).Mix) { throw 'RDP poster mistaken for a playing video.' }
    $remote = $false
    $null = Set-DreamSkinPaused -Paused $true
    if ((Test-MixFixture).Mix -or !(Test-DreamSkinPaused)) { throw 'User pause lost to mixing.' }
    $null = Set-DreamSkinPaused -Paused $false
    $client.CommandLine = $clientLine + ' --other-argument'
    $denied = $false
    try { $null = Test-MixFixture } catch { $denied = $true }
    if (!$denied -or (Test-DreamSkinPaused)) { throw 'Mixing trusted a forged profile record.' }
    $client.CommandLine = $clientLine
    $denied = $false
    try { $null = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -DetectMix } catch { $denied = $true }
    if (!$denied -or (Test-DreamSkinPaused)) { throw 'Mix probe changed the pause state.' }

    # Use a real fixture Workshop project and the active-theme parser. Only
    # the process/port inventory is synthetic. Never request the stored URL.
    $project = Join-Path $fixture 'steamapps\workshop\content\431960\123456'
    $null = New-Item -ItemType Directory -Path $project -Force
    $pkg = Join-Path $project 'scene.pkg'
    [IO.File]::WriteAllBytes($pkg, [byte[]](1,2,3))
    [IO.File]::WriteAllText((Join-Path $project 'project.json'), '{"type":"scene"}')
    $url = 'http://127.0.0.1:52310/' + ('ab' * 24) + '/stream.mp4'
    $scene = @{schemaVersion=1;image='photo.png';media=@{
      type='scene';scenePath=$pkg;workshopId='123456';codec='avc1.42c01f';streamUrl=$url;opacity=0.54
    }}
    function Publish-SceneFixture { [IO.File]::WriteAllText($metadata, ($scene | ConvertTo-Json)) }
    function Assert-SceneRejected([string]$Case) {
      Publish-SceneFixture
      $candidate = $null
      try { $candidate = Test-MixFixture } catch {}
      if ($candidate.Mix -or (Test-DreamSkinPaused)) { throw "Untrusted scene mix accepted for $Case." }
    }
    Publish-SceneFixture
    if ((Test-MixFixture).Mix) { throw 'External stream was mistaken for a manager stream.' }
    $env:GPT_PRISM_SCENE_PORT = '52310'
    Assert-SceneRejected 'missing manager fingerprint'
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $env:GPT_PRISM_SCENE_URL_SHA256 = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($url))).Replace('-','') }
    finally { $sha.Dispose() }
    $mixed = Test-MixFixture
    if ($mixed.Mix -cne 'scene:52310' -or $mixed.SceneOwner -ne 7711 -or $mixed.ScenePort -ne 52310 -or
        $mixed.WatcherPid -ne 3456 -or $mixed.Token -or (Test-DreamSkinPaused)) { throw 'Scene did not mix.' }
    $remote = $true
    Assert-SceneRejected 'RDP poster'
    $remote = $false
    $null = Set-DreamSkinPaused -Paused $true
    if ((Test-MixFixture).Mix -or !(Test-DreamSkinPaused)) { throw 'Scene mix replaced a user pause.' }
    $null = Set-DreamSkinPaused -Paused $false
    foreach ($foreign in @($url.Replace('127.0.0.1','example.invalid'),$url.Replace('ab','cd'),
        $url.Replace('52310','52311'),$url.Replace('127.0.0.1','localhost'),($url+'?bad'))) {
      $scene.media.streamUrl = $foreign
      Assert-SceneRejected 'unknown endpoint'
    }
    $scene.media.streamUrl = $url
    $scene.media.workshopId = '99'
    Assert-SceneRejected 'another workshop project'
    $scene.media.workshopId = '123456'
    $sceneManager.SessionId = 3
    Assert-SceneRejected 'wrong manager session'
    $sceneManager.SessionId = 1
    $sceneListeners[0].OwningProcess = 9988
    Assert-SceneRejected 'foreign listener'
    $sceneListeners[0].OwningProcess = 7711
    $sceneListeners[0].LocalAddress = '0.0.0.0'
    Assert-SceneRejected 'exposed listener'
    $sceneListeners[0].LocalAddress = '127.0.0.1'
    $script:sceneListeners += $sceneListeners[0]
    Assert-SceneRejected 'ambiguous listener'
    $script:sceneListeners = @($sceneListeners[0])
    if ((Test-MixFixture).Mix -cne 'scene:52310') { throw 'Scene did not resume eligible mixing.' }

    # A new selection may default to a visible mix. A refresh always keeps
    # the user's opacity, even at either endpoint.
    foreach ($case in @(
      @('photo.png', 'image', 0.61, 0.61, 0.61), @('clip.webm', 'video', 0.42, 0.42, 0.42),
      @('renamed.png', 'image', 0.42, 0.54, 1), @('photo.png', 'image', 1, 0.54, 1),
      @('photo.png', 'scene', 0, 0.54, 0), @('photo.png', 'scene', 1, 0.54, 1),
      @('photo.png', 'scene', 0.68, 0.68, 0.68))) {
      $current = @{ MediaType=$case[1]; ImagePath=Join-Path $paths.Active $case[0]
        Theme=[pscustomobject]@{media=[pscustomobject]@{opacity=$case[2]}} }
      if ((Get-DreamSkinSelectionOpacity $current -MixDefault) -ne $case[3] -or
          (Get-DreamSkinSelectionOpacity $current) -ne $case[4]) { throw 'Wrong scene opacity selection.' }
    }
    if ((Get-DreamSkinSelectionOpacity $null -MixDefault) -ne 0.54) { throw 'Missing default mix.' }
    function Assert-DreamSkinSceneStreamAvailable {
      param($StreamUrl)
      if ($StreamUrl -cne $url) { throw 'Unexpected fixture stream.' }
      return 'avc1.42c01f'
    }
    foreach ($opacity in 0, 1, 0.61) {
      $active = Set-DreamSkinActiveThemeMediaOpacity -Opacity $opacity
      $settingsPath = Join-Path $paths.Active 'theme.json'
      $beforeBytes = [IO.File]::ReadAllBytes($settingsPath)
      $beforeWrite = [IO.File]::GetLastWriteTimeUtc($settingsPath)
      $unchanged = Set-DreamSkinActiveThemeMediaOpacity -Opacity $opacity
      if ((Get-DreamSkinThemeMediaOpacity $unchanged.Theme) -ne $opacity -or
          [IO.File]::GetLastWriteTimeUtc($settingsPath) -ne $beforeWrite -or
          [Convert]::ToBase64String($beforeBytes) -cne [Convert]::ToBase64String([IO.File]::ReadAllBytes($settingsPath))) {
        throw 'An unchanged scene slider disturbed the active stream.'
      }
      $refreshed = Set-DreamSkinActiveSceneStreamTheme -ScenePath $pkg -StreamUrl $url -LoadedTheme $active -MixDefault
      if ((Get-DreamSkinThemeMediaOpacity $refreshed.Theme) -ne $opacity) { throw 'Scene refresh lost opacity.' }
    }
    $photo = Join-Path $fixture 'selection.png'
    [IO.File]::WriteAllBytes($photo, [byte[]](0x89,0x50,0x4e,0x47))
    $selected = Set-DreamSkinActiveTheme -ImagePath $photo -MixDefault
    if ($selected.MediaType -cne 'image' -or (Get-DreamSkinThemeMediaOpacity $selected.Theme) -ne 0.61) {
      throw 'Scene to image mix lost opacity.'
    }
    $selected = Set-DreamSkinActiveSceneStreamTheme -ScenePath $pkg -StreamUrl $url
    if ($selected.MediaType -cne 'scene' -or (Get-DreamSkinThemeMediaOpacity $selected.Theme) -ne 0.61) {
      throw 'Image to scene lost opacity.'
    }
    $null = Set-DreamSkinActiveThemeMediaOpacity -Opacity 1
    $selected = Set-DreamSkinActiveSceneStreamTheme -ScenePath $pkg -StreamUrl $url -MixDefault
    if ((Get-DreamSkinThemeMediaOpacity $selected.Theme) -ne 0.54) { throw 'Glass to scene did not default to 54%.' }
    function New-DreamSkinPerformanceProxy { return $null }
    $movie = Join-Path $project 'selection.webm'
    Copy-Item -LiteralPath (Join-Path $paths.Active 'clip.webm') -Destination $movie
    $null = Set-DreamSkinActiveThemeMediaOpacity -Opacity 0.43
    $selected = Set-DreamSkinActiveWallpaperEngineTheme -MediaPath $movie -MixDefault
    if ($selected.MediaType -cne 'video' -or (Get-DreamSkinThemeMediaOpacity $selected.Theme) -ne 0.43) {
      throw 'Workshop mix lost opacity.'
    }
    $selected = Set-DreamSkinActiveSceneStreamTheme -ScenePath $pkg -StreamUrl $url -MixDefault
    if ((Get-DreamSkinThemeMediaOpacity $selected.Theme) -ne 0.43) { throw 'Workshop to scene mix lost opacity.' }
    Write-DreamSkinState -Path $paths.State -State $record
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
  $env:GPT_PRISM_SCENE_PORT = $originalScenePort
  $env:GPT_PRISM_SCENE_URL_SHA256 = $originalSceneFingerprint
  $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
  if ([IO.Path]::GetFullPath($fixture).StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
      [IO.Path]::GetFileName($fixture) -cmatch '^prism wallpaper [a-f0-9]{32}$' -and
      (Test-Path -LiteralPath $fixture)) {
    Assert-DreamSkinNoReparseComponents -Path $fixture
    Remove-Item -LiteralPath $fixture -Force -Recurse
  }
}
