# Workbench sessions share Prism's fixed profile. The launcher, menu and
# restore operation must never adopt or stop a client just by its EXE path.
. (Join-Path $PSScriptRoot 'glass-wallpaper.ps1')

function Initialize-PrismWallpaperWindow {
    if ('Prism.Glass.ClientWindows' -as [type]) { return }
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase,System.Windows.Forms
    $refs = @('System.Drawing', [Windows.Automation.AutomationElement].Assembly.Location,
        [Windows.Automation.AutomationProperty].Assembly.Location, [Windows.Rect].Assembly.Location)
    Add-Type -Path @((Join-Path $PSScriptRoot 'GlassWindow.cs'),
        (Join-Path $PSScriptRoot 'ClientWindows.cs')) -ReferencedAssemblies $refs
}

function Get-PrismWallpaperBinding($Install, [int]$Port, [string]$Profile, [int]$Owner, [string]$Browser) {
    $frame = Get-PrismSessionWindow $Port $Install
    if (!$frame -or ($Owner -and $Owner -ne $frame.Owner)) { return $null }
    $process = Get-CimInstance Win32_Process -Filter "ProcessId = $($frame.Owner)" -ErrorAction Stop
    $argsLine = ConvertTo-DreamSkinArgumentLine @('--remote-debugging-address=127.0.0.1',
        "--remote-debugging-port=$Port", "--user-data-dir=$Profile")
    if (!$process -or $process.ProcessId -ne $frame.Owner -or !$process.CommandLine -or
        ![string]::Equals($process.ExecutablePath,$Install.Executable,[StringComparison]::OrdinalIgnoreCase)) { return $null }
    $command = $process.CommandLine.Trim()
    if (!$command.Equals('"' + $Install.Executable + '" ' + $argsLine) -and
        !$command.Equals($Install.Executable + ' ' + $argsLine)) { return $null }
    $identity = Get-DreamSkinVerifiedCdpIdentity -Port $Port -Codex $Install
    if (!$identity -or ($Browser -and $identity.BrowserId -cne $Browser)) { return $null }
    $page = Get-PrismSinglePage $Port
    if (!$page) { return $null }
    $check = Get-PrismSessionWindow $Port $Install
    if (!$check -or $check.Owner -ne $frame.Owner -or $check.Started -ne $frame.Started -or
        $check.Handle -ne $frame.Handle -or
        (Get-DreamSkinCdpBrowserIdentity $Port).BrowserId -cne $identity.BrowserId) { return $null }
    return @{ Window = $frame; Identity = $identity; Page = $page; Port = $Port; Profile = $Profile }
}

