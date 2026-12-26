// Loaded by Windows PowerShell 5.1. All coordinates below are physical pixels.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.Win32.SafeHandles;
using Timer = System.Threading.Timer;

namespace Prism.Glass
{
    // One reader for the worker's lifetime. Keep only the newest slider value.
    // Stop/EOF must remain observable even after the worker stops consuming it.
    public sealed class CommandPipe
    {
        readonly object gate = new object();
        readonly TaskCompletionSource<bool> stopped = new TaskCompletionSource<bool>();
        TaskCompletionSource<bool> available = new TaskCompletionSource<bool>();
        enum Phase { Starting, Managed, Mixing, Isolated, Suspending, Standby, Resuming }
        Phase phase;
        string pending;

        public CommandPipe(Stream input)
        {
            // Console.ReadLineAsync can block the STA on .NET Framework.
            Task.Run(() => Listen(new BufferedStream(input, 256)));
        }

        public Task Available { get { lock (gate) return available.Task; } }
        public Task Stopped { get { return stopped.Task; } }
        bool RepairAllowed()
        {
            return (phase == Phase.Isolated || phase == Phase.Managed || phase == Phase.Mixing) &&
                (pending == null || pending.StartsWith("reveal ", StringComparison.Ordinal));
        }
        public bool CanRepairPage { get { lock (gate) return RepairAllowed(); } }

        // The final write and acceptance of stop, EOF or suspend must be
        // ordered by the same lock. Keep the slow checks outside this gate.
        public bool TryRepairPage(Action write)
        {
            lock (gate)
            {
                if (!RepairAllowed()) return false;
                write();
                return true;
            }
        }

        public bool MarkReady(Action publish) { return MarkReady(false, publish); }
        public bool MarkMixing(Action publish) { return Publish(Phase.Mixing, publish); }
        public bool MarkReady(bool isolated, Action publish)
        {
            return Publish(isolated ? Phase.Isolated : Phase.Managed, publish);
        }
        public bool MarkStandby(Action publish) { return Publish(Phase.Standby, publish); }

        bool Publish(Phase next, Action publish)
        {
            lock (gate)
            {
                // Never acknowledge a transition after stop/EOF. Only the
                // worker may unlock the next phase, after verifying its state.
                if (pending == "stop") return false;
                if (pending != null || !(phase == Phase.Starting ||
                    (phase == Phase.Resuming && (next == Phase.Isolated || next == Phase.Standby)) ||
                    (phase == Phase.Suspending && next == Phase.Standby)))
                    throw new InvalidOperationException("Unexpected glass transition.");
                phase = next;
                publish();
                return true;
            }
        }

        public string Take()
        {
            lock (gate)
            {
                string command = pending;
                if (command != "stop" && command != "invalid")
                {
                    pending = null;
                    available = new TaskCompletionSource<bool>();
                }
                return command;
            }
        }

        // "reveal 100 100 100" is the longest preview. Accept printable ASCII plus
        // LF or CRLF only. Never allocate a line based on the sender's length.
        static string ReadFrame(Stream input, bool status)
        {
            var line = new char[status ? 10 : 18];
            int used = 0;
            bool cr = false;
            for (;;)
            {
                int b = input.ReadByte();
                if (b < 0)
                {
                    if (status && (used != 0 || cr)) throw new InvalidDataException();
                    return null;
                }
                if (b == '\n')
                {
                    if (line.Length == 17 && used != 17) throw new InvalidDataException();
                    return new string(line, 0, used);
                }
                if (b == '\r' && !cr) { cr = true; continue; }
                // Only the renderer may send the exact longer navigation frame.
                // All other statuses retain their ten-byte limit.
                if (status && used == 4 && new string(line, 0, 4) == "nav ")
                    Array.Resize(ref line, 17);
                if (line.Length == 17 && (b < (used == 4 ? '1' : '0') || b > '9'))
                    throw new InvalidDataException();
                if (cr || b < 32 || b > 126 || used == line.Length) throw new InvalidDataException();
                line[used++] = (char)b;
            }
        }

        public static Task<string> ReadStatusAsync(Stream input)
        {
            return Task.Run(() => ReadFrame(input, true));
        }

