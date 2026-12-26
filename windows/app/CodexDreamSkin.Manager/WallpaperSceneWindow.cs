using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace CodexDreamSkin.Manager;

// Only the named, transient pop-out created by us is a frame source. Do not
// capture a monitor, search for an arbitrary wallpaper window, or control the
// desktop wallpaper. See https://help.wallpaperengine.io/functionality/cli.html
internal sealed class WallpaperSceneWindow : IDisposable
{
  private const string WindowClass = "WPEOverlappedWallpaper";
  private const string RendererClass = "WPEDesktopDX11Window";
  private readonly string _title = $"GPT-Prism-{Guid.NewGuid():N}";
  private readonly Process _engine;
  private readonly string _exe;
  private nint _window;
  private bool _sent;
  private bool _openPending;
  private int _closed;
  private const int NoActivate = 0x10;
  private static readonly nint Bottom = new(1);

  private WallpaperSceneWindow(Process engine, string exe)
  {
    _engine = engine;
    _exe = exe;
  }

  internal static (int Width, int Height) Dimensions(string path)
  {
    var size = SceneStreamResolution.ForPackage(path).Split('x');
    var (width, height) = (int.Parse(size[0]), int.Parse(size[1]));
    return width < 16 || height < 16 ? (1280, 720) : (width, height);
  }

