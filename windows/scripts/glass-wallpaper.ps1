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
  foreach ($target in $targets) {
    # Embedded webviews appear alongside the primary target on the Store
    # client. Never attach to them. Native windows are checked independently.
    if ($target.type -cin 'worker','service_worker','shared_worker','iframe','webview') { continue }
    if (!(Test-DreamSkinCdpPageTarget -Target $target -Port $Port)) { return $null }
    if ($target.url -cmatch '^app://-/avatar-overlay-composition-surface\.html(\?|$)') { continue }
    if ($target.url -cnotmatch '^app://-/index\.html(\?|$)') { return $null }
    if ([uri]::UnescapeDataString($target.url) -cmatch '[?&]initialRoute=/avatar-overlay(?:[/?&#]|$)') { continue }
    if ($main) { return $null }
    $main = $target.id
  }
  return $main
}

function Enter-PrismWallpaperPause {
  param(
    [Parameter(Mandatory = $true)]$Install,
    [Parameter(Mandatory = $true)][string]$NodePath,
    [switch]$CheckOnly,
    # The owner can journal this before entry for crash recovery.
    [ValidatePattern('\A[0-9a-f]{32}\z', Options = 'None')]
    [string]$Token = [guid]::NewGuid().ToString('N'),
    [string]$StateRoot = (Join-Path $env:LOCALAPPDATA 'CodexDreamSkin')
  )
  $ErrorActionPreference = 'Stop'
  try {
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
        Page = $page; Window = $main }
      Assert-DreamSkinNoReparseComponents -Path $paths.PauseFile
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
