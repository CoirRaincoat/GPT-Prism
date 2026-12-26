using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace CodexDreamSkin.Manager;

internal sealed partial class MainForm : Form
{
  private static string DisplayName => ManagerLanguage.ProductName;
  private static string Copy(string chinese, string english) => ManagerLanguage.Text(chinese, english);
  private static readonly Color Canvas = Color.FromArgb(16, 18, 29);
  private static readonly Color Surface = Color.FromArgb(26, 29, 45);
  private static readonly Color SurfaceRaised = Color.FromArgb(37, 42, 63);
  private static readonly Color SurfaceHover = Color.FromArgb(49, 56, 84);
  private static readonly Color Accent = Color.FromArgb(151, 175, 255);
  private static readonly Color AccentHover = Color.FromArgb(183, 201, 255);
  private static readonly Color TextPrimary = Color.FromArgb(236, 239, 255);
  private static readonly Color TextMuted = Color.FromArgb(163, 173, 203);
  private static readonly Color Success = Color.FromArgb(103, 211, 155);
  private static readonly Color Warning = Color.FromArgb(245, 190, 83);

  private readonly DreamSkinService _service;
  private readonly SettingsStore _settingsStore;
  private readonly WallpaperCatalog _catalog = new();
  private readonly AppSettings _settings;
  private readonly CancellationTokenSource _lifetime = new();
  private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 4000 };
  private readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 350 };
  private readonly NotifyIcon _trayIcon;
  private readonly Icon _appIcon;
  private readonly Icon _trayGlyph;
  private readonly ToolTip _toolTip = new();

  private readonly Panel _libraryGrid = new();
  private readonly Panel _emptyLibrary = new() { Dock = DockStyle.Fill, BackColor = Canvas, Visible = false };
  private readonly DeskButton _firstImport = new(ActionGlyph.Add) { Primary = true };
  private bool _libraryEmpty = true, _activeWallpaper;
  private readonly TextBox _searchBox = new();
  private readonly Label _librarySummary = new();
  private readonly Label _statusLabel = new();
  private readonly Label _statusDot = new();
  private readonly DeskButton _startButton = new(ActionGlyph.Play) { Row = true };
  private readonly DeskButton _importButton = new(ActionGlyph.Add) { Primary = true };
  private readonly DeskButton _pauseButton = new(ActionGlyph.Pause) { Row = true };
  private readonly DeskButton _themesButton = new(ActionGlyph.SavedThemes) { Row = true };
  private readonly DeskButton _wallpaperEngineButton = new(ActionGlyph.Workshop) { Row = true };
  private readonly DeskButton _applyButton = new(ActionGlyph.Apply) { Primary = true };
  private readonly DeskButton _restoreButton = new(ActionGlyph.Reset);
  private readonly DeskButton _previewTab = new(ActionGlyph.Window);
  private readonly ParameterSlider _revealSlider = new();
  private readonly ValueLabel _revealLabel = new();
  private readonly ParameterSlider _panelSlider = new();
  private readonly ValueLabel _panelLabel = new();
  private sealed class WallpaperAdjustment(int value)
  {
    public int Value { get; } = value;
    public bool Released { get; set; }
  }
  private WallpaperAdjustment? _revealAdjustment, _panelAdjustment;
  private bool _savingParameters, _liveWallpaper, _previewingMix;
  private readonly Label _selectionTitle = new();
  private readonly Label _selectionMeta = new();
  private readonly Label _messageLabel = new();
  private readonly Label _libraryPathLabel = new();
  private readonly ParameterSwitch _autoStartCheckBox = new() { AutoCheck = true };
  private readonly DeskButton _languageButton = new(ActionGlyph.Settings) { Enabled = false };
  private readonly ContextMenuStrip _languageMenu = new();
  private WallpaperPreview? _preview;
  private bool _findingViewport, _refreshing, _refreshAgain;
  private TaskCompletionSource? _moveFinished;
  private bool Moving => _moveFinished != null;
  private readonly Panel _previewSlot = new();
  private readonly Label _previewHeading = new();
  private readonly Panel _previewActionsSlot = new();
  private readonly Panel _previewActions = new();
  private readonly DeskButton _designButton = new(ActionGlyph.Adjust);
  private readonly Panel _designTools = new();
  private readonly ComboBox _cropMode = new();
  private readonly TrackBar _cropZoom = new();
  private readonly Label _cropHint = new();
  private readonly DeskButton _resetCrop = new(ActionGlyph.Reset);
  private readonly DeskButton _cancelCrop = new(ActionGlyph.Back);
  private Size _previewTarget;
  private bool _usesScreenRatio;
  private Action? _resizePanes;

  private WallpaperItem? _selectedWallpaper;
  private Control? _selectedCard;
  private CancellationTokenSource? _libraryLoad;
  private CancellationTokenSource? _selectionLoad;
  private CancellationTokenSource? _scenePreviewLoad;
  private BitmapSource? _sceneCover;
  private string _scenePreviewStatus = string.Empty;
  private WallpaperFraming _savedFraming = WallpaperFraming.Default;
  private WallpaperFraming _draftFraming = WallpaperFraming.Default;
  private bool _framingReady;
  private bool _editingCrop;
  private bool _cropResetRequested;
  private bool _updatingCropTools;
  private bool _busy;
  private bool _allowExit, _startMinimized, _exitRequested, _exitDrained;
  private Action<int>? _enterPane;
  private bool _initializing = true;
  private bool _languageReady;
  private bool _pauseRequested, _canPause;

  public LanguagePreference? RequestedLanguage { get; private set; }
  public bool RestoreSceneOnShow { get; init; } = true;
  public string? InitialWallpaperPath { get; init; }
  public string? SelectedWallpaperPath => _selectedWallpaper?.Path;
  public string SearchText
  {
    get => _searchBox.Text;
    init => _searchBox.Text = value;
  }

  public MainForm(DreamSkinService service, SettingsStore settingsStore, bool minimized)
  {
    _startMinimized = minimized;
    _service = service;
    _settingsStore = settingsStore;
    _settings = settingsStore.Load();

    Text = DisplayName;
    // Creating the handle for the title bar fixes the DPI, but also consumes
    // CenterScreen at the default 300 x 300 size. Place the final outer bounds
    // ourselves, after scaling, on the monitor where the manager was invoked.
    var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
    StartPosition = FormStartPosition.Manual;
    Location = workArea.Location;
    BackColor = Canvas;
    ForeColor = TextPrimary;
    Font = new Font("Segoe UI Variable Text", 10f, FontStyle.Regular, GraphicsUnit.Point);
    DoubleBuffered = true;
    _appIcon = LoadBrandIcon(32);
    _trayGlyph = LoadBrandIcon(16);
    Icon = _appIcon;
    SetDarkTitleBar(Handle);

    SuspendLayout();
    BuildLayout();
    ApplyHighDpiScaling();
    MinimumSize = ManagerLayout.WindowSizes(workArea.Size, DeviceDpi).Minimum;
    Bounds = ManagerLayout.CenteredBounds(workArea, DeviceDpi);
    _pauseButton.Enabled = false;
    _service.ConfirmCodexRestart = ConfirmCodexRestart;
    _trayIcon = BuildTrayIcon();
    _service.GlassChanged += OnGlassChanged;
    ResizeBegin += (_, _) => _moveFinished ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
    ResizeEnd += (_, _) =>
    {
      _moveFinished?.TrySetResult();
      _moveFinished = null;
      if (_refreshAgain) RefreshStatus();
    };
    _statusTimer.Tick += (_, _) =>
    {
      if (!Visible || Moving || _refreshing || _busy || WindowState == FormWindowState.Minimized) return;
      RefreshStatus();
      if (_editingCrop)
      {
        UpdatePreviewTarget();
      }
    };
    Activated += (_, _) => UpdatePreviewTarget();
    _searchTimer.Tick += async (_, _) =>
    {
      _searchTimer.Stop();
      await ReloadLibraryAsync();
    };

    Shown += async (_, _) =>
    {
      _autoStartCheckBox.Checked = AutoStartManager.IsEnabled();
      if (RestoreSceneOnShow)
      {
        try
        {
          await _service.RestoreActiveSceneAsync(_lifetime.Token);
        }
        catch (OperationCanceledException exception)
        {
          ShowMessage(exception.Message, false);
        }
        catch (Exception exception)
        {
          ShowError(exception);
        }
      }
      if (_moveFinished is { } move) await move.Task;
      if (IsDisposed || _exitRequested) return;
      _initializing = false;
      RefreshStatus();
      SetParametersOpen(OpenParameters);
      await OpenLibraryAsync();
      if (IsDisposed || _exitRequested) return;
      _statusTimer.Start();
      _languageReady = true;
      _languageButton.Enabled = !_busy && !_editingCrop;
      RefreshGlassControls();
      if (_startMinimized)
      {
        Hide();
      }
    };
    FormClosing += OnFormClosing;
  }

  protected override void OnShown(EventArgs e)
  {
    // Finish the first paint before the first interactive move. Otherwise
    // Windows can run cold paint and layout work inside its nested move loop.
    Refresh();
    base.OnShown(e);
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing && !IsDisposed)
    {
      _service.GlassChanged -= OnGlassChanged;
      _moveFinished?.TrySetResult();
      _glassSlider.Finish();
      _preferenceWrite.GetAwaiter().GetResult();
      _lifetime.Cancel();
      _libraryLoad?.Cancel();
      CancelSelectionPreview();
      _statusTimer.Dispose();
      _searchTimer.Dispose();
      _toolTip.Dispose();
      _languageMenu.Dispose();
      var trayMenu = _trayIcon.ContextMenuStrip;
      _trayIcon.Dispose();
      trayMenu?.Dispose();
      _trayGlyph.Dispose();
      _appIcon.Dispose();
      _lifetime.Dispose();
      _libraryLoad?.Dispose();
    }
    base.Dispose(disposing);
  }

  protected override bool ProcessCmdKey(ref Message message, Keys keyData)
  {
    if (keyData == Keys.Escape && DismissFeedback()) return true;
    if (keyData == Keys.Escape && _editingCrop && !_busy && !_cropMode.DroppedDown)
    {
      EndCrop();
      return true;
    }
    if (keyData == Keys.Escape && ParametersOpen)
    {
      SetParametersOpen(false);
      return true;
    }
    return base.ProcessCmdKey(ref message, keyData);
  }

  private void BuildLayout()
  {
    ConfigureButton(_startButton, Copy("启动 / 重新应用", "Start / Reapply"), false);
    _startButton.Dock = DockStyle.Top;
    _startButton.Height = 42;
    _startButton.AccessibleName = Copy("启动或重新应用 Codex 动态壁纸", "Start or reapply Codex Dynamic Skin");
    _startButton.Click += async (_, _) => await RunOperationAsync(
      Copy("正在启动 Codex 动态壁纸…", "Starting Codex Dynamic Skin…"),
      () => _service.StartAsync(_lifetime.Token),
      Copy("Codex 动态壁纸已启动。", "Codex Dynamic Skin has started."));

    var sidebar = new Panel
    {
      Dock = DockStyle.Fill,
      Margin = new Padding(0),
      BackColor = Surface,
      Padding = new Padding(16, 18, 16, 12),
    };
    var left = new Panel
    {
      Dock = DockStyle.Fill,
      AutoScroll = true,
      BackColor = Surface,
    };
    var libraryHeading = CreateLabel(Copy("壁纸库", "Wallpaper library"), 11f, FontStyle.Bold, TextPrimary);
    libraryHeading.Dock = DockStyle.Top;
    libraryHeading.Height = 28;
    left.Controls.Add(libraryHeading);

    _libraryPathLabel.Dock = DockStyle.Top;
    _libraryPathLabel.Height = 32;
    _libraryPathLabel.ForeColor = TextMuted;
    _libraryPathLabel.Padding = new Padding(1, 0, 0, 6);
    _libraryPathLabel.Text = CompactPath(_settings.LibraryPath);
    _libraryPathLabel.AutoEllipsis = true;
    _libraryPathLabel.AccessibleName = Copy("当前壁纸库路径", "Current wallpaper library path");
    _toolTip.SetToolTip(_libraryPathLabel, _settings.LibraryPath);
    left.Controls.Add(_libraryPathLabel);
    left.Controls.SetChildIndex(_libraryPathLabel, 0);

    ConfigureButton(_importButton, Copy("添加壁纸", "Add wallpaper"), true);
    _importButton.Dock = DockStyle.Top;
    _importButton.Height = 40;
    _importButton.AccessibleName = Copy("添加图片或视频壁纸", "Add an image or video wallpaper");
    _importButton.Click += async (_, _) => await ImportWallpapersAsync();
    left.Controls.Add(_importButton);
    left.Controls.SetChildIndex(_importButton, 0);

    var chooseFolderButton = new DeskButton(ActionGlyph.ChangeLibrary) { Row = true };
    ConfigureButton(chooseFolderButton, Copy("更换壁纸库", "Change library"), false);
    chooseFolderButton.Dock = DockStyle.Top;
    chooseFolderButton.Height = 42;
    chooseFolderButton.Click += async (_, _) => await ChooseLibraryAsync();
    left.Controls.Add(chooseFolderButton);
    left.Controls.SetChildIndex(chooseFolderButton, 0);

    var openFolderButton = new DeskButton(ActionGlyph.OpenFolder) { Row = true };
    ConfigureButton(openFolderButton, Copy("打开文件夹", "Open folder"), false);
    openFolderButton.Dock = DockStyle.Top;
    openFolderButton.Height = 42;
    openFolderButton.Margin = new Padding(0, 8, 0, 0);
    openFolderButton.Click += (_, _) => OpenLibraryFolder();
    left.Controls.Add(openFolderButton);
    left.Controls.SetChildIndex(openFolderButton, 0);

    var actionsHeading = CreateLabel(Copy("外观管理", "Controls"), 11f, FontStyle.Bold, TextPrimary);
    actionsHeading.Dock = DockStyle.Top;
    actionsHeading.Height = 60;
    actionsHeading.Paint += (_, e) =>
    {
      var dpi = actionsHeading.DeviceDpi / 96f;
      using var separator = new Pen(SurfaceHover, dpi);
      e.Graphics.DrawLine(separator, 0, 12 * dpi, actionsHeading.Width, 12 * dpi);
    };
    actionsHeading.Padding = new Padding(0, 24, 0, 0);
    left.Controls.Add(actionsHeading);
    left.Controls.SetChildIndex(actionsHeading, 0);

    left.Controls.Add(_startButton);
    left.Controls.SetChildIndex(_startButton, 0);
    ConfigureButton(_pauseButton, Copy("暂停皮肤", "Pause skin"), false);
    _pauseButton.Dock = DockStyle.Top;
    _pauseButton.Height = 42;
    _pauseButton.Click += async (_, _) =>
    {
      var nextPaused = !_pauseRequested;
      await RunOperationAsync(
        nextPaused ? Copy("正在暂停皮肤…", "Pausing skin…") : Copy("正在恢复皮肤…", "Resuming skin…"),
        () => _service.SetPausedAsync(nextPaused, _lifetime.Token),
        nextPaused ? Copy("皮肤已暂停。", "Skin paused.") : Copy("皮肤已恢复。", "Skin resumed."));
    };
    left.Controls.Add(_pauseButton);
    left.Controls.SetChildIndex(_pauseButton, 0);

    ConfigureButton(_themesButton, Copy("已保存主题", "Saved themes"), false);
    _themesButton.Dock = DockStyle.Top;
    _themesButton.Height = 42;
    _themesButton.AccessibleName = Copy("管理已保存主题", "Manage saved themes");
    _themesButton.Click += (_, _) => ShowSavedThemes();
    left.Controls.Add(_themesButton);
    left.Controls.SetChildIndex(_themesButton, 0);

    ConfigureButton(_wallpaperEngineButton, "Wallpaper Engine", false);
    _wallpaperEngineButton.Dock = DockStyle.Top;
    _wallpaperEngineButton.Height = 42;
    _wallpaperEngineButton.AccessibleName = Copy("选择本机已下载的 Wallpaper Engine 视频", "Choose a locally downloaded Wallpaper Engine video");
    _wallpaperEngineButton.Click += async (_, _) => await ShowWallpaperEngineAsync();
    left.Controls.Add(_wallpaperEngineButton);
    left.Controls.SetChildIndex(_wallpaperEngineButton, 0);

    _restoreButton.Click += async (_, _) => await RestoreAsync();
    _languageButton.Click += (_, _) => ShowLanguageMenu();

    _autoStartCheckBox.AccessibleName = Copy("开机启动管理器", "Start manager at sign-in");
    _autoStartCheckBox.CheckedChanged += (_, _) =>
    {
      if (_initializing)
      {
        return;
      }
      try
      {
        AutoStartManager.SetEnabled(_autoStartCheckBox.Checked);
        _settings.StartWithWindows = _autoStartCheckBox.Checked;
        _settingsStore.Save(_settings);
        ShowMessage(_autoStartCheckBox.Checked ? Copy("已开启开机启动。", "The manager will start at sign-in.") : Copy("已关闭开机启动。", "Start at sign-in is off."), false);
      }
      catch (Exception exception)
      {
        ShowError(exception);
      }
    };
    sidebar.Controls.Add(left);
    EnableDoubleBuffering(left);

    var preview = BuildPreviewPanel();
    var library = BuildLibraryPanel(out var topOfLibrary);

    var rootPane = new TableLayoutPanel
    {
      ColumnCount = 3,
      RowCount = 1,
      BackColor = Canvas,
    };
    var sidebarColumn = new ColumnStyle(SizeType.Absolute, 224);
    var previewColumn = new ColumnStyle(SizeType.Absolute, 352);
    rootPane.ColumnStyles.Add(sidebarColumn);
    rootPane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    rootPane.ColumnStyles.Add(previewColumn);
    rootPane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    rootPane.Controls.Add(sidebar, 0, 0);
    rootPane.Controls.Add(library, 1, 0);
    rootPane.Controls.Add(preview, 2, 0);
    // The children paint their own surfaces. Do not allocate a full-size
    // table buffer for each step of a resize.

    var compactNavigation = new TableLayoutPanel
    {
      Dock = DockStyle.Top,
      Height = 42,
      ColumnCount = 3,
      RowCount = 1,
      Padding = new Padding(12, 0, 12, 2),
      BackColor = Surface,
      AccessibleName = Copy("管理器区域", "Manager sections"),
      Visible = false,
    };
    compactNavigation.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    var tabs = new[] { new DeskButton(ActionGlyph.SavedThemes), new DeskButton(ActionGlyph.Workshop), _previewTab };
    var tabNames = new[] { Copy("壁纸库与控制", "Library controls"), Copy("我的壁纸", "My wallpapers"), Copy("预览与应用", "Preview and apply") };
    var activePane = 1;
    var resizingPanes = false;
    // Translate the already laid-out pane. Resizing it every frame would
    // repeatedly reflow the gallery and rebuild the native video viewport.
    Motion? entrance = null;
    entrance = new Motion(rootPane, () => rootPane.Left = (int)MathF.Round(entrance!.Current));
    _enterPane = direction =>
    {
      if (!rootPane.Visible || !MotionEnabled || Moving) return;
      entrance.Snap(direction * ScalePx(12, rootPane.DeviceDpi / 96f));
      entrance.To(0, 170);
    };
    Shown += (_, _) => { if (!_startMinimized) _enterPane(1); };
    for (var index = 0; index < tabs.Length; index++)
    {
      var pane = index;
      var tab = tabs[index];
      ConfigureButton(tab, tabNames[index], false);
      tab.Dock = DockStyle.Fill;
      tab.Click += (_, _) =>
      {
        if (activePane == pane) return;
        int direction = Math.Sign(pane - activePane);
        activePane = pane;
        ResizeSidePanes();
        _enterPane(direction);
      };
      compactNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 1));
      compactNavigation.Controls.Add(tab, index, 0);
    }

    void ResizeSidePanes()
    {
      if (resizingPanes)
      {
        return;
      }
      resizingPanes = true;
      rootPane.SuspendLayout();
      try
      {
        var width = _wallpaperPage.ClientSize.Width;
        var dpi = _wallpaperPage.DeviceDpi;
        var compact = _libraryEmpty
          ? width < ScalePx(710, dpi / 96f)
          : ManagerLayout.UsesCompactPanes(width, dpi);
        var (sidebarWidth, previewWidth) = ManagerLayout.SidePaneWidths(width, dpi);
        var empty = _libraryEmpty && !_editingCrop;
        if (empty && activePane == 2) activePane = 1;
        compactNavigation.Visible = compact && !_editingCrop;
        var top = compact && !_editingCrop ? compactNavigation.Height : 0;
        rootPane.SetBounds(rootPane.Left, top, width, Math.Max(0, _wallpaperPage.ClientSize.Height - top));
        compactNavigation.ColumnStyles[2].Width = empty ? 0 : 1;
        _previewTab.Visible = !empty;
        sidebar.Visible = !_editingCrop && (!compact || activePane == 0);
        library.Visible = !_editingCrop && (!compact || activePane == 1);
        preview.Visible = !empty && (_editingCrop || !compact || activePane == 2);
        _emptyLibrary.Visible = empty;
        _firstImport.Visible = compact;
        _libraryGrid.Visible = topOfLibrary.Visible = !empty;
        sidebarColumn.Width = _editingCrop ? 0 : compact ? (activePane == 0 ? width : 0) : sidebarWidth;
        previewColumn.Width = empty ? 0 : _editingCrop ? width : compact ? (activePane == 2 ? width : 0) : previewWidth;
        for (var index = 0; index < tabs.Length; index++)
        {
          var active = index == activePane;
          tabs[index].Selected = active;
          tabs[index].AccessibleDescription = active ? Copy("当前区域", "Current section") : null;
        }
      }
      finally
      {
        rootPane.ResumeLayout(true);
        resizingPanes = false;
      }
    }
    _wallpaperPage.Resize += (_, _) => ResizeSidePanes();
    _wallpaperPage.DpiChangedAfterParent += (_, _) => ResizeSidePanes();
    _resizePanes = ResizeSidePanes;

    _wallpaperPage.Controls.Add(rootPane);
    _wallpaperPage.Controls.Add(compactNavigation);
    BuildWorkbench();
  }

  private void ApplyHighDpiScaling()
  {
    // Assign AutoScaleDimensions AFTER every child exists: the assignment arms
    // required-scaling, and the next layout pass scales the whole tree by
    // CurrentAutoScaleDimensions / AutoScaleDimensions (2.0 at 200% DPI).
    // Assigning it while the form is empty would consume the flag and leave
    // every control unscaled.
    AutoScaleMode = AutoScaleMode.Dpi;
    AutoScaleDimensions = new SizeF(96F, 96F);
    ResumeLayout(false);
    PerformLayout();
  }

  private Control BuildLibraryPanel(out Panel topOfLibrary)
  {
    var panel = new Panel
    {
      Dock = DockStyle.Fill,
      Margin = new Padding(0),
      BackColor = Canvas,
      Padding = new Padding(20, 18, 12, 12),
    };
    var top = topOfLibrary = new Panel { Dock = DockStyle.Top, Height = 100, BackColor = Canvas };
    var title = CreateLabel(Copy("我的壁纸", "My wallpapers"), 17f, FontStyle.Bold, TextPrimary);
    title.Dock = DockStyle.Top;
    title.Height = 34;
    _librarySummary.Dock = DockStyle.Top;
    _librarySummary.Height = 26;
    _librarySummary.ForeColor = TextMuted;
    _librarySummary.AutoEllipsis = true;
    _librarySummary.Text = Copy("正在读取…", "Loading…");

    var searchField = new Panel
    {
      Dock = DockStyle.Top,
      Height = 34,
      BackColor = Canvas,
      Padding = new Padding(36, 6, 12, 0),
    };
    StyleSearchField(searchField);
    _searchBox.PlaceholderText = Copy("搜索壁纸…", "Search wallpapers…");
    _searchBox.BorderStyle = BorderStyle.None;
    _searchBox.BackColor = SurfaceRaised;
    _searchBox.ForeColor = TextPrimary;
    _searchBox.Dock = DockStyle.Top;
    _searchBox.AccessibleName = Copy("搜索壁纸", "Search wallpapers");
    _searchBox.TextChanged += (_, _) =>
    {
      if (_initializing)
      {
        return;
      }
      _searchTimer.Stop();
      _searchTimer.Start();
    };
    searchField.Controls.Add(_searchBox);
    searchField.Click += (_, _) => _searchBox.Focus();
    top.Controls.Add(searchField);
    top.Controls.Add(_librarySummary);
    top.Controls.Add(title);

    _libraryGrid.Dock = DockStyle.Fill;
    _libraryGrid.AutoScroll = true;
    _libraryGrid.BackColor = Canvas;
    _libraryGrid.AccessibleName = Copy("壁纸列表", "Wallpaper list");
    _libraryGrid.Resize += (_, _) => LayoutLibraryCards();
    _libraryGrid.DpiChangedAfterParent += (_, _) => LayoutLibraryCards();
    EnableDoubleBuffering(_libraryGrid);
    BuildEmptyLibrary();
    panel.Controls.Add(_emptyLibrary);
    panel.Controls.Add(_libraryGrid);
    panel.Controls.Add(top);
    return panel;
  }

  private Control BuildPreviewPanel()
  {
    var previewPane = new Panel
    {
      Dock = DockStyle.Fill,
      Margin = new Padding(0),
      BackColor = Surface,
      Padding = new Padding(16, 18, 16, 10),
    };
    var panel = new Panel
    {
      Dock = DockStyle.Fill,
      AutoScroll = true,
      BackColor = Surface,
    };
    _previewHeading.Text = Copy("预览与应用", "Preview and apply");
    _previewHeading.Font = new Font(Font.FontFamily, 15f, FontStyle.Bold);
    _previewHeading.ForeColor = TextPrimary;
    _previewHeading.Dock = DockStyle.Top;
    _previewHeading.Height = 36;

    _previewSlot.Dock = DockStyle.Top;
    _previewSlot.Height = 170;
    _previewSlot.BackColor = Canvas;
    panel.Controls.Add(_previewSlot);
    _previewActionsSlot.Dock = DockStyle.Top;
    _previewActionsSlot.Controls.Add(_previewActions);
    panel.Controls.Add(_previewActionsSlot);
    panel.Controls.SetChildIndex(_previewActionsSlot, 0);
    panel.Resize += (_, _) => ResizePreview();
    _previewSlot.Resize += (_, _) => ResizePreview();
    _previewActionsSlot.Resize += (_, _) => ResizePreview();
    panel.DpiChangedAfterParent += (_, _) => UpdatePreviewTarget();
    _selectionTitle.Dock = DockStyle.Top;
    _selectionTitle.Height = 40;
    _selectionTitle.Padding = new Padding(0, 10, 0, 0);
    _selectionTitle.Font = new Font(Font.FontFamily, 12f, FontStyle.Bold);
    _selectionTitle.ForeColor = TextPrimary;
    _selectionTitle.Text = Copy("请选择一张壁纸", "Select a wallpaper");
    _selectionTitle.AutoEllipsis = true;

    _selectionMeta.Dock = DockStyle.Top;
    _selectionMeta.Height = 32;
    _selectionMeta.ForeColor = TextMuted;
    _selectionMeta.AutoEllipsis = true;
    _selectionMeta.Text = Copy("支持 PNG、JPEG、WebP、MP4、WebM", "PNG, JPEG, WebP, MP4, WebM");

    var cropControls = BuildCropTools();

    ConfigureButton(_applyButton, Copy("应用到 Codex", "Apply to Codex"), true);
    _applyButton.Dock = DockStyle.Top;
    _applyButton.Height = 44;
    _applyButton.TabIndex = 2;
    _applyButton.Enabled = false;
    _applyButton.Click += async (_, _) => await ApplySelectedAsync();
    _previewActions.Controls.AddRange([_applyButton, cropControls, _designButton, _selectionMeta, _selectionTitle]);

    _messageLabel.Dock = DockStyle.Bottom;
    _messageLabel.Height = 42;
    _messageLabel.ForeColor = TextMuted;
    _messageLabel.TextAlign = ContentAlignment.MiddleLeft;
    _messageLabel.AutoEllipsis = true;
    _messageLabel.Text = Copy("选择壁纸后可直接应用。", "Select a wallpaper to apply it.");
    _toolTip.SetToolTip(_messageLabel, _messageLabel.Text);
    previewPane.Controls.Add(panel);
    previewPane.Controls.Add(_messageLabel);
    previewPane.Controls.Add(_previewHeading);
    EnableDoubleBuffering(panel);
    UpdatePreviewTarget();
    UpdateCropTools();
    return previewPane;
  }

  private Control BuildCropTools()
  {
    ConfigureButton(_designButton, Copy("调整画面", "Adjust framing"), false);
    _designButton.Dock = DockStyle.Top;
    _designButton.Height = 40;
    _designButton.Click += async (_, _) => await BeginCropAsync();

    _designTools.Dock = DockStyle.Top;
    _designTools.Height = 142;
    _designTools.TabIndex = 1;
    _designTools.Visible = false;
    _cropMode.Dock = DockStyle.Top;
    _cropMode.DropDownStyle = ComboBoxStyle.DropDownList;
    _cropMode.BackColor = SurfaceRaised;
    _cropMode.ForeColor = TextPrimary;
    _cropMode.AccessibleName = Copy("画面显示方式", "Wallpaper fit");
    _cropMode.Items.AddRange([Copy("填满窗口", "Fill window"), Copy("完整显示", "Fit entire wallpaper")]);
    _cropMode.SelectedIndexChanged += (_, _) =>
    {
      if (!_updatingCropTools)
      {
        _draftFraming = (_draftFraming with { Mode = _cropMode.SelectedIndex == 1 ? "contain" : "cover" }).Normalize();
        UpdateCropTools();
      }
    };

    _cropHint.Dock = DockStyle.Top;
    _cropHint.Height = 40;
    _cropHint.ForeColor = TextMuted;
    _cropHint.TextAlign = ContentAlignment.MiddleLeft;
    _cropZoom.Dock = DockStyle.Top;
    _cropZoom.TabIndex = 1;
    _cropZoom.AutoSize = false;
    _cropZoom.Height = 32;
    _cropZoom.Minimum = 100;
    _cropZoom.Maximum = 300;
    _cropZoom.TickFrequency = 50;
    _cropZoom.SmallChange = 5;
    _cropZoom.LargeChange = 25;
    _cropZoom.AccessibleName = Copy("缩放，100% 到 300%", "Zoom, 100% to 300%");
    _cropZoom.ValueChanged += (_, _) =>
    {
      if (!_updatingCropTools)
      {
        _draftFraming = _draftFraming with { Zoom = _cropZoom.Value / 100d };
        UpdateCropTools();
      }
    };

    var actions = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 2, RowCount = 1, TabIndex = 2 };
    actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
    actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
    actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    ConfigureButton(_resetCrop, Copy("重置画面", "Reset"), false);
    _resetCrop.AccessibleName = Copy("重置画面", "Reset framing");
    _resetCrop.Dock = DockStyle.Fill;
    _resetCrop.Click += (_, _) =>
    {
      _draftFraming = WallpaperFraming.Default;
      _cropResetRequested = true;
      UpdateCropTools();
    };
    ConfigureButton(_cancelCrop, Copy("取消", "Cancel"), false);
    _cancelCrop.AccessibleName = Copy("取消并返回", "Cancel and return");
    _cancelCrop.Dock = DockStyle.Fill;
    _cancelCrop.TabIndex = 1;
    _cancelCrop.Click += (_, _) => EndCrop();
    actions.Controls.Add(_resetCrop, 0, 0);
    actions.Controls.Add(_cancelCrop, 1, 0);
    _designTools.Controls.AddRange([actions, _cropZoom, _cropHint, _cropMode]);
    return _designTools;
  }

  // WPF interop is only needed when a wallpaper has actually been selected.
  private void EnsureWallpaperPreview()
  {
    if (_preview is not null) return;
    var preview = _preview = new WallpaperPreview();
    preview.VisibleChanged += (_, _) =>
    {
      if (preview.Visible) preview.ResumeVideo();
      else preview.PauseVideo();
    };
    preview.MediaChanged += UpdateCropTools;
    preview.FramingDragged += framing =>
    {
      _draftFraming = framing;
      preview.SetFraming(_draftFraming, _editingCrop);
    };
    _previewSlot.Controls.Add(preview);
    ResizePreview();
  }

  private async void UpdatePreviewTarget()
  {
    if (_previewTarget.IsEmpty || _usesScreenRatio)
    {
      _usesScreenRatio = true;
      _previewTarget = Screen.FromControl(this).WorkingArea.Size;
      ResizePreview();
    }
    if (_selectedWallpaper is null || _findingViewport || Moving || IsDisposed) return;
    _findingViewport = true;
    Size target;
    try { target = await Task.Run(CodexClientViewport.Find); }
    catch (Exception) { target = Size.Empty; }
    finally { _findingViewport = false; }
    if (IsDisposed || _selectedWallpaper is null) return;
    _usesScreenRatio = target.IsEmpty;
    _previewTarget = _usesScreenRatio ? Screen.FromControl(this).WorkingArea.Size : target;
    ResizePreview();
    if (_editingCrop) UpdateCropHint();
  }

  private void ResizePreview()
  {
    if (_previewSlot.Parent is not Panel panel)
    {
      return;
    }
    var size = new Size(_previewSlot.ClientSize.Width, panel.ClientSize.Height);
    var bounds = ManagerLayout.PreviewBounds(size, panel.DeviceDpi, _previewTarget, design: _editingCrop);
    if (!bounds.IsEmpty)
    {
      _previewSlot.Height = bounds.Height;
      if (_preview is not null) _preview.Bounds = bounds;
    }
    var actionsWidth = _previewActionsSlot.ClientSize.Width;
    if (_editingCrop)
    {
      actionsWidth = Math.Min(actionsWidth, ScalePx(560, panel.DeviceDpi / 96f));
    }
    var actionsHeight = _selectionTitle.Height + _selectionMeta.Height + _applyButton.Height +
      (_editingCrop ? _designTools.Height : _designButton.Height);
    _previewActionsSlot.Height = actionsHeight;
    _previewActions.Bounds = new Rectangle(
      (_previewActionsSlot.ClientSize.Width - actionsWidth) / 2, 0, actionsWidth, actionsHeight);
  }

  private async Task ReloadLibraryAsync()
  {
    _libraryLoad?.Cancel();
    _libraryLoad?.Dispose();
    _libraryLoad = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
    var token = _libraryLoad.Token;
    _librarySummary.Text = Copy("正在读取壁纸库…", "Loading wallpaper library…");
    try
    {
      var libraryItems = await _catalog.LoadAsync(_settings.LibraryPath, _searchBox.Text, token);
      if (_moveFinished is { } move) await move.Task.WaitAsync(token);
      token.ThrowIfCancellationRequested();
      var importedItems = WallpaperEngineReferenceCatalog.ResolveAndPrune(
        _settings.WallpaperEngineImports,
        _searchBox.Text,
        out var importsChanged);
      if (importsChanged)
      {
        _settingsStore.Save(_settings);
      }
      var items = libraryItems
        .Concat(importedItems)
        .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
        .Select(group => group.First())
        .OrderByDescending(item => item.LastWriteTime)
        .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
        .Take(500)
        .ToArray();
      var wasEmpty = _libraryEmpty;
      _libraryEmpty = items.Length == 0 && string.IsNullOrWhiteSpace(_searchBox.Text);
      _librarySummary.Text = items.Length == 0
        ? _libraryEmpty ? Copy("暂无壁纸", "No wallpapers yet") : Copy("未找到匹配的壁纸", "No matching wallpapers")
        : Copy($"共 {items.Length} 张壁纸", items.Length == 1 ? "1 wallpaper" : $"{items.Length} wallpapers");

      // Keep the message pump responsive even with hundreds of wallpapers.
      // Do not hold a layout lock across an await or a new search.
      int next = 0;
      do
      {
        if (next > 0)
        {
          await Task.Delay(1, token);
          if (_moveFinished is { } drag) await drag.Task.WaitAsync(token);
        }
        token.ThrowIfCancellationRequested();
        _libraryGrid.SuspendLayout();
        try
        {
          if (next == 0)
          {
            ClearLibraryCards();
            _arrangeWorkbench?.Invoke();
            _resizePanes?.Invoke();
            if (wasEmpty != _libraryEmpty) _enterPane?.Invoke(_libraryEmpty ? -1 : 1);
            _libraryGrid.AutoScrollPosition = Point.Empty;
          }
          var stop = Math.Min(items.Length, next + 12);
          while (next < stop) _libraryGrid.Controls.Add(CreateWallpaperCard(items[next++]));
          LayoutLibraryCards();
        }
        finally { _libraryGrid.ResumeLayout(true); }
      } while (next < items.Length);

      _ = LoadCardThumbnailsAsync(items, token);
    }
    catch (OperationCanceledException)
    {
      // A newer search or folder selection owns the next render.
    }
    catch (Exception exception)
    {
      _libraryEmpty = false;
      _arrangeWorkbench?.Invoke();
      _resizePanes?.Invoke();
      _librarySummary.Text = Copy("读取壁纸库失败", "Could not load the wallpaper library");
      ShowError(exception);
    }
  }

  private async Task LoadCardThumbnailsAsync(
    IReadOnlyList<WallpaperItem> items,
    CancellationToken token)
  {
    var cardMap = _libraryGrid.Controls
      .OfType<Panel>()
      .Where(control => control.Tag is WallpaperItem)
      .ToDictionary(control => ((WallpaperItem)control.Tag!).Path, StringComparer.OrdinalIgnoreCase);

    foreach (var item in items)
    {
      token.ThrowIfCancellationRequested();
      var scale = _libraryGrid.DeviceDpi / 96f;
      var thumbnail = await Task.Run(
        () => ShellThumbnail.GetCardThumbnail(item, ScalePx(280, scale), ScalePx(170, scale)),
        token);
      if (thumbnail is null)
      {
        continue;
      }
      if (token.IsCancellationRequested || !cardMap.TryGetValue(item.Path, out var card) || card.IsDisposed)
      {
        thumbnail.Dispose();
        continue;
      }
      // The await above already resumed on the UI thread.
      var image = card.Controls.OfType<PictureBox>().FirstOrDefault();
      if (image == null) { thumbnail.Dispose(); continue; }
      image.Image?.Dispose();
      image.Image = thumbnail;
    }
  }

  private sealed class WallpaperCard : Panel
  {
    private readonly Motion _highlight;
    public WallpaperCard() => _highlight = new Motion(this, PaintHighlight);
    public void Highlight(bool selected, bool hover = false) => _highlight.To(selected ? 2 : hover ? 1 : 0);
    private void PaintHighlight()
    {
      var level = _highlight.Current;
      BackColor = level < 1 ? Blend(Surface, SurfaceHover, level)
        : Blend(SurfaceHover, Color.FromArgb(46, 55, 87), level - 1);
    }
  }

  private Panel CreateWallpaperCard(WallpaperItem item)
  {
    // Cards are created at runtime (after the form has scaled), so their pixel
    // constants must be scaled by the live DPI factor explicitly.
    var scale = DeviceDpi / 96f;
    var card = new WallpaperCard
    {
      Width = ScalePx(226, scale),
      BackColor = Surface,
      Cursor = Cursors.Hand,
      Tag = item,
      AccessibleName = $"{item.Name}，{item.SourceLabel}",
    };
    var image = new PictureBox
    {
      Dock = DockStyle.Top,
      Height = ScalePx(126, scale),
      BackColor = Color.FromArgb(9, 10, 13),
      SizeMode = PictureBoxSizeMode.Zoom,
      Cursor = Cursors.Hand,
    };
    card.Controls.Add(image);
    var title = CreateLabel(item.Name, 9.5f, FontStyle.Bold, TextPrimary);
    title.Location = new Point(ScalePx(10, scale), ScalePx(136, scale));
    title.Size = new Size(ScalePx(204, scale), ScalePx(22, scale));
    title.AutoEllipsis = true;
    title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
    title.Cursor = Cursors.Hand;
    _toolTip.SetToolTip(title, item.Name);
    card.Controls.Add(title);
    var metaText = $"{item.SourceLabel} · {item.SizeLabel}";
    var meta = CreateLabel(metaText, 8.5f, FontStyle.Regular, TextMuted);
    meta.Location = new Point(ScalePx(10, scale), ScalePx(162, scale));
    meta.Size = new Size(ScalePx(204, scale), ScalePx(20, scale));
    meta.AutoEllipsis = true;
    meta.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
    meta.Cursor = Cursors.Hand;
    _toolTip.SetToolTip(meta, metaText);
    card.Controls.Add(meta);
    EnableDoubleBuffering(card);

    void SelectCard(object? _, EventArgs __) => SelectWallpaper(item, card);
    card.Click += SelectCard;
    image.Click += SelectCard;
    title.Click += SelectCard;
    meta.Click += SelectCard;
    foreach (Control control in new Control[] { card, image, title, meta })
    {
      control.MouseEnter += (_, _) =>
      {
        if (card != _selectedCard)
        {
          card.Highlight(false, hover: true);
        }
      };
      control.MouseLeave += (_, _) =>
      {
        if (card != _selectedCard)
        {
          card.Highlight(false, card.ClientRectangle.Contains(card.PointToClient(Cursor.Position)));
        }
      };
    }
    return card;
  }

  private void SelectWallpaper(WallpaperItem item, Control card, bool showPreview = true)
  {
    if (_busy) return;
    if (ReferenceEquals(_selectedCard, card) && _framingReady)
    {
      if (showPreview && _previewTab.Visible) _previewTab.PerformClick();
      return;
    }
    if (_selectedCard is WallpaperCard { IsDisposed: false } previous)
    {
      previous.Highlight(false);
    }
    CancelSelectionPreview();
    SetCropEditing(false);
    _framingReady = false;
    _savedFraming = WallpaperFraming.Default;
    _draftFraming = _savedFraming;
    EnsureWallpaperPreview();
    _selectedWallpaper = item;
    _selectedCard = card;
    if (card is WallpaperCard selected) selected.Highlight(true);
    _selectionTitle.Text = item.Name;
    _selectionMeta.Text = $"{item.SourceLabel} · {item.Extension} · {item.SizeLabel}";
    _toolTip.SetToolTip(_selectionTitle, item.Name);
    _toolTip.SetToolTip(_selectionMeta, _selectionMeta.Text);
    if (showPreview && _previewTab.Visible)
    {
      _previewTab.PerformClick();
    }
    UpdatePreviewTarget();
    UpdateCropTools();
    _selectionLoad = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
    var token = _selectionLoad.Token;
    _ = LoadWallpaperFramingAsync(item, token);
    _ = ShowPreviewAsync(item, token);
  }

  private async Task LoadWallpaperFramingAsync(WallpaperItem item, CancellationToken token)
  {
    try
    {
      var framing = await _service.GetWallpaperFramingAsync(item.Path, token);
      token.ThrowIfCancellationRequested();
      _savedFraming = framing;
      _draftFraming = framing;
      _framingReady = true;
      UpdateCropTools();
    }
    catch (Exception) when (token.IsCancellationRequested)
    {
      // A new selection or shutdown owns the preview.
    }
    catch (Exception)
    {
      ShowMessage(Copy("无法读取已保存的画面设置。", "Could not load saved framing."), true);
    }
  }

  private async Task ShowPreviewAsync(WallpaperItem item, CancellationToken token)
  {
    try
    {
      switch (item.Kind)
      {
        case WallpaperKind.Video:
          _preview?.ShowVideo(item.Path);
          if (!Visible || _preview?.Visible != true) _preview?.PauseVideo();
          break;
        case WallpaperKind.Scene:
          _ = LoadSceneCoverAsync(item, token);
          await LoadScenePreviewAsync(item);
          break;
        default:
          _preview?.ShowStatus(Copy("正在加载图片…", "Loading image…"));
          var image = await Task.Run(() => WallpaperPreview.DecodeImage(item.Path), token);
          token.ThrowIfCancellationRequested();
          _preview?.ShowImage(image);
          break;
      }
    }
    catch (Exception) when (token.IsCancellationRequested)
    {
      // A new selection or shutdown owns the preview.
    }
    catch (Exception)
    {
      _preview?.ShowStatus(Copy("无法打开此壁纸的原始画面", "Could not open the original wallpaper"));
    }
  }

  private async Task BeginCropAsync()
  {
    if (_selectedWallpaper is not { } item || !_framingReady || _editingCrop || _busy)
    {
      return;
    }
    _draftFraming = _savedFraming;
    _cropResetRequested = false;
    SetCropEditing(true);
    UpdatePreviewTarget();
    UpdateCropTools();
    if (item.Kind == WallpaperKind.Scene && _preview?.HasMedia != true)
    {
      UpdateScenePlaceholder();
      await LoadScenePreviewAsync(item);
    }
  }

  private async Task LoadScenePreviewAsync(WallpaperItem item)
  {
    if (_scenePreviewLoad is not null || _selectionLoad is null)
    {
      return;
    }
    var load = CancellationTokenSource.CreateLinkedTokenSource(_selectionLoad.Token);
    _scenePreviewLoad = load;
    var token = load.Token;
    _scenePreviewStatus = Copy("正在渲染场景画面…", "Rendering scene preview…");
    UpdateScenePlaceholder();
    try
    {
      using var frame = await _service.CaptureScenePreviewAsync(item.Path, token);
      var image = await Task.Run(() => WallpaperPreview.DecodeSceneFrame(frame), token);
      token.ThrowIfCancellationRequested();
      _preview?.ShowImage(image);
    }
    catch (Exception) when (token.IsCancellationRequested)
    {
      // Cancellation or a new selection owns the preview.
    }
    catch (Exception exception)
    {
      _scenePreviewStatus = Copy("场景画面预览不可用", "Scene preview unavailable");
      UpdateScenePlaceholder();
      if (_editingCrop)
      {
        ShowMessage(exception.Message, true);
      }
    }
    finally
    {
      if (ReferenceEquals(_scenePreviewLoad, load))
      {
        _scenePreviewLoad = null;
      }
      load.Dispose();
    }
  }

  private async Task LoadSceneCoverAsync(WallpaperItem item, CancellationToken token)
  {
    try
    {
      var path = WallpaperEngineReferenceCatalog.GetPreviewPath(item);
      if (string.Equals(path, item.Path, StringComparison.OrdinalIgnoreCase))
      {
        return;
      }
      var cover = await Task.Run(() => WallpaperPreview.DecodeImage(path), token);
      token.ThrowIfCancellationRequested();
      _sceneCover = cover;
      UpdateScenePlaceholder();
    }
    catch (Exception)
    {
      // The cover is optional. The scene preview uses the renderer's frame.
    }
  }

  private void UpdateScenePlaceholder()
  {
    if (_preview?.HasMedia == true && _scenePreviewLoad is null)
    {
      return;
    }
    var cover = _editingCrop ? null : _sceneCover;
    _preview?.ShowStatus(cover is null ? _scenePreviewStatus : Copy($"工坊封面\n{_scenePreviewStatus}", $"Workshop cover\n{_scenePreviewStatus}"), cover);
  }

  private void EndCrop()
  {
    SetCropEditing(false);
    _cropResetRequested = false;
    _draftFraming = _savedFraming;
    if (_selectedWallpaper?.Kind == WallpaperKind.Scene && _preview?.HasMedia != true)
    {
      UpdateScenePlaceholder();
    }
    UpdateCropTools();
  }

  private void CancelSelectionPreview()
  {
    _scenePreviewLoad?.Cancel();
    _scenePreviewLoad = null;
    _sceneCover = null;
    _scenePreviewStatus = string.Empty;
    _selectionLoad?.Cancel();
    _selectionLoad?.Dispose();
    _selectionLoad = null;
  }

  private void SetCropEditing(bool editing)
  {
    if (_editingCrop != editing)
    {
      if (editing) SetParametersOpen(false);
      _editingCrop = editing;
      _previewHeading.Text = editing ? Copy("调整画面", "Adjust framing") : Copy("预览与应用", "Preview and apply");
      _resizePanes?.Invoke();
      ResizePreview();
      _enterPane?.Invoke(editing ? 1 : -1);
      if (_previewSlot.Parent is ScrollableControl body)
      {
        body.AutoScrollPosition = Point.Empty;
      }
    }
  }

  private void UpdateCropTools()
  {
    _updatingCropTools = true;
    try
    {
      var contain = _draftFraming.Mode == "contain";
      var canAdjust = _editingCrop && !_busy && _preview?.HasMedia == true;
      _designButton.Visible = !_editingCrop;
      _designButton.Enabled = !_busy && _framingReady &&
        (_preview?.HasMedia == true || _selectedWallpaper?.Kind == WallpaperKind.Scene);
      _designTools.Visible = _editingCrop;
      _cropMode.SelectedIndex = contain ? 1 : 0;
      _cropMode.Enabled = canAdjust;
      _cropZoom.Value = contain ? 100 : (int)Math.Round(_draftFraming.Zoom * 100);
      _cropZoom.Enabled = canAdjust && !contain;
      _resetCrop.Enabled = canAdjust;
      _cancelCrop.Enabled = !_busy;
      _languageButton.Enabled = _languageReady && !_busy && !_editingCrop;
      _parameterButton.Enabled = !_initializing && !_editingCrop && !_busy;
      _applyButton.Enabled = !_busy && _selectedWallpaper is not null && (!_editingCrop || canAdjust);
      UpdateCropHint();
      _preview?.SetFraming(_draftFraming, canAdjust);
    }
    finally
    {
      _updatingCropTools = false;
    }
  }

  private void UpdateCropHint()
  {
    if (_editingCrop)
    {
      var target = _usesScreenRatio ? Copy("屏幕工作区比例", "Screen work area") : Copy("Codex 窗口比例", "Codex window");
      _cropHint.Text = _draftFraming.Mode == "contain"
        ? Copy($"{target} · 完整显示", $"{target} · Fit entire wallpaper")
        : Copy($"{target} · 缩放 {_cropZoom.Value}%\n可拖动画面调整位置", $"{target} · Zoom {_cropZoom.Value}%\nDrag to reposition");
    }
  }

  private async Task ApplySelectedAsync()
  {
    if (_selectedWallpaper is null)
    {
      return;
    }
    var item = _selectedWallpaper;
    var applyFraming = _editingCrop;
    var changedFraming = applyFraming && (_cropResetRequested || _draftFraming != _savedFraming);
    var framing = _draftFraming;
    var applied = false;
    var hadGlass = _service.GlassEnabled;
    string? previewFallbackMessage = null;
    await RunOperationAsync(
      Copy($"正在应用 {item.Name}…", $"Applying {item.Name}…"),
      async () =>
      {
        try
        {
          if (item.Source == WallpaperSource.WallpaperEngine)
          {
            if (changedFraming)
            {
              await _service.ApplyWallpaperEngineAsync(item.Path, framing, _lifetime.Token);
            }
            else
            {
              await _service.ApplyWallpaperEngineAsync(item.Path, _lifetime.Token);
            }
          }
          else
          {
            if (changedFraming)
            {
              await _service.ApplyWallpaperAsync(item.Path, framing, _lifetime.Token);
            }
            else
            {
              await _service.ApplyWallpaperAsync(item.Path, _lifetime.Token);
            }
          }
        }
        catch (Exception exception) when (
          !applyFraming && item.Source == WallpaperSource.WallpaperEngine &&
          item.Kind == WallpaperKind.Scene &&
          exception is not OperationCanceledException)
        {
          await _service.ApplyWallpaperEngineSceneFallbackAsync(item.Path, exception, hadGlass, _lifetime.Token);
          previewFallbackMessage = Copy($"{exception.Message} 已回退应用该场景的静态预览图。", $"{exception.Message} The scene's still preview was applied instead.");
        }
        applied = true;
      },
      Copy($"已应用：{item.Name}", $"Applied: {item.Name}"));
    if (previewFallbackMessage is not null)
    {
      ShowMessage(previewFallbackMessage, true);
    }
    if (applied && applyFraming && ReferenceEquals(_selectedWallpaper, item))
    {
      _savedFraming = framing;
      EndCrop();
    }
  }

  // The preview follows the pointer. Only a release can enter the durable
  // write queue, with at most one outstanding position per slider.
  private void AdjustWallpaper(bool panel)
  {
    if (panel)
    {
      _panelAdjustment = new(_panelSlider.Value);
      UpdatePanelLabel();
    }
    else
    {
      _revealAdjustment = new(_revealSlider.Value);
      UpdateRevealLabel();
    }
    PublishWallpaperPreview();
  }

  private void PublishWallpaperPreview()
  {
    _previewingMix = _service.MixingWallpaper;
    if (_previewingMix || (_liveWallpaper && !_service.GlassActive))
      _service.PreviewWallpaper(_revealAdjustment?.Value, _panelAdjustment?.Value);
  }

  private async Task CommitWallpaperAsync(WallpaperAdjustment? released)
  {
    if (released == null || _exitRequested) return;
    released.Released = true;
    if (_busy) return;
    _savingParameters = true;
    SetBusy(true);
    try
    {
      while (!_exitRequested && (_revealAdjustment?.Released == true || _panelAdjustment?.Released == true))
      {
        bool panel = _panelAdjustment?.Released == true;
        var change = (panel ? _panelAdjustment : _revealAdjustment)!;
        change.Released = false;
        _changeResult.Text = Copy("正在保存设置…", "Saving settings…");
        try
        {
          if (panel) await _service.SetPanelTransparencyAsync(change.Value, _lifetime.Token);
          else await _service.SetRevealAsync(change.Value, _lifetime.Token);
          _changeResult.Text = panel
            ? Copy($"面板透明度已保存为 {change.Value}%。", $"Panel transparency saved at {change.Value}%.")
            : Copy($"壁纸浓度已保存为 {change.Value}%。", $"Wallpaper visibility saved at {change.Value}%.");
          _ = ReleasePreviewAsync(change, saved: true);
        }
        catch (Exception error)
        {
          _ = ReleasePreviewAsync(change, saved: false);
          _changeResult.Text = Copy("未能保存设置。", "Setting not saved.");
          if (!_exitRequested && !IsDisposed) ShowError(error);
        }
      }
    }
    finally
    {
      _savingParameters = false;
      if (!IsDisposed && !Disposing) SetBusy(false);
    }
  }

  private async Task ReleasePreviewAsync(WallpaperAdjustment change, bool saved)
  {
    // The active watcher reads the persisted theme every 1.2s. Give it two
    // cycles before handing the channel back. Never clear a newer gesture.
    if (saved && (_previewingMix || (_revealAdjustment != null && _panelAdjustment != null)))
      await Task.Delay(3000);
    if (IsDisposed || Disposing || _exitRequested) return;
    if (_revealAdjustment == change) _revealAdjustment = null;
    else if (_panelAdjustment == change) _panelAdjustment = null;
    else return;
    if (!saved && !_previewingMix) _service.ClearWallpaperPreview();
    if (saved || _previewingMix || _revealAdjustment != null || _panelAdjustment != null)
      PublishWallpaperPreview();
  }

  private async Task RestoreAsync()
  {
    if (_service.RestoreGlassOnly)
    {
      await DisableGlassAsync();
      return;
    }
    if (_service.GlassStatus == GlassState.Unconfirmed)
    {
      ShowMessage(DreamSkinService.UnconfirmedMessage, true);
      return;
    }
    // The service confirms the actual window under the wallpaper operation lock.
    await RunOperationAsync(
      Copy("正在恢复 Codex 官方外观…", "Restoring the original Codex appearance…"),
      () => _service.RestoreAsync(_lifetime.Token),
      Copy("已恢复 Codex 官方外观。", "The original Codex appearance was restored."),
      refreshLibrary: false);
  }

  private void ShowSavedThemes()
  {
    using var dialog = new SavedThemesDialog(_service, _lifetime.Token) { Icon = _appIcon };
    dialog.ShowDialog(this);
    if (dialog.LastAppliedTheme is not null)
    {
      ShowMessage(Copy($"已应用：{dialog.LastAppliedTheme.Name}", $"Applied: {dialog.LastAppliedTheme.Name}"), false);
      RefreshStatus();
    }
  }

  private async Task ShowWallpaperEngineAsync()
  {
    using var dialog = new WallpaperEngineDialog(_service, _lifetime.Token) { Icon = _appIcon };
    if (dialog.ShowDialog(this) == DialogResult.OK && dialog.ImportedItems.Count > 0)
    {
      var before = _settings.WallpaperEngineImports.ToList();
      var added = WallpaperEngineReferenceCatalog.AddImports(
        _settings.WallpaperEngineImports,
        dialog.ImportedItems);
      if (added > 0)
      {
        try { _settingsStore.Save(_settings); }
        catch (Exception error)
        {
          _settings.WallpaperEngineImports = before;
          ShowError(error);
          return;
        }
      }
      await ReloadLibraryAsync();
      ShowMessage(
        added == 0 ? Copy("所选 Wallpaper Engine 视频已在主页中。", "The selected Workshop wallpapers are already in your library.") : Copy($"已导入主页：{added} 个 Wallpaper Engine 视频。", $"Added {added} Workshop wallpapers to your library."),
        false);
    }
  }

  private async Task ImportWallpapersAsync()
  {
    using var dialog = new OpenFileDialog
    {
      Title = Copy("添加壁纸", "Add wallpaper"),
      Filter = Copy("支持的壁纸|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm|图片壁纸|*.png;*.jpg;*.jpeg;*.webp|动态壁纸|*.mp4;*.webm",
        "Wallpaper files|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm|Images|*.png;*.jpg;*.jpeg;*.webp|Videos|*.mp4;*.webm"),
      InitialDirectory = _settings.LibraryPath,
      Multiselect = true,
      CheckFileExists = true,
      RestoreDirectory = true,
    };
    if (dialog.ShowDialog(this) != DialogResult.OK)
    {
      return;
    }

    SetBusy(true);
    ShowMessage(Copy($"正在添加 {dialog.FileNames.Length} 个壁纸…", $"Adding {dialog.FileNames.Length} wallpapers…"), false);
    try
    {
      Directory.CreateDirectory(_settings.LibraryPath);
      var added = 0;
      foreach (var source in dialog.FileNames)
      {
        _lifetime.Token.ThrowIfCancellationRequested();
        var sourcePath = Path.GetFullPath(source);
        if (!WallpaperCatalog.IsSupported(sourcePath))
        {
          throw new InvalidOperationException(
            Copy($"不支持的壁纸格式：{Path.GetFileName(sourcePath)}", $"Unsupported wallpaper format: {Path.GetFileName(sourcePath)}"));
        }
        if ((File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0)
        {
          throw new InvalidOperationException(
            Copy($"壁纸不能是符号链接或重解析点：{Path.GetFileName(sourcePath)}", $"Wallpapers must be regular files: {Path.GetFileName(sourcePath)}"));
        }
        if (IsInsideDirectory(sourcePath, _settings.LibraryPath))
        {
          continue;
        }

        var destination = GetAvailableDestination(
          _settings.LibraryPath,
          Path.GetFileName(sourcePath));
        await using var input = new FileStream(
          sourcePath,
          FileMode.Open,
          FileAccess.Read,
          FileShare.Read,
          1024 * 1024,
          FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(
          destination,
          FileMode.CreateNew,
          FileAccess.Write,
          FileShare.None,
          1024 * 1024,
          FileOptions.Asynchronous | FileOptions.SequentialScan);
        await input.CopyToAsync(output, _lifetime.Token);
        await output.FlushAsync(_lifetime.Token);
        added++;
      }

      await ReloadLibraryAsync();
      ShowMessage(
        added == 0 ? Copy("所选壁纸已在当前壁纸库中。", "The selected wallpapers are already in this library.") : Copy($"已添加 {added} 个壁纸。", $"Added {added} wallpapers."),
        false);
    }
    catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
    {
      // App shutdown owns cancellation.
    }
    catch (Exception exception)
    {
      await ReloadLibraryAsync();
      ShowError(exception);
    }
    finally
    {
      SetBusy(false);
    }
  }

  private async Task ChooseLibraryAsync()
  {
    using var dialog = new FolderBrowserDialog
    {
      Description = Copy("选择 Codex 壁纸库文件夹", "Choose the Codex wallpaper library folder"),
      SelectedPath = _settings.LibraryPath,
      ShowNewFolderButton = true,
      UseDescriptionForTitle = true,
    };
    if (dialog.ShowDialog(this) != DialogResult.OK)
    {
      return;
    }
    string previous = _settings.LibraryPath;
    try
    {
      _settings.LibraryPath = Path.GetFullPath(dialog.SelectedPath);
      _settingsStore.Save(_settings);
    }
    catch (Exception error)
    {
      _settings.LibraryPath = previous;
      ShowError(error);
      return;
    }
    _libraryPathLabel.Text = CompactPath(_settings.LibraryPath);
    _toolTip.SetToolTip(_libraryPathLabel, _settings.LibraryPath);
    await ReloadLibraryAsync();
  }

  private void OpenLibraryFolder()
  {
    try
    {
      Directory.CreateDirectory(_settings.LibraryPath);
      using var explorer = Process.Start(new ProcessStartInfo
      {
        FileName = "explorer.exe",
        UseShellExecute = true,
        ArgumentList = { _settings.LibraryPath },
      });
    }
    catch (Exception error) { ShowError(error); }
  }

  private async Task RunOperationAsync(
    string progress,
    Func<Task> operation,
    string success,
    bool refreshLibrary = false)
  {
    if (_busy)
    {
      return;
    }
    SetBusy(true);
    ShowMessage(progress, false);
    try
    {
      await operation();
      ShowMessage(success, false);
      if (refreshLibrary)
      {
        await ReloadLibraryAsync();
      }
    }
    catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
    {
      // App shutdown owns cancellation.
    }
    catch (OperationCanceledException exception)
    {
      ShowMessage(exception.Message, false);
    }
    catch (Exception exception)
    {
      ShowError(exception);
    }
    finally
    {
      SetBusy(false);
    }
  }

  private async void RefreshStatus()
  {
    if (IsDisposed || Disposing || _exitRequested) return;
    RefreshGlassControls();
    if (_busy) return; // SetBusy(false) always queues a fresh snapshot.
    if (Moving || _refreshing)
    {
      _refreshAgain = true;
      return;
    }

    // A status request enumerates processes, TCP listeners and theme files.
    // Allow only one request at a time and discard superseded snapshots.
    _refreshing = true;
    try
    {
      do
      {
        _refreshAgain = false;
        var status = await Task.Run(() => _service.GetStatus() with
        {
          VisibleWindows = Prism.Glass.ClientWindows.Count("", ""),
        });
        if (IsDisposed || Disposing || _busy) return;
        if (Moving) { _refreshAgain = true; return; }
        if (!_refreshAgain) ApplyStatus(status);
      } while (_refreshAgain);
    }
    catch (Exception)
    {
      if (!IsDisposed && !Disposing)
        ShowMessage(Copy("暂时无法刷新状态。", "Could not refresh status."), true);
    }
    finally { _refreshing = false; }
  }

  private void ApplyStatus(DreamSkinStatus status)
  {
    _visibleClients = status.VisibleWindows;
    _watcherRunning = status.WatcherRunning;
    var glassActive = _service.GlassActive;
    var summary = glassActive || _service.GlassStatus == GlassState.Unconfirmed ? GlassStatusText() : status.Summary;
    _pauseRequested = status.Paused;
    _liveWallpaper = status.WatcherRunning && !status.Paused &&
      status.MediaKind is WallpaperKind.Image or WallpaperKind.Video or WallpaperKind.Scene;
    _activeWallpaper = !string.IsNullOrWhiteSpace(status.ActiveTheme) || !string.IsNullOrWhiteSpace(status.MediaPath);
    RefreshGlassControls();
    _statusLabel.Text = _activeWallpaper ? Copy($"{summary} · 当前壁纸：{status.CurrentWallpaperLabel}", $"{summary} · Current wallpaper: {status.CurrentWallpaperLabel}") : summary;
    _toolTip.SetToolTip(_statusLabel, _statusLabel.Text);
    _statusDot.ForeColor = _service.GlassStatus is GlassState.Ready or GlassState.Connected ? Success : glassActive || _service.GlassStatus == GlassState.Unconfirmed || status.Paused
      ? Warning
      : status.WatcherRunning
        ? Success
        : status.VisibleWindows > 0
          ? Accent
          : Warning;
    _pauseButton.Text = status.Paused ? Copy("恢复皮肤", "Resume skin") : Copy("暂停皮肤", "Pause skin");
    _pauseButton.Glyph = status.Paused ? ActionGlyph.Play : ActionGlyph.Pause;
    _canPause = !_busy && (status.WatcherRunning || status.Paused);
    _pauseButton.Enabled = !_busy && _canPause;
    if (!_busy && _revealAdjustment == null)
    {
      _revealSlider.SyncValue(Math.Clamp(status.RevealPercent, 0, 100));
      UpdateRevealLabel();
    }
    if (!_busy && _panelAdjustment == null)
    {
      _panelSlider.SyncValue(status.PanelTransparencyPercent ?? 30);
      UpdatePanelLabel(status.PanelTransparencyPercent is null);
    }
    _trayIcon.Text = $"{DisplayName} · {summary}";
  }

  private void UpdateRevealLabel()
  {
    _revealLabel.Text = $"{_revealSlider.Value}%";
    UpdateWallpaperHint();
  }

  private void UpdatePanelLabel(bool usingDefault = false) =>
    _panelLabel.Text = usingDefault ? Copy("默认", "Default") : $"{_panelSlider.Value}%";

  private void SetBusy(bool busy)
  {
    _busy = busy;
    if (_exitRequested)
    {
      if (!busy && _exitDrained && IsHandleCreated && !Disposing) BeginInvoke((Action)FinishExit);
      return;
    }
    if (busy)
    {
      _canPause = false;
      RefreshGlassControls();
    }
    else RefreshStatus();
    _startButton.Enabled = !busy;
    _pauseButton.Enabled = !busy && _canPause;
    _firstImport.Enabled = _importButton.Enabled = !busy;
    _restoreButton.Enabled = !busy;
    _themesButton.Enabled = !busy;
    _wallpaperEngineButton.Enabled = !busy;
    UpdateCropTools();
    _searchBox.Enabled = !busy;
    UseWaitCursor = busy && !_savingParameters;
  }

  private void ShowLanguageMenu()
  {
    if (_busy || _editingCrop)
    {
      return;
    }

    // Build once for this window. A successful switch constructs a new window.
    if (_languageMenu.Items.Count == 0)
    {
      AddLanguage("System / 系统", LanguagePreference.System);
      AddLanguage("English", LanguagePreference.English);
      AddLanguage("简体中文", LanguagePreference.Chinese);
    }
    _languageMenu.Show(_languageButton, new Point(0, _languageButton.Height));

    void AddLanguage(string label, LanguagePreference preference)
    {
      var item = new ToolStripMenuItem(label) { Checked = ManagerLanguage.Selection == preference };
      item.Click += (_, _) => ChangeLanguage(preference);
      _languageMenu.Items.Add(item);
    }
  }

  private void ChangeLanguage(LanguagePreference preference)
  {
    if (ManagerLanguage.Selection == preference || _busy || _editingCrop)
    {
      return;
    }
    try
    {
      ManagerLanguage.SavePreference(Path.GetDirectoryName(_settingsStore.SettingsPath)!, preference);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
      ShowError(exception);
      return;
    }
    RequestedLanguage = preference;
    _allowExit = true;
    Close();
  }

  private void ShowMessage(string message, bool error)
  {
    if (_exitRequested || IsDisposed || Disposing) return;
    _messageLabel.Text = message;
    _messageLabel.ForeColor = error ? Color.FromArgb(246, 128, 128) : TextMuted;
    _toolTip.SetToolTip(_messageLabel, message);
    if (error) ShowInlineWarning(message);
    else HideInlineWarning();
  }

  private void ShowError(Exception exception) => ShowMessage(exception.Message, true);

  private string GlassStatusText() => _service.GlassStatus switch
  {
    GlassState.Requested when _service.GlassSwitch.Retained => _service.GlassSwitch.Target
      ? Copy("正在开启毛玻璃…", "Turning on Native Glass…")
      : Copy("已选择关闭，正在完成切换…", "Turning off after the current change…"),
    GlassState.Requested => Copy("正在检查 ChatGPT 窗口和连接…", "Checking ChatGPT windows and connection…"),
    GlassState.Connected when _service.RetryGlass => Copy("已连接 · 请检查窗口、登录状态和系统透明效果后重试",
      "Connected · Check the window, sign-in and transparency, then retry"),
    GlassState.Connected => Copy("ChatGPT 已连接 · 毛玻璃已关闭", "ChatGPT connected · Native Glass off"),
    GlassState.Suspending when _service.GlassSwitch.Target =>
      Copy("已选择重新开启，正在完成切换…", "Turning back on after the current change…"),
    GlassState.Suspending => Copy("正在恢复外观，保留连接…", "Restoring appearance and keeping the connection…"),
    GlassState.Ready => Copy("毛玻璃 · 已应用，视觉效果待确认", "Native Glass · Applied, check visual effect"),
    GlassState.Restoring => Copy("毛玻璃 · 正在恢复", "Native Glass · Restoring"),
    GlassState.Lost when _service.GlassIsolated => Copy(
      "目标丢失，请保存后断开连接或退出独立窗口，以释放本机调试端口",
      "Target lost. Save, then disconnect or quit the separate window to close the local debug port"),
    GlassState.Unsupported when _service.GlassIsolated => Copy(
      "已降级，请保存后断开连接或退出独立窗口，以释放本机调试端口",
      "Glass unavailable. Save, then disconnect or quit the separate window to close the local debug port"),
    GlassState.Lost => Copy("毛玻璃 · 目标已丢失，请重新启用", "Native Glass · Target lost, enable again"),
    GlassState.Unsupported => Copy("毛玻璃 · 系统不支持或已降级，请检查透明效果和节能模式", "Native Glass · Unavailable, check transparency and energy saver"),
    GlassState.Unconfirmed => Copy("恢复待核实 · 在参数台重新检查", "Recovery pending · Check again in Adjustments"),
    GlassState.SceneFailed => Copy("毛玻璃 · 场景恢复失败，请重新应用壁纸", "Native Glass · Reapply the scene wallpaper"),
    GlassState.NoWindow or GlassState.Unmanaged or GlassState.MultipleWindows =>
      Copy("毛玻璃 · 未连接，打开参数台可重新检测", "Native Glass · Not connected. Open Adjustments to check again."),
    GlassState.ProfileBusy => DreamSkinService.ProfileBusyMessage,
    GlassState.Failed => Copy("毛玻璃 · 启用失败，请检查官方客户端", "Native Glass · Failed, check the official app"),
    _ => Copy("毛玻璃 · 已停用", "Native Glass · Off"),
  };

  private void OnGlassChanged()
  {
    // The helper reader runs off the UI thread. The form can also be rebuilt
    // for a language change while the service and its session remain alive.
    if (IsDisposed || !IsHandleCreated) return;
    try
    {
      BeginInvoke((Action)(() =>
      {
        if (IsDisposed || Disposing || _exitRequested) return;
        if (_service.GlassSwitch.Pending) RefreshGlassControls();
        else RefreshStatus();
        var warning = _service.GlassStatus is GlassState.Lost or GlassState.Failed or GlassState.ProfileBusy or
          GlassState.Unsupported or GlassState.Unconfirmed or GlassState.SceneFailed;
        if (warning || _confirmation == null) ShowMessage(GlassStatusText(), warning);
      }));
    }
    catch (InvalidOperationException) { } // The window closed before the notification.
  }

  private Task RecheckGlassAsync() => RunOperationAsync(
    Copy("正在检查独立实例和端口…", "Checking the separate instance and port…"),
    () => _service.RecheckGlassAsync(_lifetime.Token),
    Copy("已确认独立实例退出，可以重新连接。", "The separate instance has exited. You can reconnect."));

  private Task ConnectWindowAsync(bool restart, bool enableGlass = false) => RunOperationAsync(
    restart ? Copy("正在准备重启 ChatGPT…", "Preparing to restart ChatGPT…") : Copy("正在连接 ChatGPT…", "Connecting to ChatGPT…"),
    () => _service.ConnectWindowAsync(restart, _lifetime.Token, enableGlass),
    Copy("已连接 ChatGPT。", "ChatGPT connected."));

  private async Task SetGlassFromUiAsync(bool enabled)
  {
    if (_busy || _editingCrop || _initializing || _exitRequested || _confirmation != null) return;
    var state = _service.GlassSwitch;
    if (state.Status == GlassState.Unconfirmed && !state.Live)
    {
      await RecheckGlassAsync();
      return;
    }
    if (enabled && state.CanConnect && !_watcherRunning && _visibleClients >= 0)
    {
      await ConnectWindowAsync(restart: _visibleClients == 1, enableGlass: true);
      return;
    }
    if (!state.CanToggle(_watcherRunning) || state.Target == enabled)
    {
      RefreshGlassControls();
      return;
    }
    if (state.Retained)
    {
      // Do not lock the panel while waiting for a native receipt. This also
      // allows a second click to reverse an in-flight change.
      _service.SetConnectedGlass(enabled);
      RefreshGlassControls();
    }
    else if (enabled && !state.Live) await EnableGlassAsync();
    else if (!enabled && state.Live) await TurnOffGlassAsync();
  }

  private Task EnableGlassAsync() => RunOperationAsync(
    Copy("正在请求毛玻璃…", "Requesting Native Glass…"),
    () => _service.EnableGlassAsync(_lifetime.Token),
    Copy("已请求毛玻璃，等待窗口响应。", "Native Glass requested. Waiting for the window."));

  private Task TurnOffGlassAsync() => RunOperationAsync(
    Copy("正在停用毛玻璃…", "Turning off Native Glass…"),
    () => _service.TurnOffGlassAsync(_lifetime.Token),
    Copy("已请求恢复外观。", "Appearance restoration requested."));

  private Task DisableGlassAsync() => RunOperationAsync(
    Copy("正在断开连接…", "Disconnecting…"),
    () => _service.DisableGlassAsync(_lifetime.Token),
    Copy("已断开连接。", "Disconnected."));

  private async Task ExitManagerAsync()
  {
    if (_exitRequested) return;
    _exitRequested = true;
    _trayIcon.Visible = false;
    _statusTimer.Stop();
    CancelFeedback();
    var drain = _service.RequestManagerExitAsync();
    _preview?.PauseVideo();
    foreach (var modal in OwnedForms.Where(form => form.Modal && form.Visible)) modal.Hide();
    Hide();
    // Allow an in-flight wallpaper write to finish. SetBusy(false) completes
    // the exit without bringing the workbench or a confirmation back.
    await drain;
    _exitDrained = true;
    if (!_busy) FinishExit();
  }

  private void FinishExit()
  {
    if (_allowExit || IsDisposed || Disposing) return;
    _allowExit = true;
    Application.Exit();
  }

  private NotifyIcon BuildTrayIcon()
  {
    var menu = new ContextMenuStrip
    {
      BackColor = SurfaceRaised,
      ForeColor = TextPrimary,
      Renderer = new ToolStripProfessionalRenderer(new DarkColorTable()),
    };
    ToolStripItem AddItem(string label, ActionGlyph glyph, EventHandler onClick)
    {
      var image = ActionButton.DrawGlyph(glyph, TextPrimary, DeviceDpi);
      var item = menu.Items.Add(label, image, onClick);
      item.Disposed += (_, _) => image.Dispose();
      return item;
    }

    AddItem(Copy("打开外观工作台", "Open workbench"), ActionGlyph.Window, (_, _) => ShowManager());
    var start = AddItem(Copy("启动 / 重新应用", "Start / Reapply"), ActionGlyph.Play, async (_, _) => await RunOperationAsync(
      Copy("正在启动 Codex 动态壁纸…", "Starting Codex Dynamic Skin…"),
      () => _service.StartAsync(_lifetime.Token),
      Copy("Codex 动态壁纸已启动。", "Codex Dynamic Skin has started.")));
    var pause = AddItem(Copy("暂停 / 恢复", "Pause / Resume"), ActionGlyph.Pause, async (_, _) =>
    {
      var status = _service.GetStatus();
      await RunOperationAsync(
        status.Paused ? Copy("正在恢复皮肤…", "Resuming skin…") : Copy("正在暂停皮肤…", "Pausing skin…"),
        () => _service.SetPausedAsync(!status.Paused, _lifetime.Token),
        status.Paused ? Copy("皮肤已恢复。", "Skin resumed.") : Copy("皮肤已暂停。", "Skin paused."));
    });
    menu.Items.Add(new ToolStripSeparator());
    var glassStatus = menu.Items.Add(GlassStatusText());
    glassStatus.Enabled = false;
    var adjust = AddItem(Copy("打开参数台", "Open adjustments"), ActionGlyph.Adjust, (_, _) =>
    {
      ShowManager();
      SetParametersOpen(true);
    });
    var disable = AddItem(Copy("关闭毛玻璃", "Turn off Native Glass"), ActionGlyph.Back,
      async (_, _) => await SetGlassFromUiAsync(false));
    var disconnect = AddItem(Copy("断开 ChatGPT 连接…", "Disconnect ChatGPT…"), ActionGlyph.Close,
      async (_, _) => await DisableGlassAsync());
    var restore = AddItem(Copy("恢复官方外观…", "Restore official appearance…"), ActionGlyph.Reset,
      async (_, _) => await RestoreAsync());
    menu.Items.Add(new ToolStripSeparator());
    var exit = AddItem(Copy("退出管理器", "Exit manager"), ActionGlyph.Close, async (_, _) => await ExitManagerAsync());
    menu.Opening += (_, args) =>
    {
      if (_exitRequested) { args.Cancel = true; return; }
      var state = _service.GlassSwitch;
      bool ready = Enabled && !_busy && !_editingCrop && !_initializing && _confirmation == null;
      glassStatus.Text = GlassStatusText();
      start.Enabled = pause.Enabled = adjust.Enabled = restore.Enabled = ready;
      disable.Enabled = ready && state.Target && state.CanToggle(_watcherRunning);
      disconnect.Visible = state.Retained;
      disconnect.Enabled = ready && state.Status != GlassState.Restoring;
      exit.Text = state.Isolated ? Copy("退出管理器并关闭独立窗口", "Exit manager and close separate window")
                                 : Copy("退出管理器", "Exit manager");
    };
    var tray = new NotifyIcon
    {
      Icon = _trayGlyph,
      Text = DisplayName,
      Visible = true,
      ContextMenuStrip = menu,
    };
    tray.DoubleClick += (_, _) => ShowManager();
    return tray;
  }

  internal void ShowManager()
  {
    if (_exitRequested) return;
    _startMinimized = false;
    if (OwnedForms.FirstOrDefault(form => form.Modal && form.Visible) is { } modal)
    {
      modal.Activate();
      return;
    }
    bool returning = !Visible || WindowState == FormWindowState.Minimized;
    Show();
    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
    if (returning) _enterPane?.Invoke(1);
    Activate();
    BringToFront();
    RefreshStatus();
    if (_preview?.Visible == true) _preview.ResumeVideo();
  }

  private void OnFormClosing(object? sender, FormClosingEventArgs args)
  {
    if (_allowExit || args.CloseReason == CloseReason.WindowsShutDown)
    {
      return;
    }
    args.Cancel = true;
    _preview?.PauseVideo();
    Hide();
  }

  private void ClearLibraryCards()
  {
    CancelSelectionPreview();
    SetCropEditing(false);
    _framingReady = false;
    _savedFraming = WallpaperFraming.Default;
    _draftFraming = _savedFraming;
    _selectedWallpaper = null;
    _selectedCard = null;
    _selectionTitle.Text = Copy("请选择一张壁纸", "Select a wallpaper");
    _selectionMeta.Text = Copy("支持 PNG、JPEG、WebP、MP4、WebM", "PNG, JPEG, WebP, MP4, WebM");
    _toolTip.SetToolTip(_selectionTitle, null);
    _toolTip.SetToolTip(_selectionMeta, null);
    _preview?.ShowStatus(Copy("请选择壁纸", "Select a wallpaper"));
    for (var index = _libraryGrid.Controls.Count - 1; index >= 0; index--)
    {
      var control = _libraryGrid.Controls[index];
      foreach (var image in control.Controls.OfType<PictureBox>())
      {
        image.Image?.Dispose();
      }
      control.Dispose();
    }
  }

  private void LayoutLibraryCards()
  {
    var dpi = _libraryGrid.DeviceDpi;
    var scrollbarWidth = SystemInformation.VerticalScrollBarWidth;
    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
    {
      scrollbarWidth = Math.Max(scrollbarWidth, GetSystemMetricsForDpi(2, (uint)dpi)); // SM_CXVSCROLL
    }
    var layout = ManagerLayout.ArrangeWallpapers(
      _libraryGrid.Width, _libraryGrid.Height, _libraryGrid.Controls.Count, dpi, scrollbarWidth);
    var scrollOffset = _libraryGrid.AutoScrollPosition;
    _libraryGrid.SuspendLayout();
    try
    {
      for (var index = 0; index < _libraryGrid.Controls.Count; index++)
      {
        var bounds = layout.CardBounds(index);
        bounds.Offset(scrollOffset);
        _libraryGrid.Controls[index].Bounds = bounds;
      }
      _libraryGrid.AutoScrollMinSize = new Size(0, layout.ContentHeight);
    }
    finally
    {
      _libraryGrid.ResumeLayout(true);
    }
  }

  private static int ScalePx(int value, float scale) => (int)MathF.Round(value * scale);

  private static void EnableDoubleBuffering(Control control)
  {
    typeof(Control)
      .GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
      ?.SetValue(control, true);
  }

  private static void ConfigureButton(Button button, string text, bool primary, bool danger = false)
  {
    button.Text = text;
    button.FlatStyle = FlatStyle.Flat;
    button.FlatAppearance.BorderSize = 0;
    button.FlatAppearance.BorderColor = danger
      ? Color.FromArgb(122, 65, 76)
      : Color.FromArgb(70, 75, 88);
    button.BackColor = primary
      ? Accent
      : danger
        ? Color.FromArgb(64, 37, 43)
        : Surface;
    button.ForeColor = primary ? Canvas : danger ? Color.FromArgb(255, 178, 190) : TextPrimary;
    button.Cursor = Cursors.Hand;
    button.TextAlign = ContentAlignment.MiddleCenter;
    button.FlatAppearance.MouseOverBackColor = primary
      ? AccentHover
      : danger
        ? Color.FromArgb(83, 44, 52)
        : SurfaceHover;
  }

  private static Label CreateLabel(string text, float size, FontStyle style, Color color) => new()
  {
    Text = text,
    Font = new Font("Segoe UI Variable Text", size, style, GraphicsUnit.Point),
    ForeColor = color,
    BackColor = Color.Transparent,
  };

  private static string CompactPath(string path)
  {
    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
    return string.IsNullOrWhiteSpace(name) ? path : name;
  }

  private static bool IsInsideDirectory(string path, string directory)
  {
    var relative = Path.GetRelativePath(Path.GetFullPath(directory), Path.GetFullPath(path));
    return !Path.IsPathRooted(relative) &&
      !relative.Equals("..", StringComparison.Ordinal) &&
      !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
  }

  private static string GetAvailableDestination(string directory, string fileName)
  {
    var destination = Path.Combine(directory, fileName);
    if (!File.Exists(destination))
    {
      return destination;
    }

    var stem = Path.GetFileNameWithoutExtension(fileName);
    var extension = Path.GetExtension(fileName);
    for (var index = 2; index < 10_000; index++)
    {
      destination = Path.Combine(directory, $"{stem} ({index}){extension}");
      if (!File.Exists(destination))
      {
        return destination;
      }
    }
    throw new IOException(Copy($"无法为壁纸生成可用文件名：{fileName}", $"Could not find an available filename for wallpaper: {fileName}"));
  }

  private static Icon LoadBrandIcon(int size)
  {
    using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("CodexDreamSkin.Brand.ico")
      ?? throw new InvalidOperationException(Copy("缺少 Codex 动态壁纸图标。", "The Codex Dynamic Skin icon is missing."));
    return new Icon(stream, size, size);
  }

  private static void SetDarkTitleBar(IntPtr handle)
  {
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
    {
      return;
    }
    var enabled = 1;
    DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
  }

  [DllImport("dwmapi.dll")]
  private static extern int DwmSetWindowAttribute(
    IntPtr window,
    int attribute,
    ref int value,
    int valueSize);

  [DllImport("user32.dll", ExactSpelling = true)]
  private static extern int GetSystemMetricsForDpi(int index, uint dpi);

  private sealed class DarkColorTable : ProfessionalColorTable
  {
    public override Color ToolStripDropDownBackground => SurfaceRaised;
    public override Color ImageMarginGradientBegin => SurfaceRaised;
    public override Color ImageMarginGradientMiddle => SurfaceRaised;
    public override Color ImageMarginGradientEnd => SurfaceRaised;
    public override Color MenuItemSelected => SurfaceHover;
    public override Color MenuItemBorder => SurfaceHover;
    public override Color SeparatorDark => Color.FromArgb(68, 72, 84);
    public override Color SeparatorLight => Color.FromArgb(68, 72, 84);
  }
}
