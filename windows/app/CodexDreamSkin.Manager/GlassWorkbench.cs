using System.Drawing.Drawing2D;

namespace CodexDreamSkin.Manager;

internal sealed partial class MainForm
{
  private readonly Panel _wallpaperPage = new();
  private readonly Panel _parameters = new() { BackColor = Surface, Visible = false };
  private readonly Panel _parameterBody = new() { AutoScroll = true, BackColor = Surface };
  private readonly DeskButton _parameterButton = new(ActionGlyph.Adjust) { Primary = true };
  private readonly DeskButton _closeParameters = new(ActionGlyph.Close) { IconOnly = true };
  private readonly DeskButton _openSeparate = new(ActionGlyph.Window) { Visible = false, Primary = true };
  private readonly DeskButton _restartClient = new(ActionGlyph.Reset) { Visible = false };
  private readonly DeskButton _disconnectClient = new(ActionGlyph.Close) { Visible = false };
  private bool _watcherRunning;
  private bool _offerConnection, _offerRestart, _offerDisconnect;
  private readonly ParameterSwitch _toggleGlass = new();
  private readonly DeskButton _glassDefault = new(ActionGlyph.Reset);
  private readonly ParameterSlider _glassSlider = new();
  private readonly GlassLandscape _landscape = new();
  private readonly Label _glassDescription = new();
  private readonly ValueLabel _glassPercent = new();
  private readonly Label _wallpaperHint = new();
  private readonly Label _changeResult = new();
  private bool _glassDirty, _saveFailed;
  private int? _visibleClients;
  private Task<bool> _preferenceWrite = Task.FromResult(true);
  private Motion? _drawerProgress;
  private Action? _arrangePreview;
  private int _previewInset;
  private readonly Label _previewTitle = CreateLabel(Copy("外观预览", "Appearance preview"), 18f, FontStyle.Bold, TextPrimary);
  private static string PreviewTip => Copy("拖动背景透明度，预览桌面透出的程度。", "Drag Background transparency to preview the effect.");
  private static string PreviewInstruction => Copy("无需添加壁纸，点开「参数台」即可调整外观。",
    "Open Adjustments to customize the look without a wallpaper.");
  private readonly Label _previewDetail = CreateLabel(PreviewInstruction, 10f, FontStyle.Regular, TextMuted);
  private Action? _arrangeWorkbench;
  public bool OpenParameters { get; init; }
  public bool ParametersOpen { get; private set; }

  private async Task OpenLibraryAsync()
  {
    _resizePanes?.Invoke();
    UpdatePreviewTarget();
    await ReloadLibraryAsync();
    if (!IsDisposed && InitialWallpaperPath is { } path && _libraryGrid.Controls.Cast<Control>().FirstOrDefault(
        control => control.Tag is WallpaperItem item && StringComparer.OrdinalIgnoreCase.Equals(item.Path, path)) is { Tag: WallpaperItem selected } card)
      SelectWallpaper(selected, card, showPreview: false);
  }

  private (Rectangle Header, Rectangle Picture) PreviewRects(int inset)
  {
    int D(int n) => ScalePx(n, _emptyLibrary.DeviceDpi / 96f);
    var width = Math.Max(0, _emptyLibrary.ClientSize.Width - inset);
    var height = _emptyLibrary.ClientSize.Height;

    // Keep the same aspect ratio while the drawer slides and while the user
    // resizes the window. Avoid breakpoint jumps in padding and heading height.
    int margin = Math.Clamp((width - D(490)) / 10, D(4), D(21));
    int limit = Math.Max(1, Math.Min(D(1040), width - 2 * margin));
    // Reserve the sidebar's footprint gradually near the compact breakpoint.
    if (_firstImport.Visible) limit = Math.Min(limit, D(488));
    int head = D(91);
    int content = Math.Min(limit, Math.Max(1, (height - head - D(20)) * 16 / 9));
    int picture = Math.Max(1, (content * 9 + 8) / 16);
    int y = Math.Max(0, (height - head - picture) / 2);
    int labelWidth = Math.Min(limit, Math.Max(content, D(475)));
    int left = (width - labelWidth) / 2;
    return (new Rectangle(left, y, labelWidth, head),
      new Rectangle((width - content) / 2, y + head, content, picture));
  }

  private void BuildEmptyLibrary()
  {
    var title = _previewTitle;
    var detail = _previewDetail;
    detail.AutoEllipsis = true;
    detail.TextAlign = title.TextAlign = ContentAlignment.MiddleLeft;
    _firstImport.Text = Copy("添加壁纸", "Add wallpaper");
    _firstImport.Click += async (_, _) => await ImportWallpapersAsync();
    _landscape.AccessibleName = Copy("桌面透出效果示意图", "Illustration of desktop transparency");
    _landscape.AccessibleRole = AccessibleRole.Graphic;
    _emptyLibrary.Controls.AddRange([title, detail, _firstImport, _landscape]);
    void Arrange()
    {
      int D(int n) => ScalePx(n, _emptyLibrary.DeviceDpi / 96f);
      var (header, picture) = PreviewRects(_previewInset);
      title.SetBounds(header.Left, header.Top, Math.Max(1, header.Width - (_firstImport.Visible ? D(158) : 0)), D(38));
      detail.SetBounds(header.Left, title.Bottom, header.Width, D(44));
      _firstImport.SetBounds(header.Right - D(154), header.Top, D(154), D(38));
      _landscape.Bounds = picture;
    }
    _arrangePreview = Arrange;
    _firstImport.VisibleChanged += (_, _) => Arrange();
    _emptyLibrary.Resize += (_, _) => Arrange();
    _emptyLibrary.VisibleChanged += (_, _) => Arrange();
    _emptyLibrary.DpiChangedAfterParent += (_, _) => Arrange();
  }

