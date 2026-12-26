// Shared by the .NET manager and the Windows PowerShell 5.1 worker.
// Discovery does not grant permission to style or close a window.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Prism.Glass
{
    public static class ClientWindows
    {
        const string PrimaryApp = "OpenAI.Codex_2p2nqsd0c76g0!App";
        delegate bool Visitor(IntPtr window, IntPtr arg);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor callback, IntPtr arg);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetProp(IntPtr window, string key);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, int access, out SafeAccessTokenHandle token);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, int cmd);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int id, out int value, int size);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder name);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int GetPackageFullName(IntPtr process, ref int length, StringBuilder name);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int GetPackagePathByFullName(string package, ref int length, StringBuilder path);

        // Some builds have no UIA MenuBar. Require a standard, independently
        // resizable app frame with min/max boxes and a taskbar entry. The
        // caption disappears in fullscreen, so it cannot be a requirement.
        // No title, accessibility text, document or command line is inspected.
        public static bool AppFrame(string name, uint style, uint extended, bool owned)
        {
            const uint required = 0x00070000; // WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX
            const uint childOrPopup = 0xC0000000, app = 0x40000, auxiliary = 0x08000080; // NOACTIVATE | TOOLWINDOW
            return !owned && name == "Chrome_WidgetWin_1" && (style & (required | childOrPopup)) == required &&
                (extended & (app | auxiliary)) == app;
        }

        public static bool IsAppFrame(IntPtr window, int owner)
        {
            int pid, cloak;
            var name = new StringBuilder(64);
            return GetWindowThreadProcessId(window, out pid) != 0 && pid == owner && IsWindowVisible(window) &&
                GetClassName(window, name, name.Capacity) > 0 &&
                AppFrame(name.ToString(), GetWindowLong(window, -16), GetWindowLong(window, -20),
                    GetWindow(window, 4) != IntPtr.Zero) &&
                DwmGetWindowAttribute(window, 14, out cloak, 4) == 0 && cloak == 0;
        }

        static bool Match(Process process, string registeredPackage, string registeredExe, out string package, out string executable)
        {
            package = executable = "";
            var name = new StringBuilder(256);
            int n = name.Capacity;
            if (GetApplicationUserModelId(process.Handle, ref n, name) != 0 || name.ToString() != PrimaryApp) return false;
            n = name.Capacity;
            if (GetPackageFullName(process.Handle, ref n, name) != 0) return false;
            package = name.ToString();
            if (registeredPackage.Length != 0 && registeredPackage != package) return false;
            var root = new StringBuilder(32768);
            n = root.Capacity;
            if (GetPackagePathByFullName(package, ref n, root) != 0) return false;
            executable = Path.Combine(root.ToString(), @"app\ChatGPT.exe");
            if (registeredExe.Length != 0 && !String.Equals(registeredExe, executable, StringComparison.OrdinalIgnoreCase))
                return false;
            var module = process.MainModule;
            return module != null && String.Equals(module.FileName, executable, StringComparison.OrdinalIgnoreCase);
        }

        // Negative means discovery was unavailable. Never turn it into a
        // successful connection or a reason to restart an existing client.
        public static int Count(string registeredPackage, string registeredExe)
        {
            Process[] clients = new Process[0];
            try
            {
                clients = Process.GetProcessesByName("ChatGPT");
                if (clients.Length == 0) return 0;
                var ids = new HashSet<int>();
                foreach (var process in clients) ids.Add(process.Id);
                var windows = new Dictionary<int, List<IntPtr>>();
                if (!EnumWindows(delegate(IntPtr h, IntPtr unused)
                {
                    int pid;
                    if (GetWindowThreadProcessId(h, out pid) != 0 && ids.Contains(pid) && IsAppFrame(h, pid))
                    {
                        if (!windows.ContainsKey(pid)) windows[pid] = new List<IntPtr>();
                        windows[pid].Add(h);
                    }
                    return true;
                }, IntPtr.Zero)) return -1;
                int count = 0;
                foreach (var process in clients)
                {
                    string package, executable;
                    if (!windows.ContainsKey(process.Id) || !Match(process, registeredPackage, registeredExe, out package, out executable)) continue;
                    foreach (var window in windows[process.Id])
                        if (!process.HasExited && IsAppFrame(window, process.Id)) count++;
                }
                return count;
            }
            catch (Win32Exception) { return -1; }
            catch (InvalidOperationException) { return -1; }
            catch (NotSupportedException) { return -1; }
            catch (EntryPointNotFoundException) { return -1; }
            finally { foreach (var process in clients) process.Dispose(); }
        }

        internal struct Frame
        {
            internal IntPtr Window, Pin;
            internal int Pid, Thread;
            internal long Started;
            internal string Package, Executable;

            internal bool Unmanaged
            {
                get
                {
                    return Pin == IntPtr.Zero && Window != IntPtr.Zero && Pid > 0 && Thread != 0 && Started > 0 &&
                        !String.IsNullOrEmpty(Package) && !String.IsNullOrEmpty(Executable);
                }
            }

            internal bool SameWindow(Frame other)
            {
                return Window == other.Window && Pin == other.Pin && Pid == other.Pid && Thread == other.Thread &&
                    Started == other.Started && Package == other.Package &&
                    String.Equals(Executable, other.Executable, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static bool CanCloseSeparateFrame(IntPtr window, int owner)
        {
            if (!IsAppFrame(window, owner) || !IsWindowEnabled(window)) return false;
            bool blocked = false;
            return EnumWindows(delegate(IntPtr h, IntPtr unused)
            {
                if (IsWindowVisible(h) && GetWindow(h, 4 /* GW_OWNER */) == window) blocked = true;
                return true;
            }, IntPtr.Zero) && !blocked && IsWindowEnabled(window) && IsAppFrame(window, owner);
        }

        // Only a successful inventory may establish that the desktop is empty.
        // Keep checking for dialogs owned by the old HWND even if it is hidden.
        internal interface IRestartDesktop
        {
            bool TryInspect(IntPtr watched, out Frame[] frames);
            bool Visible(IntPtr window);
            bool ProcessExited(int pid);
            bool RequestClose(Frame original, Func<bool> stillAllowed);
        }

        // Restart Manager accepts a single process identified by its creation
        // FILETIME as well as its PID. Register no files, services or packages:
        // those could affect another instance of the same executable.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct RmProcess
        {
            public int Pid;
            public long Started;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        internal struct RmInfo
        {
            public RmProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
            public uint Type, Status, Session;
            public int Restartable;

            internal bool IsOnlyTarget(int pid, long started, int sessionId, uint count, uint reboot)
            {
                // RmUnknownApp requires force, so only accept RmMainWindow or RmOtherWindow.
                return count == 1 && reboot == 0 && Process.Pid == pid && Process.Started == started &&
                    Session == sessionId && (Type == 1 || Type == 2);
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("rstrtmgr.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint session, uint flags, StringBuilder key);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("rstrtmgr.dll", ExactSpelling = true)]
        static extern int RmRegisterResources(uint session, uint files, IntPtr fileNames, uint count,
            ref RmProcess process, uint services, IntPtr serviceNames);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("rstrtmgr.dll", ExactSpelling = true)]
        static extern int RmGetList(uint session, out uint needed, ref uint count, out RmInfo info, out uint reboot);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("rstrtmgr.dll", ExactSpelling = true)]
        static extern int RmShutdown(uint session, uint flags, IntPtr callback);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("rstrtmgr.dll", ExactSpelling = true)]
        static extern int RmEndSession(uint session);

        // Cancellation can arrive during the native inventory.
        internal static bool BackgroundReady(int pid, Task pending, Func<int, bool> inspect)
        {
            return pending != null && !pending.IsCompleted && inspect(pid) && !pending.IsCompleted;
        }

        public static bool IsIdleBackground(int pid, long started, string registeredPackage, string registeredExe, Task pending)
        {
            if (pid <= 0 || started <= 0 || String.IsNullOrEmpty(registeredPackage) ||
                String.IsNullOrEmpty(registeredExe)) return false;
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    string package, exe;
                    return process.StartTime.ToFileTimeUtc() == started && RestartDesktop.SameUser(process) &&
                        Match(process, registeredPackage, registeredExe, out package, out exe) &&
                        BackgroundReady(pid, pending, RestartDesktop.Background) && !process.HasExited;
                }
            }
            catch (Exception) { return false; }
        }

        // A previously verified tray owner may have been reactivated with
        // its own profile. Only this PID and the exact reactivated frame are
        // eligible. Other clients must neither block this check nor be closed.
        public static bool TryExitWindow(int pid, long started, string registeredPackage, string registeredExe,
            IntPtr hwnd, Task pending)
        {
            if (pid <= 0 || started <= 0 || String.IsNullOrEmpty(registeredPackage) ||
                String.IsNullOrEmpty(registeredExe) || hwnd == IntPtr.Zero) return false;
            int owner;
            int thread = GetWindowThreadProcessId(hwnd, out owner);
            if (thread == 0 || owner != pid) return false;
            var frame = new Frame { Pid = pid, Window = hwnd, Thread = thread };
            return RestartDesktop.Shutdown(pid, started, registeredPackage, registeredExe, delegate
            {
                return WindowReady(frame, pending, RestartDesktop.OnlyFrame);
            });
        }

        internal static bool WindowReady(Frame frame, Task pending, Func<Frame, bool> inspect)
        {
            // Null denotes cleanup of the worker's own session on exit.
            return (pending == null || !pending.IsCompleted) && inspect(frame) &&
                (pending == null || !pending.IsCompleted);
        }

        internal struct ExitInventory
        {
            internal int Pid;
            internal IntPtr Expected;
            bool seen, blocked;

            internal void Observe(int owner, IntPtr window, bool visible, bool pinned, int parentOwner)
            {
                if (visible && parentOwner == Pid) blocked = true;
                if (owner != Pid) return;
                if (pinned) blocked = true;
                if (!visible) return;
                if (window != Expected || seen) blocked = true;
                seen = true;
            }

            internal bool Clear { get { return !blocked && seen == (Expected != IntPtr.Zero); } }
        }

        sealed class RestartDesktop : IRestartDesktop
        {
            // Desktop.Pin() in GlassWindow.cs marks managed windows. Never
            // close one or write a marker on the user's original window.
            const string Marker = "GPT-Prism.NativeGlass.Owner";

            public static bool SameUser(Process process)
            {
                using (var self = Process.GetCurrentProcess())
                    if (self.SessionId != process.SessionId) return false;
                SafeAccessTokenHandle token;
                if (!OpenProcessToken(process.Handle, 8 /* TOKEN_QUERY */, out token)) return false;
                using (token)
                using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                using (var current = WindowsIdentity.GetCurrent())
                {
                    var sid = owner.User;
                    var self = current.User;
                    return self != null && sid != null && self.Equals(sid);
                }
            }

            static bool Ready(Frame frame)
            {
                int pid;
                return GetWindowThreadProcessId(frame.Window, out pid) == frame.Thread && pid == frame.Pid &&
                    IsAppFrame(frame.Window, pid) && IsWindowEnabled(frame.Window) &&
                    GetProp(frame.Window, Marker) == frame.Pin;
            }

            public bool TryInspect(IntPtr watched, out Frame[] frames)
            {
                frames = new Frame[0];
                Process[] clients = new Process[0];
                try
                {
                    // Sample processes after visible HWNDs so a new client
                    // appearing during enumeration is included in the lookup.
                    var visible = new List<Frame>();
                    var owners = new HashSet<IntPtr>();
                    if (!EnumWindows(delegate(IntPtr h, IntPtr unused)
                    {
                        if (!IsWindowVisible(h)) return true;
                        // Include owned dialogs even when another process hosts them.
                        owners.Add(GetWindow(h, 4 /* GW_OWNER */));
                        int pid;
                        int thread = GetWindowThreadProcessId(h, out pid);
                        if (thread == 0) return false;
                        visible.Add(new Frame { Window = h, Pid = pid, Thread = thread });
                        return true;
                    }, IntPtr.Zero)) return false;
                    if (watched != IntPtr.Zero && owners.Contains(watched)) return false;

                    // Never silently skip a popup, disabled frame, second desktop
                    // or unverified client and mistake the remainder for a match.
                    clients = Process.GetProcessesByName("ChatGPT");
                    var byPid = new Dictionary<int, Process>();
                    foreach (var process in clients) byPid.Add(process.Id, process);
                    foreach (var candidate in visible)
                    {
                        var frame = candidate;
                        if (!byPid.ContainsKey(frame.Pid)) continue;
                        var process = byPid[frame.Pid];
                        if (frames.Length != 0 || owners.Contains(frame.Window) || !SameUser(process) ||
                            !Match(process, "", "", out frame.Package, out frame.Executable)) return false;
                        frame.Started = process.StartTime.ToFileTimeUtc();
                        frame.Pin = GetProp(frame.Window, Marker);
                        if (process.HasExited || !Ready(frame)) return false;
                        frames = new[] { frame };
                    }
                    return true;
                }
                catch (Exception) { return false; }
                finally { foreach (var process in clients) process.Dispose(); }
            }

            public bool Visible(IntPtr window) { return IsWindowVisible(window); }

            public bool ProcessExited(int pid)
            {
                try { using (var process = Process.GetProcessById(pid)) return process.HasExited; }
                catch (ArgumentException) { return true; } // No process owns this PID.
                catch (Exception) { return false; }
            }

            public static bool Background(int pid)
            {
                return InspectOwner(pid, IntPtr.Zero);
            }

            public static bool OnlyFrame(Frame frame)
            {
                return InspectOwner(frame.Pid, frame.Window) && Ready(frame);
            }

            static bool InspectOwner(int pid, IntPtr expected)
            {
                var inventory = new ExitInventory { Pid = pid, Expected = expected };
                return EnumWindows(delegate(IntPtr h, IntPtr unused)
                {
                    int owner, parentOwner = 0;
                    if (GetWindowThreadProcessId(h, out owner) == 0) return false;
                    bool visible = IsWindowVisible(h);
                    IntPtr parent = GetWindow(h, 4 /* GW_OWNER */);
                    if (visible && parent != IntPtr.Zero && GetWindowThreadProcessId(parent, out parentOwner) == 0)
                        return false;
                    inventory.Observe(owner, h, visible, owner == pid && GetProp(h, Marker) != IntPtr.Zero, parentOwner);
                    return true;
                }, IntPtr.Zero) && inventory.Clear;
            }

            public static bool Shutdown(int pid, long started, string package, string exe, Func<bool> ready)
            {
                try
                {
                    using (var process = Process.GetProcessById(pid))
                    {
                        string matchedPackage, matchedExe;
                        if (process.StartTime.ToFileTimeUtc() != started || !SameUser(process) ||
                            !Match(process, package, exe, out matchedPackage, out matchedExe) || !ready()) return false;
                        uint session;
                        if (RmStartSession(out session, 0, new StringBuilder(33)) != 0) return false;
                        try
                        {
                            var target = new RmProcess { Pid = pid, Started = started };
                            if (RmRegisterResources(session, 0, IntPtr.Zero, 1, ref target, 0, IntPtr.Zero) != 0)
                                return false;
                            uint needed, count = 1, reboot;
                            RmInfo info;
                            if (RmGetList(session, out needed, ref count, out info, out reboot) != 0 ||
                                !info.IsOnlyTarget(pid, started, process.SessionId, count, reboot) ||
                                process.HasExited || !ready()) return false;
                            // No forced exit, no automatic restart and no fallback
                            // to WM_CLOSE, which can leave the app in the tray.
                            return RmShutdown(session, 0, IntPtr.Zero) == 0 && process.WaitForExit(2500);
                        }
                        finally { RmEndSession(session); }
                    }
                }
                catch (Exception) { return false; }
            }

            public bool RequestClose(Frame original, Func<bool> stillAllowed)
            {
                return Shutdown(original.Pid, original.Started, original.Package, original.Executable, delegate
                {
                    Frame[] frames;
                    return TryInspect(original.Window, out frames) && frames.Length == 1 &&
                        original.SameWindow(frames[0]) && Ready(original) && stillAllowed();
                });
            }
        }

        // Capture before asking the user. A close attempt consumes this target
        // even if a changed window, denied request or failed query vetoes it.
#if NET
        [return: System.Diagnostics.CodeAnalysis.MaybeNull]
#endif
        public static RestartTarget CaptureRestartTarget()
        {
            return RestartTarget.Capture(new RestartDesktop());
        }

        public sealed class RestartTarget
        {
            readonly IRestartDesktop desktop;
            readonly Frame original;
            int attempted;
            volatile bool posted;

            RestartTarget(IRestartDesktop desktop, Frame original)
            {
                this.desktop = desktop;
                this.original = original;
            }

            public int OriginalPid { get { return original.Pid; } }

#if NET
            [return: System.Diagnostics.CodeAnalysis.MaybeNull]
#endif
            internal static RestartTarget Capture(IRestartDesktop desktop)
            {
                Frame[] frames;
                return desktop.TryInspect(IntPtr.Zero, out frames) && frames.Length == 1 && frames[0].Unmanaged
                    ? new RestartTarget(desktop, frames[0]) : null;
            }

            public bool TryRequestClose(Func<bool> stillAllowed)
            {
                Frame[] frames;
                if (Interlocked.Exchange(ref attempted, 1) != 0 || !stillAllowed() ||
                    !desktop.TryInspect(original.Window, out frames) || frames.Length != 1 ||
                    !original.SameWindow(frames[0])) return false;
                // The manager can cancel while the native inventory is running.
                posted = desktop.RequestClose(original, stillAllowed);
                return posted;
            }

            public bool WindowClosed
            {
                get
                {
                    if (!posted) return false;
                    Frame[] frames;
                    if (desktop.TryInspect(original.Window, out frames))
                    {
                        if (frames.Length == 0 && !desktop.Visible(original.Window))
                            return desktop.ProcessExited(original.Pid);
                        if (frames.Length == 1 && original.SameWindow(frames[0])) return false;
                    }
                    // A new window, dialog or failed query voids this confirmation,
                    // even if the desktop happens to look empty on a later poll.
                    posted = false;
                    return false;
                }
            }
        }
    }
}
