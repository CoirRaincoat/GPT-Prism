# Manager-owned worker. Only the manager can request closure of an existing window.
[CmdletBinding()]
param(
    # Validate before coercion so PowerShell cannot round a fractional value.
    [ValidatePattern('\A(?:0|[1-9][0-9]?|100)\z')][string]$Transparency = '75',
    [switch]$AllowSeparateWindow,
    [switch]$ConnectOnly,
    [switch]$ReleaseBackground,
    [ValidateRange(0,2147483647)][int]$RestartOwner = 0
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'common-windows.ps1')
. (Join-Path $PSScriptRoot 'theme-windows.ps1')
. (Join-Path $PSScriptRoot 'glass-install.ps1')
. (Join-Path $PSScriptRoot 'glass-wallpaper.ps1')

function Send-PrismStatus([string]$Status) {
    try { [Console]::WriteLine($Status) } catch [IO.IOException] { }
}

function Select-PrismWindowMode($Lease, [switch]$AllowSeparateWindow, [switch]$ConnectOnly) {
    if ($ConnectOnly -and !$AllowSeparateWindow) { throw 'separate window required' }
    # Only an explicit absence from the verifier permits a new session.
    if ($null -ne $Lease) {
        if (!$Lease.Window -or !$Lease.Page -or !$Lease.BrowserId -or !$Lease.Port) { throw 'invalid lease' }
        if ($ConnectOnly) { throw 'existing wallpaper session' }
        return 'managed'
    }
    if ($AllowSeparateWindow) { return 'isolated' }
    return 'no-window'
}

function Complete-PrismWorker($Clean, $NoWindow, $Ready, $Cancelled, [int]$VisibleCount = 0) {
    # A retry prompt is safe only after releasing the operation lock and mutex.
    if (!$Clean) { return 1 }
    if ($NoWindow) {
        if ($VisibleCount -lt 0) { return 1 }
        if ($VisibleCount -gt 1) { Send-PrismStatus 'multiple-windows' }
        elseif ($VisibleCount -eq 1) { Send-PrismStatus 'unmanaged' }
        else { Send-PrismStatus 'no-window' }
    }
    Send-PrismStatus 'restored'
    if ($NoWindow -or $Ready -or $Cancelled) { return 0 }
    return 1
}

function Test-PrismSystem {
    return ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild -as [int]) -ge 22621 -and
        (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize').EnableTransparency -eq 1 -and
        ![Windows.Forms.SystemInformation]::HighContrast -and [Prism.Glass.Desktop]::SupportedPower()
}

function Test-PrismOwner {
    return $client -and !$client.HasExited -and [Prism.Glass.Desktop]::IsOriginalProcess(
        $client.Id, $started, $install.PackageFullName, $install.Executable)
}

function Get-PrismPage([int]$Port, [string]$Browser, [switch]$Repair) {
    if ($Repair) {
        # The same exclusive IPv4 loopback check without starting a CIM
        # query while the old material is visible during a page switch.
        if (![Prism.Glass.Desktop]::OwnsOnlyLoopbackListener($Port, $client.Id)) { throw 'owner' }
    } else {
        $sockets = @(Get-DreamSkinPortListeners $Port)
        if ($sockets.Count -ne 1 -or $sockets[0].OwningProcess -ne $client.Id -or
            $sockets[0].LocalAddress -ne '127.0.0.1') { throw 'owner' }
    }
    if (!(Test-PrismOwner)) { throw 'owner' }
    $version = Get-DreamSkinCdpBrowserIdentity -Port $Port
    if (!$version -or ($Browser -and $Browser -cne $version.BrowserId)) { throw 'binding' }
    $page = Get-PrismSinglePage $Port
    if (!$page) { return $null }
    return @{ browser = $version.BrowserId; port = $Port; page = $page }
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

function Start-PrismRenderer([switch]$CheckSurface) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $nodePath
    $info.Arguments = '"'+(Join-Path $PSScriptRoot 'native-glass.mjs')+'"'
    if ($CheckSurface) { $info.Arguments += ' --check-surface' }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    # The child only prints fixed protocol words. Do not forward diagnostic data.
    $null = $process.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
    return $process
}

function Test-PrismSurface($Binding) {
    # A connection alone does not authorize replacing an ordinary window.
    # Check the same page and original theme color without installing CSS.
    $probe = Start-PrismRenderer -CheckSurface
    try {
        $probe.StandardInput.WriteLine(($Binding | ConvertTo-Json -Compress))
        $answer = [Prism.Glass.CommandPipe]::ReadStatusAsync($probe.StandardOutput.BaseStream)
        if (!$answer.Wait(14000) -or $answer.Result -cne 'eligible') { return $false }
        $end = [Prism.Glass.CommandPipe]::ReadStatusAsync($probe.StandardOutput.BaseStream)
        return $probe.WaitForExit(3000) -and $probe.ExitCode -eq 0 -and $end.Wait(500) -and $null -eq $end.Result
    } catch { return $false }
    finally {
        try { $probe.StandardInput.Close() } catch { }
        $probe.Dispose()
    }
}

function Assert-PrismBinding($Window, $Binding, [switch]$Repair) {
    if ($client.HasExited -or $client.Id -le 0 -or $Window.Owner -ne $client.Id -or $Window.Handle -ne $handle -or
        !$Window.IsBound()) { throw 'window changed' }
    # Get-PrismPage pins the loopback listener to the original Store process
    # and creation time. Never replace the initial browser, page or HWND.
    $latest = Get-PrismPage $Binding.port $Binding.browser -Repair:$Repair
    if (!$latest -or $latest.browser -cne $Binding.browser -or $latest.page -cne $Binding.page -or
        $latest.port -ne $Binding.port -or (Get-PrismMain $client.Id) -ne $handle -or
        !$Window.IsBound()) { throw 'binding changed' }
}

