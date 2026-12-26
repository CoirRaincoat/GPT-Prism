using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CodexDreamSkin.Manager;

internal sealed partial class MainForm
{
  [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
  private static extern bool ReadSystemSetting(uint action, uint parameter, out int value, uint flags);

  internal static bool MotionEnabled =>
    !SystemInformation.HighContrast && !SystemInformation.TerminalServerSession &&
    ReadSystemSetting(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out int enabled, 0) && enabled != 0;

  internal static Color Blend(Color from, Color to, float amount)
  {
    int Mix(byte a, byte b) => (int)MathF.Round(a + (b - a) * amount);
    return Color.FromArgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
  }

  private static void AnimateText(Label label)
  {
    // A small wash over the new text leaves the layout, color and accessible
    // name intact even when status updates arrive on consecutive frames.
    var arrival = new Motion(label);
    label.TextChanged += (_, _) =>
    {
      if (!label.Visible || !MotionEnabled) return;
      arrival.Snap(1);
      arrival.To(0, 150);
    };
    label.Paint += (_, e) =>
    {
      if (arrival.Current <= 0) return;
      using var tint = new SolidBrush(Color.FromArgb((int)(105 * arrival.Current), label.Parent?.BackColor ?? Surface));
      e.Graphics.FillRectangle(tint, label.ClientRectangle);
    };
  }

  // Animate paint values only. A rapid change reverses from the current frame.
  // Each timer is created on first use and stopped as soon as it settles.
  internal sealed class Motion
  {
    private readonly Control _owner;
    private readonly Action _render;
    private readonly bool _easeInOut;
    private System.Windows.Forms.Timer? _clock;
    private long _start;
    private float _elapsed;
    private int _duration;
    private float _from, _target;
    public float Current { get; private set; }

    public Motion(Control owner, Action? render = null, bool easeInOut = false)
    {
      _owner = owner;
      _easeInOut = easeInOut;
      _render = render ?? owner.Invalidate;
      owner.Disposed += (_, _) => _clock?.Dispose();
      owner.VisibleChanged += (_, _) => { if (!owner.Visible) Snap(_target); };
    }

    public void Snap(float value)
    {
      _clock?.Stop();
      _target = value;
      if (Current == value) return;
      Current = value;
      if (_owner.IsHandleCreated && !_owner.IsDisposed) _render();
    }

    public void To(float value, int milliseconds = 145)
    {
      if (value == _target) return;
      if (_owner.IsDisposed || !_owner.IsHandleCreated || !_owner.Visible || !MotionEnabled || value == Current)
      {
        Snap(value);
        return;
      }
      if (_clock == null)
      {
        _clock = new System.Windows.Forms.Timer { Interval = 15 };
        _clock.Tick += Advance;
      }
      _from = Current;
      _target = value;
      _elapsed = 0;
      _start = Stopwatch.GetTimestamp();
      _duration = milliseconds;
      _clock.Start();
    }

    private void Advance(object? sender, EventArgs e)
    {
      long now = Stopwatch.GetTimestamp();
      float delta = (float)Stopwatch.GetElapsedTime(_start, now).TotalMilliseconds;
      _start = now;
      // Opening the drawer creates native controls on the first click. Cap
      // catch-up on a delayed tick so the preview never jumps across the pane.
      _elapsed += _easeInOut ? Math.Min(delta, 24f) : delta;
      float remaining = 1 - _elapsed / _duration;
      if (remaining <= 0) { Snap(_target); return; }
      float weight = remaining * remaining * (_easeInOut ? 3 - 2 * remaining : remaining);
      Current = _target + (_from - _target) * weight;
      _render();
    }
  }

  private sealed class ParameterSlider : Control
  {
    private readonly Motion _position, _highlight;
    private int _value;
    private SliderDrag? _drag;
    private bool Dragging => _drag != null;
    private bool _dirty, _inside;
    public event Action? Adjusted;
    public event Action? Committed;

    public ParameterSlider()
    {
      _position = new Motion(this);
      _highlight = new Motion(this);
      TabStop = true;
      DoubleBuffered = true;
      Cursor = Cursors.Hand;
      AccessibleRole = AccessibleRole.Slider;
      SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
    }

    public int Value
    {
      get => _value;
      set => SetValue(value, animate: true);
    }

    private void SetValue(int value, bool animate)
    {
      var next = Math.Clamp(value, 0, 100);
      if (animate) _position.To(next, 105);
      else _position.Snap(next);
      if (next == _value) return;
      _value = next;
      _dirty = true;
      Adjusted?.Invoke();
      if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }

    public void SettleVisual()
    {
      _position.Snap(Value);
      _highlight.Snap(0);
    }

    public void SyncValue(int value)
    {
      if (Dragging) return;
      _value = Math.Clamp(value, 0, 100);
      _dirty = false;
      _position.Snap(_value);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccess(this);
    private sealed class SliderAccess(ParameterSlider owner) : ControlAccessibleObject(owner)
    {
      public override string? Value
      {
        get => owner.Value + "%";
        set
        {
          if (owner.Enabled && int.TryParse(value?.TrimEnd('%'), out int v) && v is >= 0 and <= 100)
          {
            owner.Value = v;
            owner.Finish();
          }
        }
      }
    }

    private float Inset => DeviceDpi / 96f * 12;
    private float Span => Math.Max(1, Width - 2 * Inset);
    private float Pixel(float value) => Inset + Span * value / 100f;

    public void Finish()
    {
      if (!_dirty) return;
      _dirty = false;
      if (Enabled) Committed?.Invoke();
    }

    private void Highlight() => _highlight.To(Dragging ? 1 : _inside || Focused && ShowFocusCues ? .55f : 0, 115);

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _inside = true; Highlight(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _inside = false; Highlight(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
      base.OnMouseDown(e);
      if (e.Button != MouseButtons.Left || !Enabled) return;
      Focus();
      // Grabbing the edge of the thumb must not jump the stored percentage.
      bool grab = Math.Abs(e.X - Pixel(_position.Current)) <= Inset * .8f;
      float anchor = grab ? Value : Math.Clamp(100f * (e.X - Inset) / Span, 0, 100);
      _drag = new SliderDrag(e.X, anchor, ModifierKeys.HasFlag(Keys.Shift));
      Capture = true;
      Highlight();
      if (!grab) Value = (int)MathF.Round(anchor);
    }

    private void DragTo(int x)
    {
      if (_drag == null) return;
      var next = _drag.Move(x, Value, ModifierKeys.HasFlag(Keys.Shift), Inset, Width);
      if (next != Value) SetValue(next, animate: false);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
      base.OnMouseMove(e);
      DragTo(e.X);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
      if (!Enabled && Dragging) Capture = false;
      base.OnEnabledChanged(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
      base.OnMouseCaptureChanged(e);
      if (Dragging && !Capture)
      {
        _drag = null;
        Highlight();
        Finish();
      }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
      if (e.Button == MouseButtons.Left && Dragging)
      {
        DragTo(e.X);
        Capture = false;
      }
      base.OnMouseUp(e);
    }

    protected override bool IsInputKey(Keys keyData) =>
      (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or
        Keys.PageDown or Keys.PageUp || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
      base.OnKeyDown(e);
      if (Dragging) return;
      switch (e.KeyCode)
      {
        case Keys.Home: Value = 0; break;
        case Keys.End: Value = 100; break;
        case Keys.Left: case Keys.Down: Value--; break;
        case Keys.Right: case Keys.Up: Value++; break;
        case Keys.PageUp: Value += 10; break;
        case Keys.PageDown: Value -= 10; break;
        default: return;
      }
      e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (!Dragging) Finish(); }
    protected override void OnLostFocus(EventArgs e)
    {
      base.OnLostFocus(e);
      if (Dragging) Capture = false;
      Finish();
      Highlight();
      Invalidate();
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Highlight(); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
      if (Width <= 2 * Inset) return;
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      float s = DeviceDpi / 96f;
      float x = Pixel(_position.Current), y = Height / 2f;
      float emphasis = Enabled ? _highlight.Current : 0;
      float thickness = (5 + emphasis) * s;
      using var rail = new Pen(Color.FromArgb(57, 64, 91), thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      g.DrawLine(rail, Inset, y, Width - Inset, y);
      void Dot(Brush brush, float radius) => g.FillEllipse(brush, x - radius * s, y - radius * s, radius * s * 2, radius * s * 2);
      if (!Enabled)
      {
        using var disabled = new SolidBrush(Color.FromArgb(105, 114, 144));
        Dot(disabled, 6);
        return;
      }
      using var gradient = new LinearGradientBrush(ClientRectangle, Color.FromArgb(111, 201, 255), Color.FromArgb(184, 148, 255), 0f);
      using var progress = new Pen(gradient, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      g.DrawLine(progress, Inset, y, x, y);
      using var tick = new SolidBrush(Color.FromArgb((int)(115 + 110 * emphasis), TextPrimary));
      for (int i = 0; i <= 100; i += 25)
        g.FillEllipse(tick, Pixel(i) - s, y - s, s * 2, s * 2);
      if (emphasis > 0 || Focused && ShowFocusCues)
      {
        using var ring = new SolidBrush(Color.FromArgb(Focused && ShowFocusCues ? 98 : (int)(70 * emphasis), Accent));
        Dot(ring, 11 + emphasis * 3);
      }
      Dot(Brushes.White, 8.5f + emphasis);
      Dot(gradient, 5.5f + emphasis);
    }
  }
}