  internal static void ValidateProject(string scenePath)
  {
    RuntimeProvisioner.RejectRedirection(scenePath);
    var project = Path.Combine(Path.GetDirectoryName(scenePath)!, "project.json");
    RuntimeProvisioner.RejectRedirection(project);
    using var input = File.OpenRead(project);
    if (input.Length is <= 0 or > 262144) throw InvalidScene();
    var bytes = new byte[(int)input.Length];
    input.ReadExactly(bytes);
    using var doc = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }) ? 3 : 0),
      new JsonDocumentOptions { MaxDepth = 48 });
    var root = doc.RootElement;
    if (root.ValueKind != JsonValueKind.Object ||
        root.EnumerateObject().Count(p => p.Name.Equals("type", StringComparison.OrdinalIgnoreCase)) != 1 ||
        root.EnumerateObject().Count(p => p.Name.Equals("file", StringComparison.OrdinalIgnoreCase)) != 1 ||
        !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
        !"scene".Equals(type.GetString(), StringComparison.OrdinalIgnoreCase) ||
        !root.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.String ||
        file.GetString()?.ToLowerInvariant() is not ("scene.json" or "scene.pkg"))
      throw InvalidScene();
    using var pkg = File.OpenRead(scenePath);
    Span<byte> magic = stackalloc byte[8];
    if (pkg.Read(magic) != 8 || !magic.SequenceEqual("\x08\0\0\0PKGV"u8)) throw InvalidScene();
  }

  private static InvalidDataException InvalidScene() => new(ManagerLanguage.Text(
    "请选择完整的 Wallpaper Engine 场景项目。", "Select an intact Wallpaper Engine scene project."));

  public static WallpaperSceneWindow Open(string scene, string assets, int width, int height, CancellationToken token)
  {
    ValidateProject(scene);
    RuntimeProvisioner.RejectRedirection(assets);
    var directory = Path.GetDirectoryName(assets)!;
    foreach (var name in new[] { "wallpaper64", "wallpaper32" })
    {
      var exe = Path.Combine(directory, name + ".exe");
      if (!File.Exists(exe)) continue;
      RuntimeProvisioner.RejectRedirection(exe);
      var peers = Process.GetProcessesByName(name);
      Process? retained = null;
      try
      {
        foreach (var engine in peers)
        {
          if (!SameExecutable(engine, exe)) continue;
          token.ThrowIfCancellationRequested();
          var host = new WallpaperSceneWindow(engine, exe);
          retained = engine;
          try
          {
            host.Start(scene, width, height, token);
            return host;
          }
          catch { host.Dispose(); throw; }
        }
      }
      finally { foreach (var peer in peers) if (peer != retained) peer.Dispose(); }
    }
    throw new InvalidOperationException(ManagerLanguage.Text(
      "请先启动 Steam 中的 Wallpaper Engine，再点这张场景壁纸。无需安装额外的渲染器。",
      "Start Wallpaper Engine in Steam, then select this scene again. No separate renderer is needed."));
  }

  private static bool SameExecutable(Process process, string expected)
  {
    try
    {
      using var current = Process.GetCurrentProcess();
      return !process.HasExited && process.SessionId == current.SessionId &&
             expected.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase);
    }
    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
    {
      return false;
    }
  }

  private void Control(bool opening, params string[] args)
  {
    RuntimeProvisioner.RejectRedirection(_exe);
    using var locked = new FileStream(_exe, FileMode.Open, FileAccess.Read, FileShare.Read);
    VerifyPublisher(_exe);
    if (!SameExecutable(_engine, _exe)) throw Unavailable();
    var start = new ProcessStartInfo(_exe) {
      UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
      WorkingDirectory = Path.GetDirectoryName(_exe)!
    };
    start.ArgumentList.Add("-control");
    foreach (var value in args) start.ArgumentList.Add(value);
    using var helper = Process.Start(start) ?? throw Unavailable();
    if (opening) _sent = _openPending = true;
    // The helper only dispatches to an existing engine. Avoid overtaking
    // the open command when a selection is cancelled during launch.
    if (helper.WaitForExit(1200) && opening) _openPending = false;
  }

  private static InvalidOperationException Unavailable() => new(ManagerLanguage.Text(
    "无法从 Wallpaper Engine 获取场景画面。请确认它正在运行，再重新应用。",
    "No scene frames from Wallpaper Engine. Check that it is running and reapply."));

  private void Start(string scene, int width, int height, CancellationToken token)
  {
    if (FindWindow(null, _title) != 0) throw Unavailable();
    int x = Math.Max(0, SystemInformation.VirtualScreen.Right) + 96;
    int y = Math.Max(0, SystemInformation.VirtualScreen.Bottom) + 96;
    Control(true, "openWallpaper", "-file", scene, "-playInWindow", _title,
      "-width", width.ToString(), "-height", height.ToString(),
      "-borderless", "true", "-activate", "false", "-x", x.ToString(), "-y", y.ToString());
    var watch = Stopwatch.StartNew();
    while (watch.Elapsed < TimeSpan.FromSeconds(9))
    {
      token.ThrowIfCancellationRequested();
      _window = FindWindow(WindowClass, _title);
      if (_window != 0 && OwnsRenderer())
      {
        // A hidden/minimized DirectX surface returns black. Keep it entirely
        // outside the virtual desktop; never activate it. Normalize the
        // extra non-client insets added by some DPI-aware engine versions.
        if (!SetWindowPos(_window, Bottom, x, y, width, height, NoActivate)) throw Unavailable();
        return;
      }
      token.WaitHandle.WaitOne(36);
    }
    throw Unavailable();
  }

  private bool Owned(nint hwnd) =>
    hwnd != 0 && GetWindowThreadProcessId(hwnd, out int owner) != 0 && owner == _engine.Id;

  private bool OwnsRenderer() => !_engine.HasExited && _window != 0 &&
    FindWindow(WindowClass, _title) == _window && Owned(_window) &&
    Owned(FindWindowEx(_window, 0, RendererClass, null));

  public bool Copy(Bitmap bitmap)
  {
    if (!OwnsRenderer()) throw Unavailable();
    if (!GetClientRect(_window, out var rect) || rect.Width != bitmap.Width || rect.Height != bitmap.Height)
      return false;
    using var graphics = Graphics.FromImage(bitmap);
    var dc = graphics.GetHdc();
    bool result;
    try { result = PrintWindow(_window, dc, 3); } // PW_CLIENTONLY | PW_RENDERFULLCONTENT
    finally { graphics.ReleaseHdc(dc); }
    return result && OwnsRenderer();
  }

  internal void RequestClose()
  {
    if (OwnsRenderer()) PostMessage(_window, 0x0010, 0, 0);
  }

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _closed, 1) != 0) return;
    try
    {
      if (!_sent || _engine.HasExited) return;
      // Never use the global close/pause commands. A timeout may occur
      // before the pop-out appears, so address the exact random name.
      if (_window != 0 && (FindWindow(WindowClass, _title) != _window || !Owned(_window))) return;
      if (_openPending && _window == 0)
      {
        // If dispatch timed out, cancellation may race a late open. Give
        // the engine time to create that one pop-out, never kill its PID.
        SpinWait.SpinUntil(() => (_window = FindWindow(WindowClass, _title)) != 0, 1200);
        if (_window != 0 && !Owned(_window)) return;
      }
      Control(false, "closeWallpaper", "-location", _title);
      if (_window != 0 && !SpinWait.SpinUntil(() => !OwnsRenderer(), 600)) RequestClose();
    }
    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
      or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
    {
      RequestClose();
    }
    finally { _engine.Dispose(); }
  }

  // Validate the signed Steam executable, never a binary supplied by a
  // Workshop project. The caller pins the file against modification.
  private static void VerifyPublisher(string exe)
  {
    var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = Marshal.StringToCoTaskMemUni(exe) };
    var data = new TrustData {
      Size = (uint)Marshal.SizeOf<TrustData>(), UI = 2, Choice = 1,
      File = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>()), Flags = 0x1000
    };
    try
    {
      Marshal.StructureToPtr(file, data.File, false);
      var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
      if (WinVerifyTrust(new nint(-1), ref action, ref data) == 0)
      {
        using var signer = X509Certificate.CreateFromSignedFile(exe);
        using var cert = new X509Certificate2(signer);
        if (cert.GetNameInfo(X509NameType.SimpleName, false) == "Skutta Software GmbH" &&
            FileVersionInfo.GetVersionInfo(exe).ProductName == "Wallpaper Engine")
          return;
      }
      throw new InvalidOperationException(ManagerLanguage.Text(
        "未能验证 Wallpaper Engine 的签名。请通过 Steam 验证安装文件。",
        "Wallpaper Engine signature verification failed. Verify its files in Steam."));
    }
    finally
    {
      Marshal.FreeHGlobal(data.File);
      Marshal.FreeCoTaskMem(file.Path);
    }
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct TrustFile { public uint Size; public nint Path, Handle, Subject; }
  [StructLayout(LayoutKind.Sequential)]
  private struct TrustData
  {
    public uint Size;
    public nint Callback, Client;
    public uint UI, Checks, Choice;
    public nint File;
    public uint StateAction;
    public nint State, Url;
    public uint Flags, Context;
    public nint Settings;
  }

  [DllImport("wintrust.dll", ExactSpelling = true)]
  private static extern int WinVerifyTrust(nint hwnd, ref Guid action, ref TrustData data);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  private static extern nint FindWindow(string? cls, string title);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  private static extern nint FindWindowEx(nint parent, nint after, string cls, string? title);
  [DllImport("user32.dll")]
  private static extern int GetWindowThreadProcessId(nint hwnd, out int pid);
  [DllImport("user32.dll")]
  private static extern bool GetClientRect(nint hwnd, out Rectangle rect);
  [DllImport("user32.dll")]
  private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
  [DllImport("user32.dll")]
  private static extern bool SetWindowPos(nint hwnd, nint order, int x, int y, int w, int h, int flags);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
}
