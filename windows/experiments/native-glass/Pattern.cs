// Windows PowerShell 5.1 Add-Type. No screen capture or writes to the foreground window.
using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Prism.Glass
{
    // The caller verifies the target identity. Only our own surface is positioned or hidden.
    public sealed class Pattern : IDisposable
    {
        private readonly Thread thread;
        private Surface surface;
        private bool disposed;
        private static readonly string[] Frames = { "Red", "Green", "Blue", "Stripes", "Gray", "Split" };
        private static readonly Color[] Colors = { Color.Red, Color.Lime, Color.Blue, Color.Black, Color.Gray, Color.Red };

        // Draws the same pattern to either the test surface or a synthetic in-memory fixture.
        public static void Draw(Graphics canvas, Size size, string name)
        {
            int index = Array.IndexOf(Frames, name);
            if (index < 0) throw new ArgumentException("Unknown pattern.", "name");
            canvas.Clear(Colors[index]);
            if (name == "Split")
                canvas.FillRectangle(Brushes.Blue, size.Width * 74 / 100 + 96, 0, size.Width, size.Height);
            if (name == "Stripes")
                for (int x = 0; x < size.Width; x += 4)
                    canvas.FillRectangle(Brushes.White, x, 0, 2, size.Height);
        }

        // A private message loop keeps the cycle and focus guard running while PowerShell sleeps.
        public Pattern()
        {
            Exception failure = null;
            using (var ready = new ManualResetEventSlim())
            {
                thread = new Thread(delegate()
                {
                    try
                    {
                        if (SetThreadDpiAwarenessContext(new IntPtr(-4)) == IntPtr.Zero) // Per-monitor v2
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        surface = new Surface();
                        surface.CreateHandleForDispatch();
                    }
                    catch (Exception error) { failure = error; }
                    finally { ready.Set(); }
                    using (surface)
                    {
                        if (failure == null) Application.Run();
                    }
                });
                thread.IsBackground = true;
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait();
            }
            if (failure != null) throw new InvalidOperationException("Cannot start pattern window.", failure);
        }

        private void Run(Action action)
        {
            if (disposed) throw new ObjectDisposedException("Pattern");
            surface.Invoke(action);
        }

        public void ShowBehind(IntPtr target) { Run(delegate { surface.Place(target); }); }
        public void Hide() { Run(surface.Remove); }
        public void SetFrame(string frame) { Run(delegate { surface.SelectFrame(frame); }); }
        public void StartCycle(int milliseconds) { Run(delegate { surface.Cycle(milliseconds); }); }

        public string CurrentFrame
        {
            get
            {
                string frame = null;
                Run(delegate { frame = surface.VisibleFrame; });
                return frame;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            Run(delegate { surface.Remove(); Application.ExitThread(); });
            disposed = true;
            if (!thread.Join(5000)) throw new TimeoutException("Pattern thread did not exit.");
        }

        private sealed class Surface : Form
        {
            private readonly Timer cycle = new Timer();
            private readonly Timer guard = new Timer { Interval = 500 };
            private IntPtr target;
            private int frame = 4;
            private int painted = -1;

            internal Surface()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                AutoScaleMode = AutoScaleMode.None;
                DoubleBuffered = true;
                guard.Tick += delegate { if (!InPosition()) Remove(); };
                cycle.Tick += delegate
                {
                    if (!InPosition()) { Remove(); return; }
                    frame = (frame + 1) % 5; // Split is manual only.
                    Refresh();
                };
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    var p = base.CreateParams;
                    p.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                    return p;
                }
            }

            internal void CreateHandleForDispatch() { CreateHandle(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Draw(e.Graphics, ClientSize, Frames[frame]);
                painted = frame;
            }

            private bool InPosition()
            {
                if (target == IntPtr.Zero || target != GetForegroundWindow() || IsIconic(target)
                    || !IsWindowVisible(Handle)) return false;
                // WinForms can insert invisible dispatch windows in the Z order.
                // The first *visible* predecessor must still be the target.
                var above = Handle;
                for (int i = 0; i < 64; i++)
                {
                    above = GetWindow(above, 3); // GW_HWNDPREV
                    if (above == IntPtr.Zero) return false;
                    if (IsWindowVisible(above)) return above == target;
                }
                return false;
            }

            internal string VisibleFrame { get { return InPosition() && painted == frame ? Frames[frame] : null; } }

            internal void Place(IntPtr hwnd)
            {
                Remove();
                RECT rect;
                if (hwnd == IntPtr.Zero || hwnd != GetForegroundWindow() || IsIconic(hwnd)
                    || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out rect)
                    || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                    throw new InvalidOperationException("A visible foreground window is required.");

                target = hwnd;
                frame = 4;
                try
                {
                    // SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER
                    if (!SetWindowPos(Handle, hwnd, rect.Left, rect.Top, rect.Right - rect.Left,
                        rect.Bottom - rect.Top, 0x10 | 0x40 | 0x200))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    SelectFrame("Gray");
                    guard.Start();
                }
                catch { Remove(); throw; }
            }

            internal void SelectFrame(string name)
            {
                int next = Array.IndexOf(Frames, name);
                if (next < 0) throw new ArgumentException("Unknown pattern.", "name");
                if (!InPosition())
                {
                    Remove();
                    throw new InvalidOperationException("Pattern is not behind the foreground window.");
                }
                cycle.Stop();
                frame = next;
                painted = -1;
                Refresh();
                if (painted != frame)
                {
                    Remove();
                    throw new InvalidOperationException("Pattern could not be painted.");
                }
            }

            internal void Cycle(int milliseconds)
            {
                if (milliseconds < 100 || milliseconds > 10000)
                    throw new ArgumentOutOfRangeException("milliseconds");
                SelectFrame("Red");
                cycle.Interval = milliseconds;
                cycle.Start();
            }

            internal void Remove()
            {
                guard.Stop();
                cycle.Stop();
                ShowWindow(Handle, 0); // SW_HIDE
                target = IntPtr.Zero;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { guard.Dispose(); cycle.Dispose(); }
                base.Dispose(disposing);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    }

    // A diagnostic only. Confirm stripe visibility without the foreground window, its movement,
    // foreground sharpness and the off/on/off comparison separately on the composed desktop.
    public sealed class Signal
    {
        public double Response { get; private set; }
        public double StripeContrast { get; private set; }
        // Require an 8-level change on every channel and at least 4x attenuation of fine detail
        // relative to that change. Plain uniform alpha scales both signals together.
        public bool ConsistentWithBlur { get { return Response >= 8 && StripeContrast <= Response / 4; } }

        private Signal() {}

        // rgb is the same patch's mean RGB for Red, Green and Blue (nine 0..255 samples).
        // stripeContrast is max - min of the four mean intensities by physical x modulo 4
        // on the Stripes frame. Use the original pixel grid, without scaling or subsampling.
        public static Signal Measure(double[] rgb, double stripeContrast)
        {
            if (rgb == null || rgb.Length != 9) throw new ArgumentException("Expected three RGB means.");
            foreach (double value in rgb)
                if (!(value >= 0 && value <= 255)) throw new ArgumentOutOfRangeException("rgb");
            if (!(stripeContrast >= 0 && stripeContrast <= 255))
                throw new ArgumentOutOfRangeException("stripeContrast");

            double response = 255;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    if (i != j) response = Math.Min(response, rgb[3 * i + i] - rgb[3 * j + i]);
            return new Signal { Response = response, StripeContrast = stripeContrast };
        }

        public static bool AcrossWindow(Signal main, Signal title, Signal sidebar)
        {
            return main != null && title != null && sidebar != null &&
                   main.ConsistentWithBlur && title.ConsistentWithBlur && sidebar.ConsistentWithBlur;
        }
    }
}
