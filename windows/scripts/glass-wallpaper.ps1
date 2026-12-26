# Call under Enter-DreamSkinOperationLock with common-windows.ps1, theme-windows.ps1
# and a freshly verified Get-PrismInstall result. Never start or stop a watcher.
function Initialize-PrismPauseMarker {
  if ('GptPrism.PauseMarker' -as [type]) { return }
  # Compare and delete through one exclusive handle. The tray can replace the
  # marker independently of the operation lock, so a path-based delete can race.
  Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace GptPrism {
  public static class PauseMarker {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
      uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int info, ref byte value, int size);

    public static void RemoveIfOwned(string path, byte[] marker) {
      // GENERIC_READ | DELETE, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT
      using (var file = CreateFile(path, 0x80010000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero)) {
        if (file.IsInvalid) {
          int error = Marshal.GetLastWin32Error();
          if (error == 2 || error == 3) return;
          throw new Win32Exception(error);
        }
        using (var stream = new FileStream(file, FileAccess.Read)) {
          if (stream.Length != marker.Length) return;
          foreach (byte b in marker) if (stream.ReadByte() != b) return;
          byte delete = 1; // FileDispositionInfo
          if (!SetFileInformationByHandle(file, 4, ref delete, 1))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
      }
    }
  }
}
'@ -ErrorAction Stop
}

# Check the full target list. Filtering it to known app URLs first could hide a
# second work window. Only a recognized auxiliary avatar can share the session.
function Get-PrismSinglePage([int]$Port) {
  $targets = Read-DreamSkinCdpResponse $Port list | ConvertFrom-Json -ErrorAction Stop
  $main = $null
  $auxiliary = @{}
  foreach ($target in $targets) {
    # Embedded webviews appear alongside the primary target on the Store
    # client. Never attach to them. Native windows are checked independently.
    if ($target.type -cin 'worker','service_worker','shared_worker','iframe','webview') { continue }
    # During playback the Store client can also expose a non-page target
    # from chatgpt.com. Never attach to it. Require an independent, valid
    # loopback id and still require exactly one app://-/index.html page.
    if ($target.type -is [string] -and $target.type -ceq 'other' -and
        $target.url -is [string] -and $target.url -cmatch '\Ahttps://chatgpt\.com/[^\x00-\x20\\]*\z' -and
        $target.id -is [string] -and (Test-DreamSkinBrowserId $target.id) -and
        $target.webSocketDebuggerUrl -is [string] -and
        (Test-DreamSkinWebSocketUrl $target.webSocketDebuggerUrl $Port) -and
        ([uri]$target.webSocketDebuggerUrl).AbsolutePath -ceq "/devtools/page/$($target.id)") {
      if ($auxiliary.ContainsKey($target.id)) { return $null }
      $auxiliary[$target.id] = $true
      continue
    }
    if (!(Test-DreamSkinCdpPageTarget -Target $target -Port $Port)) { return $null }
    if ($target.url -cmatch '^app://-/avatar-overlay-composition-surface\.html(\?|$)') { continue }
    if ($target.url -cnotmatch '^app://-/index\.html(\?|$)') { return $null }
    if ([uri]::UnescapeDataString($target.url) -cmatch '[?&]initialRoute=/avatar-overlay(?:[/?&#]|$)') { continue }
    if ($main) { return $null }
    $main = $target.id
  }
  if ($main -and !$auxiliary.ContainsKey($main)) { return $main }
}