function Get-PrismSavedWallpaper($Install, $State, $NodePath) {
    if (!$State) { return $null }
    $root = Join-Path $env:LOCALAPPDATA 'GPT-Prism'
    $profile = Join-Path $root 'native-glass-profile'
    $paths = Get-DreamSkinThemePaths
    # A previous upstream installation may still own a live watcher. Do not
    # claim its state or use a profile path supplied by a state file.
    foreach ($key in 'schemaVersion','port','injectorPid') {
        if ($State.$key -isnot [int] -and $State.$key -isnot [long]) { throw 'Unverified wallpaper state.' }
    }
    $expected = @{ profilePath = $profile; themeDir = $paths.Active; pauseFile = $paths.PauseFile }
    foreach ($key in $expected.Keys) {
        if ($State.$key -isnot [string] -or
            ![string]::Equals($State.$key,$expected[$key],[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Unverified wallpaper state.'
        }
    }
    foreach ($key in 'platform','browserId','injectorPath','nodePath','codexExe',
        'codexPackageRoot','codexPackageFullName','codexPackageFamilyName') {
        if ($State.$key -isnot [string] -or $State.$key -match '[\x00-\x1F]') { throw 'Unverified wallpaper state.' }
    }
    if ($State.schemaVersion -ne 3 -or !$State.platform.Equals('windows') -or
        $State.injectorPid -le 0 -or $State.injectorPid -gt [int]::MaxValue -or
        !(Test-DreamSkinBrowserId $State.browserId) -or
        $State.codexPackageFullName -cnotmatch '\AOpenAI\.Codex_\d+\.\d+\.\d+\.\d+_(x64|arm64|x86)__2p2nqsd0c76g0\z' -or
        !$State.codexPackageFamilyName.Equals($Install.PackageFamilyName)) { throw 'Unverified wallpaper state.' }
    Assert-DreamSkinNoReparseComponents -Path $profile
    $port = [int]$State.port
    Assert-DreamSkinPort -Port $port
    $sameInjector = [string]::Equals($State.injectorPath,(Join-Path $PSScriptRoot 'injector.mjs'),[StringComparison]::OrdinalIgnoreCase)
    $sameNode = [string]::Equals($State.nodePath,$NodePath,[StringComparison]::OrdinalIgnoreCase)
    if ((Test-DreamSkinPortAvailable -Port $port) -and
        !(Get-Process -Id $State.injectorPid -ErrorAction SilentlyContinue)) {
        # A Store or workbench upgrade can retire either path. This record
        # can be forgotten, never used to execute a path or stop a process.
        $runtimeBase = [regex]::Escape((Join-Path $root 'manager-runtime'))
        $retired = '\A' + $runtimeBase + '\\\d+\.\d+\.\d+\\payload\\scripts\\injector\.mjs\z'
        $oldRoot = Join-Path (Split-Path -Parent $Install.PackageRoot) $State.codexPackageFullName
        if (($sameInjector -or $State.injectorPath -match $retired) -and
            ($sameNode -or $State.nodePath -match ('\A' + $runtimeBase + '\\\d+\.\d+\.\d+\\node\\node\.exe\z')) -and
            $State.codexPackageRoot.Equals($oldRoot,[StringComparison]::OrdinalIgnoreCase) -and
            $State.codexExe.Equals((Join-Path $oldRoot 'app\ChatGPT.exe'),[StringComparison]::OrdinalIgnoreCase)) {
            return $null
        }
        throw 'Unverified wallpaper state.'
    }
    if (!$sameInjector -or !$sameNode -or !(Resolve-DreamSkinCodexInstallFromState $State @($Install))) {
        throw 'Unverified wallpaper state.'
    }
    $lease = Enter-PrismWallpaperPause -Install $Install -NodePath $NodePath -CheckOnly
    if (!$lease -or $lease.BrowserId -cne $State.browserId -or $lease.Port -ne $port) {
        throw 'Unverified wallpaper watcher.'
    }
    $bound = Get-PrismWallpaperBinding $Install $port $profile $lease.Window.Owner $lease.BrowserId
    if (!$bound -or $bound.Page -cne $lease.Page -or $bound.Window.Started -ne $lease.Window.Started -or
        $bound.Window.Handle -ne $lease.Window.Handle) { throw 'Wallpaper window changed.' }
    return $bound
}

function Start-PrismWallpaperWindow($Install, $State, $NodePath) {
    Initialize-PrismWallpaperWindow
    $bound = Get-PrismSavedWallpaper $Install $State $NodePath
    if ($bound) { return $bound }
    $root = Join-Path $env:LOCALAPPDATA 'GPT-Prism'
    $profile = Join-Path $root 'native-glass-profile'
    Ensure-DreamSkinManagedDirectory -Path $profile -Root $root
    $clients = @(Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe'" -ErrorAction Stop)
    if (!(Test-PrismProfileAvailable $profile $clients)) { throw 'Prism profile is busy.' }
    $port = Select-DreamSkinPort -PreferredPort 9335
    $line = ConvertTo-DreamSkinArgumentLine @('--remote-debugging-address=127.0.0.1',
        "--remote-debugging-port=$port", "--user-data-dir=$profile")
    Initialize-DreamSkinPackageLauncher
    $owner = [CodexDreamSkin.PackageLauncher]::Launch($Install.AppUserModelId, $line)
    if ($owner -le 0 -or $owner -in @($clients | ForEach-Object { $_.ProcessId })) {
        throw 'Wallpaper activation did not create a new client.'
    }
    $deadline = (Get-Date).AddSeconds(40)
    do {
        Start-Sleep -Milliseconds 350
        if (!(Get-Process -Id $owner -ErrorAction SilentlyContinue)) { break }
        try { $bound = Get-PrismWallpaperBinding $Install $port $profile $owner '' }
        catch { continue } # The window and the endpoint become ready independently.
        if ($bound) {
            $bound.Launched = $true
            return $bound
        }
    } while ((Get-Date) -lt $deadline)
    throw 'Could not verify the separate wallpaper window.'
}

function Close-PrismWallpaperWindow($Install, $Binding) {
    $frame = $Binding.Window
    $check = Get-PrismWallpaperBinding $Install $Binding.Port $Binding.Profile $frame.Owner $Binding.Identity.BrowserId
    if (!$check -or $check.Page -cne $Binding.Page -or $check.Window.Started -ne $frame.Started -or
        $check.Window.Handle -ne $frame.Handle -or
        ![Prism.Glass.ClientWindows]::CanCloseSeparateFrame($frame.Handle,$frame.Owner) -or
        ![Prism.Glass.ClientWindows]::TryExitWindow($frame.Owner,$frame.Started,
            $Install.PackageFullName,$Install.Executable,$frame.Handle,$null) -or
        !(Wait-DreamSkinPortAvailable -Port $Binding.Port -TimeoutSeconds 5)) {
        throw 'Wallpaper window did not close safely.'
    }
}