function Start-PrismPageWatch($Renderer, $Receipt, [long]$ConfirmedAt) {
    if ($Receipt.Watching -or $Receipt.Probing) { throw 'protocol' }
    $watch = 'watch ' + $ConfirmedAt.ToString([Globalization.CultureInfo]::InvariantCulture)
    # On Windows the pipe can deliver a real DWM readback 2 ms ahead of
    # Node's wall clock. Allow the clocks to converge *after* the repair,
    # without backdating the proof or changing the receiver's freshness
    # checks. The renderer retains activations newer than the original stamp.
    $age = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() - $ConfirmedAt
    if ($age -ge 0 -and $age -lt 4) {
        [Threading.Thread]::Sleep([int](4 - $age))
    }
    if (!$Renderer.StandardInput.WriteLineAsync($watch).Wait(1000)) { throw 'stalled' }
    $Receipt.Watching = $true
}

# A single reader owns the pipe throughout the lease. Each watch permits one
# wake-up. Geometry can request proof before that wake-up reaches the pipe.
# Leave terminal or unexpected replies in place for the cleanup checks.
function Receive-PrismPageEvent($Renderer, $Receipt) {
    $line = $Receipt.End.Result
    if ($Receipt.Watching -and ($line -cin 'pulse','hint' -or $line -cmatch '\Anav [1-9][0-9]{12}\z')) {
        $Receipt.Watching = $false
        # Only a new activation supersedes a pending second reset.
        if ($line -ceq 'pulse') { $Receipt.Settling = $null }
    } elseif ($Receipt.Probing -and ($line -cin 'moved','same' -or ($line -ceq 'settled' -and $Receipt.Settling))) {
        $Receipt.Probing = $null
        $Receipt.Watching = $false
        $Receipt.Settling = $null
    } else { return $null }
    $Receipt.End = [Prism.Glass.CommandPipe]::ReadStatusAsync($Renderer.StandardOutput.BaseStream)
    return $line
}

function Enter-PrismRenderer($Commands, $Renderer, $Window, $Binding, [int]$Percent, $Receipt, [switch]$Isolated) {
    $Receipt.Isolated = [bool]$Isolated
    $request = $Binding.Clone()
    $request.transparency = $Percent
    $Renderer.StandardInput.WriteLine(($request | ConvertTo-Json -Compress))
    $first = [Prism.Glass.CommandPipe]::ReadStatusAsync($Renderer.StandardOutput.BaseStream)
    if (!$first.Wait(20000) -or $first.Result -cnotin 'ready','inactive') { throw 'style' }

    # Track the renderer independently of manager readiness. Stop or EOF may
    # have arrived while the client was loading, after installation began.
    $Receipt.Start = $first.Result
    $Receipt.End = [Prism.Glass.CommandPipe]::ReadStatusAsync($Renderer.StandardOutput.BaseStream)
    if ($Receipt.Start -ceq 'inactive') { throw 'style' }
    if ($Commands.Stopped.IsCompleted) { return $false }
    if ($Isolated) {
        Assert-PrismBinding $Window $Binding
        if ($Receipt.End.IsCompleted) { throw 'lost' }
        if ($Commands.Stopped.IsCompleted) { return $false }
    }
    # Let the selected tint cover the shell before exposing any Acrylic. An
    # ineligible page or a delayed renderer must never reveal the desktop.
    try { $result = $Window.Apply() }
    catch {
        # PowerShell wraps exceptions raised by .NET method invocation.
        $Receipt.MovedBeforeWrite = $_.Exception.GetBaseException() -is [Prism.Glass.GeometryChangedBeforeWriteException]
        throw
    }
    if ($result -ne 0 -or $Window.Read() -ne 3) { throw 'material' }
    if ($Commands.Stopped.IsCompleted) { return $false }
    Start-PrismPageWatch $Renderer $Receipt $Window.AcrylicReadAt
    return $Commands.MarkReady([bool]$Isolated, { Send-PrismStatus 'ready' })
}

function Stop-PrismRenderer($Renderer, $Receipt) {
    try {
        if (!$Renderer.HasExited) { $Renderer.StandardInput.Close() }
        if (!$Renderer.WaitForExit(6500) -or !$Receipt.End -or !$Receipt.End.Wait(500)) { return $false }
        if ($Receipt.Start -ceq 'inactive') {
            # Only the explicit pre-install refusal followed by clean EOF and
            # normal process exit establishes that no style was installed.
            return $Renderer.ExitCode -eq 0 -and $null -eq $Receipt.End.Result
        }
        if ($Renderer.ExitCode -ne 0 -or $Receipt.Start -cne 'ready') { return $false }
        # Stop wins over an in-flight wake-up and/or challenge. Neither is
        # evidence of restoration. Require the final receipt and exact EOF.
        for ($i = 0; $i -lt 2 -and (Receive-PrismPageEvent $Renderer $Receipt); $i++) {
            if (!$Receipt.End.Wait(500)) { return $false }
        }
        if ($Receipt.End.Result -cne 'restored') { return $false }
        $end = [Prism.Glass.CommandPipe]::ReadStatusAsync($Renderer.StandardOutput.BaseStream)
        return $end.Wait(500) -and $null -eq $end.Result
    } catch { return $false }
    finally { $Renderer.Dispose() }
}