# The manager passes a fingerprint of its *current* in-process stream, never
# the token, in this worker's environment. Do not contact an endpoint found
# in a theme. A saved scene, an external viewer and a stale stream cannot
# authorize blending just because a URL looks like loopback.
function Get-PrismSceneOwner($Active, [int]$Port) {
  $media = $Active.Theme.media
  $url = $media.streamUrl
  if ($Port -lt 1024 -or $Port -gt 65535 -or
      $media.type -isnot [string] -or $media.type -cne 'scene' -or
      $media.workshopId -isnot [string] -or $media.workshopId -cnotmatch '\A[0-9]{1,20}\z' -or
      $media.scenePath -isnot [string] -or $media.codec -isnot [string] -or
      $media.codec -cnotmatch '\Aavc1\.[0-9a-f]{6}\z' -or
      (Get-DreamSkinMediaType -Path $Active.ImagePath) -cne 'image' -or
      $url -isnot [string] -or $url -cnotmatch "\Ahttp://127\.0\.0\.1:$Port/[0-9a-f]{48}/stream\.mp4\z" -or
      $env:GPT_PRISM_SCENE_URL_SHA256 -cnotmatch '\A[0-9A-F]{64}\z') { throw 'Invalid scene stream.' }
  $sha = [Security.Cryptography.SHA256]::Create()
  try { $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($url))).Replace('-','') }
  finally { $sha.Dispose() }
  if ($digest -cne $env:GPT_PRISM_SCENE_URL_SHA256) { throw 'Scene stream changed.' }
  $null = Get-DreamSkinSceneThemeProject -LoadedTheme $Active
  $worker = Get-CimInstance Win32_Process -Filter "ProcessId = $PID" -ErrorAction Stop
  $owner = [int]$worker.ParentProcessId
  if ($worker.ProcessId -ne $PID -or $owner -le 0 -or $owner -eq $PID) { throw 'Missing scene manager.' }
  $manager = Get-CimInstance Win32_Process -Filter "ProcessId = $owner" -ErrorAction Stop
  if ($manager.ProcessId -ne $owner -or $manager.SessionId -ne $worker.SessionId -or
      !$manager.CreationDate -or !$worker.CreationDate -or $manager.CreationDate -gt $worker.CreationDate -or
      [IO.Path]::GetFileName($manager.ExecutablePath) -ine 'CodexDreamSkinManager.exe') { throw 'Invalid scene manager.' }
  Assert-DreamSkinNoReparseComponents -Path $manager.ExecutablePath
  $listeners = @(Get-DreamSkinPortListeners -Port $Port)
  if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -cne '127.0.0.1' -or
      $listeners[0].OwningProcess -ne $owner) { throw 'Scene listener changed.' }
  return $owner
}

# Called only by the glass worker during its read-only lease probe. Existing
# upstream sessions can still be paused but never authorize mixed rendering.
function Get-PrismWallpaperMix($State, $Paths, $Install, $Lease) {
  $profile = Join-Path $env:LOCALAPPDATA 'GPT-Prism\native-glass-profile'
  if ($State.profilePath -isnot [string] -or
      !$State.profilePath.Equals($profile, [StringComparison]::OrdinalIgnoreCase)) { return $null }
  Assert-DreamSkinNoReparseComponents -Path $profile
  $metadata = Read-DreamSkinThemeMetadata -ThemePath (Join-Path $Paths.Active 'theme.json')
  if (($metadata.PSObject.Properties['ui'] -and ($metadata.ui -isnot [string] -or $metadata.ui -cne 'wallpaper-only')) -or
      $metadata.media.source -ceq 'wallpaper-engine-scene') { return $null }
  if ($metadata.media.type -ceq 'scene' -and !$env:GPT_PRISM_SCENE_PORT) { return $null }
  # Only the kind and (for the manager's private stream) the port may
  # cross the renderer pipe. Never send URLs, paths, CSS or process IDs.
  $active = Read-DreamSkinTheme -ThemeDirectory $Paths.Active
  if ($active.MediaType -cnotin 'image','video','scene' -or
      ($active.MediaType -cin 'video','scene' -and (Test-DreamSkinRemoteSession)) -or
      ($active.MediaType -ceq 'image' -and (Test-DreamSkinBlankWallpaper -Path $active.ImagePath))) { return $null }
  $mix = $active.MediaType
  if ($mix -ceq 'scene') {
    if ($metadata.media.type -cne 'scene') { return $null }
    if ($env:GPT_PRISM_SCENE_PORT -cnotmatch '\A[1-9][0-9]{3,4}\z') { throw 'Invalid scene port.' }
    $port = [int]$env:GPT_PRISM_SCENE_PORT
    $owner = Get-PrismSceneOwner $active $port
    $Lease | Add-Member NoteProperty SceneOwner $owner
    $Lease | Add-Member NoteProperty ScenePort $port
    $mix = "scene:$port"
  } elseif ($active.Theme.media.streamUrl) {
    return $null
  }
  # The exact Prism launch arguments and original HWND must agree with both
  # the watcher and the Store process, even if a saved profile path was forged.
  $bound = Get-PrismWallpaperBinding $Install $Lease.Port $profile $Lease.Window.Owner $Lease.BrowserId
  if (!$bound -or $bound.Page -cne $Lease.Page -or $bound.Window.Started -ne $Lease.Window.Started -or
      $bound.Window.Handle -ne $Lease.Window.Handle) { throw 'Wallpaper window changed.' }
  return $mix
}

