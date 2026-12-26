using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexDreamSkin.Manager;

// One independent scene session per selection. A candidate must produce a
// decodable first GOP before it can replace the currently committed wallpaper.
internal sealed class BuiltInSceneStream : IDisposable
{
  private const int Fps = 15;
  private readonly CancellationTokenSource _stop = new();
  private readonly SceneLoopbackServer _server = new();
  private readonly Task _worker;
  private readonly object _gate = new();
  private Bitmap? _latest;
  private int _disposed;

  private BuiltInSceneStream(string scene, string assets)
  {
    _worker = Task.Factory.StartNew(() => Render(scene, assets, _stop.Token),
      CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    // Observe faults after startup as well. On error the HTTP clients must
    // see EOF rather than wait on a stalled renderer.
    _ = _worker.ContinueWith(t => { _ = t.Exception; _server.Dispose(); },
      CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
  }

  public Uri Uri => _server.Uri;

  public static async Task<BuiltInSceneStream> StartAsync(string scene, string assets, CancellationToken token)
  {
    token.ThrowIfCancellationRequested();
    var host = new BuiltInSceneStream(scene, assets);
    try
    {
      await Task.WhenAny(host._server.Ready, host._worker).WaitAsync(TimeSpan.FromSeconds(22), token);
      if (host._worker.IsCompleted) await host._worker;
      await host._server.Ready;
      token.ThrowIfCancellationRequested();
      return host;
    }
    catch (Exception error)
    {
      host.Dispose();
      token.ThrowIfCancellationRequested();
      if (error is InvalidOperationException && error.InnerException == null) throw;
      throw RenderError();
    }
  }

  private static InvalidOperationException RenderError() => new(ManagerLanguage.Text(
    "未获得有效的场景视频，请检查 Wallpaper Engine 的播放状态和系统媒体组件。",
    "No scene video was produced. Check Wallpaper Engine playback and Windows Media Foundation."));

  public Bitmap? Preview()
  {
    lock (_gate)
      return _latest is null ? null : AsRgb(_latest);
  }

  private static Bitmap AsRgb(Bitmap frame) =>
    frame.Clone(new Rectangle(0, 0, frame.Width, frame.Height), PixelFormat.Format32bppRgb);

  public static Bitmap Capture(string scene, string assets, CancellationToken token)
  {
    var (width, height) = WallpaperSceneWindow.Dimensions(scene);
    using var window = WallpaperSceneWindow.Open(scene, assets, width, height, token);
    using var close = token.Register(window.RequestClose);
    using var frame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
    var wait = Stopwatch.StartNew();
    while (wait.Elapsed < TimeSpan.FromSeconds(10))
    {
      token.ThrowIfCancellationRequested();
      if (window.Copy(frame) && HasPicture(frame)) return AsRgb(frame);
      token.WaitHandle.WaitOne(100);
    }
    throw RenderError();
  }

  private static bool HasPicture(Bitmap frame)
  {
    // PrintWindow can succeed with an all-black surface during startup.
    for (int y = 1; y < frame.Height; y += Math.Max(1, frame.Height / 16))
      for (int x = 1; x < frame.Width; x += Math.Max(1, frame.Width / 24))
        if ((frame.GetPixel(x, y).ToArgb() & 0xffffff) != 0) return true;
    return false;
  }

  private SceneMp4Encoder CreateEncoder(string scene, CancellationToken token)
  {
    // PerMonitorV2 screen bounds are physical pixels, unlike the CSS size
    // of a ChatGPT page at high DPI. Negotiate before opening any pop-out.
    var canvas = SceneStreamResolution.CanvasForPackage(scene);
    var sizes = SceneStreamResolution.StreamSizes(canvas, Screen.AllScreens.Select(s => s.Bounds.Size));
    foreach (var size in sizes)
    {
      token.ThrowIfCancellationRequested();
      try { return new SceneMp4Encoder(size.Width, size.Height, Fps, _server.SetInit, _server.Publish); }
      catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException)
      {
        // Older media components can reject a larger AVC frame or output
        // buffer. Retry only negotiation, never an active stream or a
        // failing signature / project / renderer check.
      }
    }
    throw RenderError();
  }

  private void Render(string scene, string assets, CancellationToken token)
  {
    using var encoder = CreateEncoder(scene, token);
    var width = encoder.FrameSize.Width;
    var height = encoder.FrameSize.Height;
    using var window = WallpaperSceneWindow.Open(scene, assets, width, height, token);
    using var close = token.Register(window.RequestClose);
    using var frame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
    var timer = Stopwatch.StartNew();
    long next = 0;
    var failed = 0;
    var initialized = false;
    try
    {
      while (!token.IsCancellationRequested)
      {
        bool ready;
        lock (_gate)
        {
          ready = window.Copy(frame) && (initialized || HasPicture(frame));
          if (ready)
          {
            // Write locks the bitmap bits. A framing preview must never
            // clone this same surface while it is being read by the encoder.
            encoder.Write(frame);
            _latest = frame;
          }
        }
        if (ready)
        {
          initialized = true;
          failed = 0;
        }
        else if (++failed >= Fps * 10) throw RenderError();
        next = Math.Max(next + Stopwatch.Frequency / Fps, timer.ElapsedTicks);
        var delay = (next - timer.ElapsedTicks) * 1000 / Stopwatch.Frequency;
        if (delay > 0) token.WaitHandle.WaitOne((int)delay);
      }
    }
    finally { lock (_gate) _latest = null; }
  }

  public async Task StopAsync()
  {
    Cancel();
    try { await _worker.WaitAsync(TimeSpan.FromSeconds(3)); }
    catch (Exception) when (_stop.IsCancellationRequested) { }
  }

  public void Dispose()
  {
    Cancel();
    // A normal manager exit must allow the worker's finally block to
    // release the named pop-out before the CLR tears down worker threads.
    if (!_worker.IsCompleted) Task.WhenAny(_worker, Task.Delay(1500)).GetAwaiter().GetResult();
  }

  private void Cancel()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
    _stop.Cancel();
    _server.Dispose();
    _ = _worker.ContinueWith(_ => _stop.Dispose(), CancellationToken.None,
      TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
  }
}
