# Run the real decision logic with synthetic windows. The renamed namespace
# avoids colliding with glass-command.tests.ps1 when both run in one process.
$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\scripts\ClientWindows.cs'))
$worker = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\scripts\GlassWindow.cs'))
if ($worker -cnotmatch 'const string Marker = "([^"]+)";' -or
    !$source.Contains('const string Marker = "' + $Matches[1] + '";')) {
    throw 'Restart verification and Desktop.Pin must use the same property.'
}
$source = $source.Replace('namespace Prism.Glass', 'namespace Prism.RestartTests')
# Even an accidental call to a native method cannot reach a user window.
$source = $source.Replace('[DllImport("', '[DllImport("PrismTestsDisabled.')
$tests = @'
namespace Prism.RestartTests
{
    using Frame = ClientWindows.Frame;
    using Target = ClientWindows.RestartTarget;

    public static class Checks
    {
        static readonly Frame Original = new Frame {
            Window = new IntPtr(100), Pid = 10, Thread = 11, Started = 1, Package = "pkg", Executable = "client"
        };
        static readonly Frame Replacement = new Frame {
            Window = new IntPtr(200), Pid = 20, Thread = 21, Started = 2, Package = "pkg", Executable = "client",
            Pin = new IntPtr(123)
        };

        sealed class Desktop : ClientWindows.IRestartDesktop
        {
            internal Frame[] Frames = new[] { Original };
            internal bool OriginalVisible = true, Accepted = true, Inspected = true, Dialog, Exited;
            internal int Requests, Inspections;
            public bool TryInspect(IntPtr watched, out Frame[] frames)
            {
                Check(watched == (Inspections++ == 0 ? IntPtr.Zero : Original.Window), "Wrong dialog owner watched");
                frames = Frames;
                return Inspected && !Dialog;
            }
            public bool Visible(IntPtr h)
            {
                Check(h == Original.Window, "Wrong window checked after request");
                return OriginalVisible;
            }
            public bool ProcessExited(int pid)
            {
                Check(pid == Original.Pid, "Wrong process checked after shutdown request");
                return Exited;
            }
            public bool RequestClose(Frame original, Func<bool> stillAllowed)
            {
                Check(original.SameWindow(Original), "Wrong close target");
                if (!stillAllowed()) return false;
                Requests++;
                return Accepted;
            }
        }

        static void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
        }

        // A changed identity or second window must block both the close request
        // and confirmation of closure. Restoring a clean state cannot retry it.
        static void Reject(string reason, params Frame[] frames)
        {
            RejectChange(reason, d => d.Frames = frames);
        }

        static void RejectIncomplete(Frame frame)
        {
            Check(Target.Capture(new Desktop { Frames = new[] { frame } }) == null, "Incomplete target captured");
        }

        static void RejectChange(string reason, Action<Desktop> change)
        {
            var desktop = new Desktop();
            var target = Target.Capture(desktop);
            change(desktop);
            Check(!target.TryRequestClose(() => true), "Before request: " + reason);
            desktop.Frames = new[] { Original };
            desktop.Inspected = true;
            desktop.Dialog = false;
            Check(!target.TryRequestClose(() => true) && desktop.Requests == 0 &&
                !target.WindowClosed, "Retry reused rejected confirmation: " + reason);

            desktop = new Desktop();
            target = Target.Capture(desktop);
            Check(target.TryRequestClose(() => true), "No request for unique window");
            desktop.Frames = new Frame[0];
            desktop.OriginalVisible = false;
            desktop.Exited = true;
            change(desktop);
            Check(!target.WindowClosed, "After request: " + reason);
            desktop.Frames = new Frame[0];
            desktop.Inspected = true;
            desktop.Dialog = false;
            Check(!target.WindowClosed && !target.TryRequestClose(() => true) && desktop.Requests == 1,
                "Invalidated request accepted on a later poll: " + reason);
        }

