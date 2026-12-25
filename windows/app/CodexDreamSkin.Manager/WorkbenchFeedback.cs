using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CodexDreamSkin.Manager;

internal sealed partial class MainForm
{
  private TaskCompletionSource<bool>? _confirmation;
  private FeedbackBar? _confirmationBar;
  private FeedbackBar? _warningBar;
  private long? _lastApproval;
  private string? _pendingWarning;

  // In particular, the saved-theme picker may be waiting on the same service
  // as the workbench. Its parent window cannot take focus until it returns.
  private Form FeedbackHost => OwnedForms.FirstOrDefault(form => form.Modal && form.Visible && !form.Disposing) ?? this;

  private void ShowInlineWarning(string message)
  {
    if (_exitRequested || Disposing || IsDisposed || _lifetime.IsCancellationRequested) return;
    // Never cover a question, change its wording or steal its keyboard focus.
    if (_confirmation != null || !Visible)
    {
      _pendingWarning = message;
      VisibleChanged -= ResumeWarning;
      VisibleChanged += ResumeWarning;
      return;
    }

    var host = FeedbackHost;
    if (_warningBar == null || _warningBar.IsDisposed || _warningBar.Parent != host)
    {
      _warningBar?.Dispose();
      var bar = _warningBar = new FeedbackBar(host, confirm: false);
      bar.Disposed += (_, _) => { if (_warningBar == bar) _warningBar = null; };
      bar.Dismiss.Click += (_, _) =>
      {
        if (_messageLabel.Text == bar.AccessibleName) ShowMessage(string.Empty, false);
        else bar.CloseCard();
      };
    }
    _warningBar.Display(message);
  }

  private void ResumeWarning(object? sender, EventArgs e)
  {
    if (!Visible || _confirmation != null || _pendingWarning == null) return;
    VisibleChanged -= ResumeWarning;
    var message = _pendingWarning;
    _pendingWarning = null;
    ShowInlineWarning(message);
  }

  private void HideInlineWarning()
  {
    VisibleChanged -= ResumeWarning;
    _pendingWarning = null;
    _warningBar?.CloseCard();
  }

  private bool DismissFeedback()
  {
    if (_confirmation != null)
    {
      _confirmationBar?.CloseCard();
      return true;
    }
    if (_warningBar is not { Visible: true } warning) return false;
    warning.Dismiss.PerformClick();
    return true;
  }

  private void CancelFeedback()
  {
    VisibleChanged -= ResumeWarning;
    _pendingWarning = null;
    _warningBar?.Cancel();
    _confirmationBar?.Cancel();
    _confirmation?.TrySetResult(false);
  }

  private async Task<bool> ConfirmCodexRestart(string message)
  {
    if (_exitRequested || Disposing || IsDisposed || _confirmation != null || _lifetime.IsCancellationRequested) return false;
    var host = FeedbackHost;
    if (host == this && (!Visible || WindowState == FormWindowState.Minimized)) ShowManager();
    if (!host.Enabled || !host.Visible || host.Disposing || host.IsDisposed) return false;

    _warningBar?.Cancel();
    using var bar = new FeedbackBar(host, confirm: true);
    _confirmationBar = bar;
    var choice = _confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
    try
    {
      bar.Closed += approved => choice.TrySetResult(approved);
      bar.Dismiss.Click += (_, _) => bar.CloseCard();
      bar.Proceed.Click += (_, _) =>
      {
        // Neither a click during entry nor the second half of a double click
        // on the previous prompt can authorize another operation.
        if (!bar.Ready || choice.Task.IsCompleted) return;
        long now = Environment.TickCount64;
        if (_lastApproval is long last && now - last < SystemInformation.DoubleClickTime) return;
        _lastApproval = now;
        bar.CloseCard(approved: true);
      };
      bar.Display(message);
      return await choice.Task && !_exitRequested && !host.IsDisposed && !host.Disposing && host.Visible &&
        host.Enabled && host.WindowState != FormWindowState.Minimized && !_lifetime.IsCancellationRequested;
    }
    finally
    {
      _confirmationBar = null;
      _confirmation = null;
      bar.Cancel();
      ResumeWarning(null, EventArgs.Empty);
    }
  }

  // Only our two sibling child HWNDs participate in the fade. No capture,
  // reparenting, resizing or opacity changes to the host, drawer or media.
  private class FeedbackLayer : Panel
  {
    private bool _layered;

    protected override CreateParams CreateParams
    {
      get
      {
        var styles = base.CreateParams;
        if (_layered) styles.ExStyle |= 0x80000; // WS_EX_LAYERED
        return styles;
      }
    }

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);

