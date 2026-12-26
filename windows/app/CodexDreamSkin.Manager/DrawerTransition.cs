using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexDreamSkin.Manager;

internal sealed partial class MainForm : IMessageFilter
{
  private Panel _workbenchArea = null!;
  private DrawerComposition? _drawerDevice;
  private readonly System.Windows.Forms.Timer _completeSlide = new();
  private readonly System.Windows.Forms.Timer _warmSlide = new() { Interval = 180 };
  private bool _compositionUnavailable, _sliding;
  private bool _guardingMedia;
  private SlideState? _preparedSlide;
  private Size _preparedScene;

  private readonly record struct SlideState(
    int Dpi, Size Area, Rectangle Library, Size Drawer, Point Scroll, int Glass, int Wallpaper, int Panel,
    bool Active, bool Pending, bool Startup, bool GlassEnabled, bool SwitchEnabled, bool WallpaperEnabled,
    string Description, string Hint, string PanelLabel, string Result,
    string ConnectionAction, bool Restart, bool Disconnect);

  private SlideState CurrentSlide() => new(
    DeviceDpi, _workbenchArea.ClientSize, _libraryEmpty ? _emptyLibrary.Bounds : Rectangle.Empty,
    _parameters.Size, _parameterBody.AutoScrollPosition,
    _glassSlider.Value, _revealSlider.Value, _panelSlider.Value, _toggleGlass.Checked, _toggleGlass.Pending, _autoStartCheckBox.Checked,
    _glassSlider.Enabled, _toggleGlass.Enabled, _revealSlider.Enabled,
    _glassDescription.Text, _wallpaperHint.Text, _panelLabel.Text, _changeResult.Text,
    _offerConnection ? _openSeparate.Text : string.Empty, _offerRestart, _offerDisconnect);

  private bool CanCompose =>
    !_compositionUnavailable && !_editingCrop && _workbenchArea.Visible && WindowState != FormWindowState.Minimized &&
    _workbenchArea.IsHandleCreated && _workbenchArea.Width >= ScalePx(845, DeviceDpi / 96f) &&
    _workbenchArea.Width <= 8192 && _workbenchArea.Height is > 100 and <= 4320 &&
    _parameters.Width > 0 && _parameters.Height > 0 && !Moving && MotionEnabled &&
    (!_libraryEmpty || _emptyLibrary.Visible && PreviewRects(_parameters.Width).Picture.Width > 290 * DeviceDpi / 96f);

  private void BindComposition(Panel area)
  {
    _workbenchArea = area;
    _completeSlide.Tick += (_, _) => FinishSlide();
    _landscape.SceneReady += () =>
    {
      // The first render can arrive after warm-up. A zoomed image cached
      // during a close also needs replacing when full-size art is available.
      if (ParametersOpen || _sliding || !_libraryEmpty || !area.Visible ||
          _preparedSlide != null && _preparedScene == _landscape.ClientSize) return;
      _preparedSlide = null;
      _warmSlide.Start();
    };
    _warmSlide.Tick += (_, _) =>
    {
      if (Moving || _initializing) return;
      _warmSlide.Stop();
      if (!CanCompose || _sliding || ParametersOpen || _parameters.Left < area.Width || _busy) return;
      try
      {
        // Create the device and child handles after first paint. The closed
        // drawer is entirely beyond the right edge of the workbench.
        var device = _drawerDevice ??= new DrawerComposition(area.Handle);
        if (PrepareSlide(device)) device.Prepare();
      }
      catch (Exception e) when (CompositionError(e)) { DisableComposition(); }
      finally { _parameters.Hide(); }
    };
    VisibleChanged += (_, _) =>
    {
      if (area.IsDisposed || Disposing) return;
      if (Visible) _warmSlide.Start();
      else
      {
        _warmSlide.Stop();
        FinishSlide();
        ReleaseDevice();
      }
    };
    void ResizeSlide(object? sender, EventArgs args)
    {
      FinishSlide();
      _warmSlide.Stop();
      if (area.Visible && !ParametersOpen) _warmSlide.Start();
    }
    area.Resize += ResizeSlide;
    area.DpiChangedAfterParent += ResizeSlide;
    _emptyLibrary.VisibleChanged += (_, _) =>
    {
      FinishSlide();
      ReleaseDevice();
      _warmSlide.Stop();
      if (area.Visible && !ParametersOpen) _warmSlide.Start();
    };
    bool restore = false;
    area.HandleCreated += (_, _) =>
    {
      if (!restore) return;
      restore = false;
      SettleDrawer();
    };
    area.HandleDestroyed += (_, _) =>
    {
      _warmSlide.Stop();
      _completeSlide.Stop();
      restore |= _sliding;
      _sliding = false;
      ReleaseDevice();
    };
    area.Disposed += (_, _) => { _completeSlide.Dispose(); _warmSlide.Dispose(); };
    ResizeBegin += (_, _) => FinishSlide();
  }

