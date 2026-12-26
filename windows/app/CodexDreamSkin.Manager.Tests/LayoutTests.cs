using CodexDreamSkin.Manager;

internal static class LayoutTests
{
  internal static void Run()
  {
    var opening = new DrawerCurve(0, true);
    var closing = new DrawerCurve(1, false);
    Check(opening.Milliseconds == 155 && closing.Milliseconds == 245, "drawer keeps its quick opening and slower close");
    var reverse = new DrawerCurve(opening.Position(65), false);
    Check(reverse.Position(0) == opening.Position(65) && reverse.Milliseconds < closing.Milliseconds,
      "a reversal starts at the current position and shortens the return");
    foreach (var slide in new[] { opening, closing, reverse, new DrawerCurve(.98f, true), new DrawerCurve(.01f, false) })
    {
      Check(slide.Milliseconds >= 55 && slide.Position(-5) == slide.From &&
        Math.Abs(slide.Position(slide.Milliseconds + 50) - (slide.Open ? 1 : 0)) < .00001f, "bounded drawer timeline");
      foreach (var (closed, open) in new[] { (2134f, 1470f), (0f, 712f), (1f, .61f), (0f, 0f) })
      {
        var (start, end, quadratic, cubic) = slide.Coefficients(closed, open);
        Check(end == (slide.Open ? open : closed), "native curve ends at the real control position");
        float previous = slide.From;
        for (int i = 0; i <= 100; i++)
        {
          float t = slide.Seconds * i / 100;
          float progress = slide.Position(slide.Milliseconds * i / 100d);
          float native = start + t * t * (quadratic + cubic * t);
          Check(slide.Open ? progress >= previous : progress <= previous, "no backwards frames");
          Check(Math.Abs(native - (closed + progress * (open - closed))) < .001f,
            "native offset and scale curves follow the same path as a reversal");
          previous = progress;
        }
      }
    }

    // Screenshot: 175% scaling, 1113 pixels before the native scroll bar.
    var screenshot = ManagerLayout.ArrangeWallpapers(1113, 959, 20, 168, 30);
    Check(screenshot.Columns == 2 && screenshot.CardBounds(0).Top == screenshot.CardBounds(1).Top,
      "both cards fit in the screenshot's first row");
    Check(screenshot.CardBounds(1).Right == 1113 - 30 - 7,
      "the two cards fill the usable width");

    foreach (var dpi in new[] { 96, 144, 168, 192 })
    {
      int Px(int value) => (int)Math.Round(value * dpi / 96d);
      var scrollbar = Px(17);
      var width = Px(434) + Px(4);
      var height = Px(250);
      var fittingPair = ManagerLayout.ArrangeWallpapers(width, height, 2, dpi, scrollbar);
      Check(fittingPair.Columns == 2 && fittingPair.ContentHeight <= height,
        $"two cards fit without scroll at {dpi} DPI");
      var overflowing = ManagerLayout.ArrangeWallpapers(width, height, 8, dpi, scrollbar);
      Check(overflowing.Columns == 1 && overflowing.ContentHeight > height,
        $"the exact two-column threshold accounts for the scroll bar at {dpi} DPI");
      var expanded = ManagerLayout.ArrangeWallpapers(Px(950), height, 20, dpi, scrollbar);
      Check(expanded.Columns == 4, $"wide layouts fit four columns at {dpi} DPI");
      for (var column = 1; column < expanded.Columns; column++)
      {
        Check(expanded.CardBounds(column).Left - expanded.CardBounds(column - 1).Right == expanded.Gap,
          $"each gap is applied once at {dpi} DPI");
      }
      Check(expanded.CardBounds(3).Right == Px(950) - Px(4) - scrollbar,
        $"the last column reaches the edge at {dpi} DPI");
      Check(expanded.CardBounds(19).Bottom + Px(12) == expanded.ContentHeight,
        $"the bottom row remains inside the scroll range at {dpi} DPI");

      var narrow = ManagerLayout.ArrangeWallpapers(Px(175), height, 20, dpi, scrollbar);
      Check(narrow.Columns == 1 && narrow.CardBounds(0).Right == Px(175) - Px(4) - scrollbar,
        $"the single column shrinks to the viewport at {dpi} DPI");
      Check(ManagerLayout.ArrangeWallpapers(width, height, 0, dpi, scrollbar).ContentHeight == 0,
        $"empty search results do not scroll at {dpi} DPI");

      var (sidebar, preview) = ManagerLayout.SidePaneWidths(Px(1800), dpi);
      Check(sidebar == Px(224) && preview == Px(352),
        $"side panes stop taking width from the library at {dpi} DPI");
      Check(ManagerLayout.UsesCompactPanes(Px(820) - 1, dpi) &&
        !ManagerLayout.UsesCompactPanes(Px(820), dpi), $"compact pane breakpoint at {dpi} DPI");
      var wideTarget = new Size(1920, 1080);
      var lowPreview = ManagerLayout.PreviewBounds(new Size(Px(320), Px(300)), dpi, wideTarget);
      var tallPreview = ManagerLayout.PreviewBounds(new Size(Px(320), Px(660)), dpi, wideTarget);
      Check(lowPreview.Height == Px(120) && tallPreview.Size == new Size(Px(320), Px(180)),
        $"limited height scales the wide preview without stretching at {dpi} DPI");
      var portraitPreview = ManagerLayout.PreviewBounds(new Size(Px(320), Px(660)), dpi, new Size(4, 5));
      Check(Math.Abs(portraitPreview.Width / (double)portraitPreview.Height - 0.8) < 0.004 &&
        Math.Abs(portraitPreview.Left - (Px(320) - portraitPreview.Right)) <= 1,
        $"the preview centers a portrait Codex viewport at {dpi} DPI");
      var designPreview = ManagerLayout.PreviewBounds(
        new Size(Px(800), Px(660)), dpi, new Size(4, 5), design: true);
      Check(designPreview.Height > portraitPreview.Height &&
        Math.Abs(designPreview.Width / (double)designPreview.Height - 0.8) < 0.004,
        $"the expanded design canvas gives the same target ratio more space at {dpi} DPI");
    }

    var compactScreen = new Size(1366, 720);
    var (compactMinimum, compactInitial) = ManagerLayout.WindowSizes(compactScreen, 168);
    Check(compactInitial == new Size(1202, 720) && compactMinimum == new Size(875, compactScreen.Height) &&
      ManagerLayout.UsesCompactPanes(compactInitial.Width, 168), "a 175% laptop work area opens in compact mode");
    var (desktopMinimum, desktopInitial) = ManagerLayout.WindowSizes(new Size(1920, 1032), 192);
    Check(desktopMinimum == new Size(1000, 840) && desktopInitial == new Size(1689, 908),
      "a 200% work area bounds the initial window with space on all sides");
    CheckWindowPlacement();
    CheckSliderGestures();

    var viewport = new SizeF(400, 200);
    var portrait = new SizeF(300, 600);
    Check(ManagerLayout.PreviewMediaBounds(viewport, portrait, false, 1, 0.5, 0.5) ==
      new RectangleF(0, -300, 400, 800), "cover fills the viewport and centers the cropped portrait");
    Check(ManagerLayout.PreviewMediaBounds(viewport, portrait, false, 2, 1, 0) ==
      new RectangleF(-400, 0, 800, 1600), "zoom compounds cover and preserves edge alignment");
    Check(ManagerLayout.PreviewMediaBounds(viewport, portrait, true, 3, 0, 1) ==
      new RectangleF(150, 0, 100, 200), "contain always centers the whole unzoomed image");
    Check(ManagerLayout.DragPreviewPosition(0.5, 150, 600) == 0.25 &&
      ManagerLayout.DragPreviewPosition(0.5, 999, 600) == 0 &&
      ManagerLayout.DragPreviewPosition(0.5, -999, 600) == 1 &&
      ManagerLayout.DragPreviewPosition(0.5, 150, 0) == 0.5,
      "dragging tracks the visible image, clamps both limits and preserves a fitted axis");
    Console.WriteLine("Manager layout checks passed.");
  }

