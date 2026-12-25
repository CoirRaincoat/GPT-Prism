namespace CodexDreamSkin.Manager;

internal static class ManagerLayout
{
  internal static (Size Minimum, Size Initial) WindowSizes(Size workArea, int dpi)
  {
    var minimum = new Size(Math.Min(workArea.Width, Scale(500, dpi)), Math.Min(workArea.Height, Scale(420, dpi)));
    // Leave 6% on each side where the minimum window size permits.
    int Fit(int available, int preferred, int min) =>
      Math.Max(min, Math.Min(Scale(preferred, dpi), (int)(available * 88L / 100)));
    return (minimum, new Size(Fit(workArea.Width, 1120, minimum.Width), Fit(workArea.Height, 720, minimum.Height)));
  }

  internal static Rectangle CenteredBounds(Rectangle workArea, int dpi)
  {
    // WorkingArea already includes the monitor's physical desktop offset.
    var size = WindowSizes(workArea.Size, dpi).Initial;
    return new Rectangle(
      workArea.Left + (workArea.Width - size.Width) / 2,
      workArea.Top + (workArea.Height - size.Height) / 2,
      size.Width, size.Height);
  }

  internal static bool UsesCompactPanes(int width, int dpi) => width < Scale(820, dpi);

  internal static (int Sidebar, int Preview) SidePaneWidths(int width, int dpi)
  {
    return (
      Math.Clamp(width * 18 / 100, Scale(176, dpi), Scale(224, dpi)),
      Math.Clamp(width * 28 / 100, Scale(248, dpi), Scale(352, dpi)));
  }

  internal static Rectangle PreviewBounds(Size available, int dpi, Size target, bool design = false)
  {
    if (available.Width <= 0 || available.Height <= 0 || target.Width <= 0 || target.Height <= 0)
    {
      return Rectangle.Empty;
    }
    var heightLimit = Math.Max(Scale(90, dpi), available.Height * (design ? 3 : 2) / 5);
    var scale = Math.Min(available.Width / (double)target.Width, heightLimit / (double)target.Height);
    var width = Math.Max(1, (int)Math.Round(target.Width * scale));
    var height = Math.Max(1, (int)Math.Round(target.Height * scale));
    return new Rectangle((available.Width - width) / 2, 0, width, height);
  }

  internal static RectangleF PreviewMediaBounds(
    SizeF viewport, SizeF media, bool contain, double zoom, double x, double y)
  {
    if (viewport.Width <= 0 || viewport.Height <= 0 || media.Width <= 0 || media.Height <= 0)
    {
      return RectangleF.Empty;
    }
    var widthScale = viewport.Width / (double)media.Width;
    var heightScale = viewport.Height / (double)media.Height;
    var scale = contain ? Math.Min(widthScale, heightScale) : Math.Max(widthScale, heightScale) * zoom;
    var width = (float)(media.Width * scale);
    var height = (float)(media.Height * scale);
    return new RectangleF(
      (float)((viewport.Width - width) * (contain ? 0.5 : x)),
      (float)((viewport.Height - height) * (contain ? 0.5 : y)),
      width,
      height);
  }

  internal static double DragPreviewPosition(double origin, double offset, double overflow) =>
    overflow > 0.001 ? Math.Clamp(origin - offset / overflow, 0, 1) : origin;

  internal static WallpaperGrid ArrangeWallpapers(int width, int height, int count, int dpi, int scrollbarWidth)
  {
    var gap = Scale(14, dpi);
    var top = Scale(6, dpi);
    var bottom = Scale(12, dpi);
    var cardHeight = Scale(190, dpi);
    var minimumWidth = Scale(210, dpi);
    var innerWidth = Math.Max(0, width - Scale(4, dpi));
    var columns = ColumnsFor(innerWidth);

    // A vertical scrollbar can push the last column onto a new row.
    // Decide whether it is needed before placing cards.
    if (ContentHeight(columns) > height)
    {
      innerWidth = Math.Max(0, innerWidth - scrollbarWidth);
      columns = ColumnsFor(innerWidth);
    }
    return new WallpaperGrid(innerWidth, columns, cardHeight, gap, top, ContentHeight(columns));

    int ColumnsFor(int availableWidth) => Math.Max(1, (availableWidth + gap) / (minimumWidth + gap));

    int ContentHeight(int columnCount)
    {
      var rows = (count + columnCount - 1) / columnCount;
      return rows == 0 ? 0 : top + bottom + rows * cardHeight + (rows - 1) * gap;
    }
  }

  private static int Scale(int value, int dpi) => (int)Math.Round(value * dpi / 96d);
}

// The compositor and a mid-slide reversal must agree on the same smoothstep
// position, even if WinForms has not had a chance to process another message.
internal readonly record struct DrawerCurve(float From, bool Open)
{
  internal static int Duration(bool open) => open ? 155 : 245;
  internal int Milliseconds => Math.Max(55, (int)MathF.Round(Duration(Open) * Math.Abs((Open ? 1 : 0) - From)));
  internal float Seconds => Milliseconds / 1000f;

  internal float Position(double elapsedMs)
  {
    float t = Math.Clamp((float)elapsedMs / Milliseconds, 0, 1);
    return From + ((Open ? 1 : 0) - From) * (t * t * (3 - 2 * t));
  }

  internal (float Start, float End, float Quadratic, float Cubic) Coefficients(float closed, float expanded)
  {
    float start = closed + (expanded - closed) * From;
    float end = Open ? expanded : closed;
    float seconds = Seconds;
    float slope = (end - start) / (seconds * seconds);
    return (start, end, 3 * slope, -2 * slope / seconds);
  }
}

// Pointer movement is relative to the point grabbed. Re-anchor on every
// precision-mode change so releasing Shift cannot undo the fine adjustment.
internal sealed class SliderDrag(int x, float value, bool fine)
{
  private int _anchorX = x, _lastX = x;
  private float _anchorValue = value;
  private bool _fine = fine;

  public int Move(int x, int current, bool fine, float inset, int width)
  {
    if (x == _lastX) return current;
    if (_fine != fine)
    {
      _anchorX = _lastX;
      _anchorValue = current;
      _fine = fine;
    }
    _lastX = x;
    if (!fine && (x <= inset || x >= width - inset)) return x <= inset ? 0 : 100;
    float scale = (fine ? 20f : 100f) / Math.Max(1, width - 2 * inset);
    return Math.Clamp((int)MathF.Round(_anchorValue + (x - _anchorX) * scale), 0, 100);
  }
}

internal readonly record struct WallpaperGrid(int Width, int Columns, int CardHeight, int Gap, int Top, int ContentHeight)
{
  internal Rectangle CardBounds(int index)
  {
    var column = index % Columns;
    var row = index / Columns;
    var totalCardWidth = Width - Gap * (Columns - 1);
    var left = totalCardWidth * column / Columns;
    var right = totalCardWidth * (column + 1) / Columns;
    return new Rectangle(left + Gap * column, Top + (CardHeight + Gap) * row, right - left, CardHeight);
  }
}