        bool AcceptPreview(string line)
        {
            if (phase != Phase.Managed && phase != Phase.Mixing && phase != Phase.Isolated) return false;
            const string percent = @"(?:0|[1-9][0-9]?|100)";
            if (Regex.IsMatch(line, @"\Areveal " + percent + @"\z")) return true;
            // '-' relinquishes the preview override to the wallpaper watcher.
            return phase == Phase.Mixing &&
                Regex.IsMatch(line, @"\Areveal " + percent + @"(?: (?:-|" + percent + @")){2}\z");
        }

        void Listen(Stream input)
        {
            try
            {
                for (;;)
                {
                    bool discard = false;
                    string line;
                    try { line = ReadFrame(input, false); }
                    catch (InvalidDataException) { line = ""; discard = true; }
                    if (line == null || line == "stop") break;
                    lock (gate)
                    {
                        // Suspend supersedes any pending slider preview. A
                        // preview may never overwrite either transition.
                        if (pending != "invalid")
                        {
                            if (phase == Phase.Isolated && line == "suspend")
                                phase = Phase.Suspending;
                            else if (phase == Phase.Standby && Regex.IsMatch(line, @"\Aresume (0|[1-9][0-9]?|100)\z"))
                                phase = Phase.Resuming;
                            else if (!AcceptPreview(line) &&
                                !(phase == Phase.Starting && line == "continue" && pending == null))
                                line = "invalid";
                            pending = line;
                        }
                        available.TrySetResult(true);
                    }
                    // An invalid prefix must not turn a suffix into "stop".
                    if (discard)
                    {
                        int b;
                        do { b = input.ReadByte(); } while (b >= 0 && b != '\n');
                        if (b < 0) break;
                    }
                }
            }
            catch (IOException) { } // Broken manager pipe is equivalent to EOF.
            finally
            {
                lock (gate)
                {
                    pending = "stop";
                    stopped.TrySetResult(true);
                    available.TrySetResult(true);
                }
            }
        }
    }

    // A trusted sidebar gesture grants one short preview on the existing
    // binding. The worker always requests a fresh page proof after a write.
    // No background callback survives Run, even if the worker is suspended.
    internal static class NavigationRepair
    {
        internal const int Lifetime = 1200;
        internal const int Retry = 40;

        // A conflicting material ends the session. Returning false or a
        // partial preview would let a later page proof reclaim the window.
        static int RequireKnownMaterial(int value)
        {
            if (value != 2 && value != 3) throw new InvalidOperationException("Material changed.");
            return value;
        }

        internal static bool Run(CommandPipe commands, int initial, Func<double> elapsed, Func<bool> wait,
            Func<bool> current, Func<int> read, Func<bool> validate, Action write, Action confirmFirst = null)
        {
            if (RequireKnownMaterial(initial) != 3 || !commands.CanRepairPage || elapsed() < 0 || elapsed() >= Lifetime ||
                !current()) return false;
            bool attempted = false;
            double deadline = Lifetime;
            while (commands.CanRepairPage && elapsed() < deadline && current())
            {
                int value = RequireKnownMaterial(read());
                if (value == 2)
                {
                    double detected = elapsed();
                    if (detected >= deadline || !validate() || !current() || elapsed() >= deadline) break;
                    bool second = attempted;
                    // Never hold the stop lock over the sleep or the port and
                    // policy checks. Re-test the original value under the lock.
                    if (!commands.TryRepairPage(delegate {
                        if (!current() || RequireKnownMaterial(read()) != 2 || !current() || elapsed() >= deadline) return;
                        write();
                        attempted = true;
                    })) break;
                    if (!attempted) break;
                    // If the first write was already overwritten, there is
                    // no reason to sleep before revalidating the second edge.
                    int observed = RequireKnownMaterial(read());
                    if (second) break;
                    // The first activation after launch can reset twice,
                    // hundreds of ms apart. Start the page proof now. Only
                    // while that exact proof is pending may the remaining
                    // write follow it, never beyond the original click budget.
                    if (confirmFirst != null && commands.CanRepairPage && current())
                    {
                        confirmFirst();
                        deadline = Math.Min(Lifetime, detected + 900);
                    }
                    else deadline = Math.Min(Lifetime, detected + Retry);
                    if (observed == 2) continue;
                }
                if (!wait()) break;
            }
            return attempted;
        }
    }