  private static bool CompositionError(Exception e) =>
    e is COMException or InvalidCastException or InvalidOperationException or ArgumentException
      or ExternalException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException
      or OutOfMemoryException or UnauthorizedAccessException or NotImplementedException;

  private void DisableComposition()
  {
    _completeSlide.Stop();
    _compositionUnavailable = true;
    _sliding = false;
    ReleaseDevice();
  }

  // A visual has no input surface. While it covers the media page, do not
  // forward presses to a wallpaper card behind it. Navigation stays live.
  bool IMessageFilter.PreFilterMessage(ref Message m) =>
    _guardingMedia && (m.Msg is 0x201 or 0x203 or 0x204 or 0x206 or 0x207 or 0x209 or 0x20A or 0x20B)
    && Control.FromChildHandle(m.HWnd) is { } control &&
    (control == _wallpaperPage || _wallpaperPage.Contains(control));

  private void GuardMedia(bool enabled)
  {
    if (_guardingMedia == enabled) return;
    _guardingMedia = enabled;
    if (enabled) Application.AddMessageFilter(this);
    else Application.RemoveMessageFilter(this);
  }

  private void ReleaseDevice()
  {
    GuardMedia(false);
    _preparedSlide = null;
    _drawerDevice?.Dispose();
    _drawerDevice = null;
  }

  private bool TryComposeDrawer(bool show)
  {
    if (!CanCompose)
    {
      FinishSlide();
      return false;
    }
    float from = _sliding ? _drawerDevice!.Progress : _drawerProgress!.Current;
    try
    {
      var device = _drawerDevice ??= new DrawerComposition(_workbenchArea.Handle);
      if (!_sliding)
      {
        if (!PrepareSlide(device)) return false;
        _drawerProgress!.Snap(from); // stop a WinForms animation interrupted by a reversal
      }
      _completeSlide.Stop();
      var slide = new DrawerCurve(from, show);
      device.Play(slide);
      _sliding = true;
      // Only this one-shot handoff is scheduled on the UI thread. No HWND
      // moves, GDI stretching or illustration render requests on each frame.
      _completeSlide.Interval = slide.Milliseconds;
      _completeSlide.Start();
      // The composition visual has no hit testing. Keep the nav button active
      // for reversals and leave no interactive controls under the snapshot.
      _parameters.Hide();
      if (!_libraryEmpty)
      {
        GuardMedia(true);
        // Reveal the full gallery under the departing panel once. Opening
        // keeps it at full width until handoff. Never rasterize a media host.
        if (!show) _arrangeWorkbench?.Invoke();
      }
      return true;
    }
    catch (Exception error) when (CompositionError(error))
    {
      DisableComposition();
      _drawerProgress!.Snap(from);
      if (from > 0) _parameters.Show();
      return false;
    }
  }

  private void FinishSlide()
  {
    if (!_sliding) return;
    _sliding = false;
    GuardMedia(false);
    _completeSlide.Stop();
    if (!IsDisposed && !Disposing && _workbenchArea.IsHandleCreated)
      SettleDrawer();
    try { _drawerDevice?.Detach(); }
    catch (Exception error) when (CompositionError(error)) { DisableComposition(); }
  }