  private void SetParametersOpen(bool show)
  {
    if (show && (_editingCrop || _initializing)) return;
    if (show == ParametersOpen) return;
    ParametersOpen = show;
    if (show) RefreshStatus();
    _previewDetail.Text = show ? PreviewTip : PreviewInstruction;
    _parameterButton.Selected = show;
    _parameterButton.AccessibleDescription = show ? Copy("已展开", "Expanded") : Copy("已收起", "Collapsed");
    _parameterButton.Focus();
    if (TryComposeDrawer(show)) return;
    if (show)
    {
      _parameters.Show();
      FocusFirstParameter();
    }
    _drawerProgress?.To(show ? 1 : 0, DrawerCurve.Duration(show));
    _arrangeWorkbench?.Invoke();
  }

  private void FocusFirstParameter()
  {
    if (_toggleGlass.CanFocus) _toggleGlass.Focus();
    else if (_openSeparate.CanFocus) _openSeparate.Focus();
    else if (_glassSlider.CanFocus) _glassSlider.Focus();
  }

  private void BuildWorkbench()
  {
    var nav = new Panel { Height = 66, Dock = DockStyle.Top, BackColor = Surface };
    EnableDoubleBuffering(nav);
    var name = CreateLabel(Copy("外观工作台", "Appearance"), 12f, FontStyle.Bold, TextPrimary);
    name.TextAlign = ContentAlignment.MiddleLeft;
    _parameterButton.Text = Copy("参数台", "Adjustments");
    _parameterButton.Click += (_, _) => SetParametersOpen(!ParametersOpen);
    _statusDot.Text = "●";
    _statusDot.TextAlign = _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
    _statusLabel.ForeColor = TextMuted;
    _statusLabel.AutoEllipsis = true;
    AnimateText(_statusLabel);
    AnimateText(_previewDetail);
    _restoreButton.Text = Copy("恢复官方外观", "Restore Codex");
    _languageButton.Text = Copy("语言", "Language");
    foreach (var button in new[] { _restoreButton, _languageButton })
    {
      button.AccessibleName = button.Text;
      _toolTip.SetToolTip(button, button.Text);
    }
    nav.Controls.AddRange([name, _statusDot, _statusLabel, _parameterButton, _restoreButton, _languageButton]);
    nav.Paint += (_, e) =>
    {
      var g = e.Graphics;
      var scale = nav.DeviceDpi / 96f;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      using var line = new Pen(SurfaceRaised, scale);
      g.DrawLine(line, 0, nav.Height - scale, nav.Width, nav.Height - scale);
      if (!name.Visible) return;
      g.TranslateTransform(26 * scale, (nav.Height - 30 * scale) / 2f);
      g.ScaleTransform(scale, scale);
      using var gradient = new LinearGradientBrush(new Rectangle(0, 0, 31, 30),
        Color.FromArgb(112, 217, 250), Color.FromArgb(185, 142, 255), 50f);
      using var pen = new Pen(gradient, 2.1f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
      g.FillPolygon(gradient, new Point[] { new(1, 9), new(15, 2), new(29, 9), new(15, 16) });
      for (var y = 15; y < 25; y += 6)
        g.DrawLines(pen, new Point[] { new(2, y), new(15, y + 7), new(28, y) });
    };
    void ArrangeNav()
    {
      int D(int n) => ScalePx(n, nav.DeviceDpi / 96f);
      int size = nav.ClientSize.Width;
      name.SetBounds(D(68), 0, D(135), nav.Height);
      int y = (nav.Height - D(38)) / 2;
      _languageButton.IconOnly = _restoreButton.IconOnly = size < D(700);
      var langWidth = D(_languageButton.IconOnly ? 42 : 110);
      var resetWidth = D(_restoreButton.IconOnly ? 42 : 158);
      _languageButton.SetBounds(size - D(14) - langWidth, y, langWidth, D(37));
      _restoreButton.SetBounds(_languageButton.Left - resetWidth, y, resetWidth, D(37));
      _parameterButton.SetBounds(_restoreButton.Left - D(154), y, D(142), D(38));
      _statusDot.Visible = _statusLabel.Visible = _parameterButton.Left > D(435);
      _statusDot.SetBounds(D(210), 0, D(20), nav.Height);
      _statusLabel.SetBounds(_statusDot.Right, 0, Math.Max(1, _parameterButton.Left - _statusDot.Right - D(15)), nav.Height);
    }
    nav.Resize += (_, _) => ArrangeNav();
    nav.DpiChangedAfterParent += (_, _) => ArrangeNav();

    var area = new Panel { Dock = DockStyle.Fill, BackColor = Canvas };
    area.Controls.AddRange([_parameters, _wallpaperPage]);
    BuildParameters();
    // The empty library has no video host. Keep its table and sidebar stable
    // and reserve exactly the visible part of the drawer for each preview frame.
    // With media, reflow the native host only at the final size.
    void ArrangeWorkbench()
    {
      int D(int n) => ScalePx(n, area.DeviceDpi / 96f);
      int width = area.ClientSize.Width;
      bool full = width < D(845);
      int drawerWidth = full ? width : D(356);
      bool preview = _libraryEmpty && !_editingCrop && !full;
      float progress = _drawerProgress?.Current ?? 0;
      int visible = (int)MathF.Round(progress * drawerWidth);
      int remaining = !preview && ParametersOpen && progress >= 1 ? width - drawerWidth : width;
      int inset = preview ? visible : 0;
      bool changed = _previewInset != inset;
      _previewInset = inset;
      _wallpaperPage.Visible = remaining > 0;
      if (remaining > 0) _wallpaperPage.SetBounds(0, 0, remaining, area.Height);
      if (changed) _arrangePreview?.Invoke();
      _parameters.SetBounds(width - visible, 0, drawerWidth, area.Height);
      if (!ParametersOpen && progress <= 0) _parameters.Hide();
    }
    _drawerProgress = new Motion(area, ArrangeWorkbench, easeInOut: true);
    _arrangeWorkbench = ArrangeWorkbench;
    BindComposition(area);
    area.Resize += (_, _) => ArrangeWorkbench();
    area.DpiChangedAfterParent += (_, _) => ArrangeWorkbench();
    Shown += (_, _) => { ArrangeNav(); ArrangeWorkbench(); };
    Controls.Add(area);
    Controls.Add(nav);
    RefreshGlassControls();
  }

  private void BuildParameters()
  {
    EnableDoubleBuffering(_parameters);
    _parameters.AccessibleName = Copy("参数台", "Adjustments");
    var heading = CreateLabel(_parameters.AccessibleName, 16f, FontStyle.Bold, TextPrimary);
    heading.TextAlign = ContentAlignment.MiddleLeft;
    _closeParameters.Text = Copy("收起参数台", "Close adjustments");
    _closeParameters.AccessibleName = _closeParameters.Text;
    _toolTip.SetToolTip(_closeParameters, _closeParameters.Text + " (Esc)");
    _closeParameters.Click += (_, _) => SetParametersOpen(false);
    var body = _parameterBody;
    var settings = new Panel { BackColor = Surface };
    _parameters.Controls.AddRange([heading, _closeParameters, body]);
    EnableDoubleBuffering(body);
    body.Controls.Add(settings);
    EnableDoubleBuffering(settings);
    _parameters.Paint += (_, e) =>
    {
      using var pen = new Pen(SurfaceHover, _parameters.DeviceDpi / 96f);
      e.Graphics.DrawLine(pen, 0, 0, 0, _parameters.Height);
    };
    var glass = CreateLabel(Copy("原生毛玻璃", "Native glass"), 12f, FontStyle.Bold, TextPrimary);
    glass.TextAlign = ContentAlignment.MiddleLeft;
    _toggleGlass.AccessibleName = glass.Text;
    glass.ForeColor = Color.FromArgb(164, 198, 255);
    _toggleGlass.Click += async (_, _) => await SetGlassFromUiAsync(!_toggleGlass.Checked);
    _toggleGlass.EnabledChanged += (_, _) => glass.Cursor = _toggleGlass.Enabled ? Cursors.Hand : Cursors.Default;
    glass.Click += (_, _) => { if (_toggleGlass.Enabled) _toggleGlass.PerformSwitch(); };
    _openSeparate.Click += async (_, _) =>
    {
      if (_service.GlassStatus == GlassState.Unconfirmed) await RecheckGlassAsync();
      else await ConnectWindowAsync(restart: false);
    };
    _restartClient.Text = Copy("重启并连接…", "Restart…");
    _restartClient.AccessibleName = Copy("重启并连接 ChatGPT", "Restart and connect ChatGPT");
    _toolTip.SetToolTip(_restartClient, _restartClient.AccessibleName);
    _restartClient.Click += async (_, _) => await ConnectWindowAsync(restart: true);
    _disconnectClient.Text = Copy("断开连接…", "Disconnect…");
    _disconnectClient.Click += async (_, _) => await DisableGlassAsync();
    _glassDefault.Text = Copy("恢复默认", "Reset");
    _glassDefault.AccessibleName = Copy("恢复默认透明度 75%", "Reset transparency to 75%");
    _toolTip.SetToolTip(_glassDefault, _glassDefault.AccessibleName);
    _glassDefault.Click += (_, _) =>
    {
      _glassSlider.Value = GlassPreferences.DefaultTransparency;
      _glassSlider.Finish();
      if (_saveFailed && _glassDirty) PersistGlass();
    };
    var fine = CreateLabel(Copy("Shift + 拖动微调", "Shift + drag for precision"), 9f, FontStyle.Regular, TextMuted);
    fine.TextAlign = ContentAlignment.MiddleLeft;
    settings.Controls.Add(fine);
    var divider = new Panel { BackColor = SurfaceHover };
    var lowerDivider = new Panel { BackColor = SurfaceHover };
    var start = CreateLabel(_autoStartCheckBox.AccessibleName!, 10.5f, FontStyle.Regular, TextPrimary);
    start.TextAlign = ContentAlignment.MiddleLeft;
    var wallpaper = CreateLabel(Copy("壁纸与面板", "Wallpaper and panels"), 12f, FontStyle.Bold, TextPrimary);
    wallpaper.TextAlign = ContentAlignment.MiddleLeft;
    wallpaper.ForeColor = Color.FromArgb(190, 171, 255);
    foreach (var label in new[] { _glassDescription, _wallpaperHint, _changeResult })
    {
      label.ForeColor = TextMuted;
      label.AutoEllipsis = true;
      // The mix readout changes on every drag event. Keep the numerals
      // steady instead of starting a new fade on every frame.
      if (label != _wallpaperHint) AnimateText(label);
    }
    settings.Controls.AddRange([glass, _toggleGlass, _glassDescription, _openSeparate, _restartClient, _disconnectClient, _glassDefault,
      divider, wallpaper, _wallpaperHint, _changeResult, lowerDivider, start, _autoStartCheckBox]);
    Label AddSlider(string title, ParameterSlider slider, Label value)
    {
      var label = CreateLabel(title, 10.5f, FontStyle.Regular, TextPrimary);
      label.TextAlign = ContentAlignment.MiddleLeft;
      slider.AccessibleName = title;
      slider.AccessibleDescription = Copy("按住 Shift 拖动或用方向键微调。Home 和 End 调至两端。",
        "Shift-drag or use arrows for precision. Home and End jump to the limits.");
      value.ForeColor = Accent;
      value.TextAlign = ContentAlignment.MiddleCenter;
      value.BackColor = Surface;
      value.Font = new Font(Font.FontFamily, 11f, FontStyle.Bold);
      settings.Controls.AddRange([label, value, slider]);
      return label;
    }
    var background = AddSlider(Copy("背景透明度", "Background transparency"), _glassSlider, _glassPercent);
    var visibility = AddSlider(Copy("壁纸浓度", "Wallpaper visibility"), _revealSlider, _revealLabel);
    var panel = AddSlider(Copy("面板透明度", "Panel transparency"), _panelSlider, _panelLabel);
    _revealSlider.Adjusted += () => AdjustWallpaper(panel: false);
    _panelSlider.Adjusted += () => AdjustWallpaper(panel: true);
    _revealSlider.Committed += async () => await CommitWallpaperAsync(_revealAdjustment);
    _panelSlider.Committed += async () => await CommitWallpaperAsync(_panelAdjustment);
    _saveFailed = _glassDirty = _service.PreferenceSaveFailed;
    _glassSlider.SyncValue(_service.GlassTransparency);
    _panelSlider.SyncValue(30);
    _revealSlider.SyncValue(100);
    DisplayGlassValue();
    _glassSlider.Adjusted += () =>
    {
      DisplayGlassValue();
      try
      {
        _service.PreviewGlassTransparency(_glassSlider.Value);
        _glassDirty = true;
      }
      catch (Exception error)
      {
        _glassSlider.SyncValue(_service.GlassTransparency);
        DisplayGlassValue();
        ShowError(error);
      }
    };
    _glassSlider.Committed += PersistGlass;
    var arranging = false;
    void Arrange()
    {
      if (arranging || _parameters.Width <= 1) return;
      arranging = true;
      try
      {
        int D(int px) => ScalePx(px, _parameters.DeviceDpi / 96f);
        int width = _parameters.ClientSize.Width;
        int margin = D(21);
        heading.SetBounds(margin, D(12), width - D(90), D(42));
        _closeParameters.SetBounds(width - D(54), D(15), D(36), D(36));
        body.SetBounds(0, D(60), width, Math.Max(1, _parameters.Height - D(60)));
        int extra = _offerConnection || _offerDisconnect ? D(43) : 0;
        int height = D(514) + extra;
        int scroll = height > body.Height ? SystemInformation.VerticalScrollBarWidth : 0;
        int w = Math.Max(1, width - 2 * margin - scroll);
        settings.SetBounds(margin, body.AutoScrollPosition.Y, w, height);
        body.AutoScrollMinSize = new Size(0, height);
        glass.SetBounds(0, 0, w - D(60), D(34));
        _toggleGlass.SetBounds(w - D(48), D(3), D(48), D(28));
        _glassDescription.SetBounds(0, D(35), w, D(44));
        int first = _offerRestart ? Math.Max(1, (w - D(6)) / 2) : w;
        _openSeparate.SetBounds(0, D(79), first, D(36));
        _restartClient.SetBounds(first + D(6), D(79), Math.Max(1, w - first - D(6)), D(36));
        _disconnectClient.SetBounds(0, D(79), w, D(36));
        void PlaceSlider(Label name, Label value, Control slider, int y)
        {
          name.SetBounds(0, y, w - D(72), D(26));
          value.SetBounds(w - D(66), y, D(66), D(26));
          slider.SetBounds(0, y + D(26), w, D(34));
        }
        PlaceSlider(background, _glassPercent, _glassSlider, D(82) + extra);
        fine.SetBounds(0, D(145) + extra, w - D(110), D(30));
        _glassDefault.SetBounds(w - D(110), D(145) + extra, D(110), D(30));
        divider.SetBounds(0, D(187) + extra, w, Math.Max(1, D(1)));
        wallpaper.SetBounds(0, D(199) + extra, w, D(31));
        _wallpaperHint.SetBounds(0, D(233) + extra, w, D(43));
        PlaceSlider(visibility, _revealLabel, _revealSlider, D(278) + extra);
        PlaceSlider(panel, _panelLabel, _panelSlider, D(345) + extra);
        _changeResult.SetBounds(0, D(407) + extra, w, D(40));
        lowerDivider.SetBounds(0, D(453) + extra, w, Math.Max(1, D(1)));
        start.SetBounds(0, D(466) + extra, w - D(64), D(32));
        _autoStartCheckBox.SetBounds(w - D(48), D(468) + extra, D(48), D(28));
      }
      finally { arranging = false; }
    }
    _openSeparate.VisibleChanged += (_, _) => Arrange();
    _restartClient.VisibleChanged += (_, _) => Arrange();
    _disconnectClient.VisibleChanged += (_, _) => Arrange();
    _parameters.VisibleChanged += (_, _) => Arrange();
    _parameters.Resize += (_, _) => Arrange();
    _parameters.DpiChangedAfterParent += (_, _) => Arrange();
  }

  private void DisplayGlassValue()
  {
    _glassPercent.Text = $"{_glassSlider.Value}%";
    _landscape.Reveal = _glassSlider.Value;
  }

  private async void PersistGlass()
  {
    if (!_glassDirty) return;
    _glassDirty = false;
    int value = _glassSlider.Value;
    // Snapshot the release value. Disk flushes run in order off the UI thread,
    // including when the next gesture has already started.
    var previous = _preferenceWrite;
    var write = _preferenceWrite = Task.Run(async () =>
    {
      await previous.ConfigureAwait(false);
      try { _service.SaveGlassTransparency(value); return true; }
      catch (Exception) { return false; }
    });
    bool saved = await write;
    if (IsDisposed || Disposing || write != _preferenceWrite) return;
    _saveFailed = !saved;
    _glassDirty |= !saved;
    RefreshGlassControls();
  }

  private void RefreshGlassControls()
  {
    var state = _service.GlassSwitch;
    var status = state.Status;
    var live = state.Live;
    bool interactive = !_initializing && !_busy && !_editingCrop && !_exitRequested;
    bool recheck = !live && status == GlassState.Unconfirmed;
    bool ready = interactive && !recheck;
    bool connectable = state.CanConnect && !_watcherRunning && _visibleClients >= 0;
    _parameterButton.Enabled = !_initializing && !_editingCrop && !_busy;
    _autoStartCheckBox.Enabled = !_initializing && !_busy;
    _toggleGlass.Enabled = interactive && (recheck || connectable || state.CanToggle(_watcherRunning));
    _toggleGlass.Checked = state.Target;
    _toggleGlass.Pending = state.Pending;
    // The durable writer serializes theme changes. While it drains, allow
    // another drag on any slider without dropping intermediate previews.
    bool canAdjustParameters = ready || (_savingParameters && !_exitRequested && !recheck);
    bool canAdjust = canAdjustParameters && state.CanAdjust;
    if (!canAdjust && _glassSlider.Enabled) _glassSlider.Finish();
    _glassSlider.Enabled = _glassDefault.Enabled = canAdjust;
    // Discovery controls which actions are offered. The worker still checks
    // for an existing binding under the operation lock before a new launch.
    bool connecting = live && status == GlassState.Requested && !state.Retained && !state.Target;
    _offerConnection = connecting || connectable || recheck;
    _offerRestart = !recheck && _offerConnection && _visibleClients == 1;
    _offerDisconnect = state.Retained;
    _openSeparate.Text = recheck ? _service.CanRecheckGlass ? Copy("重新检查", "Check again") : Copy("查看恢复步骤", "Recovery steps") :
      _visibleClients == 0 ? Copy("启动并连接…", "Start and connect…") :
      Copy("另开并连接…", "New window…");
    _openSeparate.Visible = _offerConnection;
    _restartClient.Visible = _offerRestart;
    _disconnectClient.Visible = _offerDisconnect;
    _openSeparate.Enabled = interactive && !connecting;
    _restartClient.Enabled = ready && !connecting;
    _disconnectClient.Enabled = ready && status != GlassState.Restoring;
    bool detectionFailed = _visibleClients < 0 && !live && !_watcherRunning;
    _glassDescription.ForeColor = !detectionFailed && status is GlassState.Off or GlassState.Ready or GlassState.Connected
      or GlassState.Requested or GlassState.Suspending ? TextMuted : Warning;
    _glassDescription.Text = status switch
    {
      GlassState.Off or GlassState.Connected when _saveFailed => Copy("无法保存设置，请检查本地偏好文件。", "Could not save your preferences."),
      GlassState.Off or GlassState.NoWindow or GlassState.Unmanaged or GlassState.MultipleWindows when detectionFailed =>
        Copy("暂时无法识别 ChatGPT 窗口，正在重试。", "Unable to detect ChatGPT windows. Retrying…"),
      GlassState.Unconfirmed when !_service.CanRecheckGlass =>
        Copy("恢复凭据不完整。点开关查看恢复步骤。", "Incomplete recovery record. Click the switch for help."),
      GlassState.Unconfirmed => Copy("恢复待核实。退出独立实例后点开关复查。",
        "Quit the separate instance, then click the switch or Check again."),
      GlassState.Off when _offerRestart => Copy("已识别 ChatGPT。点击开关可确认重启并开启毛玻璃。",
        "ChatGPT detected. Use the switch to confirm restart and enable glass."),
      GlassState.Off when _offerConnection && _visibleClients > 1 =>
        Copy($"已检测到 {_visibleClients} 个 ChatGPT 窗口。可另开独立窗口连接。",
          $"{_visibleClients} ChatGPT windows detected. Open a new window to connect."),
      GlassState.Off when _visibleClients > 1 => Copy($"已检测到 {_visibleClients} 个 ChatGPT 窗口。开启时检查连接。",
        $"{_visibleClients} ChatGPT windows detected. Turn on to check connection."),
      GlassState.Off when _visibleClients == 1 => Copy("已检测到 ChatGPT 窗口。开启时检查连接。",
        "ChatGPT detected. Turn on to check connection."),
      GlassState.Off when _visibleClients == 0 && _watcherRunning =>
        Copy("未发现 ChatGPT 主窗口。请先打开窗口。", "Open a ChatGPT window to enable glass."),
      GlassState.Off when _visibleClients == 0 => Copy("请先连接 ChatGPT。透明度可预调。",
        "Start and connect ChatGPT. You can set transparency now."),
      GlassState.Off => Copy("正在检查 ChatGPT 窗口和连接…", "Checking ChatGPT windows and connection…"),
      GlassState.Ready when _saveFailed => Copy("已应用，但无法保存透明度。", "Applied, but the setting could not be saved."),
      GlassState.Connected when _service.RetryGlass => GlassStatusText(),
      GlassState.Connected => Copy("ChatGPT 已连接。开启毛玻璃后可实时调节。", "ChatGPT connected. Turn on glass for live adjustments."),
      GlassState.Ready when _service.GlassIsolated => Copy("已应用。关闭毛玻璃会保留窗口和连接。",
        "Applied. Switching glass off keeps ChatGPT connected."),
      GlassState.Ready when _service.MixingWallpaper => Copy("拖动壁纸浓度可改变毛玻璃占比。背景透明度调节桌面透出程度。",
        "Wallpaper visibility sets the blend. Background transparency reveals the desktop."),
      GlassState.Ready => Copy("已应用。可实时调整背景透明度。", "Applied. Adjust the background in real time."),
      GlassState.NoWindow or GlassState.Unmanaged or GlassState.MultipleWindows when _saveFailed =>
        Copy("透明度保存失败。请检查本地偏好文件。", "Could not save your transparency preference."),
      GlassState.Unmanaged when _visibleClients == 1 =>
        Copy("已找到 ChatGPT，当前窗口未连接。可另开窗口或重启连接。",
          "ChatGPT found, not connected. Open a new window or restart to connect."),
      GlassState.MultipleWindows when _visibleClients > 1 =>
        Copy($"已找到 {_visibleClients} 个 ChatGPT 窗口，未连接。可另开窗口。",
          $"{_visibleClients} ChatGPT windows found, none connected. You can open another."),
      GlassState.NoWindow or GlassState.Unmanaged or GlassState.MultipleWindows => _visibleClients switch
      {
        0 => Copy("未检测到 ChatGPT 主窗口。打开后可重试。", "No ChatGPT window detected. Open it and retry."),
        > 0 => Copy("检测到新的 ChatGPT 窗口。请重新开启以检查连接。",
          "ChatGPT windows changed. Turn on again to check connection."),
        _ => GlassStatusText(),
      },
      _ => GlassStatusText(),
    };
    _toolTip.SetToolTip(_glassDescription, _glassDescription.Text);
    _toggleGlass.AccessibleDescription = _glassDescription.Text;
    bool mixing = _service.MixingWallpaper;
    bool editable = canAdjustParameters && _activeWallpaper && (!live || mixing);
    if (!editable || (_previewingMix && !mixing))
    {
      if (_revealAdjustment != null || _panelAdjustment != null)
      {
        _revealAdjustment = _panelAdjustment = null;
        _service.ClearWallpaperPreview();
      }
      _previewingMix = false;
    }
    _revealSlider.Enabled = _panelSlider.Enabled = editable;
    _revealLabel.ForeColor = _panelLabel.ForeColor = _revealSlider.Enabled ? Accent : TextMuted;
    UpdateWallpaperHint();
  }

  private void UpdateWallpaperHint()
  {
    int wallpaper = _revealSlider.Value;
    _wallpaperHint.Text = _service.MixingWallpaper
      ? Copy($"壁纸 {wallpaper}%  ·  毛玻璃 {100 - wallpaper}%",
        $"Wallpaper {wallpaper}%  ·  Glass {100 - wallpaper}%")
      : _service.GlassIsolated
      ? Copy("断开独立窗口的连接后，可调整已应用的壁纸。", "Disconnect the separate window to adjust an active wallpaper.")
      : _service.GlassActive
      ? Copy("关闭毛玻璃后，可调整已应用的壁纸。", "Turn off glass to adjust the active wallpaper.")
      : _liveWallpaper && _service.WallpaperPreviewConnected
      ? Copy("拖动实时预览，松开后保存。开启毛玻璃可混合桌面背景。",
        "Drag to preview, release to save. Enable glass to blend in the desktop.")
      : _liveWallpaper
        ? Copy("松开后应用。若预览一直未连接，请重新启动壁纸窗口。",
          "Release to apply. If preview stays offline, restart the wallpaper window.")
      : _activeWallpaper
        ? Copy("松开滑杆后应用到当前主题。", "Release a slider to apply it to the current theme.")
        : Copy("应用壁纸后可调节下方两项。", "Apply a wallpaper to unlock these two settings.");
  }

  private void StyleSearchField(Panel field)
  {
    EnableDoubleBuffering(field);
    var focus = new Motion(field);
    _searchBox.GotFocus += (_, _) => focus.To(1);
    _searchBox.LostFocus += (_, _) => focus.To(0);
    field.Resize += (_, _) => field.Invalidate();
    field.Paint += (_, e) =>
    {
      float s = field.DeviceDpi / 96f;
      if (field.Width <= 2 * s || field.Height <= 2 * s) return;
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      using var frame = Rounded(new RectangleF(s, s, field.Width - 2 * s, field.Height - 2 * s), 10 * s);
      using var brush = new SolidBrush(SurfaceRaised);
      using var border = new Pen(Blend(SurfaceRaised, Accent, focus.Current), 1.25f * s);
      g.FillPath(brush, frame);
      g.DrawPath(border, frame);
      using var lens = new Pen(Blend(TextMuted, Accent, focus.Current), 1.6f * s) { EndCap = LineCap.Round };
      g.DrawEllipse(lens, 12 * s, 10 * s, 11 * s, 11 * s);
      g.DrawLine(lens, 21.5f * s, 19.5f * s, 26 * s, 24 * s);
    };
  }

  private sealed class ValueLabel : Label
  {
    public ValueLabel()
    {
      DoubleBuffered = true;
      SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      if (Width == 0 || Height == 0) return;
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      using var shape = Rounded(ClientRectangle, Height * .5f);
      using var bg = new SolidBrush(ForeColor == Accent ? Color.FromArgb(44, 54, 86) : SurfaceRaised);
      g.FillPath(bg, shape);
      TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
  }

  private sealed class ParameterSwitch : CheckBox
  {
    private readonly Motion _position, _hover;
    private readonly System.Windows.Forms.Timer _pulse = new() { Interval = 16 };
    private bool _pending;
    public bool Pending
    {
      get => _pending;
      set
      {
        if (_pending == value) return;
        _pending = value;
        UpdatePulse();
      }
    }

    public void PerformSwitch()
    {
      if (!Enabled || !Visible) return;
      Focus();
      OnClick(EventArgs.Empty);
    }

    private void UpdatePulse()
    {
      if (IsDisposed || Disposing) return;
      _pulse.Enabled = Pending && Visible && MotionEnabled;
      Invalidate();
    }
    public void SettleVisual()
    {
      _position.Snap(Checked ? 1 : 0);
      _hover.Snap(0);
    }

    public ParameterSwitch()
    {
      _position = new Motion(this);
      _hover = new Motion(this);
      _pulse.Tick += (_, _) => Invalidate();
      VisibleChanged += (_, _) => UpdatePulse();
      Disposed += (_, _) => _pulse.Dispose();
      CheckedChanged += (_, _) => _position.To(Checked ? 1 : 0, 175);
      MouseEnter += (_, _) => _hover.To(1);
      MouseLeave += (_, _) => _hover.To(0);
      AutoCheck = false;
      Cursor = Cursors.Hand;
      DoubleBuffered = true;
      SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
      var g = e.Graphics;
      // The opaque CheckBox skips background painting. Clear the corners too
      // when the switch reuses a buffer or is drawn into a drawer snapshot.
      g.Clear(Parent?.BackColor ?? Surface);
      float s = DeviceDpi / 96f;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      var rail = new RectangleF(2 * s, 2 * s, Width - 4 * s, Height - 4 * s);
      using var track = Rounded(rail, rail.Height / 2);
      var tint = Blend(Color.FromArgb(70, 79, 111), Accent, _position.Current);
      using var brush = new SolidBrush(Enabled || Pending ? Blend(tint, AccentHover, _hover.Current * .26f) : SurfaceRaised);
      g.FillPath(brush, track);
      float size = rail.Height - 6 * s;
      using var dot = new SolidBrush(Enabled || Pending ? Blend(TextPrimary, Canvas, _position.Current) : TextMuted);
      var thumb = new RectangleF(rail.X + 3 * s + (rail.Width - rail.Height) * _position.Current, rail.Y + 3 * s, size, size);
      g.FillEllipse(dot, thumb);
      if (Pending)
      {
        thumb.Inflate(-4 * s, -4 * s);
        using var pen = new Pen(Blend(Canvas, Accent, _position.Current), 1.7f * s)
          { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, thumb, _pulse.Enabled ? (Environment.TickCount64 % 850) * 360 / 850f : -90, 242);
      }
      if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle, Accent, Surface);
    }
  }

  private static GraphicsPath Rounded(RectangleF area, float radius, bool top = true, bool bottom = true)
  {
    var path = new GraphicsPath();
    float d = Math.Min(radius * 2, Math.Min(area.Width, area.Height));
    if (d <= 0) return path;
    if (top)
    {
      path.AddArc(area.Left, area.Top, d, d, 180, 90);
      path.AddArc(area.Right - d, area.Top, d, d, 270, 90);
    }
    else path.AddLine(area.Left, area.Top, area.Right, area.Top);
    if (bottom)
    {
      path.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
      path.AddArc(area.Left, area.Bottom - d, d, d, 90, 90);
    }
    else path.AddLine(area.Right, area.Bottom, area.Left, area.Bottom);
    path.CloseFigure();
    return path;
  }

  internal sealed class DeskButton : Button
  {
    private readonly Motion _hover, _press, _selection;
    private ActionGlyph _icon;
    private bool _selected, _iconOnly;
    public bool Row { get; init; }
    public ActionGlyph Glyph
    {
      get => _icon;
      set { if (_icon != value) { _icon = value; Invalidate(); } }
    }
    public bool Selected
    {
      get => _selected;
      set
      {
        if (_selected == value) return;
        _selected = value;
        _selection.To(value ? 1 : 0, 150);
        AccessibleDescription = value ? Copy("当前区域", "Current section") : null;
        Invalidate();
      }
    }
    public bool IconOnly { get => _iconOnly; set { if (_iconOnly != value) { _iconOnly = value; Invalidate(); } } }
    public bool Primary { get; init; }

    public void SettleVisual()
    {
      _hover.Snap(0);
      _press.Snap(0);
      _selection.Snap(Selected ? 1 : 0);
    }

    public DeskButton(ActionGlyph icon)
    {
      _hover = new Motion(this);
      _press = new Motion(this);
      _selection = new Motion(this);
      _icon = icon;
      Cursor = Cursors.Hand;
      FlatStyle = FlatStyle.Flat;
      FlatAppearance.BorderSize = 0;
      DoubleBuffered = true;
      SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(0); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
      base.OnMouseDown(e);
      if (e.Button == MouseButtons.Left) _press.To(1, 70);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
      base.OnMouseCaptureChanged(e);
      if (!Capture) _press.To(0, 100);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      var g = e.Graphics;
      float s = DeviceDpi / 96f;
      var background = Parent?.BackColor ?? Canvas;
      g.Clear(background);
      g.SmoothingMode = SmoothingMode.AntiAlias;
      float selection = _selection.Current;
      var ink = !Enabled ? Color.FromArgb(115, 126, 159) :
        Primary ? Canvas : Blend(Row ? TextPrimary : Blend(TextMuted, TextPrimary, _hover.Current), Accent, selection);
      float hot = Enabled ? _hover.Current : 0;
      float press = Enabled ? _press.Current : 0;
      var fill = Primary ? Blend(Accent, AccentHover, hot) :
        Blend(Blend(background, SurfaceHover, hot), Color.FromArgb(46, 55, 87), selection);
      if (Primary && !Enabled) fill = SurfaceRaised;
      if (selection > 0 || Primary || hot > 0)
      {
        float pad = press * 1.5f * s;
        using var path = Rounded(new RectangleF(pad, pad, Width - 2 * pad, Height - 2 * pad), 10 * s);
        if (Primary && Enabled)
        {
          using var bg = new LinearGradientBrush(ClientRectangle, Blend(fill, Color.FromArgb(117, 220, 255), .46f + .36f * selection),
            Blend(fill, Color.FromArgb(198, 152, 255), .55f + .25f * selection), 10f);
          g.FillPath(bg, path);
        }
        else
        {
          using var bg = new SolidBrush(fill);
          g.FillPath(bg, path);
        }
      }
      using var icon = ActionButton.DrawGlyph(_icon, ink, DeviceDpi);
      using var bold = new Font(Font, FontStyle.Bold);
      var font = Primary || Selected ? bold : Font;
      const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
      int gap = IconOnly ? 0 : (int)(8 * s);
      int textWidth = IconOnly ? 0 : TextRenderer.MeasureText(g, Text, font, new Size(32000, 32000),
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
      int x = Math.Max((int)(4 * s), (Width - icon.Width - textWidth - gap) / 2);
      if (Row) x = (int)(s * (8 + hot * 2));
      int y = (Height - icon.Height) / 2 + (int)Math.Round(press * s);
      if (_icon is ActionGlyph.Adjust or ActionGlyph.Settings)
      {
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(s, s);
        using var stroke = new Pen(ink, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (_icon == ActionGlyph.Adjust)
        {
          foreach (var (cx, cy) in new[] { (6, 3), (12, 9), (7, 15) })
          {
            g.DrawLine(stroke, 1, cy, cx - 2, cy);
            g.DrawLine(stroke, cx + 2, cy, 17, cy);
            g.DrawEllipse(stroke, cx - 2, cy - 2, 4, 4);
          }
        }
        else
        {
          g.DrawEllipse(stroke, 1, 1, 16, 16);
          g.DrawEllipse(stroke, 5.6f, 1, 6.8f, 16);
          g.DrawLine(stroke, 1, 9, 17, 9);
        }
        g.Restore(state);
      }
      else g.DrawImageUnscaled(icon, x, y);
      x += icon.Width + gap;
      if (!IconOnly) TextRenderer.DrawText(g, Text, font, new Rectangle(x, 0, Math.Max(0, Width - x), Height), ink, flags);
      if (Focused && ShowFocusCues)
        ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), ink, fill);
    }
  }
}