    public sealed class GeometryChangedBeforeWriteException : InvalidOperationException
    {
        public GeometryChangedBeforeWriteException() : base("Window geometry changed before material write.") {}
    }

    public sealed class MaterialChangedException : InvalidOperationException
    {
        public MaterialChangedException() : base("Material changed.") {}
    }

    // Only the Store client's observed TRANSIENTWINDOW -> MAINWINDOW reset is
    // recoverable on a verified page transition. Never adopt a new baseline.
    internal static class PageMaterial
    {
        internal static bool IsReset(bool marked, bool changed, int original, int current)
        {
            return marked && changed && original == 2 && current == 2;
        }

        // Once the full-screen edge and reset have been observed, take one
        // final reading before sharing the page-repair stop/suspend lock.
        internal static bool RepairMode(int original, CommandPipe commands, Func<int> read, Action write)
        {
            if (read() != original) throw new InvalidOperationException("Material changed.");
            return commands.TryRepairPage(write);
        }

        internal static void Repair(bool marked, bool changed, int original, CommandPipe commands, Func<int> read, Action write)
        {
            if (commands == null) throw new ArgumentNullException("commands");
            if (!marked || !changed || original != 2) throw new InvalidOperationException("Not an active page material.");
            int current = read();
            if (current == 2)
            {
                if (!commands.TryRepairPage(write)) return;
            }
            else if (current != 3) throw new InvalidOperationException("Material changed.");
            if (read() != 3) throw new InvalidOperationException("Material readback failed.");
        }
    }

    // UIA notifications can only wake the owner. They supply no evidence for
    // an Acrylic write. A fresh signal per activation isolates queued timers.
    internal sealed class FrameSignal : IDisposable
    {
        const int settleMs = 300;
        readonly object gate = new object();
        readonly Stopwatch settling = new Stopwatch();
        readonly Timer timer;
        bool disposed;
        TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>();

        internal FrameSignal()
        {
            timer = new Timer(OnSettled, null, Timeout.Infinite, Timeout.Infinite);
        }

        internal Task Pending { get { lock (gate) return ready.Task; } }

        internal void Notify(AutomationProperty property, object value)
        {
            if (property == AutomationElement.BoundingRectangleProperty ||
                property == WindowPattern.WindowVisualStateProperty)
            {
                Settle();
                return;
            }
            if (!(value is bool) || !(property == AutomationElement.HasKeyboardFocusProperty && (bool)value ||
                property == AutomationElement.IsOffscreenProperty && !(bool)value)) return;
            lock (gate)
                if (!disposed && !settling.IsRunning) ready.TrySetResult(false);
        }

        internal void Settle()
        {
            lock (gate)
            {
                if (disposed) return;
                settling.Restart();
                timer.Change(settleMs, Timeout.Infinite);
            }
        }

        void OnSettled(object state)
        {
            lock (gate)
            {
                if (disposed || !settling.IsRunning) return;
                // A second resize may have arrived after this callback queued.
                long remaining = settleMs - settling.ElapsedMilliseconds;
                if (remaining > 0) { timer.Change((int)remaining, Timeout.Infinite); return; }
                settling.Reset();
                ready.TrySetResult(true);
            }
        }

        internal bool ConsumeActivation()
        {
            lock (gate)
            {
                if (!ready.Task.IsCompleted) return false;
                bool activation = !ready.Task.Result;
                ready = new TaskCompletionSource<bool>();
                return activation;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                timer.Dispose();
            }
        }
    }

