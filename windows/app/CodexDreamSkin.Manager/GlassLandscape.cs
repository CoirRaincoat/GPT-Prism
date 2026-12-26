using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CodexDreamSkin.Manager;

internal sealed partial class MainForm
{
  // A self-contained illustration for the manager. There is no access to
  // desktop pixels, wallpaper files or the user's conversation in this view.
  private sealed class GlassLandscape : Control
  {
    // Snapshot all control and language state on the UI thread. A render owns
    // its GDI objects exclusively until it hands the completed frame to the UI.
    private sealed record SceneView(Size Size, int Dpi, string Face, string Label, string Chat,
      string Search, string Heading, string Message);
    private sealed record Frame(SceneView View, Bitmap Background, Bitmap Foreground,
      GraphicsPath Pane, Rectangle Bounds) : IDisposable
    {
      public void Dispose()
      {
        Foreground.Dispose();
        Background.Dispose();
        Pane.Dispose();
      }
    }

    private readonly object _handoff = new();
    private Frame? _frame, _pending;
    private Bitmap? _resizeImage;
    private SceneView? _requested;
    private CancellationTokenSource? _cancel;
    private Task _render = Task.CompletedTask;
    public event Action? SceneReady;
    private int _reveal = 75;
    public int Reveal
    {
      get => _reveal;
      set
      {
        value = Math.Clamp(value, 0, 100);
        if (_reveal == value) return;
        _reveal = value;
        ClearResizeImage();
        if (_frame is not { } frame || !Visible) return;
        var bounds = frame.Bounds;
        if (frame.Background.Size != ClientSize)
        {
          float sx = (float)Width / frame.Background.Width;
          float sy = (float)Height / frame.Background.Height;
          bounds = Rectangle.Ceiling(new RectangleF(bounds.X * sx, bounds.Y * sy, bounds.Width * sx, bounds.Height * sy));
          bounds.Inflate(2, 2);
        }
        Invalidate(bounds);
      }
    }

    public GlassLandscape()
    {
      BackColor = Canvas;
      DoubleBuffered = true;
      SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
      HandleCreated += (_, _) => RequestFrame();
      HandleDestroyed += (_, _) => CancelFrame();
      VisibleChanged += (_, _) => RequestFrame();
      SizeChanged += (_, _) => RequestFrame();
      DpiChangedAfterParent += (_, _) => RequestFrame();
      FontChanged += (_, _) => RequestFrame();
    }

    private void RequestFrame()
    {
      if (!IsHandleCreated || !Visible || Disposing || IsDisposed || Width < 60 || Height < 60)
      {
        CancelFrame();
        return;
      }
      var view = new SceneView(ClientSize, DeviceDpi, Font.Name, Copy("效果示意", "Preview"),
        Copy("新聊天", "New chat"), Copy("搜索", "Search"),
        Copy("今天想做点什么？", "What’s on your mind?"), Copy("发送消息…", "Send a message…"));
      if (_requested == view) return;
      bool resizing = _requested != null;
      CancelFrame();
      _requested = view;
      if (_frame?.View == view) return;
      _cancel = new CancellationTokenSource();
      var token = _cancel.Token;
      // Start the first frame immediately. Subsequent sizes share one quiet
      // period, and a new bitmap cannot be allocated until its predecessor exits.
      var delay = resizing ? Task.Delay(80, token) : Task.CompletedTask;
      _render = RenderAsync(Task.WhenAll(_render, delay), view, token);
    }

    private void CancelFrame()
    {
      _requested = null;
      _cancel?.Cancel();
      _cancel?.Dispose();
      _cancel = null;
      lock (_handoff)
      {
        _pending?.Dispose();
        _pending = null;
      }
    }

    private async Task RenderAsync(Task previous, SceneView view, CancellationToken token)
    {
      try
      {
        await previous.ConfigureAwait(false);
        var frame = await Task.Run(() => Render(view, token), token).ConfigureAwait(false);
        lock (_handoff)
        {
          if (token.IsCancellationRequested) { frame.Dispose(); return; }
          _pending = frame;
        }
        try { BeginInvoke((Action)PublishFrame); }
        catch (InvalidOperationException)
        {
          // The handle may have gone away between rendering and posting.
          lock (_handoff)
          {
            if (_pending == frame) { _pending = null; frame.Dispose(); }
          }
        }
      }
      catch (OperationCanceledException) when (token.IsCancellationRequested) { }
      catch (Exception error) when (error is ArgumentException or OutOfMemoryException or
        System.Runtime.InteropServices.ExternalException)
      {
        // Keep the last valid illustration if GDI+ cannot allocate the next one.
        System.Diagnostics.Debug.WriteLine("Glass preview unavailable: " + error.GetType().Name);
      }
    }