  private void SettleDrawer()
  {
    _drawerProgress!.Snap(ParametersOpen ? 1 : 0);
    _arrangeWorkbench?.Invoke();
    _parameters.Visible = ParametersOpen;
    if (ParametersOpen && _parameterButton.Focused) FocusFirstParameter();
    if (_workbenchArea.Visible) _workbenchArea.Update();
  }

  private bool PrepareSlide(DrawerComposition device)
  {
    // A hidden panel has no hit target. Reuse its offscreen drawing only
    // while the values, scroll offset, geometry and status still match.
    if (_preparedSlide == CurrentSlide()) return true;
    using var scene = _libraryEmpty ? _landscape.CopyScene() : null;
    if (_libraryEmpty && scene == null) return false;
    _preparedSlide = null;
    device.Clear();
    _parameters.Show();
    var area = _workbenchArea;
    int width = _parameters.Width;
    if (scene != null) AddPreviewLayers(device, scene);

    // Do not cache a half-completed keyboard nudge, press or hover effect.
    _glassSlider.SettleVisual();
    _panelSlider.SettleVisual();
    _revealSlider.SettleVisual();
    _toggleGlass.SettleVisual();
    _autoStartCheckBox.SettleVisual();
    _glassDefault.SettleVisual();
    _closeParameters.SettleVisual();
    _openSeparate.SettleVisual();
    _restartClient.SettleVisual();
    _disconnectClient.SettleVisual();
    using var drawer = new Bitmap(width, _parameters.Height, PixelFormat.Format32bppPArgb);
    _parameters.DrawToBitmap(drawer, new Rectangle(Point.Empty, drawer.Size));
    device.Add(drawer, new Rectangle(area.Width, 0, width, drawer.Height),
      new Rectangle(area.Width - width, 0, width, drawer.Height));
    _preparedSlide = CurrentSlide();
    _preparedScene = scene?.Size ?? Size.Empty;
    return true;
  }

  private void AddPreviewLayers(DrawerComposition device, Bitmap scene)
  {
    var area = _workbenchArea;
    var origin = area.PointToClient(_emptyLibrary.PointToScreen(Point.Empty));
    int D(int n) => ScalePx(n, DeviceDpi / 96f);
    int width = _parameters.Width;
    var closed = PreviewRects(0);
    var open = PreviewRects(width);
    Rectangle At(Rectangle r) => new(origin.X + r.Left, origin.Y + r.Top, r.Width, r.Height);

    // Cover only the illustration and parameter area. All snapshots are drawn
    // from owned controls and the built-in illustration, never the video host.
    var background = new Rectangle(origin.X, 0, area.Width - origin.X, area.Height);
    using (var pixel = new Bitmap(2, 2, PixelFormat.Format32bppPArgb))
    {
      using (var g = Graphics.FromImage(pixel)) g.Clear(Canvas);
      device.Add(pixel, background, background);
    }
    device.Add(scene, At(closed.Picture), At(open.Picture));
    using (var badge = new Bitmap(D(125), D(44), PixelFormat.Format32bppPArgb))
    {
      using (var g = Graphics.FromImage(badge)) _landscape.PaintBadge(g);
      device.Add(badge, new Rectangle(At(closed.Picture).Location, badge.Size),
        new Rectangle(At(open.Picture).Location, badge.Size), transparent: true);
    }
    using (var header = new Bitmap(Math.Max(open.Header.Width, closed.Header.Width), closed.Header.Height, PixelFormat.Format32bppPArgb))
    {
      using (var g = Graphics.FromImage(header))
      {
        g.Clear(Canvas);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, _previewTitle.Text, _previewTitle.Font,
          new Rectangle(0, 0, header.Width, D(38)), TextPrimary, flags);
        TextRenderer.DrawText(g, PreviewTip, _previewDetail.Font,
          new Rectangle(0, D(38), Math.Min(header.Width, open.Header.Width), D(44)), TextMuted, flags);
      }
      device.Add(header, new Rectangle(At(closed.Header).Location, header.Size),
        new Rectangle(At(open.Header).Location, header.Size));
    }
  }
}