function Enter-PrismWallpaperPause {
  param(
    [Parameter(Mandatory = $true)]$Install,
    [Parameter(Mandatory = $true)][string]$NodePath,
    [switch]$CheckOnly,
    [switch]$DetectMix,
    # The owner can journal this before entry for crash recovery.
    [ValidatePattern('\A[0-9a-f]{32}\z', Options = 'None')]
    [string]$Token = [guid]::NewGuid().ToString('N'),
    [string]$StateRoot = (Join-Path $env:LOCALAPPDATA 'CodexDreamSkin')
  )
  $ErrorActionPreference = 'Stop'
  try {
    if ($DetectMix -and !$CheckOnly) { throw 'Mix detection must be read-only.' }
    $paths = Get-DreamSkinThemePaths -StateRoot $StateRoot
    Assert-DreamSkinNoReparseComponents -Path $paths.State
    if (-not (Test-Path -LiteralPath $paths.State)) { return $null }

    # Pin state against writes and replacement while using the existing parser.
    $guard = [IO.File]::Open($paths.State, 'Open', 'Read', 'Read')
    try {
      if ($guard.Length -gt 65536) { throw 'Oversized state.' }
      $state = Read-DreamSkinState -Path $paths.State
      foreach ($key in 'schemaVersion','port','injectorPid') {
        if ($state.$key -isnot [int] -and $state.$key -isnot [long]) { throw 'Invalid number.' }
      }
      foreach ($key in 'platform','browserId','injectorPath','nodePath','codexExe',
          'codexPackageRoot','codexPackageFullName','codexPackageFamilyName','themeDir','pauseFile') {
        if ($state.$key -isnot [string] -or $state.$key -match '[\x00-\x1F]') { throw 'Invalid field.' }
      }
      if ($state.schemaVersion -ne 3 -or $state.platform -cne 'windows') { throw 'Unknown state.' }
      $watch = Get-CimInstance Win32_Process -Filter "ProcessId = $($state.injectorPid)" -ErrorAction Stop
      if ($null -eq $watch) { return $null }
      $injector = Join-Path $PSScriptRoot 'injector.mjs'
      foreach ($path in $injector, $NodePath, $paths.Active) {
        Assert-DreamSkinNoReparseComponents -Path $path
      }
      $started = $state.injectorStartedAt
      if ($started -is [datetime]) { $started = $started.ToUniversalTime().ToString('o') }
      $registered = Resolve-DreamSkinCodexInstallFromState -State $state -RegisteredInstalls @($Install)
      if (!$registered -or $registered.SignatureKind -cne 'Store' -or
          $registered.AppUserModelId -cne 'OpenAI.Codex_2p2nqsd0c76g0!App' -or
          $watch.ProcessId -ne $state.injectorPid -or $started -isnot [string] -or
          $started -cne (Get-DreamSkinProcessStartedAt -ProcessId $state.injectorPid) -or
          [IO.Path]::GetFileName($NodePath) -ine 'node.exe' -or
          $state.nodePath -ine $NodePath -or $state.injectorPath -ine $injector -or
          $state.themeDir -ine $paths.Active -or $state.pauseFile -ine $paths.PauseFile -or
          !(Test-DreamSkinPathEqual (Get-DreamSkinProcessExecutablePath $watch) $NodePath)) {
        throw 'Wrong watcher identity.'
      }
      # Match the *whole* argv emitted by Start-DreamSkinDetachedNodeDaemon,
      # including the pause target. Duplicate flags or unrelated scripts fail.
      $expected = ConvertTo-DreamSkinArgumentLine @($state.nodePath, $state.injectorPath, '--watch',
        '--port', "$($state.port)", '--browser-id', $state.browserId, '--theme-dir', $state.themeDir,
        '--pause-file', $state.pauseFile)
      if (![string]::Equals($watch.CommandLine, $expected, [StringComparison]::Ordinal)) {
        throw 'Unexpected watcher arguments.'
      }
      $identity = Get-DreamSkinVerifiedCdpIdentity -Port $state.port -Codex $registered
      if (!$identity -or $identity.BrowserId -cne $state.browserId -or
          $started -cne (Get-DreamSkinProcessStartedAt -ProcessId $state.injectorPid)) {
        throw 'Session changed.'
      }

      # Pausing the watcher affects every window. Verify the single target
      # and its native owner before changing anything, including scene playback.
      $page = Get-PrismSinglePage $state.port
      if (!$page) { throw 'Ambiguous wallpaper session.' }
      $main = Get-PrismSessionWindow $state.port $registered
      if (!$main -or (Get-DreamSkinCdpBrowserIdentity $state.port).BrowserId -cne $identity.BrowserId -or
          (Get-PrismSinglePage $state.port) -cne $page) { throw 'Changed wallpaper session.' }
      $lease = [pscustomobject]@{ Port = [int]$state.port; BrowserId = $state.browserId; Token = $null
        Page = $page; Window = $main; Mix = $null }
      Assert-DreamSkinNoReparseComponents -Path $paths.PauseFile
      if ($DetectMix -and !(Test-DreamSkinPaused -StateRoot $StateRoot)) {
        $lease.Mix = Get-PrismWallpaperMix $state $paths $registered $lease
        if ($lease.Mix) {
          $lease | Add-Member NoteProperty WatcherPid $state.injectorPid
          $lease | Add-Member NoteProperty WatcherStarted $started
        }
      }
      if ($CheckOnly -or (Test-DreamSkinPaused -StateRoot $StateRoot)) { return $lease }
      Initialize-PrismPauseMarker
      $lease.Token = $Token
      # ExpectedBytes = null selects the atomic create-only move, never replace.
      Write-DreamSkinUtf8FileAtomically -Path $paths.PauseFile -ExpectedBytes $null `
        -Content "gpt-prism:$($lease.Token)"
      return $lease
    } finally { $guard.Dispose() }
  } catch {
    Write-Verbose "Glass wallpaper verification stopped at line $($_.InvocationInfo.ScriptLineNumber) ($($_.Exception.GetType().Name))."
    throw 'Unable to verify and pause the wallpaper session safely.'
  }
}

function Exit-PrismWallpaperPause {
  param(
    [AllowNull()]$Lease,
    [string]$StateRoot = (Join-Path $env:LOCALAPPDATA 'CodexDreamSkin')
  )
  if ($null -eq $Lease -or $null -eq $Lease.Token) { return }
  if ($Lease.Token -isnot [string] -or $Lease.Token -cnotmatch '\A[0-9a-f]{32}\z') { throw 'Invalid wallpaper lease.' }
  try {
    $path = (Get-DreamSkinThemePaths -StateRoot $StateRoot).PauseFile
    Assert-DreamSkinNoReparseComponents -Path $path
    Initialize-PrismPauseMarker
    [GptPrism.PauseMarker]::RemoveIfOwned($path, [Text.Encoding]::ASCII.GetBytes("gpt-prism:$($Lease.Token)"))
  } catch {
    throw 'Unable to safely restore wallpaper pause state.'
  }
}

# Only a marker ID, never a path, PID, browser ID or theme. The caller owns
# both the Prism worker mutex and the operation lock. A user pause always wins.
function Repair-PrismPause {
  param([string]$Root = (Join-Path $env:LOCALAPPDATA 'GPT-Prism'))
  $journal = Join-Path $Root 'wallpaper-lease'
  Assert-DreamSkinNoReparseComponents -Path $journal
  if (!(Test-Path -LiteralPath $journal)) { return }
  $stream = [IO.File]::Open($journal, 'Open', 'Read', 'Read')
  try {
    $bytes = [byte[]]::new(32)
    if ($stream.Length -ne 32 -or $stream.Read($bytes,0,32) -ne 32) { throw 'Unexpected pause journal.' }
    $token = [Text.Encoding]::ASCII.GetString($bytes)
    if ($token -cnotmatch '\A[0-9a-f]{32}\z') { throw 'Invalid pause journal.' }
    Exit-PrismWallpaperPause -Lease @{Token = $token}
  } finally { $stream.Dispose() }
  Initialize-PrismPauseMarker
  [GptPrism.PauseMarker]::RemoveIfOwned($journal, $bytes)
}

function Get-PrismMain([int]$OwnerId) {
    # A UIA menu can appear late or belong to a popup. Use the same native
    # frame signature as the workbench, only within the verified owner.
    $candidates = @(foreach ($h in [Prism.Glass.Desktop]::WindowsFor($OwnerId)) {
        if ([Prism.Glass.ClientWindows]::IsAppFrame($h, $OwnerId)) { $h }
    })
    if ($candidates.Count -eq 1) { return $candidates[0] }
}

function Get-PrismSessionWindow([int]$Port, $Registered) {
    $listeners = @(Get-DreamSkinPortListeners $Port)
    if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1') { return $null }
    $ownerProcess = Get-Process -Id $listeners[0].OwningProcess
    try {
        $stamp = $ownerProcess.StartTime.ToFileTimeUtc()
        if (![Prism.Glass.Desktop]::IsOriginalProcess($ownerProcess.Id,$stamp,$Registered.PackageFullName,
            $Registered.Executable)) { return $null }
        $main = Get-PrismMain $ownerProcess.Id
        if ($main -and !$ownerProcess.HasExited) {
            return @{ Owner = $ownerProcess.Id; Started = $stamp; Handle = $main }
        }
    } finally { $ownerProcess.Dispose() }
}

function Test-PrismProfileAvailable([string]$ProfilePath, [object[]]$Clients, [int]$RestartId = 0, [switch]$BeforeClose) {
    # The manager pins and verifies the original. Its own Electron children
    # can carry the same profile argument until it quits. Never exempt them
    # at activation, or exempt a separate browser process during preflight.
    $byId = @{}
    foreach ($entry in $Clients) {
        $id = [int]$entry.ProcessId
        if ($id -le 0 -or $byId.ContainsKey($id) -or [string]::IsNullOrWhiteSpace($entry.CommandLine)) { return $false }
        $byId[$id] = $entry
    }
    if ($RestartId -and $byId.ContainsKey($RestartId) -ne [bool]$BeforeClose) { return $false }
    $owner = $byId[$RestartId]
    $token = "--user-data-dir=$ProfilePath"
    foreach ($entry in $Clients) {
        # Accept either Windows quoting form when *detecting conflicts*.
        $arguments = $entry.CommandLine -replace '--user-data-dir="', '"--user-data-dir='
        if (!(Test-DreamSkinCommandLineToken $arguments $token) -and
            !(Test-DreamSkinCommandLineToken $arguments "$token\")) { continue }
        if (!$BeforeClose -or !$owner) { return $false }
        if ($entry.ProcessId -eq $RestartId) { continue }
        if (!$owner.ExecutablePath -or !(Test-DreamSkinCommandLineToken $owner.CommandLine $token)) { return $false }
        $node = $entry
        for ($depth = 0; $node.ProcessId -ne $RestartId; $depth++) {
            if ($depth -ge 8 -or $node.ExecutablePath -ne $owner.ExecutablePath -or
                $node.CommandLine -notmatch '(?:^|\s)"?--type=[a-z0-9-]+(?="|\s|$)') { return $false }
            $parent = $byId[[int]$node.ParentProcessId]
            if (!$parent -or !$parent.CreationDate -or !$node.CreationDate -or
                $parent.CreationDate -gt $node.CreationDate) { return $false }
            $node = $parent
        }
    }
    return $true
}