    private void PublishFrame()
    {
      Frame? next;
      lock (_handoff) { next = _pending; _pending = null; }
      if (next == null) return;
      if (IsDisposed || Disposing || next.View != _requested) { next.Dispose(); return; }
      ClearResizeImage();
      _frame?.Dispose();
      _frame = next;
      Invalidate();
      SceneReady?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing)
      {
        CancelFrame();
        ClearResizeImage();
        _frame?.Dispose();
        _frame = null;
      }
      base.Dispose(disposing);
    }

    private static Color Rgb(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));

    private static void DrawDusk(Graphics g, int width, int height, CancellationToken token)
    {
      // Logical coordinates keep the mountain, skyline and reflection aligned.
      g.ScaleTransform(width / 1200f, height / 480f);
      float aspect = (float)height * 2.5f / width;
      var random = new Random(283);
      g.SmoothingMode = SmoothingMode.AntiAlias;
      using var sky = new LinearGradientBrush(new Rectangle(0, -1, 1200, 483), Color.Black, Color.White, 90f);
      sky.InterpolationColors = new ColorBlend
      {
        Colors = [Rgb(0x253670), Rgb(0x6460b5), Rgb(0xae81cf), Rgb(0xfa9cb2),
          Rgb(0xffc190), Rgb(0xff9989), Rgb(0x585287)],
        Positions = [0, .20f, .37f, .51f, .62f, .75f, 1]
      };
      g.FillRectangle(sky, 0, 0, 1200, 480);

      void Polygon(Color color, params PointF[] vertices)
      {
        using var fill = new SolidBrush(color);
        g.FillPolygon(fill, vertices);
      }
      void Disk(Color color, float x, float y, float r)
      {
        using var fill = new SolidBrush(color);
        g.FillEllipse(fill, x - r * aspect, y - r, 2 * r * aspect, 2 * r);
      }
      using var haloPath = new GraphicsPath();
      haloPath.AddEllipse(625, -110, 700, 630);
      using var halo = new PathGradientBrush(haloPath)
      {
        CenterColor = Color.FromArgb(190, 255, 172, 92), SurroundColors = [Color.Transparent]
      };
      g.FillPath(halo, haloPath);
      for (var i = 0; i < 205; i++)
      {
        float x = random.Next(1200), y = random.Next(198);
        Disk(Color.FromArgb(random.Next(48, 202), Color.White), x, y, random.Next(3, 13) / 10f);
        if (i % 23 == 0)
        {
          using var line = new Pen(Color.FromArgb(162, Color.White), .7f);
          g.DrawLine(line, x, y - 3.8f, x, y + 3.8f);
          g.DrawLine(line, x - 3.1f * aspect, y, x + 3.1f * aspect, y);
        }
      }

      for (int i = 0; i < 24; i++)
        Disk(Color.FromArgb(4, 255, 219, 162), 974, 179, 52 + i * 3);
      Disk(Rgb(0xffefc4), 974, 179, 51);

      // Thin streaks of illuminated cloud across the sky.
      for (var i = 0; i < 65; i++)
      {
        float x = random.Next(-160, 1200), y = random.Next(124, 284);
        float span = random.Next(24, 225), lift = random.Next(2, 12);
        if (y < 213 && x > 810 && x < 1020) continue;
        var tint = Color.FromArgb(random.Next(25, 105), y > 200 ? Rgb(0xffdeae) : Rgb(0xfba5bb));
        Polygon(tint, new(x, y), new(x + span * .3f, y - lift * .4f),
          new(x + span * .45f, y - lift), new(x + span * .7f, y - lift * .75f),
          new(x + span * .85f, y - lift * .42f), new(x + span, y - lift * .45f));
      }

      var mountain = new PointF[] { new(446, 344), new(672, 289), new(753, 259),
        new(803, 232), new(838, 209), new(854, 204), new(874, 206), new(897, 219),
        new(927, 239), new(983, 270), new(1052, 295), new(1196, 338) };
      Polygon(Rgb(0x73629c), mountain);
      Polygon(Rgb(0xa87ca6), new(838, 209), new(873, 206), new(921, 236), new(984, 270),
        new(1052, 295), new(967, 275), new(908, 250), new(900, 252), new(877, 237), new(849, 229));
      Polygon(Rgb(0xfcd3c3), new(785, 242), new(838, 209), new(851, 203), new(874, 204), new(897, 219),
        new(949, 253), new(895, 231), new(901, 238), new(866, 220), new(876, 232), new(852, 220),
        new(841, 235), new(842, 223), new(810, 247), new(819, 234));
      Polygon(Rgb(0xc4a8d0), new(795, 239), new(838, 209), new(851, 203), new(839, 220),
        new(810, 247), new(819, 234));
      for (int i = 0; i < 3; i++)
      {
        var ridge = new List<PointF> { new(0, 480) };
        for (int x = 0; x <= 1210; x += 10)
        {
          var y = 298 + i * 26 + 15 * Math.Sin(x / 66d + i * 4) + 9 * Math.Cos(x / 23d)
            + random.Next(9) - Math.Max(0, 450 - x) / 7d;
          ridge.Add(new(x, (float)y));
        }
        ridge.Add(new(1210, 480));
        Polygon(new[] { Rgb(0x8a6eaa), Rgb(0x635c98), Rgb(0x484783) }[i], ridge.ToArray());
      }

      // Distant roofs, water towers and occasional warm windows.
      for (var layer = 0; layer < 3; layer++)
      {
        token.ThrowIfCancellationRequested();
        using var structure = new SolidBrush(new[] { Rgb(0x504778), Rgb(0x303561), Rgb(0x1b2144) }[layer]);
        using var lit = new SolidBrush(Color.FromArgb(130 + 45 * layer, 255, 194, 139));
        using var cool = new SolidBrush(Color.FromArgb(125, 153, 168, 239));
        for (int x = -3; x < 1200;)
        {
          int w = random.Next(6, 24 + layer * 18);
          int y = 345 + layer * 49 - random.Next(8, 78) - (int)(Math.Cos(x * .032) * 13);
          if (layer > 0 && x > 850 && x < 1030) y += 27;
          g.FillRectangle(structure, x, y, w, 480 - y);
          if (random.Next(3) == 0)
          {
            g.FillRectangle(structure, x + w / 3, y - 8, 5 + layer * 3, 10);
            g.FillRectangle(structure, x + w / 3, y - 18, 1, 18);
          }
          for (int row = y + 6; row < 476; row += 6 + layer * 3)
            for (int col = x + 4; col < x + w - 4; col += 5 + layer * 3)
            {
              int n = random.Next(13);
              if (n < 5) g.FillRectangle(n < 2 ? lit : cool, col, row, 2 + layer * 2, 1.6f + layer);
            }
          x += w + random.Next(0, 3);
        }
      }

      // Observatory spire, lamps, bracing and two viewing platforms.
      using var tower = new Pen(Rgb(0x382d59), 2);
      using var light = new Pen(Rgb(0xff946d), 1.9f);
      float centre = 1109;
      g.DrawLine(tower, centre, 110, centre, 199);
      for (int y = 130; y < 191; y += 8)
        g.DrawLine(y % 16 == 2 ? light : tower, centre - 2, y, centre + 2, y);
      Disk(Rgb(0xffc797), centre, 109, 2.8f);
      float Half(int y) => 3 + (y - 163) * (y - 163) * .00082f;
      for (int y = 168; y < 365; y += 11)
      {
        float a = Half(y), b = Half(y + 11);
        foreach (int dir in new[] { -1, 1 })
        {
          g.DrawLine(tower, centre + a * dir, y, centre + b * dir, y + 11);
          g.DrawLine(light, centre + a * dir, y, centre - b * dir, y + 11);
        }
        g.DrawLine(tower, centre - a, y, centre + a, y);
      }
      foreach (var (y, w) in new[] { (194, 10), (259, 22) })
      {
        using var rail = new SolidBrush(tower.Color);
        g.FillRectangle(rail, centre - w, y - 2, w * 2, 11);
        g.DrawLine(light, centre - w, y + 2, centre + w, y + 2);
      }

      // Foreground silhouette and suspended utility lines.
      var dark = Rgb(0x151a39);
      using var post = new SolidBrush(dark);
      using var wire = new Pen(dark, 1.4f);
      g.FillRectangle(post, 102, 137, 8, 344);
      g.FillRectangle(post, 76, 156, 62, 4);
      g.FillRectangle(post, 86, 186, 41, 4);
      foreach (int x in new[] { 80, 93, 120, 132 })
      {
        g.FillRectangle(post, x - 2, 149, 4, 8);
        g.DrawBezier(wire, x, 150, x + 92, 213, 321, 139, 510, -34 + (x - 76) * 2);
        g.DrawBezier(wire, x, 150, x - 60, 159, -30, 123, -94, 46 + x / 2);
      }
      g.DrawBezier(wire, 99, 187, 263, 294, 484, 190, 744, 47);
      g.DrawBezier(wire, 113, 187, 277, 290, 505, 212, 754, 59);
      g.FillRectangle(post, 116, 208, 14, 36);
      g.FillRectangle(post, 98, 204, 30, 4);
      Polygon(dark, new(0, 384), new(33, 374), new(192, 436), new(166, 435), new(166, 480), new(0, 480));
      Polygon(dark, new(928, 480), new(973, 438), new(1127, 389), new(1200, 403), new(1200, 480));
      using var bird = new Pen(Rgb(0x343059), 1.5f);
      foreach (var (x, y) in new[] { (866, 116), (837, 99), (908, 93), (888, 130) })
      {
        g.DrawBezier(bird, x - 8, y - 3, x - 3, y - 3, x, y, x, y + 2);
        g.DrawBezier(bird, x, y + 2, x + 2, y - 2, x + 5, y - 4, x + 10, y - 5);
      }
    }

    private static Frame Render(SceneView view, CancellationToken token)
    {
      // Physical pixels at normal DPI. Bound the largest backing surface to
      // 2400 x 1350 without distorting the preview on very large monitors.
      float ratio = Math.Min(1f, Math.Min(2400f / view.Size.Width, 1350f / view.Size.Height));
      int w = Math.Max(1, (int)MathF.Round(view.Size.Width * ratio));
      int h = Math.Max(1, (int)MathF.Round(view.Size.Height * ratio));
      float dpi = view.Dpi / 96f * ratio;
      var area = new Rectangle(0, 0, w, h);
      float boxH = Math.Min(h * .77f, w * .349f);
      float boxW = Math.Min(w * .55f, boxH * 2.16f);
      var window = new RectangleF((w - boxW) * .31f, (h - boxH) * .50f, boxW, boxH);
      float scale = Math.Min(boxW / 556, boxH / 275);
      int pad = (int)Math.Ceiling(scale) + 2;
      var bounds = Rectangle.Inflate(Rectangle.Round(window), pad, pad);

      var background = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
      Bitmap? foreground = null;
      GraphicsPath? pane = null;
      try
      {
        using var art = Rounded(area, 16 * dpi);
        using (var g = Graphics.FromImage(background))
        {
          g.Clear(Canvas);
          g.SetClip(art);
          DrawDusk(g, w, h, token);
        }
        token.ThrowIfCancellationRequested();
        using var soft = new Bitmap(40, Math.Max(8, h * 40 / w), PixelFormat.Format32bppPArgb);
        using (var reduced = Graphics.FromImage(soft))
        {
          reduced.InterpolationMode = InterpolationMode.HighQualityBicubic;
          reduced.DrawImage(background, new Rectangle(Point.Empty, soft.Size));
        }

        token.ThrowIfCancellationRequested();
        pane = Rounded(window, 15 * scale);
        using (var g = Graphics.FromImage(background))
        {
          g.SmoothingMode = SmoothingMode.AntiAlias;
          g.SetClip(art);
          using var shade = new SolidBrush(Color.FromArgb(8, 8, 8, 32));
          for (var i = 1; i <= 10; i++)
          {
            var r = RectangleF.Inflate(window, i * 1.5f * scale, i * 1.5f * scale);
            r.Offset(0, 8 * scale);
            using var shadow = Rounded(r, (i + 15) * scale);
            g.FillPath(shade, shadow);
          }
          var state = g.Save();
          g.SetClip(pane, CombineMode.Intersect);
          g.InterpolationMode = InterpolationMode.HighQualityBicubic;
          g.DrawImage(soft, area);
          g.Restore(state);
        }

        token.ThrowIfCancellationRequested();
        // Render type, buttons, gradient and frame at their final resolution.
        // The foreground is cropped to the window, not a second full scene.
        foreground = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(foreground))
        {
          g.SmoothingMode = SmoothingMode.AntiAlias;
          g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
          g.TranslateTransform(-bounds.X, -bounds.Y);
          var state = g.Save();
          g.SetClip(pane);
          using var top = new LinearGradientBrush(window, Color.FromArgb(42, 3, 9, 30), Color.FromArgb(110, 12, 16, 38), 90f);
          g.FillRectangle(top, window);
          g.TranslateTransform(window.X, window.Y);
          g.ScaleTransform(scale, scale);
          DrawClient(g, boxW / scale, boxH / scale, view);
          g.Restore(state);
          using var border = new Pen(Color.FromArgb(120, Color.White), Math.Max(1f, scale));
          g.DrawPath(border, pane);
        }
        return new Frame(view, background, foreground, pane, bounds);
      }
      catch
      {
        pane?.Dispose();
        foreground?.Dispose();
        background.Dispose();
        throw;
      }
    }

    private void ClearResizeImage()
    {
      _resizeImage?.Dispose();
      _resizeImage = null;
    }

    // Capture only the manager's generated artwork, never desktop pixels.
    public Bitmap? CopyScene()
    {
      if (_frame is not { } frame) return null;
      var copy = frame.Background.Clone(new Rectangle(Point.Empty, frame.Background.Size), PixelFormat.Format32bppPArgb);
      try
      {
        using var g = Graphics.FromImage(copy);
        DrawPane(g, frame);
        return copy;
      }
      catch { copy.Dispose(); throw; }
    }

    private void DrawPane(Graphics g, Frame frame)
    {
      using var tint = new SolidBrush(Color.FromArgb(255 - (int)(_reveal * 1.70f), 26, 27, 38));
      g.FillPath(tint, frame.Pane);
      g.DrawImageUnscaled(frame.Foreground, frame.Bounds.Location);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
      public uint Size;
      public int Width, Height;
      public ushort Planes, Bits;
      public uint Compression, ImageBytes;
      public int HorizontalDensity, VerticalDensity;
      public uint ColorsUsed, ColorsRequired;
    }

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr dc, int mode);

    [DllImport("gdi32.dll")]
    private static extern int StretchDIBits(IntPtr dc, int x, int y, int width, int height,
      int sourceX, int sourceY, int sourceWidth, int sourceHeight, IntPtr data,
      ref BitmapHeader header, uint usage, uint operation);

    // Composite once per frame/reveal, then scale a single opaque surface
    // directly into the WinForms back buffer until the sharp render arrives.
    private void DrawResized(Graphics g, Frame frame)
    {
      if (_resizeImage == null)
      {
        _resizeImage = frame.Background.Clone(new Rectangle(Point.Empty, frame.Background.Size),
          PixelFormat.Format32bppPArgb);
        using var image = Graphics.FromImage(_resizeImage);
        DrawPane(image, frame);
      }
      var bitmap = _resizeImage;
      var bounds = new Rectangle(Point.Empty, bitmap.Size);
      var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
      bool success = false;
      try
      {
        if (data.Stride == bitmap.Width * 4)
        {
          var header = new BitmapHeader
          {
            Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = bitmap.Width,
            Height = -bitmap.Height, Planes = 1, Bits = 32,
          };
          var dc = g.GetHdc();
          try
          {
            int previous = SetStretchBltMode(dc, 3 /* COLORONCOLOR */);
            success = StretchDIBits(dc, 0, 0, Width, Height, 0, 0, bitmap.Width, bitmap.Height,
              data.Scan0, ref header, 0, 0x00CC0020 /* SRCCOPY */) > 0;
            if (previous != 0) SetStretchBltMode(dc, previous);
          }
          finally { g.ReleaseHdc(dc); }
        }
      }
      finally { bitmap.UnlockBits(data); }
      if (!success) g.DrawImage(bitmap, ClientRectangle, bounds, GraphicsUnit.Pixel);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
      var g = e.Graphics;
      var clip = e.ClipRectangle;
      if (_frame is not { } frame || Width < 60 || Height < 60)
      {
        g.Clear(Canvas);
        return;
      }
      if (frame.Background.Size != ClientSize)
      {
        DrawResized(g, frame);
      }
      else
      {
        ClearResizeImage();
        g.DrawImage(frame.Background, clip, clip, GraphicsUnit.Pixel);
        if (clip.IntersectsWith(frame.Bounds)) DrawPane(g, frame);
      }
      float dpi = DeviceDpi / 96f;
      if (Width > 290 * dpi && clip.Top < 42 * dpi)
      {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawLabel(g, frame.View, dpi);
      }
    }

    public void PaintBadge(Graphics g)
    {
      g.SmoothingMode = SmoothingMode.AntiAlias;
      if (_frame != null) DrawLabel(g, _frame.View, DeviceDpi / 96f);
    }

    private static void DrawLabel(Graphics g, SceneView view, float s)
    {
      g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
      using var font = new Font(view.Face, 9 * s * 96 / 72, FontStyle.Regular, GraphicsUnit.Pixel);
      float labelW = g.MeasureString(view.Label, font).Width + 20 * s;
      var labelBox = new RectangleF(15 * s, 14 * s, labelW, 25 * s);
      using var labelShape = Rounded(labelBox, 8 * s);
      using var labelFill = new SolidBrush(Color.FromArgb(125, 13, 17, 50));
      g.FillPath(labelFill, labelShape);
      using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
      g.DrawString(view.Label, font, Brushes.White, labelBox, centered);
    }

    private static void DrawClient(Graphics g, float w, float h, SceneView view)
    {
      using var sidebar = new SolidBrush(Color.FromArgb(81, 11, 14, 33));
      float rail = w * .235f;
      g.FillRectangle(sidebar, 0, 0, rail, h);
      using var ink = new SolidBrush(Color.FromArgb(221, 248, 249, 255));
      using var light = new Pen(ink, 1.35f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
      using var tint = new SolidBrush(Color.FromArgb(50, Color.White));
      using var row = new SolidBrush(Color.FromArgb(24, Color.White));
      using var text = new Font(view.Face, 12f, FontStyle.Regular, GraphicsUnit.Pixel);
      using var heading = new Font(view.Face, 22.5f, FontStyle.Bold, GraphicsUnit.Pixel);
      using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
      g.DrawRectangle(light, 16, 15, 16, 12);
      g.DrawLine(light, 22, 15, 22, 27);
      g.DrawLine(light, w - 93, 21, w - 84, 21);
      g.DrawRectangle(light, w - 61, 16, 9, 9);
      g.DrawLine(light, w - 30, 16, w - 21, 25);
      g.DrawLine(light, w - 30, 25, w - 21, 16);
      using var nav = Rounded(new RectangleF(9, 45, rail - 18, 28), 7);
      g.FillPath(row, nav);
      g.DrawLine(light, 21, 59, 31, 59);
      g.DrawLine(light, 26, 54, 26, 64);
      g.DrawString(view.Chat, text, ink, 39, 50);
      g.DrawEllipse(light, 21, 86, 9, 9);
      g.DrawLine(light, 29, 94, 33, 98);
      g.DrawString(view.Search, text, ink, 39, 83);
      int n = 0;
      foreach (int width in new[] { 83, 66, 91, 57, 73 })
      {
        if (137 + n * 20 > h - 50) break;
        using var placeholder = Rounded(new RectangleF(21, 123 + n++ * 20, width, 5), 2.5f);
        g.FillPath(tint, placeholder);
      }
      g.FillEllipse(tint, 18, h - 34, 19, 19);
      using var profile = Rounded(new RectangleF(46, h - 27, 40, 5), 2.5f);
      g.FillPath(tint, profile);
      g.DrawString(view.Heading, heading, Brushes.White,
        new RectangleF(rail, h * .32f, w - rail, 44), center);
      var composer = new RectangleF(rail + 34, h * .54f, w - rail - 68, 54);
      using var input = Rounded(composer, 19);
      using var bg = new SolidBrush(Color.FromArgb(152, 24, 26, 49));
      using var stroke = new Pen(Color.FromArgb(60, Color.White), 1);
      g.FillPath(bg, input);
      g.DrawPath(stroke, input);
      g.DrawString(view.Message, text, ink, composer.Left + 20, composer.Top + 18);
      float cx = composer.Right - 28, cy = composer.Top + 27;
      g.FillEllipse(ink, cx - 13, cy - 13, 26, 26);
      using var arrow = new Pen(Canvas, 1.6f);
      g.DrawLine(arrow, cx, cy + 5, cx, cy - 5);
      g.DrawLines(arrow, new PointF[] { new(cx - 5, cy), new(cx, cy - 5), new(cx + 5, cy) });
    }
  }
}