        public static void Run()
        {
            var tray = new ClientWindows.ExitInventory { Pid = Original.Pid };
            tray.Observe(Original.Pid, Original.Window, false, false, 0);
            tray.Observe(Replacement.Pid, Replacement.Window, true, true, 0);
            Check(tray.Clear, "Unrelated app blocked idle hidden owner");
            var changedTray = tray;
            changedTray.Observe(Original.Pid, Original.Window, false, true, 0);
            Check(!changedTray.Clear, "Hidden pinned frame ignored");
            changedTray = tray;
            changedTray.Observe(Replacement.Pid, Replacement.Window, true, false, Original.Pid);
            Check(!changedTray.Clear, "Owned cross-process prompt ignored for tray");
            tray.Observe(Original.Pid, Original.Window, true, false, 0);
            Check(!tray.Clear, "Visible frame accepted as idle tray");

            var frame = new ClientWindows.ExitInventory { Pid = Original.Pid, Expected = Original.Window };
            frame.Observe(Replacement.Pid, Replacement.Window, true, true, 0);
            Check(!frame.Clear, "Other instance authorized a missing frame");
            var other = frame;
            other.Observe(Original.Pid, Replacement.Window, true, false, 0);
            Check(!other.Clear, "Wrong HWND accepted");
            frame.Observe(Original.Pid, Original.Window, true, false, 0);
            Check(frame.Clear, "Unrelated app blocked exact isolated frame");
            other = frame;
            other.Observe(Original.Pid, Replacement.Window, true, false, 0);
            Check(!other.Clear, "Second frame bypassed guard");
            other = frame;
            other.Observe(Replacement.Pid, Replacement.Window, true, false, Original.Pid);
            Check(!other.Clear, "Cross-process modal prompt ignored for window");
            other = frame;
            other.Observe(Original.Pid, Replacement.Window, false, true, 0);
            Check(!other.Clear, "Hidden pinned frame overlooked during exit");
            var active = new TaskCompletionSource<bool>();
            Check(ClientWindows.WindowReady(Original, null, f => f.SameWindow(Original)) &&
                !ClientWindows.WindowReady(Original, null, f => false), "Owned cleanup skipped its frame check");
            Check(ClientWindows.WindowReady(Original, active.Task, f => true) &&
                !ClientWindows.WindowReady(Original, active.Task, f => {
                    active.SetResult(true);
                    return true;
                }) && !ClientWindows.WindowReady(Original, active.Task, f => true),
                "Cancelled reactivated window still authorized");

            var pending = new TaskCompletionSource<bool>();
            Check(ClientWindows.BackgroundReady(17, pending.Task, pid => pid == 17),
                "Pending restart on hidden owner refused");
            Check(!ClientWindows.BackgroundReady(17, pending.Task, pid => false),
                "Visible owner authorized for background exit");
            Check(!ClientWindows.BackgroundReady(17, pending.Task, pid => {
                pending.SetResult(true);
                return true;
            }), "Stop during final background check ignored");
            Check(!ClientWindows.BackgroundReady(17, pending.Task, pid => { throw new Exception("Late check"); }) &&
                !ClientWindows.BackgroundReady(17, null, pid => true), "Missing or completed request accepted");

            Check(Marshal.SizeOf(typeof(ClientWindows.RmProcess)) == 12 &&
                Marshal.SizeOf(typeof(ClientWindows.RmInfo)) == 668, "Restart Manager ABI changed");
            var app = new ClientWindows.RmInfo {
                Process = new ClientWindows.RmProcess { Pid = 17, Started = 12345678912345L }, Session = 4, Type = 1
            };
            Check(app.IsOnlyTarget(17, 12345678912345L, 4, 1, 0), "Valid main window rejected");
            app.Type = 2;
            Check(app.IsOnlyTarget(17, 12345678912345L, 4, 1, 0), "Valid other window rejected");
            Check(!app.IsOnlyTarget(18, 12345678912345L, 4, 1, 0) &&
                !app.IsOnlyTarget(17, 12345678912346L, 4, 1, 0) &&
                !app.IsOnlyTarget(17, 12345678912345L, 5, 1, 0) &&
                !app.IsOnlyTarget(17, 12345678912345L, 4, 0, 0) &&
                !app.IsOnlyTarget(17, 12345678912345L, 4, 2, 0) &&
                !app.IsOnlyTarget(17, 12345678912345L, 4, 1, 1), "Unsafe Restart Manager target accepted");
            foreach (var type in new uint[] { 0, 3, 4, 5, 1000 })
            {
                app.Type = type;
                Check(!app.IsOnlyTarget(17, 12345678912345L, 4, 1, 0), "Unexpected application type");
            }

            var desktop = new Desktop { Frames = new Frame[0] };
            Check(Target.Capture(desktop) == null, "Capture with no verified frame");
            Check(Target.Capture(new Desktop { Inspected = false }) == null, "Partial inventory used at capture");
            Check(Target.Capture(new Desktop { Dialog = true }) == null, "Capture with a save prompt");
            desktop = new Desktop { Frames = new[] { Replacement } };
            Check(Target.Capture(desktop) == null, "Capture of a window owned by another glass session");
            desktop = new Desktop { Frames = new[] { Original, Replacement } };
            Check(Target.Capture(desktop) == null, "Ambiguous capture");

            var changed = Original; changed.Pid = 0;
            RejectIncomplete(changed);
            changed = Original; changed.Thread = 0;
            RejectIncomplete(changed);
            changed = Original; changed.Started = 0;
            RejectIncomplete(changed);
            changed = Original; changed.Window = IntPtr.Zero;
            RejectIncomplete(changed);
            changed = Original; changed.Package = "";
            RejectIncomplete(changed);
            changed = Original; changed.Executable = "";
            RejectIncomplete(changed);

            RejectChange("Failed inspection", d => d.Inspected = false);
            RejectChange("Owned save prompt", d => d.Dialog = true);
            Reject("Unexpected replacement", Replacement);
            Reject("Second window before restart", Original, Replacement);
            Reject("Reversed enumeration order", Replacement, Original);
            Reject("Third window", Original, Replacement, Replacement);
            changed = Original; changed.Pid++;
            Reject("Changed owner", changed);
            changed = Original; changed.Pid = 0;
            Reject("Missing owner", changed);
            changed = Original; changed.Started++;
            Reject("Recycled PID", changed);
            changed = Original; changed.Thread++;
            Reject("Changed UI thread", changed);
            changed = Original; changed.Pin = new IntPtr(42);
            Reject("Original claimed by another session", changed);
            changed = Original; changed.Window = new IntPtr(300);
            Reject("Recreated window", changed);
            Reject("Second window in same process", Original, changed);
            changed = Original; changed.Package = "other";
            Reject("Changed package", changed);
            changed = Original; changed.Executable = "other";
            Reject("Changed executable", changed);
            changed = Replacement; changed.Package = "other";
            Reject("Different replacement package", Original, changed);
            changed = Replacement; changed.Executable = "other";
            Reject("Different replacement executable", Original, changed);
            changed = Replacement; changed.Window = Original.Window;
            Reject("Reused HWND", changed);
            changed = Replacement; changed.Pin = IntPtr.Zero;
            Reject("Unmarked replacement", changed);
            Reject("Two unmarked windows", Original, changed);
            Check(Target.Capture(new Desktop { Frames = new[] { Original, changed } }) == null,
                "Capture of two unmarked windows");
            changed = Replacement; changed.Started = Original.Started;
            Reject("Pre-existing process", Original, changed);
            changed = Replacement; changed.Started++;
            Reject("Replacement identity changed", changed);
            changed = Replacement; changed.Pin = new IntPtr(124);
            Reject("Replacement marker changed", changed);

            desktop = new Desktop();
            var target = Target.Capture(desktop);
            desktop.Frames = new Frame[0];
            desktop.OriginalVisible = false;
            Check(!target.TryRequestClose(() => true) && desktop.Requests == 0 && !target.WindowClosed,
                "Original already gone before confirmation");

            desktop = new Desktop { Accepted = false };
            target = Target.Capture(desktop);
            Check(!target.TryRequestClose(() => true) && !target.TryRequestClose(() => true) && desktop.Requests == 1,
                "Rejected post retried");
            desktop.OriginalVisible = false;
            desktop.Frames = new Frame[0];
            Check(!target.WindowClosed, "Denied post treated as closed");

            desktop = new Desktop();
            target = Target.Capture(desktop);
            Check(!target.TryRequestClose(() => false) && !target.TryRequestClose(() => true) &&
                desktop.Inspections == 1 && desktop.Requests == 0, "Cancelled request reused");

            desktop = new Desktop();
            target = Target.Capture(desktop);
            int checks = 0;
            Check(!target.TryRequestClose(() => ++checks == 1) && checks == 2 && desktop.Requests == 0 &&
                !target.TryRequestClose(() => true), "Exit during inspection must veto the original window close");

            desktop = new Desktop();
            target = Target.Capture(desktop);
            Check(target.TryRequestClose(() => true), "Close not requested");
            desktop.Frames = new Frame[0];
            Check(!target.WindowClosed, "Old handle still visible");

            desktop = new Desktop();
            target = Target.Capture(desktop);
            Check(target.OriginalPid == Original.Pid && !target.WindowClosed && desktop.Requests == 0,
                "Capture had side effects or lost original PID");
            Check(target.TryRequestClose(() => true) && !target.TryRequestClose(() => true) && desktop.Requests == 1,
                "Expected one request for the original without starting another window");
            Check(!target.WindowClosed && !target.WindowClosed, "Unacknowledged close treated as success");
            desktop.Frames = new Frame[0];
            desktop.OriginalVisible = false;
            Check(!target.WindowClosed && !target.WindowClosed, "Hidden tray process treated as exited");
            desktop.Exited = true;
            Check(target.WindowClosed && target.WindowClosed && target.OriginalPid == Original.Pid,
                "A clean desktop and verified process exit must allow launch");
            desktop.Exited = false;
            Check(!target.WindowClosed, "Stale confirmation despite a live PID");
            desktop.Exited = true;
            desktop.Frames = new[] { Replacement };
            Check(!target.WindowClosed, "Stale authorization despite a new window");
            desktop.Frames = new Frame[0];
            Check(!target.WindowClosed && desktop.Requests == 1, "Stale confirmation revived");
        }
    }
}
'@
Add-Type -TypeDefinition ($source + [Environment]::NewLine + $tests)
[Prism.RestartTests.Checks]::Run()
Write-Output 'PASS: native glass restart target (simulated desktop only)'