  private static void CheckSliderGestures()
  {
    foreach (var scale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f })
    {
      int Px(int n) => (int)Math.Round(n * scale);
      var drag = new SliderDrag(Px(118), 50, false);
      int Move(int x, int value, bool fine = false) => drag.Move(Px(x), value, fine, Px(12), Px(224));
      Check(Move(118, 50) == 50 && Move(138, 50) == 60, "grabbing 6px off center preserves the thumb offset");
      Check(Move(188, 60, true) == 65, "Shift divides pointer gain by five");
      Check(Move(188, 65) == 65 && Move(168, 65) == 55, "releasing Shift re-anchors at the fine adjustment");
      Check(Move(-10, 55) == 0 && Move(250, 0) == 100, "pointer capture reaches both ends outside the track");
      var precision = new SliderDrag(Px(12), 0, true);
      Check(precision.Move(Px(212), 0, true, Px(12), Px(224)) == 20, "fine dragging to the end does not snap to 100");
    }
    Console.WriteLine("PASS slider grab, endpoints, precision, mode changes at six DPIs");
  }

  private static void CheckWindowPlacement()
  {
    Check(ManagerLayout.CenteredBounds(new Rectangle(0, 48, 1920, 1032), 96) == new Rectangle(400, 204, 1120, 720),
      "the window centers below a top taskbar");
    Check(ManagerLayout.CenteredBounds(new Rectangle(-1872, -120, 1872, 1080), 120) == new Rectangle(-1636, -30, 1400, 900),
      "the left monitor's taskbar and negative desktop origin are preserved at 125%");
    foreach (var dpi in new[] { 96, 120, 144, 168, 192, 216, 240 })
    {
      int Px(int value) => (int)Math.Round(value * dpi / 96d);
      var wide = new Rectangle(1920, -2160, 3840, 2112);
      var preferred = ManagerLayout.CenteredBounds(wide, dpi);
      Check(preferred.Size == new Size(Px(1120), Px(720)), $"logical opening size scales once at {dpi} DPI");
      var small = new Rectangle(-420, 100, 413, 379);
      Check(ManagerLayout.CenteredBounds(small, dpi) == small, $"a work area smaller than the minimum fits at {dpi} DPI");

      foreach (var area in new[] { wide, small, new Rectangle(-1367, -721, 1367, 721),
        new Rectangle(48, 0, 1872, 1080), new Rectangle(2560, 53, 1149, 1891) })
      {
        var (minimum, initial) = ManagerLayout.WindowSizes(area.Size, dpi);
        var bounds = ManagerLayout.CenteredBounds(area, dpi);
        Check(minimum == new Size(Math.Min(area.Width, Px(500)), Math.Min(area.Height, Px(420))) &&
          initial == bounds.Size && initial.Width >= minimum.Width && initial.Height >= minimum.Height &&
          area.Contains(bounds), $"opening bounds respect the minimum and selected work area {area} at {dpi} DPI");
        var left = bounds.Left - area.Left;
        var top = bounds.Top - area.Top;
        Check(Math.Abs(left - (area.Right - bounds.Right)) <= 1 && Math.Abs(top - (area.Bottom - bounds.Bottom)) <= 1,
          $"opposite margins differ by at most one pixel on {area} at {dpi} DPI");
        Check((initial.Width == minimum.Width || left >= area.Width * 6 / 100) &&
          (initial.Height == minimum.Height || top >= area.Height * 6 / 100),
          $"opening margins remain clear when space permits on {area} at {dpi} DPI");
      }
    }
  }

  private static void Check(bool condition, string assertion)
  {
    if (!condition)
    {
      throw new InvalidOperationException(assertion);
    }
  }
}