function Wait-PrismRenderer($Commands, $Renderer, $Receipt, $Window, $Geometry, $Binding) {
    # A drag may keep the command pipe readable indefinitely. Preserve the
    # policy deadline across previews and service geometry before a new write.
    $clock = [Diagnostics.Stopwatch]::StartNew()
    # A pulse can slightly precede the first DWM change. On a first mount,
    # the client can reset its material again about a second later. Both
    # schedules are absolute offsets, bounded and interruptible by the pipes.
    $mountLimit = 2500
    $tail = @(635, 720, 805, 890, 975, 1060, 1145, 1230, 1315, 1400, 1485, 1570, 1655,
              1760, 1890, 2040, 2210, ($mountLimit - 100))
    $earlyChecks = @(20, 65, 130, 210, 285, 420, 550) + $tail
    $mountChecks = @(50, 135, 260, 420, 550) + $tail
    $recheck = $null
    # A navigation click can precede both the native reset and the DOM
    # activation. Race a few readbacks against the existing mount checks.
    # This hint cannot authorize a write or extend the mount deadline.
    $hintChecks = @(20, 38, 52, 68, 90, 125, 175, 250, 350)
    $hint = $null
    $preview = $false
    $lastNavigation = 0L
    while ($true) {
        $signal = $Commands.Available
        $tasks = @($Receipt.End, $signal)
        if ($Receipt.Probing) {
            # A geometry event may already be signaled. Keep handling the
            # control pipe without polling it or extending the proof deadline.
            $remaining = 2500 - $Receipt.Probing.ElapsedMilliseconds
        } else {
            $tasks += $Geometry
            $remaining = 5000 - $clock.ElapsedMilliseconds
            if ($recheck) { $remaining = [Math]::Min($remaining, ($offsets[$nextCheck] - $recheck.ElapsedMilliseconds)) }
            if ($hint) { $remaining = [Math]::Min($remaining, ($hintChecks[$nextHint] - $hint.ElapsedMilliseconds)) }
        }
        [void][Threading.Tasks.Task]::WaitAny([Threading.Tasks.Task[]]$tasks, [int][Math]::Max([long]0, $remaining))
        if ($Commands.Stopped.IsCompleted) { return 'stop' }
        if (!$Commands.CanRepairPage) {
            $line = $Commands.Take()
            if ($line -cin 'stop','suspend') { return $line }
            throw 'protocol'
        }
        if ($Receipt.Probing -and $Receipt.Probing.ElapsedMilliseconds -ge 2500) { throw 'stalled' }
        $pulse = $false
        $navReset = $false
        if ($Receipt.End.IsCompleted) {
            $mount = $Receipt.Settling
            $notice = Receive-PrismPageEvent $Renderer $Receipt
            if (!$notice) { throw 'lost' }
            # Only a fresh, prevalidated gesture on the installed thread can
            # preview a reset. A normal hint, pulse or old watch never can.
            if ($notice -cmatch '\Anav ([1-9][0-9]{12})\z') {
                $clicked = [long]$Matches[1]
                $age = [Prism.Glass.Desktop]::NavigationAge($clicked)
                $notice = 'hint'
                if (!$Receipt.Probing -and $age -ge -1 -and $age -lt 1200 -and
                    $clicked -gt $lastNavigation -and $Commands.CanRepairPage) {
                    $lastNavigation = $clicked
                    # Observe the leading 3 before loopback verification. No
                    # writes are allowed until the full binding is verified.
                    $initial = $Window.BeginNavigation()
                    Assert-PrismBinding $Window $Binding -Repair
                    if (!(Test-PrismSystem)) { return 'unsupported' }
                    if ($Receipt.End.IsCompleted -or $Renderer.HasExited) { throw 'lost' }
                    if (!$Commands.CanRepairPage) { continue }
                    try {
                        $attempted = $Window.PreviewNavigation($Commands, $Renderer, $Receipt.End, $Binding.port, $clicked, $initial)
                    } finally {
                        # The first proof may already be in the pipe when
                        # suspend wins. Cleanup must drain that reply once.
                        if ($initial -and $initial.Probing) {
                            $Receipt.Probing = $initial.Probing
                            $Receipt.Settling = $null
                        }
                    }
                    if ($attempted) {
                        if (!$Commands.CanRepairPage) { continue }
                        # Even a successful double write is provisional. Only a
                        # newly verified activation can retain it. On refusal
                        # or timeout the session finally restores both layers.
                        $preview = $true
                        $Receipt.Settling = $null
                        $recheck = $null
                        $hint = $null
                        if (!$Receipt.Probing) {
                            if (!$Renderer.StandardInput.WriteLineAsync('confirm-nav').Wait(1000)) { throw 'stalled' }
                            $Receipt.Probing = [Diagnostics.Stopwatch]::StartNew()
                        }
                        continue
                    }
                    if (!$Commands.CanRepairPage) { continue }
                    # A full binding check may have outlasted the leading
                    # reset. Check now instead of starting another 20 ms wait.
                    # This read alone never authorizes a write.
                    $value = $Window.Read()
                    if ($value -notin 2,3) { throw 'material' }
                    $navReset = $value -eq 2
                }
            }
            if ($notice -ceq 'hint') {
                if (!$Receipt.Probing) {
                    $hint = [Diagnostics.Stopwatch]::StartNew()
                    $nextHint = 0
                    $hintReadAt = $Window.AcrylicReadAt
                }
            } elseif ($notice -ceq 'pulse') {
                $recheck = $null
                $pulse = $true
            } else {
                if (!$Commands.CanRepairPage) { continue }
                if ($preview -and $notice -ceq 'same' -and $Receipt.Isolated) {
                    Assert-PrismBinding $Window $Binding -Repair
                    return 'withdraw'
                }
                if ($notice -cnotin 'moved','settled') { throw 'material' }
                Assert-PrismBinding $Window $Binding -Repair
                if (!(Test-PrismSystem)) { return 'unsupported' }
                if ($Receipt.End.IsCompleted -or $Renderer.HasExited -or
                    (!$preview -and !$Window.CanRepairPageMaterial())) { throw 'lost' }
                if ($preview -and $notice -cne 'moved') { throw 'material' }
                if (!$Commands.CanRepairPage) { continue }
                if ($notice -ceq 'settled' -and (!$mount -or $mount.ElapsedMilliseconds -gt $mountLimit)) { throw 'material' }
                $Geometry = $Window.RepairPageMaterial($Commands)
                $preview = $false
                if (!$Commands.CanRepairPage) { continue }
                # A second reset cannot authorize a third. Only a separately
                # proven page transition starts a fresh set of checks.
                if ($notice -ceq 'moved') {
                    $recheck = [Diagnostics.Stopwatch]::StartNew()
                    $afterMove = $true
                    $offsets = $mountChecks
                    $nextCheck = 0
                }
                Start-PrismPageWatch $Renderer $Receipt $Window.AcrylicReadAt
                $clock.Restart()
            }
        }
        $fullCheck = $navReset -or $pulse -or $Geometry.IsCompleted -or $clock.ElapsedMilliseconds -ge 5000
        $due = $recheck -and $recheck.ElapsedMilliseconds -ge $offsets[$nextCheck]
        # Follow-up reads check the pinned HWND without re-reading system
        # policy on every tick. Any discrepancy takes the full guarded path.
        # A successful fast read never postpones the five-second policy check.
        $hintDue = $hint -and $hint.ElapsedMilliseconds -ge $hintChecks[$nextHint]
        if (!$Receipt.Probing -and !$fullCheck -and ($due -or $hintDue)) {
            $value = $Window.Read()
            if ($value -notin 2,3) { throw 'material' }
            $fullCheck = $value -eq 2
        }
        if (!$Receipt.Probing -and $fullCheck) {
            if (!(Test-PrismSystem)) { return 'unsupported' }
            try { $Geometry = $Window.CheckMaterial($Commands) }
            catch {
                # Only the original material returning on our pinned window is
                # eligible. Ask the existing renderer once, never reconnect.
                if ($_.Exception.GetBaseException() -isnot [Prism.Glass.MaterialChangedException] -or
                    !$Window.CanRepairPageMaterial()) { throw }
                if ($Renderer.HasExited -or ($Receipt.End.IsCompleted -and
                    (!$Receipt.Watching -or ($Receipt.End.Result -cnotin 'pulse','hint' -and
                    $Receipt.End.Result -cnotmatch '\Anav [1-9][0-9]{12}\z')))) { throw 'lost' }
                if (!$Commands.CanRepairPage) { continue }
                $challenge = 'page'
                if ($recheck -and $afterMove -and (!$Receipt.End.IsCompleted -or $Receipt.End.Result -ceq 'hint') -and
                    $recheck.ElapsedMilliseconds -le $mountLimit) {
                    $challenge = 'settle'
                    $Receipt.Settling = $recheck
                }
                if (!$Renderer.StandardInput.WriteLineAsync($challenge).Wait(1000)) { throw 'stalled' }
                $Receipt.Probing = [Diagnostics.Stopwatch]::StartNew()
                $recheck = $null
                $hint = $null
            }
            if (!$Receipt.Probing -and $pulse) {
                # The DOM may activate well before DWM changes. If it never
                # changes, discard only the activation already seen here.
                # A newer page can have arrived during the checks, while the
                # one-shot watch was disarmed.
                $pulseReadAt = $Window.AcrylicReadAt
                $recheck = [Diagnostics.Stopwatch]::StartNew()
                $afterMove = $false
                $offsets = $earlyChecks
                $nextCheck = 0
            }
            $clock.Restart()
        }
        if ($hintDue -and $hint) {
            while ($nextHint -lt $hintChecks.Count -and $hint.ElapsedMilliseconds -ge $hintChecks[$nextHint]) { $nextHint++ }
            if ($nextHint -eq $hintChecks.Count) {
                $hint = $null
                # Preserve any activation that arrived with the watch disarmed.
                if ($Commands.CanRepairPage) { Start-PrismPageWatch $Renderer $Receipt $hintReadAt }
            }
        }
        if ($due -and $recheck) {
            # Coalesce missed deadlines instead of replaying stale reads.
            while ($nextCheck -lt $offsets.Count -and $recheck.ElapsedMilliseconds -ge $offsets[$nextCheck]) { $nextCheck++ }
            if ($nextCheck -eq $offsets.Count) {
                $recheck = $null
                if (!$afterMove -and $Commands.CanRepairPage) {
                    Start-PrismPageWatch $Renderer $Receipt $pulseReadAt
                }
            }
        }
        if ($signal.IsCompleted) {
            $line = $Commands.Take()
            if ($line -cin 'stop','suspend') { return $line }
            if ($line -cnotlike 'reveal *') { throw 'protocol' }
            if (!$Renderer.StandardInput.WriteLineAsync($line).Wait(1000)) { throw 'stalled' }
        }
    }
}

