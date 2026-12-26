using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexDreamSkin.Manager;

internal sealed class DreamSkinService : IDisposable
{
  private readonly RuntimeProvisioner _runtime;
  private readonly PowerShellRunner _runner;
  private readonly GlassPreferences _glassPreferences;
  private readonly LiveWallpaperPreview _livePreview;
  private int _glassTransparency;
  private readonly SemaphoreSlim _wallpaperChange = new(1, 1);
  private SceneStreamHost? _sceneStream;
  private SceneStreamHost? _pendingSceneStream;
  private volatile bool _disposed, _exiting;
  private volatile GlassController? _glass;
  private GlassController? _uncertain;
  private volatile GlassState _lastGlassState;
  private string? _glassScenePath;

  public DreamSkinService(RuntimeProvisioner runtime)
  {
    _runtime = runtime;
    _runner = new PowerShellRunner(runtime);
    _glassPreferences = new GlassPreferences(runtime);
    _livePreview = new LiveWallpaperPreview(runtime);
    _glassTransparency = _glassPreferences.InitialTransparency;
  }

  public int GlassTransparency => Volatile.Read(ref _glassTransparency);

  public void PreviewGlassTransparency(int percent)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent));
    if (Interlocked.Exchange(ref _glassTransparency, percent) != percent)
      _glass?.RequestPreview();
  }

  public bool MixingWallpaper => _glass?.Mixing == true;
  public bool WallpaperPreviewConnected => _livePreview.Connected;

  public void PreviewWallpaper(int? reveal, int? panel)
  {
    if (reveal is < 0 or > 100 || panel is < 0 or > 100) throw new ArgumentOutOfRangeException();
    if (_disposed || _exiting || _lastGlassState == GlassState.Unconfirmed) return;
    // A native session exclusively owns the preview channel, even while it
    // is being established or restored. Never start a competing renderer.
    if (_glass is { } glass) glass.RequestMixPreview(reveal, panel);
    else _livePreview.Update(reveal, panel);
  }

  public void ClearWallpaperPreview()
  {
    if (_disposed) return;
    _glass?.RequestMixPreview(null, null);
    _livePreview.Clear();
  }

  public void SaveGlassTransparency() => SaveGlassTransparency(GlassTransparency);

  public bool PreferenceSaveFailed { get; private set; }

  internal void SaveGlassTransparency(int percent)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    try
    {
      _glassPreferences.Save(percent);
      PreferenceSaveFailed = false;
    }
    catch
    {
      PreferenceSaveFailed = true;
      throw;
    }
  }

  public Func<string, Task<bool>>? ConfirmCodexRestart { get; set; }
  public event Action? GlassChanged;
  // A live helper can also be holding a connection with all effects removed.
  public bool GlassActive => _glass != null;
  public bool GlassEnabled => _glass?.State == GlassState.Ready;
  public GlassSwitchState GlassSwitch => _glass?.Switch ?? new(_lastGlassState, false, false, false, false, false);
  public bool RetryGlass => _glass?.RetryGlass == true;
  public GlassState GlassStatus => _glass?.State ?? _lastGlassState;
  public bool GlassIsolated => _glass?.Isolated == true;
  public bool RestoreGlassOnly => _glass?.RestoreGlassOnly == true;
  public bool CanRecheckGlass => _uncertain?.CanRecheck == true;
  public static string UnconfirmedMessage => ManagerLanguage.Text(
    "尚未确认恢复。请先保存输入，从 ChatGPT 托盘退出本次独立实例，再点「重新检查」。如果仍无法核实，请检查独立窗口和本机端口后重新打开管理器。",
    "Restoration is unconfirmed. Save your work, quit the separate ChatGPT instance from its tray and select Check again. If verification still fails, check the window and local port before reopening the manager.");

  public async Task RecheckGlassAsync(CancellationToken cancellationToken = default)
  {
    await _wallpaperChange.WaitAsync(cancellationToken);
    try
    {
      if (_glass != null || _lastGlassState != GlassState.Unconfirmed) return;
      if (_uncertain is not { CanRecheck: true } prior)
        throw new InvalidOperationException(ManagerLanguage.Text(
          "上次连接没有留下完整的退出凭据。请保存工作，检查独立窗口、调试端口和壁纸状态后，从托盘退出并重新打开管理器。",
          "The previous connection left no complete shutdown record. Save your work, check the separate window, debugging port and wallpaper, then exit the manager from the tray and reopen it."));
      if (!await Task.Run(prior.IsReleased, cancellationToken))
        throw new InvalidOperationException(UnconfirmedMessage);
      _uncertain = null;
      _lastGlassState = GlassState.Off;
      NotifyGlassChanged();
    }
    finally { _wallpaperChange.Release(); }
  }

  private GlassController StartGlassSession(bool allowSeparateWindow, bool connectOnly = false,
    RestartWindow? restart = null, CancellationToken restartCancellation = default)
  {
    _livePreview.Clear();
    var session = new GlassController(_runtime, PauseGlassSceneAsync, NotifyGlassChanged,
      transparency: () => GlassTransparency, allowSeparateWindow: allowSeparateWindow, connectOnly: connectOnly,
      restart: restart, restartCancellation: restartCancellation,
      ownedStream: connectOnly ? null : _sceneStream?.OwnedStream);
    _glass = session;
    _ = ObserveGlassAsync(session);
    NotifyGlassChanged();
    return session;
  }

  public Task EnableGlassAsync(CancellationToken cancellationToken = default, bool allowSeparateWindow = false) =>
    RunWallpaperChangeAsync(() =>
    {
      if (_glass == null) StartGlassSession(allowSeparateWindow);
      else _glass.SetConnectedEffect(true);
      return Task.FromResult(true);
    }, cancellationToken, keepGlass: true);

  internal static string ProfileBusyMessage => ManagerLanguage.Text(
    "固定配置未释放。请保存工作，从托盘退出占用它的 ChatGPT 后重试。",
    "Profile still in use. Save your work, quit that ChatGPT instance from the tray and retry.");

  internal sealed record RestartWindow(int OriginalPid, Func<Func<bool>, bool> RequestClose, Func<bool> Closed)
  {
    public volatile bool Attempted, ConfirmedClosed;

    // Run only after the worker holds the operation lock, has ruled out an
    // existing wallpaper session and has prepared the official launcher.
    public async Task<bool> CloseAsync(Func<bool> allowed, CancellationToken token)
    {
      if (!allowed() || Attempted) return false;
      Attempted = true;
      if (!RequestClose(allowed)) return false;
      for (int i = 0; i < 48 && allowed(); i++)
      {
        await Task.Delay(150, token).ConfigureAwait(false);
        if (!Closed()) continue;
        // A replacement window may appear during shutdown. Require the
        // original PID to be gone and the desktop to remain clear.
        await Task.Delay(250, token).ConfigureAwait(false);
        ConfirmedClosed = allowed() && Closed();
        return ConfirmedClosed;
      }
      return false;
    }
  }

  internal Func<RestartWindow?> CaptureRestartWindow { get; init; } = () =>
  {
    var window = Prism.Glass.ClientWindows.CaptureRestartTarget();
    return window == null ? null : new RestartWindow(window.OriginalPid, window.TryRequestClose, () => window.WindowClosed);
  };

  public Task ConnectWindowAsync(bool restart, CancellationToken cancellationToken = default, bool enableGlass = false) =>
    RunWallpaperChangeAsync(async () =>
    {
      if (_glass != null) throw new OperationCanceledException(ManagerLanguage.Text(
        "连接状态已变化，请重新检查。", "Connection changed. Please check again."));
      // Pin only the original window, before asking. Never replace this snapshot
      // with a different window if the user switches apps during confirmation.
      var target = restart ? await Task.Run(CaptureRestartWindow, cancellationToken) : null;
      if (restart && target == null) throw new InvalidOperationException(ManagerLanguage.Text(
        "无法确认唯一可重启的 ChatGPT 窗口。请检查其他窗口和对话框，或选择另开窗口。",
        "Cannot identify one ChatGPT window to restart. Check other windows and dialogs, or open a separate window."));
      await ConfirmRestartAsync(
        (restart ? ManagerLanguage.Text(
          "将退出当前 ChatGPT 进程，再启动并连接。重启失败时不会自动重开。",
          "ChatGPT will quit before we restart and connect it. If startup fails it won't reopen automatically.")
          : ManagerLanguage.Text("将打开独立的 ChatGPT 窗口，保留其他可见窗口。", "Open a separate ChatGPT window and keep other visible windows."))
        + (enableGlass ? ManagerLanguage.Text("连接后将开启毛玻璃。", " Glass will be enabled after connecting.") : "")
        + ManagerLanguage.Text(
          "请先保存所有草稿。将唤回并退出占用固定配置的 Prism 实例，无法唤回且无窗口和页面的残留进程会被结束。新窗口使用本机调试端口，首次可能需登录。断开、换壁纸或退出时将请求关窗。继续吗？",
          " Save all drafts. Prism will reopen and quit its tray instance, ending an unresponsive one only if it has no windows or pages. The fixed profile uses local debugging and may need sign-in. Disconnecting, changing wallpaper or quitting closes it. Continue?"),
        ManagerLanguage.Text("已取消连接。", "Connection cancelled."), cancellationToken);
      var session = StartGlassSession(allowSeparateWindow: true, connectOnly: true,
        restart: target, restartCancellation: cancellationToken);
      int owner;
      try { owner = await session.Connection.WaitAsync(TimeSpan.FromSeconds(115), cancellationToken); }
      catch (TimeoutException)
      {
        session.RequestStop();
        throw new InvalidOperationException(ManagerLanguage.Text(
          "连接超时，已停止本次连接。请检查 ChatGPT 窗口或保存提示。", "Timed out. Check ChatGPT for a window or a save prompt."));
      }
      catch (OperationCanceledException) { session.RequestStop(); throw; }
      if (target is { Attempted: true, ConfirmedClosed: false })
        throw new InvalidOperationException(ManagerLanguage.Text(
          "未确认原进程完全退出，已停止重启。请检查保存提示和托盘中的 ChatGPT。",
          "Could not confirm that ChatGPT quit. Check for save prompts or a tray instance. Restart stopped."));
      if (owner <= 0 && await session.Completion == GlassState.ProfileBusy)
        throw new OperationCanceledException(ProfileBusyMessage);
      if (owner <= 0 || session.ConnectedOwner != owner)
        throw new OperationCanceledException(target?.ConfirmedClosed == true
          ? ManagerLanguage.Text("原进程已退出，新窗口未能连接。请检查 ChatGPT 后重试。",
              "ChatGPT quit, but the new window did not connect. Check ChatGPT and retry.")
          : ManagerLanguage.Text("连接准备失败，未请求关闭原窗口。请检查已有连接。",
              "Connection failed. The original window was left alone. Check existing connections."));
      if (enableGlass && !_exiting) session.SetConnectedEffect(true);
      return true;
    }, cancellationToken, keepGlass: true);

  // A switch changes appearance only. It can never implicitly disconnect an
  // isolated client, even if a failure races the click.
  public Task TurnOffGlassAsync(CancellationToken cancellationToken = default) =>
    RunWallpaperChangeAsync(async () =>
    {
      if (_glass is { } session)
      {
        if (session.Isolated) session.SetConnectedEffect(false);
        else if (session.State == GlassState.Ready || session.Switch.CanCancelStartup)
          await StopGlassAsync(cancellationToken);
      }
      return true;
    }, cancellationToken, keepGlass: true);

  // Target the same live helper, even if a failure races the user's click.
  // Never turn a stale switch gesture into a new launch.
  public bool SetConnectedGlass(bool enabled) => !_disposed && !_exiting && _glass?.SetConnectedEffect(enabled) == true;

  // A dedicated tray Exit command already expresses the decision to quit.
  // Stop/EOF retain all native identity, restoration and window-close guards.
  public async Task RequestManagerExitAsync()
  {
    _exiting = true;
    _glass?.RequestStop();
    // Modal editors and initial scene restoration use the same transaction
    // lock. Drain any write already in progress before disposing its runner.
    await _wallpaperChange.WaitAsync().ConfigureAwait(false);
    try { await StopSceneStreamAsync().ConfigureAwait(false); }
    finally { _wallpaperChange.Release(); }
  }

  public async Task DisableGlassAsync(CancellationToken cancellationToken = default)
  {
    // A stop or manager exit must remain possible after unconfirmed cleanup.
    await _wallpaperChange.WaitAsync(cancellationToken);
    try { await StopGlassAsync(cancellationToken); }
    finally { _wallpaperChange.Release(); }
  }

  private void NotifyGlassChanged() => GlassChanged?.Invoke();

  // The worker only requests this after verifying the managed session and
  // successfully acquiring its own pause marker. Never unpause a user's marker.
  private async Task PauseGlassSceneAsync(CancellationToken cancellationToken)
  {
    await _wallpaperChange.WaitAsync(cancellationToken);
    try
    {
      cancellationToken.ThrowIfCancellationRequested();
      ObjectDisposedException.ThrowIf(_disposed, this);
      if (_sceneStream != null)
      {
        var scene = GetStatus().MediaPath;
        if (scene == null || _sceneStream.GetActivePreviewUri(scene) == null)
          throw new InvalidOperationException();
        _glassScenePath = scene;
        await StopSceneStreamAsync();
      }
    }
    finally
    {
      _wallpaperChange.Release();
    }
  }

  private async Task ObserveGlassAsync(GlassController session)
  {
    var result = await session.Completion.ConfigureAwait(false);
    await _wallpaperChange.WaitAsync().ConfigureAwait(false);
    try
    {
      if (_glass == session) await FinishGlassAsync(result);
    }
    finally
    {
      _wallpaperChange.Release();
    }
  }

  private async Task FinishGlassAsync(GlassState result)
  {
    var scene = _glassScenePath;
    _glassScenePath = null;
    try
    {
      if (result != GlassState.Unconfirmed && !_disposed && !_exiting && scene != null &&
          GetStatus() is { Paused: false, WatcherRunning: true, MediaKind: WallpaperKind.Scene } status &&
          StringComparer.OrdinalIgnoreCase.Equals(scene, status.MediaPath))
      {
        await RefreshActiveSceneStreamAsync(CancellationToken.None);
      }
    }
    catch
    {
      result = GlassState.SceneFailed;
    }
    _uncertain = result == GlassState.Unconfirmed && _glass?.CanRecheck == true ? _glass : null;
    _lastGlassState = result;
    _glass = null;
    NotifyGlassChanged();
  }

  private async Task ConfirmRestartAsync(string message, string cancelled, CancellationToken cancellationToken)
  {
    if (_exiting || ConfirmCodexRestart is not { } confirm || !await confirm(message).WaitAsync(cancellationToken) || _exiting)
      throw new OperationCanceledException(cancelled);
    cancellationToken.ThrowIfCancellationRequested();
    ObjectDisposedException.ThrowIf(_disposed, this);
  }

  private async Task StopGlassAsync(CancellationToken cancellationToken)
  {
    if (_glass is not { } session) return;
    if (session.MayCloseSeparateWindow && session.State != GlassState.Restoring)
    {
      // All callers hold _wallpaperChange, so the session cannot be replaced while awaiting consent.
      await ConfirmRestartAsync(
        ManagerLanguage.Text(
          "断开连接会请求关闭管理器打开的独立 ChatGPT 窗口。未发送的输入可能丢失，请先保存。是否继续？",
          "Disconnecting requests closure of the separate ChatGPT window. Save any unsent input first. Continue?"),
        ManagerLanguage.Text("已取消断开连接。", "Disconnect cancelled."), cancellationToken);
    }
    session.RequestStop();
    GlassState result;
    try
    {
      result = await session.Completion.WaitAsync(TimeSpan.FromSeconds(30));
    }
    catch (TimeoutException)
    {
      throw new OperationCanceledException(ManagerLanguage.Text(
        "仍在等待毛玻璃恢复。请检查官方窗口是否在等待确认，稍后重试。",
        "Still restoring Native Glass. Check the official window for prompts and retry."));
    }
    await FinishGlassAsync(result);
    if (_lastGlassState == GlassState.Unconfirmed)
      throw new OperationCanceledException(UnconfirmedMessage);
    if (_lastGlassState == GlassState.SceneFailed)
      throw new OperationCanceledException(ManagerLanguage.Text(
        "未能确认外观已恢复，请检查窗口和壁纸状态。", "Could not verify restoration. Check the window and wallpaper."));
  }

  public Task StartAsync(CancellationToken cancellationToken = default) =>
    RunMediaChangeAsync(async _ =>
    {
      if (_sceneStream == null && GetStatus().MediaKind == WallpaperKind.Scene)
        await RefreshActiveSceneStreamAsync(cancellationToken);
      await StartCoreAsync(cancellationToken);
      return true;
    }, cancellationToken);

  private async Task StartCoreAsync(CancellationToken cancellationToken)
  {
    if (_exiting) throw new OperationCanceledException();
    var arguments = new List<string> { "-PrismWindow" };
    var status = GetStatus();
    if (!status.WatcherRunning && status.CodexRunning)
    {
      await ConfirmRestartAsync(
        ManagerLanguage.Text("将在 Prism 独立窗口中启用动态壁纸，保留普通 ChatGPT 窗口。是否继续？", "Enable the wallpaper in the separate Prism window and leave regular ChatGPT windows open?"),
        ManagerLanguage.Text("已取消启动；Codex 未发生更改。", "Startup cancelled. Codex was not changed."), cancellationToken);
    }
    if (_exiting) throw new OperationCanceledException();
    var result = await _runner.RunScriptAsync(
      _runtime.StartScript,
      arguments,
      cancellationToken,
      captureOutput: true,
      timeoutMilliseconds: PowerShellRunner.StartTimeoutMilliseconds);
    result.ThrowIfFailed(ManagerLanguage.Text("启动 Codex 动态壁纸", "Start Codex Dynamic Skin"));
  }

  public Task<bool> RestoreActiveSceneAsync(CancellationToken cancellationToken = default)
  {
    return RunWallpaperChangeAsync(async () =>
    {
      // Keep this check inside the wallpaper gate, after pending glass cleanup.
      var skip = await Task.Run(CanSkipActiveSceneResolution, cancellationToken);
      cancellationToken.ThrowIfCancellationRequested();
      ObjectDisposedException.ThrowIf(_disposed, this);
      if (skip) return false;
      var restored = await RefreshActiveSceneStreamAsync(cancellationToken);
      if (restored && !GetStatus().WatcherRunning)
      {
        await StartCoreAsync(cancellationToken);
      }
      return restored;
    }, cancellationToken);
  }

  private const int MaxActiveThemeBytes = 1024 * 1024;
  private const int MaxWatcherStateBytes = 64 * 1024;
  private string ActiveThemePath => Path.Combine(_runtime.StateRoot, "active-theme", "theme.json");

  private byte[] ReadStateFile(string path, int maxBytes)
  {
    _runtime.CheckStatePath(path);
    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    _runtime.CheckStatePath(path);
    var length = input.Length;
    if (length > maxBytes) throw new InvalidDataException();
    var bytes = new byte[(int)length];
    input.ReadExactly(bytes);
    if (input.ReadByte() != -1) throw new InvalidDataException();
    return bytes;
  }

  private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

  private static string DecodeStateFile(byte[] bytes)
  {
    var offset = bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0;
    return StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
  }

  private JsonElement ReadStateObject(string path, int maxBytes)
  {
    var json = DecodeStateFile(ReadStateFile(path, maxBytes));
    var root = JsonSerializer.Deserialize<JsonElement>(json);
    CheckUniqueProperties(root);
    return root;
  }

  private static void CheckUniqueProperties(JsonElement element)
  {
    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var property in element.EnumerateObject())
      if (!names.Add(property.Name)) throw new InvalidDataException();
  }

  private JsonElement ReadActiveTheme()
  {
    var theme = ReadStateObject(ActiveThemePath, MaxActiveThemeBytes);
    if (theme.TryGetProperty("schemaVersion", out var version) && version.GetDouble() != 1)
      throw new InvalidDataException();
    if (theme.TryGetProperty("media", out var media)) CheckUniqueProperties(media);
    return theme;
  }

  private bool CanSkipActiveSceneResolution()
  {
    byte[] bytes;
    try
    {
      // A paused scene must stay idle across manager upgrades. Explicit
      // Resume creates a new private stream before lifting the marker.
      var paused = Path.Combine(_runtime.StateRoot, "paused");
      _runtime.CheckStatePath(paused);
      if (File.Exists(paused)) return true;
      bytes = ReadStateFile(ActiveThemePath, MaxActiveThemeBytes);
    }
    catch (FileNotFoundException) { return true; }
    catch (DirectoryNotFoundException) { return true; }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
    {
      throw new InvalidOperationException(ManagerLanguage.Text(
        "无法安全读取当前主题。请检查主题配置是否超限或被占用。",
        "Cannot safely read the active theme. Check for oversized or locked metadata."));
    }

    // ResolveScene handles both legacy .pkg media and scene streams with an
    // image preview. Only bypass the script for unambiguous images and videos.
    try
    {
      var json = DecodeStateFile(bytes);
      var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
      if (JsonNode.Parse(json, options) is not JsonObject theme ||
          theme["schemaVersion"] is not JsonValue schema || !schema.TryGetValue<int>(out var version) || version != 1 ||
          theme["image"] is not JsonValue name || !name.TryGetValue<string>(out var image) ||
          string.IsNullOrWhiteSpace(image) || Path.IsPathRooted(image) ||
          Path.GetExtension(image).Equals(".pkg", StringComparison.OrdinalIgnoreCase) || !WallpaperCatalog.IsSupported(image))
        return false;
      if (!theme.TryGetPropertyValue("media", out var media)) return true;
      if (media is not JsonObject metadata) return false;
      if (!metadata.TryGetPropertyValue("type", out var type)) return true;
      return type is JsonValue kind && kind.TryGetValue<string>(out var value) &&
        value == (WallpaperCatalog.GetKind(image) == WallpaperKind.Video ? "video" : "image");
    }
    catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
    {
      // Preserve the script's validation and error reporting for ambiguous data.
      return false;
    }
  }

  public Task ApplyWallpaperAsync(string path, CancellationToken cancellationToken = default) =>
    ApplyWallpaperCoreAsync(path, null, cancellationToken);

  public Task ApplyWallpaperAsync(string path, WallpaperFraming framing, CancellationToken cancellationToken = default) =>
    ApplyWallpaperCoreAsync(path, framing, cancellationToken);

  private async Task ApplyWallpaperCoreAsync(
    string path, WallpaperFraming? framing, CancellationToken cancellationToken, string? framingSourcePath = null,
    bool fallbackMix = false)
  {
    if (!File.Exists(path) || !WallpaperCatalog.IsSupported(path))
    {
      throw new InvalidOperationException(ManagerLanguage.Text("请选择有效的 PNG、JPEG、WebP、MP4 或 WebM 文件。", "Select a valid PNG, JPEG, WebP, MP4, or WebM file."));
    }

    await RunMediaChangeAsync(async mix =>
    {
      var arguments = new List<string> { "-Action", "SetWallpaper", "-Path", path };
      if (mix) arguments.Add("-MixDefault");
      if (framingSourcePath is not null)
      {
        arguments.AddRange(new[] { "-FramingSourcePath", framingSourcePath });
      }
      var result = await ApplyNonSceneCommandAsync(
        WithFraming(arguments, framing), ManagerLanguage.Text("切换壁纸", "Switch wallpaper"), cancellationToken);
      if (!GetStatus().WatcherRunning)
      {
        await StartCoreAsync(cancellationToken);
      }
      return result;
    }, cancellationToken, fallbackMix: fallbackMix);
  }

  public async Task<IReadOnlyList<WallpaperEngineItem>> ListWallpaperEngineAsync(
    CancellationToken cancellationToken = default)
  {
    var result = await RunManagerCommandAsync(
      new[] { "-Action", "ListWallpaperEngine" },
      cancellationToken);
    result.ThrowIfFailed(ManagerLanguage.Text("读取 Wallpaper Engine 本地壁纸", "Load local Wallpaper Engine wallpapers"));
    using var response = JsonDocument.Parse(result.StandardOutput);
    if (!response.RootElement.TryGetProperty("items", out var items) ||
        items.ValueKind != JsonValueKind.Array)
    {
      throw new InvalidOperationException(ManagerLanguage.Text("Wallpaper Engine 壁纸列表响应无效。", "The Wallpaper Engine wallpaper list response is invalid."));
    }
    return items.EnumerateArray().Select(ParseWallpaperEngineItem).ToArray();
  }

  public Task<SavedTheme> ApplyWallpaperEngineAsync(string mediaPath, CancellationToken cancellationToken = default) =>
    ApplyWallpaperEngineCoreAsync(mediaPath, null, cancellationToken);

  public Task<SavedTheme> ApplyWallpaperEngineAsync(
    string mediaPath, WallpaperFraming framing, CancellationToken cancellationToken = default) =>
    ApplyWallpaperEngineCoreAsync(mediaPath, framing, cancellationToken);

  private async Task<SavedTheme> ApplyWallpaperEngineCoreAsync(
    string mediaPath, WallpaperFraming? framing, CancellationToken cancellationToken)
  {
    if (string.IsNullOrWhiteSpace(mediaPath))
    {
      throw new ArgumentException(ManagerLanguage.Text("Wallpaper Engine 媒体路径不能为空。", "The Wallpaper Engine media path cannot be empty."), nameof(mediaPath));
    }
    return await RunMediaChangeAsync(async mix =>
    {
      var operation = ManagerLanguage.Text("应用 Wallpaper Engine 本地壁纸", "Apply the local Wallpaper Engine wallpaper");
      ProcessResult result;
      string[] options = mix ? ["-MixDefault"] : [];
      if (string.Equals(Path.GetFileName(mediaPath), "scene.pkg", StringComparison.OrdinalIgnoreCase))
      {
        var scenePath = await ResolveScenePathAsync(new[] { "-Path", mediaPath }, cancellationToken)
          ?? throw new InvalidOperationException(ManagerLanguage.Text("未找到 Wallpaper Engine 场景源。", "The Wallpaper Engine scene source could not be found."));
        result = await ApplySceneStreamAsync(
          scenePath, WithFraming(["-Action", "UseSceneStream", .. options], framing), operation, cancellationToken);
      }
      else
      {
        result = await ApplyNonSceneCommandAsync(
          WithFraming(["-Action", "UseWallpaperEngine", "-Path", mediaPath, .. options], framing), operation, cancellationToken);
      }
      var theme = ParseThemeResult(result.StandardOutput);
      if (!GetStatus().WatcherRunning)
      {
        await StartCoreAsync(cancellationToken);
      }
      return theme;
    }, cancellationToken);
  }

  // Falls back to the scene's static preview image after the live stream path
  // failed; keeps the desktop usable instead of leaving a dead stream theme.
  public Task ApplyWallpaperEngineSceneFallbackAsync(
    string mediaPath, Exception origin, bool fallbackMix, CancellationToken cancellationToken)
  {
    var previewPath = FindWallpaperEngineScenePreview(mediaPath)
      ?? throw new InvalidOperationException(ManagerLanguage.Text($"{origin.Message}；也未找到可回退的静态预览图。", $"{origin.Message} A fallback preview image could not be found."), origin);
    return ApplyWallpaperCoreAsync(previewPath, null, cancellationToken, mediaPath, fallbackMix);
  }

  public Task<Bitmap> CaptureScenePreviewAsync(string scenePath, CancellationToken cancellationToken) =>
    ScenePreview.CaptureAsync(_runtime.StateRoot, scenePath, _sceneStream, cancellationToken);

  private static string? FindWallpaperEngineScenePreview(string mediaPath)
  {
    var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(mediaPath));
    if (string.IsNullOrWhiteSpace(projectDirectory) || !Directory.Exists(projectDirectory))
    {
      return null;
    }
    var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
      ".jpg", ".jpeg", ".png", ".webp",
    };
    try
    {
      return Directory
        .EnumerateFiles(projectDirectory, "preview.*", SearchOption.TopDirectoryOnly)
        .FirstOrDefault(path => extensions.Contains(Path.GetExtension(path)));
    }
    catch (IOException)
    {
      return null;
    }
    catch (UnauthorizedAccessException)
    {
      return null;
    }
  }

  public async Task<IReadOnlyList<SavedTheme>> ListSavedThemesAsync(
    CancellationToken cancellationToken = default)
  {
    var result = await RunManagerCommandAsync(new[] { "-Action", "ListThemes" }, cancellationToken);
    result.ThrowIfFailed(ManagerLanguage.Text("读取已保存主题", "Load saved themes"));
    using var response = JsonDocument.Parse(result.StandardOutput);
    if (!response.RootElement.TryGetProperty("themes", out var themes) ||
        themes.ValueKind != JsonValueKind.Array)
    {
      throw new InvalidOperationException(ManagerLanguage.Text("主题列表响应无效。", "The theme list response is invalid."));
    }
    return themes.EnumerateArray().Select(ParseSavedTheme).ToArray();
  }

  public async Task<SavedTheme> SaveCurrentThemeAsync(
    string name,
    CancellationToken cancellationToken = default)
  {
    if (string.IsNullOrWhiteSpace(name))
    {
      throw new ArgumentException(ManagerLanguage.Text("主题名称不能为空。", "The theme name cannot be empty."), nameof(name));
    }
    return await RunWallpaperChangeAsync(async () =>
    {
      var result = await RunManagerCommandAsync(
        new[] { "-Action", "SaveTheme", "-Name", name.Trim() }, cancellationToken);
      result.ThrowIfFailed(ManagerLanguage.Text("保存当前主题", "Save the current theme"));
      return ParseThemeResult(result.StandardOutput);
    }, cancellationToken, keepGlass: true);
  }

  public Task<SavedTheme> ApplySavedThemeAsync(string themeId, CancellationToken cancellationToken = default) =>
    ApplySavedThemeCoreAsync(themeId, null, cancellationToken);

  public Task<SavedTheme> ApplySavedThemeAsync(
    string themeId, WallpaperFraming framing, CancellationToken cancellationToken = default) =>
    ApplySavedThemeCoreAsync(themeId, framing, cancellationToken);

  private async Task<SavedTheme> ApplySavedThemeCoreAsync(
    string themeId, WallpaperFraming? framing, CancellationToken cancellationToken)
  {
    if (string.IsNullOrWhiteSpace(themeId))
    {
      throw new ArgumentException(ManagerLanguage.Text("主题标识不能为空。", "The theme identifier cannot be empty."), nameof(themeId));
    }
    return await RunMediaChangeAsync(async _ =>
    {
      var operation = ManagerLanguage.Text("应用已保存主题", "Apply the saved theme");
      var selection = new[] { "-ThemeId", themeId };
      var scenePath = await ResolveScenePathAsync(selection, cancellationToken);
      var arguments = WithFraming(new[] { "-Action", "UseTheme", "-ThemeId", themeId }, framing);
      var result = scenePath is null
        ? await ApplyNonSceneCommandAsync(arguments, operation, cancellationToken)
        : await ApplySceneStreamAsync(scenePath, arguments, operation, cancellationToken);
      var theme = ParseThemeResult(result.StandardOutput);
      if (!GetStatus().WatcherRunning)
      {
        await StartCoreAsync(cancellationToken);
      }
      return theme;
    }, cancellationToken);
  }

  public Task<WallpaperFraming> GetWallpaperFramingAsync(string path, CancellationToken cancellationToken = default) =>
    GetWallpaperFramingCoreAsync(new[] { "-Path", path }, cancellationToken);

  public Task<WallpaperFraming> GetSavedThemeFramingAsync(string themeId, CancellationToken cancellationToken = default) =>
    GetWallpaperFramingCoreAsync(new[] { "-ThemeId", themeId }, cancellationToken);

  public WallpaperFraming GetActiveWallpaperFraming()
  {
    try
    {
      var path = Path.Combine(_runtime.StateRoot, "active-theme", "theme.json");
      using var theme = JsonDocument.Parse(File.ReadAllText(path));
      return WallpaperFraming.Read(theme.RootElement);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
    {
      return WallpaperFraming.Default;
    }
  }

  private async Task<WallpaperFraming> GetWallpaperFramingCoreAsync(
    string[] selection, CancellationToken cancellationToken)
  {
    var result = await RunManagerCommandAsync(new[] { "-Action", "GetFraming" }.Concat(selection), cancellationToken);
    result.ThrowIfFailed(ManagerLanguage.Text("读取画面设置", "Load framing settings"));
    using var response = JsonDocument.Parse(result.StandardOutput);
    return WallpaperFraming.Read(response.RootElement);
  }

  private static string[] WithFraming(IEnumerable<string> arguments, WallpaperFraming? framing)
  {
    if (framing is not { } value)
    {
      return arguments.ToArray();
    }
    var normalized = value.Normalize();
    return arguments.Concat(new[]
    {
      "-FramingMode", normalized.Mode,
      "-FramingZoom", normalized.Zoom.ToString("R", CultureInfo.InvariantCulture),
      "-FramingX", normalized.X.ToString("R", CultureInfo.InvariantCulture),
      "-FramingY", normalized.Y.ToString("R", CultureInfo.InvariantCulture),
    }).ToArray();
  }

  public async Task SetRevealAsync(int percent, CancellationToken cancellationToken = default)
  {
    if (percent is < 0 or > 100)
    {
      throw new ArgumentOutOfRangeException(nameof(percent));
    }
    await RunWallpaperChangeAsync(async () =>
    {
      var result = await RunManagerCommandAsync(
        new[] { "-Action", "SetReveal", "-Percent", percent.ToString() }, cancellationToken);
      result.ThrowIfFailed(ManagerLanguage.Text("调整壁纸透出程度", "Adjust wallpaper reveal"));
      return result;
    }, cancellationToken, keepGlass: true);
  }

  // Panel translucency (frosted-glass strength) rides the existing theme
  // preferences chain: theme-preferences.json stores
  // themes.<activeThemeId>.transparency (0 = most solid, 100 = most
  // translucent), the running injector watcher polls that file, folds the
  // value into the payload fingerprint and hot-applies it through the
  // renderer's --ds-user-surface-alpha knob — no Codex restart, no extra
  // injection channel.
  public Task SetPanelTransparencyAsync(int percent, CancellationToken cancellationToken = default) =>
    RunWallpaperChangeAsync(async () =>
    {
      await SetPanelTransparencyCoreAsync(percent, cancellationToken);
      return true;
    }, cancellationToken, keepGlass: true);

  private async Task SetPanelTransparencyCoreAsync(int percent, CancellationToken cancellationToken)
  {
    if (percent is < 0 or > 100)
    {
      throw new ArgumentOutOfRangeException(nameof(percent));
    }
    var themeId = await GetActiveThemeIdAsync(cancellationToken);
    if (string.IsNullOrWhiteSpace(themeId))
    {
      throw new InvalidOperationException(ManagerLanguage.Text("当前没有已应用的动态壁纸主题，请先应用一个壁纸。", "Apply a wallpaper before adjusting its panel transparency."));
    }
    try
    {
      var original = ReadThemePreferences();
      var root = original == null
        ? new JsonObject { ["schemaVersion"] = 1, ["themes"] = new JsonObject() }
        : ParseThemePreferences(original);
      var themes = root["themes"]!.AsObject();
      (themes[themeId] ??= new JsonObject())["transparency"] = percent;
      var bytes = JsonSerializer.SerializeToUtf8Bytes(root);
      if (bytes.Length > MaxThemePreferencesBytes) throw new InvalidDataException();
      await WriteThemePreferencesAsync(original, bytes, cancellationToken);
    }
    catch (Exception error) when (error is JsonException or IOException or InvalidDataException or
      UnauthorizedAccessException or ArgumentException or InvalidOperationException)
    {
      throw new InvalidOperationException(ManagerLanguage.Text(
        "无法安全保存面板透明度。请检查主题偏好文件是否已更改、损坏、超限或被占用。",
        "Cannot safely save panel transparency. Check for changed, damaged, oversized or locked theme preferences."));
    }
  }

  private const int MaxThemePreferencesBytes = 256 * 1024;

  private byte[]? ReadThemePreferences()
  {
    var path = ThemePreferencesPath;
    _runtime.CheckStatePath(path);
    try
    {
      using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
      var length = input.Length;
      if (length is < 1 or > MaxThemePreferencesBytes) throw new InvalidDataException();
      var bytes = new byte[(int)length];
      input.ReadExactly(bytes);
      if (input.ReadByte() != -1) throw new InvalidDataException();
      return bytes;
    }
    catch (FileNotFoundException) { return null; }
  }

  private static JsonObject ParseThemePreferences(byte[] bytes)
  {
    // Match theme-preferences.mjs, including fractional transparency. Keep
    // additional fields intact and reject malformed entries in other themes.
    if (JsonNode.Parse(bytes) is not JsonObject root ||
        root["schemaVersion"] is not JsonValue schema || !schema.TryGetValue<double>(out var version) ||
        version != 1 || root["themes"] is not JsonObject themes)
      throw new InvalidDataException();
    foreach (var (id, item) in themes)
    {
      if (string.IsNullOrWhiteSpace(id) || item is not JsonObject entry ||
          entry["transparency"] is not JsonValue value || !value.TryGetValue<double>(out var percent) ||
          !double.IsFinite(percent) || percent is < 0 or > 100)
        throw new InvalidDataException();
    }
    return root;
  }

  private async Task WriteThemePreferencesAsync(byte[]? original, byte[] bytes, CancellationToken cancellationToken)
  {
    var preferencesPath = ThemePreferencesPath;
    _runtime.CheckStatePath(preferencesPath);
    var temporaryPath = $"{preferencesPath}.{Guid.NewGuid():N}.tmp";
    var created = false;
    try
    {
      _runtime.CheckStatePath(temporaryPath);
      await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
        FileShare.None, 4096, FileOptions.Asynchronous))
      {
        created = true;
        await output.WriteAsync(bytes, cancellationToken);
      }
      // A writer outside this manager may have changed the file during staging.
      var current = ReadThemePreferences();
      if (original == null ? current != null : current == null || !original.AsSpan().SequenceEqual(current))
        throw new InvalidDataException();
      _runtime.CheckStatePath(temporaryPath);
      _runtime.CheckStatePath(preferencesPath);
      cancellationToken.ThrowIfCancellationRequested();
      File.Move(temporaryPath, preferencesPath, overwrite: original != null);
      created = false;
    }
    finally
    {
      if (created)
      {
        _runtime.CheckStatePath(temporaryPath);
        try { File.Delete(temporaryPath); } catch (IOException) { }
      }
    }
  }

  private string ThemePreferencesPath => Path.Combine(_runtime.StateRoot, "theme-preferences.json");

  private async Task<string?> GetActiveThemeIdAsync(CancellationToken cancellationToken)
  {
    var themePath = Path.Combine(_runtime.StateRoot, "active-theme", "theme.json");
    _runtime.CheckStatePath(themePath);
    if (!File.Exists(themePath))
    {
      return null;
    }
    using var theme = JsonDocument.Parse(await File.ReadAllTextAsync(themePath, cancellationToken));
    return theme.RootElement.TryGetProperty("id", out var idElement) &&
      idElement.ValueKind == JsonValueKind.String
        ? idElement.GetString()
        : null;
  }

  private int? ReadPanelTransparencyPercent(string? themeId)
  {
    if (string.IsNullOrWhiteSpace(themeId))
    {
      return null;
    }
    try
    {
      var bytes = ReadThemePreferences();
      if (bytes == null) return null;
      var value = ParseThemePreferences(bytes)["themes"]![themeId]?["transparency"];
      return value == null ? null : (int)Math.Round(value.GetValue<double>());
    }
    catch
    {
      // Status rendering stays available even while the preferences file is
      // being replaced atomically or holds a partially written document.
      return null;
    }
  }

  public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
  {
    // Resume for a glass-owned pause only relinquishes that lease. A generic
    // Resume would delete a newer marker and could start the same scene twice.
    if (!paused && _glass?.PausedWallpaper == true)
    {
      await DisableGlassAsync(cancellationToken);
      return;
    }
    await RunMediaChangeAsync(async _ =>
    {
      if (!paused && await RefreshActiveSceneStreamAsync(cancellationToken) && !GetStatus().WatcherRunning)
      {
        await StartCoreAsync(cancellationToken);
      }
      var result = await RunManagerCommandAsync(
        new[] { "-Action", paused ? "Pause" : "Resume" }, cancellationToken);
      result.ThrowIfFailed(paused ? ManagerLanguage.Text("暂停皮肤", "Pause the skin") : ManagerLanguage.Text("恢复皮肤", "Resume the skin"));
      if (paused)
      {
        await StopSceneStreamAsync();
      }
      return result;
    }, cancellationToken);
  }

  public async Task RestoreAsync(CancellationToken cancellationToken = default)
  {
    // Capture scope both at click time and under the serialized operation.
    // A helper becoming ready while queued must never broaden the request.
    var scoped = RestoreGlassOnly;
    await RunWallpaperChangeAsync(async () =>
    {
      var onlyGlass = scoped || RestoreGlassOnly;
      _livePreview.Clear();
      await StopGlassAsync(cancellationToken);
      if (_lastGlassState == GlassState.Unconfirmed)
        throw new InvalidOperationException(UnconfirmedMessage);
      if (onlyGlass) return true;
      cancellationToken.ThrowIfCancellationRequested();
      ObjectDisposedException.ThrowIf(_disposed, this);
      var arguments = new List<string> { "-PrismWindow" };
      if (File.Exists(Path.Combine(_runtime.StateRoot, "state.json")))
      {
        await ConfirmRestartAsync(
          ManagerLanguage.Text("将移除动态壁纸并关闭 Prism 管理的壁纸窗口。请先保存未发送的输入。普通窗口会保留。是否继续？", "Remove the wallpaper and close its managed window? Save unsent input first. Regular windows will stay open."),
          ManagerLanguage.Text("已取消恢复；Codex 未发生更改。", "Restore cancelled. Codex was not changed."), cancellationToken);
      }
      var result = await _runner.RunScriptAsync(
        _runtime.RestoreScript,
        arguments,
        cancellationToken,
        timeoutMilliseconds: PowerShellRunner.RestoreTimeoutMilliseconds);
      result.ThrowIfFailed(ManagerLanguage.Text("恢复 Codex 官方外观", "Restore the official Codex appearance"));
      await StopSceneStreamAsync();
      return true;
    }, cancellationToken, keepGlass: true);
  }

  private bool IsWatcherRunning()
  {
    try
    {
      var state = ReadStateObject(Path.Combine(_runtime.StateRoot, "state.json"), MaxWatcherStateBytes);
      if (!state.TryGetProperty("port", out var port) || !port.TryGetInt32(out var cdpPort) ||
          cdpPort is < 1024 or > 65535 ||
          !state.TryGetProperty("injectorPid", out var id) || !id.TryGetInt32(out var pid) || pid <= 0)
        return false;
      using var process = Process.GetProcessById(pid);
      var running = !process.HasExited &&
        process.ProcessName.Equals("node", StringComparison.OrdinalIgnoreCase) &&
        System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
          .GetActiveTcpListeners()
          .Any(endpoint => endpoint.Port == cdpPort && System.Net.IPAddress.IsLoopback(endpoint.Address));
      if (running && !_disposed && !_exiting && _glass == null) _livePreview.Bind(state, process);
      return running;
    }
    catch
    {
      // A stale process or unavailable watcher state says nothing about the active theme.
      return false;
    }
  }

  public DreamSkinStatus GetStatus()
  {
    var watcherRunning = IsWatcherRunning();
    var codexRunning = IsAnyProcessRunning("ChatGPT") || IsAnyProcessRunning("Codex");
    var paused = false;
    try
    {
      var path = Path.Combine(_runtime.StateRoot, "paused");
      _runtime.CheckStatePath(path);
      paused = File.Exists(path);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }

    try
    {
      var theme = ReadActiveTheme();
      var id = theme.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
      var name = theme.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
      var image = theme.GetProperty("image").GetString();
      if (string.IsNullOrWhiteSpace(image)) throw new InvalidDataException();
      var mediaPath = Path.Combine(Path.GetDirectoryName(ActiveThemePath)!, image);
      var mediaKind = WallpaperCatalog.GetKind(mediaPath);
      var reveal = 100;
      if (theme.TryGetProperty("media", out var media))
      {
        if (media.TryGetProperty("opacity", out var opacityElement))
        {
          var opacity = opacityElement.GetDouble();
          if (!double.IsFinite(opacity)) throw new InvalidDataException();
          reveal = Math.Clamp((int)Math.Round(opacity * 100), 0, 100);
        }
        if (media.TryGetProperty("type", out var type) &&
            type.GetString()?.Equals("scene", StringComparison.OrdinalIgnoreCase) == true)
        {
          mediaKind = WallpaperKind.Scene;
          if (media.TryGetProperty("scenePath", out var scene) && scene.GetString() is { } path && File.Exists(path))
            mediaPath = path;
        }
      }

      return new DreamSkinStatus(watcherRunning, codexRunning, paused,
        name == null ? null : ManagerLanguage.ThemeDisplayName(id, name),
        mediaPath, mediaKind, reveal, ReadPanelTransparencyPercent(id), id);
    }
    catch
    {
      // Never publish a partial theme (for example, a name without its media).
      return new DreamSkinStatus(watcherRunning, codexRunning, paused, null, null, null, 100);
    }
  }

  private Task<ProcessResult> RunManagerCommandAsync(
    IEnumerable<string> arguments,
    CancellationToken cancellationToken) =>
    _runner.RunScriptAsync(
      _runtime.ManagerCommandScript,
      arguments,
      cancellationToken,
      timeoutMilliseconds: PowerShellRunner.DefaultTimeoutMilliseconds);

  private static SavedTheme ParseThemeResult(string json)
  {
    using var response = JsonDocument.Parse(json);
    return ParseSavedTheme(response.RootElement);
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }
    _disposed = true;
    _glass?.RequestStop();
    _livePreview.Dispose();
    _pendingSceneStream?.Dispose();
    _pendingSceneStream = null;
    _sceneStream?.Dispose();
    _sceneStream = null;
  }

  private Task<T> RunWallpaperChangeAsync<T>(
    Func<Task<T>> change, CancellationToken cancellationToken, bool keepGlass = false) =>
    RunMediaChangeAsync(_ => change(), cancellationToken, keepGlass, resumeGlass: false);

  private async Task<T> RunMediaChangeAsync<T>(
    Func<bool, Task<T>> change, CancellationToken cancellationToken, bool keepGlass = false,
    bool resumeGlass = true, bool fallbackMix = false)
  {
    await _wallpaperChange.WaitAsync(cancellationToken);
    try
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      if (_exiting) throw new OperationCanceledException();
      var wasEnabled = resumeGlass && (GlassEnabled || (fallbackMix && _glass == null));
      if (!keepGlass)
      {
        _livePreview.Clear();
        await StopGlassAsync(cancellationToken);
      }
      // A timed-out helper can still be recovering the original session.
      // Check under the lock after any stop and before every mutation,
      // including preference writes that normally leave glass running.
      if (_lastGlassState == GlassState.Unconfirmed)
        throw new InvalidOperationException(UnconfirmedMessage);
      cancellationToken.ThrowIfCancellationRequested();
      ObjectDisposedException.ThrowIf(_disposed, this);
      if (_exiting) throw new OperationCanceledException();
      var result = await change(wasEnabled);
      // A new file or scene replaces the installation token. Reacquire the
      // verified watcher, including when resuming from glass alone. A manual
      // pause stays in place and the worker applies glass without a mix.
      if (wasEnabled && !_disposed && !_exiting && !cancellationToken.IsCancellationRequested &&
          _glass == null && GetStatus() is { WatcherRunning: true } status &&
          (status.Paused || status.MediaKind is WallpaperKind.Image or WallpaperKind.Video ||
            (status.MediaKind == WallpaperKind.Scene && _sceneStream?.OwnedStream != null)))
        StartGlassSession(allowSeparateWindow: false);
      return result;
    }
    finally
    {
      _wallpaperChange.Release();
    }
  }

  private async Task<string?> ResolveScenePathAsync(
    IEnumerable<string> selection,
    CancellationToken cancellationToken)
  {
    var result = await RunManagerCommandAsync(new[] { "-Action", "ResolveScene" }.Concat(selection), cancellationToken);
    result.ThrowIfFailed(ManagerLanguage.Text("读取 Wallpaper Engine 场景来源", "Load the Wallpaper Engine scene source"));
    using var response = JsonDocument.Parse(result.StandardOutput);
    var path = response.RootElement.GetProperty("scenePath");
    return path.ValueKind == JsonValueKind.Null ? null : path.GetString();
  }

  private async Task<bool> RefreshActiveSceneStreamAsync(CancellationToken cancellationToken)
  {
    var scenePath = await ResolveScenePathAsync(Array.Empty<string>(), cancellationToken);
    if (scenePath is null)
    {
      return false;
    }
    await ApplySceneStreamAsync(
      scenePath, new[] { "-Action", "UseSceneStream", "-RefreshActiveScene" },
      ManagerLanguage.Text("恢复 Wallpaper Engine 场景", "Restore the Wallpaper Engine scene"), cancellationToken);
    return true;
  }

  private async Task<ProcessResult> ApplySceneStreamAsync(
    string scenePath,
    string[] arguments,
    string operation,
    CancellationToken cancellationToken)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    var candidate = new SceneStreamHost(_runtime.StateRoot);
    _pendingSceneStream = candidate;
    try
    {
      var streamUrl = await candidate.StartAsync(scenePath, cancellationToken);
      cancellationToken.ThrowIfCancellationRequested();
      ObjectDisposedException.ThrowIf(_disposed, this);
      // Once publication begins, wait for the result before deciding which host to keep.
      var result = await RunManagerCommandAsync(
        arguments.Concat(new[] { "-Path", scenePath, "-StreamUrl", streamUrl }), CancellationToken.None);
      result.ThrowIfFailed(operation);
      await StopSceneStreamAsync();
      ObjectDisposedException.ThrowIf(_disposed, this);
      _sceneStream = candidate;
      return result;
    }
    catch
    {
      candidate.Dispose();
      throw;
    }
    finally
    {
      _pendingSceneStream = null;
    }
  }

  private async Task<ProcessResult> ApplyNonSceneCommandAsync(
    string[] arguments,
    string operation,
    CancellationToken cancellationToken)
  {
    var result = await RunManagerCommandAsync(arguments, cancellationToken);
    result.ThrowIfFailed(operation);
    await StopSceneStreamAsync();
    return result;
  }

  private async Task StopSceneStreamAsync()
  {
    var previous = _sceneStream;
    if (previous is null)
    {
      return;
    }
    try
    {
      await previous.StopAsync();
    }
    catch
    {
      // The theme change is already committed. Disposal retries cleanup.
    }
    finally
    {
      previous.Dispose();
      _sceneStream = null;
    }
  }

  private static SavedTheme ParseSavedTheme(JsonElement element)
  {
    var id = RequireJsonString(element, "themeId", "id");
    return new SavedTheme(
      id,
      ManagerLanguage.ThemeDisplayName(id, RequireJsonString(element, "name")),
      ParseWallpaperKind(RequireJsonString(element, "mediaType")));
  }

  private static WallpaperEngineItem ParseWallpaperEngineItem(JsonElement element)
  {
    if (!element.TryGetProperty("length", out var lengthElement) || !lengthElement.TryGetInt64(out var length) ||
        length < 1)
    {
      throw new InvalidOperationException(ManagerLanguage.Text("Wallpaper Engine 条目缺少有效的媒体大小。", "The Wallpaper Engine item has an invalid media size."));
    }
    return new WallpaperEngineItem(
      RequireJsonString(element, "workshopId"),
      RequireJsonString(element, "name"),
      RequireJsonString(element, "workshopRoot"),
      RequireJsonString(element, "projectDirectory"),
      RequireJsonString(element, "relativePath"),
      RequireJsonString(element, "mediaPath"),
      ParseWallpaperKind(RequireJsonString(element, "mediaType")),
      length);
  }

  private static string RequireJsonString(
    JsonElement element,
    string property,
    string? fallbackProperty = null)
  {
    if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString()))
    {
      return value.GetString()!;
    }
    if (fallbackProperty is not null && element.TryGetProperty(fallbackProperty, out value) &&
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
    {
      return value.GetString()!;
    }
    throw new InvalidOperationException(ManagerLanguage.Text($"主题响应缺少有效字段：{property}。", $"The theme response is missing a valid field: {property}."));
  }

  private static WallpaperKind ParseWallpaperKind(string mediaType) =>
    mediaType.Equals("video", StringComparison.OrdinalIgnoreCase)
      ? WallpaperKind.Video
      : mediaType.Equals("scene", StringComparison.OrdinalIgnoreCase)
        ? WallpaperKind.Scene
      : mediaType.Equals("image", StringComparison.OrdinalIgnoreCase)
        ? WallpaperKind.Image
        : throw new InvalidOperationException(ManagerLanguage.Text($"主题响应包含未知媒体类型：{mediaType}。", $"The theme response contains an unknown media type: {mediaType}."));

  private static bool IsAnyProcessRunning(string processName)
  {
    var processes = Process.GetProcessesByName(processName);
    try
    {
      return processes.Any(process => !process.HasExited);
    }
    finally
    {
      foreach (var process in processes)
      {
        process.Dispose();
      }
    }
  }
}