    public sealed partial class Desktop : IDisposable
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rectangle rect);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public Rectangle Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        delegate bool Enumerate(IntPtr h, IntPtr arg);
        [DllImport("user32.dll")] static extern bool EnumWindows(Enumerate visit, IntPtr arg);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern int GetClassName(IntPtr h, StringBuilder name, int count);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Rectangle rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point pt);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll", SetLastError=true)] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpi);
        [DllImport("kernel32.dll", ExactSpelling=true)]
        static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", ExactSpelling=true)]
        static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern int GetApplicationUserModelId(SafeProcessHandle process, ref int length, StringBuilder name);
        [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        static extern int GetPackageFullName(SafeProcessHandle process, ref int length, StringBuilder name);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int id, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int id, ref int value, int size);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr h, string key, IntPtr value);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr h, string key);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr h, string key);

        const int Backdrop = 38;
        const string Marker = "GPT-Prism.NativeGlass.Owner";
        readonly IntPtr cookie = new IntPtr(new Random().Next(1, int.MaxValue));
        readonly IntPtr oldDpi;
        readonly int owner;
        readonly long started;
        readonly string package;
        readonly string executable;
        readonly bool requireFocus;
        bool marked, changed, disposed;
        bool fullScreen;
        AutomationElement observed;
        volatile FrameSignal geometry;
        public IntPtr Handle { get; private set; }
        public int Original { get; private set; }
        public uint Dpi { get; private set; }
        public Rectangle Bounds { get; private set; }

        public static IntPtr Foreground() { return GetForegroundWindow(); }
        public int Owner { get { return owner; } }

        // Use the UIA-verified primary window, never Process.MainWindowHandle
        // (the avatar overlay can be reported as the main window).
        public static bool Focus(IntPtr handle, int ownerId)
        {
            int pid;
            return GetWindowThreadProcessId(handle, out pid) != 0 && pid == ownerId &&
                IsWindowVisible(handle) && !IsIconic(handle) &&
                (Foreground() == handle || SetForegroundWindow(handle));
        }

        public static IntPtr[] WindowsFor(int ownerId)
        {
            var found = new System.Collections.Generic.List<IntPtr>();
            if (!EnumWindows(delegate(IntPtr h, IntPtr unused)
            {
                int pid;
                if (GetWindowThreadProcessId(h, out pid) != 0 && pid == ownerId && IsWindowVisible(h))
                    found.Add(h);
                return true;
            }, IntPtr.Zero)) throw new InvalidOperationException("Enumeration failed.");
            return found.ToArray();
        }

        public static bool SupportedPower()
        {
            Power power;
            return GetSystemPowerStatus(out power) && power.Saving == 0;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Power
        {
            public byte Line, Battery, Percent, Saving;
            public uint Lifetime, Full;
        }
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power power);

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, bool sort,
            int family, int tableClass, int reserved);

        // Recheck one pinned endpoint during a page repair. No discovery,
        // cached owner or fallback to a partial snapshot on an API failure.
        public static bool OwnsOnlyLoopbackListener(int port, int owner)
        {
            if (port < 1024 || port > 65535 || owner <= 0) return false;
            try
            {
                return CheckListeners(port, owner, false) && CheckListeners(port, owner, true);
            }
            catch { return false; }
        }

        static bool CheckListeners(int port, int owner, bool ipv6)
        {
            const int ownerPidListener = 3, afInet = 2, afInet6 = 23;
            const uint insufficientBuffer = 122;
            int capacity = 8192;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                byte[] table = new byte[capacity];
                try
                {
                    int size = capacity;
                    uint error = GetExtendedTcpTable(table, ref size, false, ipv6 ? afInet6 : afInet,
                        ownerPidListener, 0);
                    if (error == insufficientBuffer && size > capacity && size <= 1024 * 1024)
                    {
                        capacity = size;
                        continue;
                    }
                    if (error != 0 || size < 4 || size > capacity) return false;
                    // DWORD count followed by MIB_TCP[6]ROW_OWNER_PID rows.
                    // Only inspect the network-order port on unrelated rows.
                    int stride = ipv6 ? 56 : 24;
                    int count = BitConverter.ToInt32(table, 0);
                    if (count < 0 || count > (size - 4) / stride) return false;
                    bool found = false;
                    for (int index = 0, row = 4; index < count; index++, row += stride)
                    {
                        int local = row + (ipv6 ? 20 : 8);
                        if ((table[local] << 8 | table[local + 1]) != port) continue;
                        if (ipv6 || found || BitConverter.ToInt32(table, row) != 2 ||
                            table[row + 4] != 127 || table[row + 5] != 0 ||
                            table[row + 6] != 0 || table[row + 7] != 1 ||
                            BitConverter.ToInt32(table, row + 20) != owner) return false;
                        found = true;
                    }
                    return ipv6 || found;
                }
                finally { Array.Clear(table, 0, table.Length); }
            }
            return false;
        }

        internal static bool MatchesProcessImage(SafeProcessHandle process, long start, string path)
        {
            long created, exited, kernel, user;
            if (process.IsInvalid || process.IsClosed || String.IsNullOrEmpty(path) || path.Length >= 32768 ||
                !GetProcessTimes(process, out created, out exited, out kernel, out user) || created != start) return false;
            // The API requires room for the terminator and returns the length without it.
            int length = path.Length + 1;
            var image = new StringBuilder(length);
            return QueryFullProcessImageNameW(process, 0, image, ref length) && length == path.Length &&
                String.Equals(image.ToString(), path, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsOriginalProcess(int pid, long start, string fullName, string path)
        {
            if (pid <= 0) return false;
            // Recheck the complete identity on one handle each time. Enumerating
            // modules through Process.MainModule stalls the DWM read/write path.
            const int queryLimitedInformation = 0x1000;
            using (var process = OpenProcess(queryLimitedInformation, false, pid))
            {
                if (!MatchesProcessImage(process, start, path)) return false;
                var name = new StringBuilder(256);
                int n = name.Capacity;
                if (GetApplicationUserModelId(process, ref n, name) != 0 ||
                    name.ToString() != "OpenAI.Codex_2p2nqsd0c76g0!App") return false;
                n = name.Capacity;
                return GetPackageFullName(process, ref n, name) == 0 && name.ToString() == fullName;
            }
        }

        public Desktop(string packageFullName, string path)
            : this(packageFullName, path, Foreground(), true) {}

        // The manager can be foreground while its verified client is behind
        // the menu. Experiments that sample the screen always require focus.
        public Desktop(string packageFullName, string path, IntPtr target, bool foreground)
        {
            Handle = target;
            requireFocus = foreground;
            package = packageFullName;
            executable = path;
            if (Handle == IntPtr.Zero || GetWindowThreadProcessId(Handle, out owner) == 0)
                throw new InvalidOperationException("No active window.");
            using (var p = Process.GetProcessById(owner)) started = p.StartTime.ToFileTimeUtc();
            oldDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (oldDpi == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { CaptureBaseline(); }
            catch { Dispose(); throw; }
        }

        // The user can move the window or change its appearance while idle.
        // Each activation restores to its own freshly verified starting point.
        public void CaptureBaseline()
        {
            if (changed || geometry != null || !Same()) throw new InvalidOperationException("Window busy or changed.");
            Bounds = GetBounds();
            Dpi = GetDpiForWindow(Handle);
            Check();
            Original = Read();
            if (Original < 0 || Original > 4)
                throw new InvalidOperationException("No safe off baseline.");
        }

        bool Same()
        {
            int pid;
            if (disposed || GetWindowThreadProcessId(Handle, out pid) == 0 || pid != owner ||
                (marked && GetProp(Handle, Marker) != cookie)) return false;
            var name = new StringBuilder(256);
            return IsOriginalProcess(pid, started, package, executable) &&
                GetClassName(Handle, name, name.Capacity) > 0 && name.ToString() == "Chrome_WidgetWin_1";
        }

        Rectangle GetBounds()
        {
            Rectangle rect;
            var origin = new Point();
            // Client rect starts at (0,0), so right and bottom equal width and height.
            if (!GetClientRect(Handle, out rect) || !ClientToScreen(Handle, ref origin))
                throw new InvalidOperationException("No usable client area.");
            return new Rectangle(origin, rect.Size);
        }

        // Any nonempty client area can use the material. Position, size and
        // DPI must still match the snapshot taken for this activation.
        public static bool MatchesGeometry(Rectangle bounds, uint dpi, Rectangle current, uint currentDpi)
        {
            return dpi != 0 && currentDpi == dpi && bounds == current && bounds.Width > 0 && bounds.Height > 0;
        }

        public void Check() { CheckWindow(false); }

        void CheckVisible()
        {
            int cloak;
            if (!Same()) throw new InvalidOperationException("Window identity changed.");
            if (requireFocus && Foreground() != Handle) throw new InvalidOperationException("Lost foreground.");
            if (IsIconic(Handle)) throw new InvalidOperationException("Minimized.");
            if (!IsWindowVisible(Handle)) throw new InvalidOperationException("Hidden.");
            Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(Handle, 14, out cloak, 4));
            if (cloak != 0) throw new InvalidOperationException("Cloaked: " + cloak);
        }

        void CheckWindow(bool beforeWrite)
        {
            CheckVisible();
            Rectangle current = GetBounds();
            uint currentDpi = GetDpiForWindow(Handle);
            if (!MatchesGeometry(Bounds, Dpi, current, currentDpi))
            {
                // Only a valid move/resize of the same pinned, untouched
                // window is retryable. An empty area or failed DPI read is not.
                if (beforeWrite && marked && !changed && Original != 3 && Read() == Original &&
                    Dpi != 0 && Bounds.Width > 0 && Bounds.Height > 0 &&
                    currentDpi != 0 && current.Width > 0 && current.Height > 0)
                    throw new GeometryChangedBeforeWriteException();
                throw new InvalidOperationException("Window geometry changed.");
            }
        }

        // Order renderer activations against the DWM readback itself, even
        // when the worker or its pipe is briefly busy after a rapid switch.
        public long AcrylicReadAt { get; private set; }

        public int Read()
        {
            int value;
            if (!Same()) throw new InvalidOperationException("Window identity changed.");
            Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(Handle, Backdrop, out value, 4));
            if (value == 3) AcrylicReadAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return value;
        }

        // Hold only an identity property across standby. Windows removes it
        // on destruction, including when this PID later reuses the same HWND.
        public void Pin()
        {
            if (marked || !Same() || GetProp(Handle, Marker) != IntPtr.Zero ||
                !SetProp(Handle, Marker, cookie)) throw new InvalidOperationException("Window busy or changed.");
            marked = true;
            if (!Same()) throw new InvalidOperationException("Window identity changed.");
        }

        public bool IsBound() { return marked && Same(); }

        public int Apply()
        {
            CheckWindow(true);
            if (Original == 3 || changed || Read() != Original) throw new InvalidOperationException("Window busy or changed.");
            if (!marked) Pin();
            CheckWindow(true);
            if (Read() != Original) throw new InvalidOperationException("Window changed.");
            fullScreen = IsFullScreen();
            int requested = 3; // DWMSBT_TRANSIENTWINDOW
            int hr = DwmSetWindowAttribute(Handle, Backdrop, ref requested, 4);
            changed = hr == 0;
            return hr;
        }

        bool IsFullScreen()
        {
            Rectangle rect;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetWindowRect(Handle, out rect) || !GetMonitorInfo(MonitorFromWindow(Handle, 2), ref info))
                throw new InvalidOperationException("Cannot classify window mode.");
            // Both rectangles are Win32 RECTs in physical screen coordinates.
            return !IsZoomed(Handle) && rect == info.Monitor;
        }

        public Task WatchGeometry()
        {
            if (geometry != null || !Same()) throw new InvalidOperationException("Window busy or changed.");
            // UI Automation can take several seconds to detach and reconnect.
            // Subscribe once per verified HWND. Only an active effect arms the
            // timer, and a callback from a previous activation cannot wake it.
            if (observed == null)
            {
                observed = AutomationElement.FromHandle(Handle);
                Automation.AddAutomationPropertyChangedEventHandler(observed, TreeScope.Element, OnFrameChanged,
                    AutomationElement.BoundingRectangleProperty, WindowPattern.WindowVisualStateProperty,
                    AutomationElement.IsOffscreenProperty, AutomationElement.HasKeyboardFocusProperty);
            }
            geometry = new FrameSignal();
            return geometry.Pending;
        }

        public void UnwatchGeometry()
        {
            FrameSignal active = geometry;
            geometry = null;
            if (active != null) active.Dispose();
            if (disposed && observed != null)
            {
                Automation.RemoveAutomationPropertyChangedEventHandler(observed, OnFrameChanged);
                observed = null;
            }
        }

        void OnFrameChanged(object sender, AutomationPropertyChangedEventArgs args)
        {
            FrameSignal active = geometry;
            if (active != null) active.Notify(args.Property, args.NewValue);
        }

        void WriteAcrylic()
        {
            int value = 3;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(Handle, Backdrop, ref value, 4));
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string name, int flags, int access);
        [DllImport("kernel32.dll")]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr callback, IntPtr data, bool resume);
        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(SafeWaitHandle timer, int timeout);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int button);
        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public int Size; public uint Tick; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput input);
        [StructLayout(LayoutKind.Sequential)]
        struct HighContrast { public int Size, Flags; public IntPtr Scheme; }
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        static extern bool SystemParametersInfo(int action, int size, ref HighContrast info, int flags);

        static bool AllowsGlass()
        {
            var contrast = new HighContrast { Size = Marshal.SizeOf(typeof(HighContrast)) };
            return SupportedPower() && SystemParametersInfo(0x42, contrast.Size, ref contrast, 0) &&
                (contrast.Flags & 1) == 0 && object.Equals(1, Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "EnableTransparency", null));
        }

        bool firstNavigation = true;
        public sealed class NavigationStart
        {
            internal readonly Rectangle Bounds;
            internal readonly uint Dpi, Input;
            internal readonly int Material;
            public Stopwatch Probing { get; internal set; }
            internal NavigationStart(Rectangle bounds, uint dpi, uint input, int material)
            {
                Bounds = bounds; Dpi = dpi; Input = input; Material = material;
            }
        }

        // Capture input and geometry before the first read. A second user
        // action while the worker validates the binding cancels the preview.
        public NavigationStart BeginNavigation()
        {
            var input = new LastInput { Size = Marshal.SizeOf(typeof(LastInput)) };
            if (!marked || !changed || Original != 2 || geometry == null || Foreground() != Handle ||
                !GetLastInputInfo(ref input) || GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0) return null;
            Rectangle position = GetBounds();
            uint dpi = GetDpiForWindow(Handle);
            if (position.Width <= 0 || position.Height <= 0 || dpi == 0) return null;
            return new NavigationStart(position, dpi, input.Tick, Read());
        }

        // .NET Framework's UTC clock can lag the renderer by several ms.
        // Use the same high-resolution UTC time base for both age checks.
        // Never extend a gesture by subtracting a guessed clock offset.
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern void GetSystemTimePreciseAsFileTime(out long time);
        public static long NavigationAge(long clicked)
        {
            long time;
            GetSystemTimePreciseAsFileTime(out time);
            return (time - 116444736000000000L) / 10000L - clicked;
        }

        // Resolve the Windows APIs and compile the short polling path at
        // connection time, before the first click can race assembly loading.
        // No gesture, input snapshot or authority to write is retained.
        public void PrepareNavigation(int port)
        {
            if (!Same() || !OwnsOnlyLoopbackListener(port, owner))
                throw new InvalidOperationException("Navigation owner changed.");
            NavigationAge(0);
            using (var timer = CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x100002))
            {
                if (timer.IsInvalid) return; // Normal page verification remains available.
                long due = -3000;
                if (!SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) return;
                WaitForSingleObject(timer, 30);
            }
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(new Func<NavigationStart>(BeginNavigation));
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(
                new Func<CommandPipe, Process, Task, int, long, NavigationStart, bool>(PreviewNavigation));
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(
                new Func<CommandPipe, int, Func<double>, Func<bool>, Func<bool>, Func<int>, Func<bool>, Action, Action, bool>(
                    NavigationRepair.Run));
        }

        // Use cheap HWND checks during the bounded poll. Verify the process
        // image, package, creation time, port, geometry and policy at each edge.
        public bool PreviewNavigation(CommandPipe commands, Process renderer, Task receipt, int port, long clicked, NavigationStart initial)
        {
            var clock = Stopwatch.StartNew();
            long age = NavigationAge(clicked);
            if (initial == null || age < -1 || age >= NavigationRepair.Lifetime || !marked || !changed ||
                Original != 2 || geometry == null || !Same() || Foreground() != Handle) return false;
            var input = new LastInput { Size = Marshal.SizeOf(typeof(LastInput)) };
            // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, local unnamed timer.
            using (var timer = CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x100002))
            {
                if (timer.IsInvalid) return false;
                Action confirmFirst = null;
                if (firstNavigation)
                {
                    confirmFirst = delegate {
                        // A cancelled probe must not consume the first proof.
                        firstNavigation = false;
                        initial.Probing = Stopwatch.StartNew();
                        if (!renderer.StandardInput.WriteLineAsync("confirm-nav").Wait(1000))
                            throw new TimeoutException("Navigation proof stalled.");
                    };
                }
                return NavigationRepair.Run(commands, initial.Material,
                    () => Math.Max(0L, age) + clock.Elapsed.TotalMilliseconds,
                    delegate {
                        long due = -3000; // relative 300 us, local timer only
                        return SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false) &&
                            WaitForSingleObject(timer, 30) == 0;
                    },
                    delegate {
                        int pid;
                        return !receipt.IsCompleted && !commands.Available.IsCompleted &&
                            Foreground() == Handle && GetWindowThreadProcessId(Handle, out pid) != 0 &&
                            pid == owner && GetProp(Handle, Marker) == cookie &&
                            GetLastInputInfo(ref input) && input.Tick == initial.Input &&
                            GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0;
                    },
                    delegate {
                        int value;
                        Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(Handle, Backdrop, out value, 4));
                        return value;
                    },
                    delegate {
                        if (renderer.HasExited || !AllowsGlass() || !OwnsOnlyLoopbackListener(port, owner)) return false;
                        CheckVisible();
                        return MatchesGeometry(initial.Bounds, initial.Dpi, GetBounds(), GetDpiForWindow(Handle)) &&
                            IsFullScreen() == fullScreen;
                    }, WriteAcrylic, confirmFirst);
            }
        }

        public Task CheckMaterial(CommandPipe commands)
        {
            bool activation = geometry.ConsumeActivation();
            int current = Read();
            if (!IsIconic(Handle) && IsWindowVisible(Handle))
            {
                bool mode = IsFullScreen();
                // A focus event can precede the first bounds notification.
                // Leave the mode edge intact until the F11 transition settles.
                if (activation && mode != fullScreen && (current == 3 || current == Original))
                {
                    geometry.Settle();
                    return geometry.Pending;
                }
                // The Store client resets its material on F11. Repair only the
                // exact saved value on that transition, never unrelated edits.
                if (mode != fullScreen && current == Original && marked && changed)
                {
                    if (!PageMaterial.RepairMode(Original, commands, Read, WriteAcrylic)) return geometry.Pending;
                    current = Read();
                }
                fullScreen = mode;
            }
            if (PageMaterial.IsReset(marked, changed, Original, current)) throw new MaterialChangedException();
            if (current != 3) throw new InvalidOperationException("Material changed.");
            return geometry.Pending;
        }

        int ReadPageMaterial()
        {
            // Moving since activation is fine. Check the current frame, not the
            // old activation rectangle, and verify the pin again in Read().
            CheckVisible();
            Rectangle bounds = GetBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0 || GetDpiForWindow(Handle) == 0)
                throw new InvalidOperationException("No usable client area.");
            return Read();
        }

        public bool CanRepairPageMaterial()
        {
            try { return PageMaterial.IsReset(marked, changed, Original, ReadPageMaterial()); }
            catch { return false; }
        }

        // The worker verifies a page transition and the entire original CDP
        // binding before calling this. A probe never grants a later write.
        public Task RepairPageMaterial(CommandPipe commands)
        {
            PageMaterial.Repair(marked, changed, Original, commands, ReadPageMaterial, WriteAcrylic);
            geometry.ConsumeActivation();
            return geometry.Pending;
        }

        public string Restore()
        {
            if (!marked || !changed) return "no-write";
            if (!Same()) return "window-lost";
            int current = Read();
            if (current != 3)
            {
                changed = false; // A later Dispose must not reclaim a user change.
                return current == Original ? "already-restored" : "conflict-preserved";
            }
            int value = Original;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(Handle, Backdrop, ref value, 4));
            if (Read() != Original) throw new InvalidOperationException("Restore readback failed.");
            changed = false;
            return "original";
        }

        public void Dispose()
        {
            if (disposed) return;
            try { Restore(); }
            finally
            {
                if (marked && GetProp(Handle, Marker) == cookie) RemoveProp(Handle, Marker);
                SetThreadDpiAwarenessContext(oldDpi);
                disposed = true;
                UnwatchGeometry();
            }
        }
    }
}