function Wait-PrismResume($Commands, $Window, $Binding) {
    # No renderer, armed geometry timer or material polling in standby. Check
    # the local HWND every five seconds and the CDP binding every 15 seconds.
    $ticks = 0
    while (!$Commands.Available.Wait(5000)) {
        if ($client.HasExited -or !$Window.IsBound()) { throw 'lost' }
        if (++$ticks -eq 3) {
            Assert-PrismBinding $Window $Binding
            $ticks = 0
        }
    }
    $line = $Commands.Take()
    if ($line -ceq 'stop') { return $null }
    if ($line -cnotmatch '\Aresume (0|[1-9][0-9]?|100)\z') { throw 'protocol' }
    return [int]$Matches[1]
}

function Invoke-PrismSession($Commands, $Window, $Binding, [int]$Percent, $Session,
                             [switch]$Isolated, [switch]$ConnectOnly) {
    if ($ConnectOnly -and !$Isolated) { throw 'separate window required' }
    if ($Isolated) { $Window.Pin() }
    $standby = $ConnectOnly
    $retry = $false
    while ($true) {
        if ($standby) {
            Assert-PrismBinding $Window $Binding
            if (!$Session.Connected) {
                $eligible = Test-PrismSurface $Binding
                Assert-PrismBinding $Window $Binding
                if ($eligible) {
                    # Do not report a stale result if the window moved during preflight.
                    try { $Window.Check() } catch { $eligible = $false }
                }
                if ($eligible) { Send-PrismStatus 'eligible' }
            }
            if (!$Commands.MarkStandby({
                if (!$Session.Connected) { Send-PrismStatus ('owner ' + $client.Id.ToString([Globalization.CultureInfo]::InvariantCulture)) }
                if ($retry) { Send-PrismStatus 'retry' } else { Send-PrismStatus 'standby' }
            })) { return }
            $Session.Connected = $true
            $next = Wait-PrismResume $Commands $Window $Binding
            if ($null -eq $next) { return }
            Assert-PrismBinding $Window $Binding
            if ($Commands.Stopped.IsCompleted) { return }
            # A minimized window or a disabled Windows transparency effect
            # need not invalidate the binding. No style has been applied yet.
            $retry = $true
            if (!(Test-PrismSystem)) { continue }
            try { $Window.CaptureBaseline() } catch { continue }
            $retry = $false
            $Percent = $next
        }

        $renderer = $null
        $receipt = @{}
        $action = $null
        try {
            $geometry = $Window.WatchGeometry()
            $renderer = Start-PrismRenderer
            if (!(Enter-PrismRenderer $Commands $renderer $Window $Binding $Percent $receipt -Isolated:$Isolated)) { return }
            $Session.Connected = $true
            $action = Wait-PrismRenderer $Commands $renderer $receipt $Window $geometry $Binding
            if ($action -ceq 'stop') { return }
            if ($action -ceq 'unsupported') { $Session.Unsupported = $true; throw 'degraded' }
            if (!$Isolated -or $action -cnotin 'suspend','withdraw') { throw 'protocol' }
        } catch {
            # Only a pre-install refusal or verified movement before the first
            # write may retry. Cleanup and revalidation still precede standby.
            if (!$standby -or ($receipt.Start -cne 'inactive' -and !$receipt.MovedBeforeWrite)) { throw }
            $retry = $true
        } finally {
            # Restore the original material before releasing the page tint.
            # Never issue a standby receipt for a partial restoration.
            try {
                $restoration = $Window.Restore()
                $Session.WindowLost = $restoration -ceq 'window-lost'
                if ($retry -and $restoration -cne 'no-write') { $Session.Clean = $false }
                if ($restoration -cnotin 'original','already-restored' -and
                    ($restoration -cne 'no-write' -or $action -ceq 'suspend')) { $Session.Clean = $false }
            } catch { $Session.Clean = $false }
            try { $Window.UnwatchGeometry() } catch { $Session.Clean = $false }
            if ($renderer -and !(Stop-PrismRenderer $renderer $receipt)) { $Session.Clean = $false }
        }
        if (!$Session.Clean) { throw 'restore failed' }
        if ($action -ceq 'withdraw') {
            # A cancelled or mismatched gesture must not keep a preview.
            # Only after both layers are restored may the GUI request suspend.
            # Never acknowledge standby until its command has actually arrived.
            if ($Commands.Stopped.IsCompleted) { return }
            Send-PrismStatus 'withdraw'
            $drain = [Diagnostics.Stopwatch]::StartNew()
            do {
                $left = 5000 - $drain.ElapsedMilliseconds
                if ($left -le 0 -or !$Commands.Available.Wait([int]$left)) { throw 'stalled' }
                $line = $Commands.Take()
                if ($line -ceq 'stop') { return }
                if ($line -ceq 'suspend') { break }
                if ($line -cnotlike 'reveal *') { throw 'protocol' }
            } while ($true)
        }
        $standby = $true
    }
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

function Get-PrismBackgroundOwner([string]$ProfilePath, [object[]]$Clients, [int]$RestartId, $Registered) {
    # Match only a previous Prism launch, including the entire argument list.
    # A visible or pinned window is independently rejected by the native check.
    if (!$Registered.Executable -or !$Registered.PackageFullName -or
        ($RestartId -and $RestartId -notin @($Clients | ForEach-Object { $_.ProcessId }))) { return $null }
    foreach ($entry in $Clients) {
        if (!$entry.CreationDate -or $entry.ProcessId -eq $RestartId -or
            $entry.ExecutablePath -ne $Registered.Executable -or
            $entry.CommandLine -cnotmatch ' --remote-debugging-port=([1-9][0-9]{4}) ') { continue }
        $candidatePort = [int]$Matches[1]
        if ($candidatePort -lt 19335 -or $candidatePort -gt 19435) { continue }
        $line = ConvertTo-DreamSkinArgumentLine @('--remote-debugging-address=127.0.0.1',
            "--remote-debugging-port=$candidatePort", "--user-data-dir=$ProfilePath")
        if ($entry.CommandLine.Trim() -cne ('"' + $Registered.Executable + '" ' + $line) -and
            $entry.CommandLine.Trim() -cne ($Registered.Executable + ' ' + $line)) { continue }
        if (!(Test-PrismProfileAvailable $ProfilePath $Clients $entry.ProcessId -BeforeClose)) { return $null }
        return @{ Id = [int]$entry.ProcessId; Port = $candidatePort; Created = $entry.CreationDate }
    }
    return $null
}

function Test-PrismEmptyOwner($Background, $Registered, $Pending, [int]$Listener, [string]$Browser,
                              [string]$Directory, $Created) {
    if (!$Pending -or $Pending.IsCompleted -or !$Browser -or $Background.HasExited) { return $false }
    $inventory = @(Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe'" -ErrorAction Stop)
    $owner = Get-PrismBackgroundOwner $Directory $inventory 0 $Registered
    if (!$owner -or $owner.Id -ne $Background.Id -or $owner.Port -ne $Listener -or
        $owner.Created -ne $Created) { return $false }
    $sockets = @(Get-DreamSkinPortListeners $Listener)
    if ($sockets.Count -ne 1 -or $sockets[0].LocalAddress -ne '127.0.0.1' -or
        $sockets[0].OwningProcess -ne $Background.Id -or
        (Get-DreamSkinCdpBrowserIdentity $Listener).BrowserId -cne $Browser) { return $false }
    $pages = Read-DreamSkinCdpResponse $Listener list
    if ($pages -isnot [string] -or $pages -cnotmatch '^\s*\[\s*\]\s*$') { return $false }
    return [Prism.Glass.ClientWindows]::IsIdleBackground($Background.Id,$Background.StartTime.ToFileTimeUtc(),
        $Registered.PackageFullName,$Registered.Executable,$Pending)
}

function Stop-PrismEmptyOwner($Background, $Registered, $Pending, $Candidate, $Browser, $Directory, $SawFrame) {
    if ($SawFrame -or !$Pending -or $Pending.IsCompleted -or $Background.HasExited) { return $false }
    if (!(Test-PrismEmptyOwner $Background $Registered $Pending $Candidate.Port $Browser $Directory $Candidate.Created)) {
        return $false
    }
    if ($Pending.Wait(400) -or
        !(Test-PrismEmptyOwner $Background $Registered $Pending $Candidate.Port $Browser $Directory $Candidate.Created) -or
        $Pending.IsCompleted -or $Background.HasExited) { return $false }
    Stop-Process -InputObject $Background -ErrorAction Stop
    return $Background.WaitForExit(2500)
}

function Request-PrismBackgroundExit($Background, $Registered, [Threading.Tasks.Task]$Pending,
                                     [scriptblock]$Wake, $Candidate, $Directory) {
    $Listener = $Candidate.Port
    if (!$Pending -or $Pending.IsCompleted -or !$Wake -or !$Listener -or $Background.HasExited) { return $false }
    $stamp = $Background.StartTime.ToFileTimeUtc()
    $version = Get-DreamSkinCdpBrowserIdentity $Listener
    if (!$version.BrowserId -or ![Prism.Glass.ClientWindows]::IsIdleBackground(
        $Background.Id,$stamp,$Registered.PackageFullName,$Registered.Executable,$Pending)) { return $false }

    # A tray-only instance on this Store build times out in RmShutdown.
    # Ask the official launcher to bring that same single instance back.
    # Never send an exit request to the activation result or a different PID.
    if ($Background.HasExited -or $Pending.IsCompleted) { return $false }
    $activation = & $Wake
    if (!$activation) { return $false }
    $timeout = [Diagnostics.Stopwatch]::StartNew()
    $sawFrame = $false
    while ($timeout.ElapsedMilliseconds -lt 10000) {
        if ($Pending.IsCompleted) { return $false }
        if ($Background.HasExited) { return $false }
        $frame = Get-PrismMain $Background.Id
        if ($frame) {
            $sawFrame = $true
            $listeners = @(Get-DreamSkinPortListeners $Listener)
            if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1' -or
                $listeners[0].OwningProcess -ne $Background.Id -or
                (Get-DreamSkinCdpBrowserIdentity $Listener).BrowserId -cne $version.BrowserId) { return $false }
            $page = Get-PrismSinglePage $Listener
            if ($page) {
                Start-Sleep -Milliseconds 250
                if ($Background.HasExited -or $Pending.IsCompleted -or
                    (Get-PrismMain $Background.Id) -ne $frame -or
                    (Get-PrismSinglePage $Listener) -cne $page) { return $false }
                return [Prism.Glass.ClientWindows]::TryExitWindow($Background.Id,$stamp,
                    $Registered.PackageFullName,$Registered.Executable,$frame,$Pending)
            }
        }
        Start-Sleep -Milliseconds 200
    }
    # Older builds could leave an empty owner that no longer responds to
    # activation. Explicit consent covers only that verified Prism process.
    # Never use this path for an original window, a declined exit, a live
    # renderer, a failed query, or an instance that showed a frame.
    return (Stop-PrismEmptyOwner $Background $Registered $Pending $Candidate $version.BrowserId $Directory $sawFrame)
}

function Close-PrismBackground([string]$ProfilePath, [object[]]$Clients, [int]$RestartId, $Registered, $Pending, [scriptblock]$Wake) {
    $background = $null
    try {
        $candidate = Get-PrismBackgroundOwner $ProfilePath $Clients $RestartId $Registered
        if (!$candidate -or $Pending.IsCompleted) { return $false }
        $background = Get-Process -Id $candidate.Id -ErrorAction Stop
        $null = $background.Handle
        $listeners = @(Get-DreamSkinPortListeners $candidate.Port)
        if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1' -or
            $listeners[0].OwningProcess -ne $candidate.Id) { return $false }
        # Re-read the inventory with the handle pinned. A recycled PID, changed
        # owner, extra profile claimant, or pending cancellation vetoes exit.
        $current = @(Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe'" -ErrorAction Stop)
        $verified = Get-PrismBackgroundOwner $ProfilePath $current $RestartId $Registered
        if (!$verified -or $verified.Id -ne $candidate.Id -or $verified.Port -ne $candidate.Port -or
            $verified.Created -ne $candidate.Created -or $background.HasExited -or $Pending.IsCompleted) { return $false }
        if (!(Request-PrismBackgroundExit $background $Registered $Pending $Wake $candidate $ProfilePath)) { return $false }
        return (Test-PrismReleased $background $candidate.Port)
    } catch { return $false }
    finally { if ($background) { $background.Dispose() } }
}

function Test-PrismReleased($Process, [int]$Port) {
    # Verify the pinned owner and all listening addresses after a normal exit.
    try {
        if (!$Process -or $Port -lt 1 -or !$Process.WaitForExit(5000)) { return $false }
        for ($round = 0; $round -lt 6; $round++) {
            $listeners = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
            if ($Port -notin @($listeners | ForEach-Object { $_.Port })) { return $true }
            Start-Sleep -Milliseconds 150
        }
        return $false
    } catch { return $false }
}

function Close-PrismClient {
    # Validate the bound UI, browser and renderer before releasing our pin.
    # Ask Windows to quit the application while the main window still exists.
    # Closing only the browser window first can leave an owner in the tray.
    if ($client.HasExited) { return (Test-PrismReleased $client $port) }
    if (!(Test-PrismOwner) -or !$isolated -or !$browser) { return $false }
    $bound = Get-PrismPage $port $browser
    if (!$bound -or !$binding -or !$handle -or $session.WindowLost -or $binding.page -cne $bound.page -or
        ($session.Connected -and !$window.IsBound()) -or (Get-PrismMain $client.Id) -ne $handle -or
        ![Prism.Glass.ClientWindows]::CanCloseSeparateFrame($handle,$client.Id)) { return $false }
    $latest = Get-PrismPage $port $browser
    if (!$latest -or $latest.page -cne $binding.page -or
        ($session.Connected -and !$window.IsBound())) { return $false }
    if ($window) { $window.Dispose() }
    if (![Prism.Glass.ClientWindows]::TryExitWindow($client.Id,$started,
        $install.PackageFullName,$install.Executable,$handle,$null)) { return $false }
    return (Test-PrismReleased $client $port)
}
$lock = $null
$worker = $null
$original = $null
$journaled = $false
$lease = $null
$client = $null
$isolated = $false
$browser = $null
$binding = $null
$window = $null
$handle = $null
$session = @{ Connected = $false; WindowLost = $false; Unsupported = $false; Clean = $true }
$cancelled = $false
$noWindow = $false
$visibleCount = 0
$degraded = $false
$clean = $true
$failure = 'failed'
try {
    Send-PrismStatus 'requested'
    if (($RestartOwner -or $ReleaseBackground) -and (!$ConnectOnly -or !$AllowSeparateWindow)) {
        throw 'restart requires explicit connection'
    }
    if ($ConnectOnly -and !$AllowSeparateWindow) { throw 'separate window required' }
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase,System.Windows.Forms
    $references = @('System.Drawing', [Windows.Automation.AutomationElement].Assembly.Location,
        [Windows.Automation.AutomationProperty].Assembly.Location, [Windows.Rect].Assembly.Location)
    Add-Type -Path @((Join-Path $PSScriptRoot 'GlassWindow.cs'), (Join-Path $PSScriptRoot 'ClientWindows.cs')) -ReferencedAssemblies $references
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $worker = [Threading.Mutex]::new($false,"Local\GPT-Prism.NativeGlass.$sid")
    try { $owns = $worker.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owns = $true }
    if (!$owns) { throw 'already running' }
    $root = Join-Path $env:LOCALAPPDATA 'GPT-Prism'
    $lock = Enter-DreamSkinOperationLock
    Repair-PrismPause
    if (!$ConnectOnly -and !(Test-PrismSystem)) { $failure = 'unsupported'; throw 'system' }
    $commands = [Prism.Glass.CommandPipe]::new([Console]::OpenStandardInput())
    $command = $commands.Available
    $install = Get-PrismInstall
    $nodePath = (Get-DreamSkinNodeRuntime).Path
    Ensure-DreamSkinManagedDirectory -Path $root -Root $root
    if ($ConnectOnly) {
        # An existing watcher vetoes a new connection without pausing it.
        $lease = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -CheckOnly
    } else {
        $token = [guid]::NewGuid().ToString('N')
        Write-DreamSkinUtf8FileAtomically -Path (Join-Path $root 'wallpaper-lease') -ExpectedBytes $null -Content $token
        $journaled = $true
        $lease = Enter-PrismWallpaperPause -Install $install -NodePath $nodePath -Token $token
        if (!$lease -or !$lease.Token) {
            Repair-PrismPause
            $journaled = $false
        }
    }
    $mode = Select-PrismWindowMode $lease -AllowSeparateWindow:$AllowSeparateWindow -ConnectOnly:$ConnectOnly
    if ($mode -ceq 'managed') {
        $port = $lease.Port
        $browser = $lease.BrowserId
        $owners = @(Get-DreamSkinPortListeners $port)
        if ($owners.Count -ne 1) { throw 'ownership' }
        $client = Get-Process -Id $owners[0].OwningProcess
        $started = $client.StartTime.ToFileTimeUtc()
        if ($lease.Window.Owner -ne $client.Id -or $lease.Window.Started -ne $started) { throw 'owner changed' }
        if ($lease.Token) {
            Send-PrismStatus 'wallpaper'
            if (!$command.Wait(15000) -or $commands.Take() -cne 'continue') { throw 'cancelled' }
            $command = $commands.Available
            # The existing watcher observes the pause marker asynchronously.
            # The renderer still refuses any residual wallpaper or media.
            if ($command.Wait(1600)) { throw 'cancelled' }
        }
    } elseif ($mode -ceq 'isolated') {
        $clients = @(Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe'" -ErrorAction Stop)
        $profilePath = Join-Path $root 'native-glass-profile'
        Ensure-DreamSkinManagedDirectory -Path $profilePath -Root $root
        Initialize-DreamSkinPackageLauncher
        $activate = {
            param([string[]]$Flags)
            [CodexDreamSkin.PackageLauncher]::Launch($install.AppUserModelId,(ConvertTo-DreamSkinArgumentLine $Flags))
        }
        $prior = @($clients | ForEach-Object { $_.ProcessId })
        if (!(Test-PrismProfileAvailable $profilePath $clients $RestartOwner -BeforeClose)) {
            $failure = 'profile-busy'
            if (!$ReleaseBackground -or !$AllowSeparateWindow -or !$ConnectOnly) { throw 'profile unavailable' }
            $wake = { & $activate @("--user-data-dir=$profilePath") }
            if (!(Close-PrismBackground $profilePath $clients $RestartOwner $install $command $wake)) {
                throw 'profile unavailable'
            }
            for ($attempt = 0; ; $attempt++) {
                $clients = @(Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe'" -ErrorAction Stop)
                $prior += @($clients | ForEach-Object { $_.ProcessId })
                if (Test-PrismProfileAvailable $profilePath $clients $RestartOwner -BeforeClose) { break }
                if ($attempt -ge 8 -or $command.Wait(150)) { throw 'profile unavailable' }
            }
            $failure = 'failed'
        }
        $port = Select-DreamSkinPort -PreferredPort 19335
        $arguments = @('--remote-debugging-address=127.0.0.1',"--remote-debugging-port=$port","--user-data-dir=$profilePath")
        if ($command.IsCompleted) { throw 'cancelled' }
        if ($RestartOwner) {
            $original = Get-Process -Id $RestartOwner -ErrorAction Stop
            $null = $original.Handle
            if ($original.HasExited) { throw 'original missing' }
            Send-PrismStatus 'restart-ready'
            if (!$command.Wait(50000) -or $commands.Take() -cne 'continue') { throw 'cancelled' }
            $command = $commands.Available
            if (!$original.HasExited) { $failure = 'profile-busy'; throw 'original still running' }
        }
        # Keep both inventories. Allow a short grace period for utility
        # processes to drain, but never launch with an occupied profile.
        for ($attempt = 0; ; $attempt++) {
            if ($command.IsCompleted) { throw 'cancelled' }
            $now = @(Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe'" -ErrorAction Stop)
            $prior += @($now | ForEach-Object { $_.ProcessId })
            if (Test-PrismProfileAvailable $profilePath $now $RestartOwner) { break }
            if (!$RestartOwner -or $attempt -ge 8) { $failure = 'profile-busy'; throw 'profile unavailable' }
            if ($command.Wait(150)) { throw 'cancelled' }
        }
        Ensure-DreamSkinManagedDirectory -Path $profilePath -Root $root
        if ($command.IsCompleted) { throw 'cancelled' }
        Send-PrismStatus 'isolated'
        $newId = & $activate $arguments
        if (!$newId -or $newId -in $prior) { throw 'existing' }
        $clean = $false
        $client = Get-Process -Id $newId
        $started = $client.StartTime.ToFileTimeUtc()
        $owner = Get-CimInstance Win32_Process -Filter "ProcessId = $newId"
        foreach ($flag in $arguments) {
            if (!(Test-DreamSkinCommandLineToken -CommandLine $owner.CommandLine -Token $flag)) { throw 'activation' }
        }
        if (!(Test-PrismOwner)) { throw 'not App' }
        $isolated = $true
        Send-PrismStatus ('pid ' + $client.Id.ToString([Globalization.CultureInfo]::InvariantCulture))
        Send-PrismStatus ('port ' + $port.ToString([Globalization.CultureInfo]::InvariantCulture))
        $clean = $true
    } else {
        if ($mode -cne 'no-window' -or $command.IsCompleted) { throw 'cancelled' }
        # Ordinary windows are discoverable even without a wallpaper watcher.
        # Never promote a discovered HWND to a verified renderer binding.
        $visibleCount = [Prism.Glass.ClientWindows]::Count($install.PackageFullName, $install.Executable)
        if ($visibleCount -lt 0) { throw 'window discovery unavailable' }
        $noWindow = $true
    }
    if (!$noWindow) {
        Exit-DreamSkinOperationLock $lock
        $lock = $null
        $limit = [DateTime]::UtcNow.AddSeconds(40)
        do {
            if ($client.HasExited) { throw 'exited' }
            if ([DateTime]::UtcNow -ge $limit) { throw 'startup timeout' }
            if ($command.IsCompleted -and !$isolated) { throw 'cancelled' }
            Start-Sleep -Milliseconds 450
            if (!(Test-DreamSkinCodexPortOwner -Port $port -Codex $install)) { continue }
            if (!$browser) {
                $sockets = @(Get-DreamSkinPortListeners $port)
                if ($sockets.Count -ne 1 -or $sockets[0].OwningProcess -ne $client.Id -or
                    $sockets[0].LocalAddress -ne '127.0.0.1' -or !(Test-PrismOwner)) { throw 'owner' }
                $browser = (Get-DreamSkinCdpBrowserIdentity $port).BrowserId
                if (!$browser) { continue }
            }
            $binding = Get-PrismPage $port $browser
            if ($lease -and (!$binding -or $lease.Page -cne $binding.page)) { throw 'wallpaper target changed' }
        } until ($binding)
        $browser = $binding.browser
        while (!$window) {
            if ([DateTime]::UtcNow -ge $limit -or !(Test-PrismOwner)) { throw 'focus timeout' }
            if (!$handle) {
                $handle = Get-PrismMain $client.Id
                if ($lease -and $lease.Window.Handle -ne $handle) { throw 'window changed' }
                if ($command.IsCompleted -and ($handle -or !$isolated)) { throw 'cancelled' }
                if ($handle) { [void][Prism.Glass.Desktop]::Focus($handle,$client.Id) }
            }
            if ($handle) {
                $window = [Prism.Glass.Desktop]::new($install.PackageFullName,$install.Executable,$handle,$false)
            } else { Start-Sleep -Milliseconds 500 }
        }
        $latest = Get-PrismPage $port $browser
        if (!$latest -or $binding.page -cne $latest.page -or $window.Handle -ne $handle -or
            $window.Owner -ne $client.Id -or $command.IsCompleted) { throw 'changed' }
        $window.PrepareNavigation($binding.port)
        Invoke-PrismSession $commands $window $binding $Transparency $session -Isolated:$isolated -ConnectOnly:$ConnectOnly
        $cancelled = !$session.Connected
    }
} catch {
    Write-Verbose "Glass startup or monitoring stopped at line $($_.InvocationInfo.ScriptLineNumber)."
    $degraded = $session.Connected
    if ($session.Unsupported) { $failure = 'unsupported' }
    elseif ($degraded) { $failure = 'lost' }
    Send-PrismStatus $failure
} finally {
    if ($original) { $original.Dispose() }
    if ($lock) { Exit-DreamSkinOperationLock $lock }
    if (!$session.Clean) { $clean = $false }
    if ($journaled) {
        try {
            $guard = Enter-DreamSkinOperationLock -TimeoutMilliseconds 5000
            try {
                if ($lease -and $lease.Token) { Exit-PrismWallpaperPause -Lease $lease }
                Repair-PrismPause
            } finally { Exit-DreamSkinOperationLock $guard }
        } catch { $clean = $false }
    }
    if ($isolated) {
        # A policy change or a renderer reload is not consent to close work.
        # Keep the original app usable until the user explicitly stops or exits.
        try {
            # A transient absence of windows during recreation is not a stop.
            if ($degraded) {
                while (!$client.HasExited -and !$commands.Stopped.Wait(3000)) { }
            }
            if (!(Close-PrismClient)) { $clean = $false }
        } catch {
            Write-Verbose "Glass shutdown stopped at line $($_.InvocationInfo.ScriptLineNumber)."
            $clean = $false
        }
    }
    if ($window) { try { $window.Dispose() } catch { $clean = $false } }
    # Only this verified, isolated app owned the transient material and tint.
    # This cannot forgive a failed wallpaper restoration or a live endpoint.
    if (!$clean -and $isolated -and !$journaled -and !$lease -and (Test-PrismReleased $client $port)) {
        $clean = $true
    }
    if ($client) { $client.Dispose() }
    if ($worker) {
        if ($owns) { $worker.ReleaseMutex() }
        $worker.Dispose()
    }
}
exit (Complete-PrismWorker $clean $noWindow $session.Connected $cancelled $visibleCount)