    public bool SetOpacity(byte alpha)
    {
      if (_layered != (alpha < 255))
      {
        _layered = alpha < 255;
        UpdateStyles();
      }
      // Restore ordinary hit testing and native text selection at rest.
      if (!_layered || SetLayeredWindowAttributes(Handle, 0, alpha, 2 /* LWA_ALPHA */)) return true;
      _layered = false;
      UpdateStyles();
      return false;
    }
  }

  private sealed class FeedbackBar : FeedbackLayer
  {
    private readonly Form _host;
    private readonly bool _confirm;
    private readonly FeedbackLayer _shade = new() { Visible = false, BackColor = Color.FromArgb(6, 8, 22) };
    private readonly TextBox _text = new()
    {
      ReadOnly = true, Multiline = true, WordWrap = true, BorderStyle = BorderStyle.None,
      BackColor = SurfaceRaised, ForeColor = TextPrimary, TabStop = true, TabIndex = 2,
      AccessibleName = Copy("操作提示", "Action details"),
    };
    private readonly WorkbenchSceneMotion _motion;
    private Control[] _siblings = [];
    private Control? _focus;
    private bool _wait, _open, _closing, _approved;
    public bool Ready => _open && !_closing && _motion.Current == 1 && Visible &&
      _host.Enabled && _host.WindowState != FormWindowState.Minimized;
    public DeskButton Dismiss { get; }
    public DeskButton Proceed { get; } = new(ActionGlyph.Apply) { Primary = true, TabIndex = 1 };
    public event Action<bool>? Closed;

    public FeedbackBar(Form host, bool confirm)
    {
      _host = host;
      _confirm = confirm;
      Visible = false;
      BackColor = SurfaceRaised;
      DoubleBuffered = true;
      AccessibleRole = confirm ? AccessibleRole.Dialog : AccessibleRole.Alert;
      Dismiss = new DeskButton(ActionGlyph.Close) { Primary = !confirm, TabIndex = 0 };
      Dismiss.Text = confirm ? Copy("取消", "Cancel") : Copy("关闭提示", "Dismiss");
      Dismiss.AccessibleName = Dismiss.Text;
      Proceed.Text = Copy("继续", "Continue");
      Proceed.AccessibleName = Proceed.Text;
      Proceed.Visible = confirm;
      Controls.AddRange([Dismiss, Proceed, _text]);
      _motion = new WorkbenchSceneMotion(this, Render);
      DpiChangedAfterParent += Arrange;
    }

    public void Display(string message)
    {
      if (_open && !_closing && AccessibleName == message) return;
      try
      {
        if (!_open)
        {
          _focus = _host.ActiveControl;
          _wait = _host.UseWaitCursor;
          _siblings = _host.Controls.Cast<Control>().Where(c => c != this && c != _shade && c.Enabled).ToArray();
          _open = true;
          _host.ClientSizeChanged += Arrange;
          _host.VisibleChanged += CheckHost;
          _host.FormClosing += Abort;
          _host.HandleDestroyed += Abort;
          if (Parent == null) _host.Controls.AddRange([_shade, this]);
          if (_confirm) _host.UseWaitCursor = false;
          foreach (var control in _siblings) control.Enabled = false;
        }
        _approved = _closing = false;
        AccessibleName = _text.Text = message;
        _text.Select(0, 0);
        Arrange(null, EventArgs.Empty);
        Show();
        // Creating a layered child can change its native z-order. Bring the
        // card above the shade only once both child handles are visible.
        _shade.BringToFront();
        BringToFront();
        Dismiss.Focus();
        _motion.To(true, 190);
        AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
      }
      catch
      {
        Cancel();
        throw;
      }
    }

    public void CloseCard(bool approved = false)
    {
      if (!_open) return;
      if (!approved) _approved = false;
      if (_closing) return;
      _approved = approved;
      _closing = true;
      _motion.To(false, 145, Finish);
    }

    private void CheckHost(object? sender, EventArgs e)
    {
      if (!_host.Visible) Cancel();
    }

    private void Abort(object? sender, EventArgs e) => Cancel();

    public void Cancel()
    {
      if (!_open) return;
      _approved = false;
      Finish();
    }

    private void Finish()
    {
      if (!_open) return;
      _open = false;
      _host.ClientSizeChanged -= Arrange;
      _host.VisibleChanged -= CheckHost;
      _host.FormClosing -= Abort;
      _host.HandleDestroyed -= Abort;
      bool approved = false;
      try
      {
        _motion.Snap(false);
        if (!_host.IsDisposed && !_host.Disposing)
        {
          if (!Disposing) Hide();
          if (!_shade.IsDisposed) _shade.Hide();
          foreach (var control in _siblings)
            if (!control.IsDisposed && control.Parent == _host) control.Enabled = true;
          if (_confirm) _host.UseWaitCursor = _wait;
          if (_host.Visible && _focus?.CanFocus == true) _focus.Focus();
          approved = _approved && _host.Visible && !_host.Disposing;
        }
      }
      finally
      {
        _focus = null;
        _siblings = [];
        Closed?.Invoke(approved);
      }
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing && !IsDisposed)
      {
        Cancel();
        if (!_host.Disposing) _shade.Dispose();
      }
      base.Dispose(disposing);
    }

    private int D(int n) => ScalePx(n, _host.DeviceDpi / 96f);

    private void Arrange(object? sender, EventArgs e)
    {
      if (!_open || _host.WindowState == FormWindowState.Minimized) return;
      var area = _host.ClientRectangle;
      int width = Math.Max(1, Math.Min(D(478), area.Width - D(32)));
      int padding = D(width < D(380) ? 18 : 26);
      int available = Math.Max(1, width - padding * 2);
      int top = D(72), footer = D(74);
      int limit = Math.Max(D(24), Math.Min(D(230), area.Height - D(32) - top - footer));
      var measured = TextRenderer.MeasureText(_text.Text, _text.Font, new Size(available, int.MaxValue),
        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
      int textHeight = measured.Width > available ? limit : Math.Clamp(measured.Height + D(8), D(24), limit);
      int height = top + textHeight + footer;
      _shade.Bounds = area;
      SetBounds((area.Width - width) / 2, (area.Height - height) / 2, width, height);
      _text.ScrollBars = measured.Height + D(4) > limit || measured.Width > available
        ? ScrollBars.Vertical : ScrollBars.None;
      _text.SetBounds(padding, top, available, textHeight);
      int gap = D(10), actions = _confirm ? 2 : 1;
      int button = Math.Max(1, Math.Min(D(124), (available - gap * (actions - 1)) / actions));
      Proceed.SetBounds(width - padding - button, height - D(58), button, D(38));
      Dismiss.SetBounds(_confirm ? Proceed.Left - gap - button : Proceed.Left, Proceed.Top, button, Proceed.Height);
      Render(_motion.Current);
    }

    private RectangleF Frame(float progress)
    {
      float inset = Math.Min((1 - progress) * D(16), Math.Min(Width, Height) / 3f);
      return new RectangleF(inset, inset * .6f, Width - inset * 2, Height - inset * 1.2f);
    }

    private void Render(float progress)
    {
      if (!_open || !_host.IsHandleCreated || _host.Disposing || IsDisposed || Disposing) return;
      // Reveal from the centre, keeping the text at its native DPI throughout.
      using var clip = Rounded(Frame(progress), D(20));
      Region = new Region(clip);
      _shade.Visible = _shade.SetOpacity((byte)MathF.Round(142 * progress));
      SetOpacity((byte)MathF.Round(255 * progress));
      if (Visible && _host.Controls.GetChildIndex(this) != 0) BringToFront();
      Invalidate(progress == 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      base.OnPaint(e);
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      var accent = _confirm ? Accent : Warning;
      int left = _text.Left;
      float scale = _host.DeviceDpi / 96f;
      var bounds = Frame(_motion.Current);
      bounds.Inflate(-scale, -scale);
      using var path = Rounded(bounds, D(19));
      using var edge = new Pen(Blend(SurfaceRaised, accent, .4f), scale);
      g.DrawPath(edge, path);
      using var disc = new SolidBrush(Blend(SurfaceRaised, accent, .13f));
      g.FillEllipse(disc, left, D(20), D(34), D(34));
      using var pen = new Pen(accent, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
      using var ink = new SolidBrush(accent);
      g.DrawLine(pen, left + D(17), D(30), left + D(17), D(38));
      g.FillEllipse(ink, left + D(17) - 1.4f * scale, D(42), 2.8f * scale, 2.8f * scale);

      const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
      using var heading = new Font(Font.FontFamily, 13f, FontStyle.Bold);
      TextRenderer.DrawText(g, _confirm ? Copy("确认操作", "Confirm action") : Copy("操作提示", "Attention"),
        heading, new Rectangle(left + D(44), D(18), Math.Max(1, _text.Width - D(44)), D(38)), TextPrimary, flags);
      if (Dismiss.Left - left >= D(60))
      {
        var key = new Rectangle(left, Dismiss.Top + D(7), D(40), D(24));
        using var keycap = Rounded(key, D(6));
        using var outline = new Pen(Blend(SurfaceRaised, TextMuted, .35f), scale);
        g.DrawPath(outline, keycap);
        TextRenderer.DrawText(g, "Esc", Font, key, TextMuted, flags | TextFormatFlags.HorizontalCenter);
      }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
      if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
      Dismiss.PerformClick();
      return true;
    }
  }
}
