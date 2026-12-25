using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexDreamSkin.Manager;

// A temporary visual tree above the manager's own client area. The compositor
// receives pixels once and advances the curves independently of WinForms.
internal sealed class DrawerComposition : IDisposable
{
  private readonly record struct Layer(IVisual Visual, IScale Scale, Size Size, Rectangle Closed, Rectangle Open);
  private readonly List<Layer> _layers = new();
  private nint _context;
  private IDevice _device = null!;
  private ITarget _target = null!;
  private IVisual _root = null!;
  private long _started;
  private DrawerCurve _slide;

  public DrawerComposition(nint window)
  {
    nint d3d = 0, dxgi = 0;
    try
    {
      // D3D_DRIVER_TYPE_HARDWARE, BGRA support, D3D11_SDK_VERSION.
      Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out d3d, out _, out _context));
      var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
      Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, in dxgiId, out dxgi));
      var id = typeof(IDevice).GUID;
      Marshal.ThrowExceptionForHR(DCompositionCreateDevice(dxgi, in id, out _device));
      _device.CreateTargetForHwnd(window, true, out _target);
      _device.CreateVisual(out _root);
    }
    catch
    {
      Dispose();
      throw;
    }
    finally
    {
      if (dxgi != 0) Marshal.Release(dxgi);
      if (d3d != 0) Marshal.Release(d3d);
    }
  }

  public void Add(Bitmap bitmap, Rectangle closed, Rectangle open, bool transparent = false)
  {
    if (bitmap.Width > 8192 || bitmap.Height > 8192 || (long)bitmap.Width * bitmap.Height > 12_000_000)
      throw new ArgumentOutOfRangeException(nameof(bitmap));
    IVisual? visual = null;
    IScale? scale = null;
    // DXGI_FORMAT_B8G8R8A8_UNORM. GDI text is opaque. The badge uses
    // premultiplied alpha so its size can stay constant above the moving scene.
    _device.CreateSurface(bitmap.Width, bitmap.Height, 87, transparent ? 1 : 3, out var surface);
    try
    {
      Upload(surface, bitmap);
      _device.CreateVisual(out visual);
      _device.CreateScaleTransform(out scale);
      visual.SetTransform(scale);
      visual.SetBorderMode(1); // HARD: clamp samples at the opaque canvas edges
      visual.SetBitmapInterpolationMode(bitmap.Width == 2 ? 0 : 1);
      visual.SetContent(surface);
      // With no reference visual FALSE places each layer above all siblings.
      _root.AddVisual(visual, false, null);
      _layers.Add(new Layer(visual, scale, bitmap.Size, closed, open));
    }
    catch
    {
      if (visual != null) Marshal.ReleaseComObject(visual);
      if (scale != null) Marshal.ReleaseComObject(scale);
      throw;
    }
    finally { Marshal.ReleaseComObject(surface); }
  }

  private void Upload(ISurface surface, Bitmap image)
  {
    var surfaceId = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    surface.BeginDraw(0, in surfaceId, out var destination, out var offset);
    nint texture = 0;
    try
    {
      var textureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
      Marshal.ThrowExceptionForHR(Marshal.QueryInterface(destination, in textureId, out texture));
      var rect = new Rectangle(Point.Empty, image.Size);
      var bits = image.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
      try
      {
        if (bits.Stride != image.Width * 4 || offset.X < 0 || offset.Y < 0)
          throw new InvalidOperationException("Unexpected composition surface layout.");
        var box = new TextureBox(offset.X, offset.Y, 0, offset.X + image.Width, offset.Y + image.Height, 1);
        // ID3D11DeviceContext::UpdateSubresource, d3d11.h vtable slot 48.
        var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(_context), 48 * IntPtr.Size);
        Marshal.GetDelegateForFunctionPointer<UpdateTexture>(method)(_context, texture, 0, in box, bits.Scan0, bits.Stride, 0);
      }
      finally { image.UnlockBits(bits); }
    }
    finally
    {
      if (texture != 0) Marshal.Release(texture);
      Marshal.Release(destination);
      surface.EndDraw();
    }
  }

  public float Progress => _slide.Position(Stopwatch.GetElapsedTime(_started).TotalMilliseconds);

  public void Play(DrawerCurve slide)
  {
    _slide = slide;
    _started = Stopwatch.GetTimestamp();
    foreach (var part in _layers)
    {
      var a = part.Closed;
      var b = part.Open;
      Animate(a.X, b.X, part.Visual.X, part.Visual.AnimateX);
      Animate(a.Y, b.Y, part.Visual.Y, part.Visual.AnimateY);
      Animate((float)a.Width / part.Size.Width, (float)b.Width / part.Size.Width, part.Scale.X, part.Scale.AnimateX);
      Animate((float)a.Height / part.Size.Height, (float)b.Height / part.Size.Height, part.Scale.Y, part.Scale.AnimateY);
    }
    _target.SetRoot(_root);
    _device.Commit();

    void Animate(float closed, float expanded, Action<float> set, Action<IAnimation> bind)
    {
      var (start, end, quadratic, cubic) = slide.Coefficients(closed, expanded);
      if (start == end) { set(end); return; }
      _device.CreateAnimation(out var curve);
      try
      {
        curve.SetAbsoluteBeginTime(_started);
        curve.AddCubic(0, start, 0, quadratic, cubic);
        curve.End(slide.Seconds, end);
        bind(curve);
      }
      finally { Marshal.ReleaseComObject(curve); }
    }
  }

  // Unattached surfaces are prepared once while idle and reused across both
  // directions until the drawer's content or layout changes.
  public void Prepare() => _device.Commit();

  public void Detach()
  {
    _target.SetRoot(null);
    _device.Commit();
  }

  public void Clear()
  {
    try { _root.RemoveAllVisuals(); }
    finally { ReleaseLayers(); }
  }

  private void ReleaseLayers()
  {
    foreach (var layer in _layers)
    {
      Marshal.ReleaseComObject(layer.Scale);
      Marshal.ReleaseComObject(layer.Visual);
    }
    _layers.Clear();
  }

  public void Dispose()
  {
    ReleaseLayers();
    if (_target != null) { Marshal.ReleaseComObject(_target); _target = null!; }
    if (_root != null) { Marshal.ReleaseComObject(_root); _root = null!; }
    if (_device != null) { Marshal.ReleaseComObject(_device); _device = null!; }
    if (_context != 0) { Marshal.Release(_context); _context = 0; }
  }

  [DllImport("d3d11.dll", ExactSpelling = true)]
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags,
    nint levels, uint count, uint sdkVersion, out nint device, out uint level, out nint context);

  [DllImport("dcomp.dll", ExactSpelling = true)]
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int DCompositionCreateDevice(nint dxgi, in Guid id, out IDevice device);

  [StructLayout(LayoutKind.Sequential)]
  private readonly record struct TextureBox(int Left, int Top, int Front, int Right, int Bottom, int Back);

  [UnmanagedFunctionPointer(CallingConvention.StdCall)]
  private delegate void UpdateTexture(nint context, nint texture, uint index, in TextureBox box, nint source, int stride, int depth);

  // Minimal Windows SDK projections (dcomp.h, dcompanimation.h). Unused slots
  // preserve ABI order. MSVC emits the animation overload before each scalar.
  [ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  private interface IDevice
  {
    void Commit();
    void WaitForCommitCompletion();
    void GetFrameStatistics(nint statistics);
    void CreateTargetForHwnd(nint window, [MarshalAs(UnmanagedType.Bool)] bool topmost, out ITarget target);
    void CreateVisual(out IVisual visual);
    void CreateSurface(int width, int height, int format, int alphaMode, out ISurface surface);
    void CreateVirtualSurface();
    void CreateSurfaceFromHandle();
    void CreateSurfaceFromHwnd();
    void CreateTranslateTransform();
    void CreateScaleTransform(out IScale scale);
    void CreateRotateTransform();
    void CreateSkewTransform();
    void CreateMatrixTransform();
    void CreateTransformGroup();
    void CreateTranslateTransform3D();
    void CreateScaleTransform3D();
    void CreateRotateTransform3D();
    void CreateMatrixTransform3D();
    void CreateTransform3DGroup();
    void CreateEffectGroup();
    void CreateRectangleClip();
    void CreateAnimation(out IAnimation curve);
  }

  [ComImport, Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  private interface ITarget { void SetRoot(IVisual? root); }

  [ComImport, Guid("4d93059d-097b-4651-9a60-f0f25116e2f3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  private interface IVisual
  {
    void AnimateX(IAnimation animation);
    void X(float position);
    void AnimateY(IAnimation animation);
    void Y(float position);
    void SetTransform(IScale scale);
    void SetMatrix();
    void SetTransformParent();
    void SetEffect();
    void SetBitmapInterpolationMode(int mode);
    void SetBorderMode(int mode);
    void SetClip();
    void SetClipRect();
    void SetContent([MarshalAs(UnmanagedType.IUnknown)] object surface);
    void AddVisual(IVisual child, [MarshalAs(UnmanagedType.Bool)] bool above, IVisual? reference);
    void RemoveVisual();
    void RemoveAllVisuals();
  }

  [ComImport, Guid("71FDE914-40EF-45ef-BD51-68B037C339F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  private interface IScale
  {
    void AnimateX(IAnimation animation);
    void X(float value);
    void AnimateY(IAnimation animation);
    void Y(float value);
  }

  [ComImport, Guid("BB8A4953-2C99-4F5A-96F5-4819027FA3AC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  private interface ISurface
  {
    void BeginDraw(nint bounds, in Guid id, out nint surface, out Point offset);
    void EndDraw();
  }

  [ComImport, Guid("CBFD91D9-51B2-45e4-B3DE-D19CCFB863C5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  private interface IAnimation
  {
    void Reset();
    void SetAbsoluteBeginTime(long time);
    void AddCubic(double begin, float constant, float linear, float quadratic, float cubic);
    void AddSinusoidal();
    void AddRepeat();
    void End(double end, float value);
  }
}
