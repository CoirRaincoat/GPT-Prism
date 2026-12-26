using System.Drawing;
using System.Text.Json;

namespace CodexDreamSkin.Manager;

internal static class SceneStreamResolution
{
  private const int LongEdge = 1280;
  private const int ShortEdge = 720;
  private const string DefaultResolution = "1280x720";
  private const int MaxEntries = 4096;
  private const int MaxEntryNameBytes = 1024;
  private const int MaxSceneJsonBytes = 4 * 1024 * 1024;

  internal static (int Width, int Height)? CanvasForPackage(string packagePath)
  {
    try
    {
      using var package = File.OpenRead(packagePath);
      return ReadCanvas(package);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
    {
      return null;
    }
  }

  // A projection describes the scene's coordinates, not the pixel count of
  // a raster image. Ask Wallpaper Engine to render at display resolution
  // directly. Fit the cover crop on the largest connected display so moving
  // the client to another monitor does not require restarting a live stream.
  internal static IEnumerable<Size> StreamSizes((int Width, int Height)? canvas, IEnumerable<Size> displays)
  {
    var (width, height) = canvas ?? (16, 9);
    // Even the smallest tier must have room for at least one macroblock.
    if (Math.Min(width, height) <= 0 || Math.Max(width, height) > (long)Math.Min(width, height) * LongEdge / 16)
      (width, height) = (16, 9);
    var longer = Math.Max(width, height);
    var shorter = Math.Min(width, height);
    double demand = 0;
    foreach (var display in displays)
    {
      if (display.Width <= 0 || display.Height <= 0) continue;
      demand = Math.Max(demand, Math.Max((double)display.Width / width, (double)display.Height / height));
    }
    var previous = Size.Empty;
    foreach (var limit in new[] { 2560, 1920, LongEdge })
    {
      var scale = Math.Min((double)limit / longer, (double)(limit * 9 / 16) / shorter);
      if (demand > 0) scale = Math.Min(demand, scale);
      else if (limit != LongEdge) continue;
      // Round to the nearest even pixel for NV12. Avoid repeated negotiation
      // when a display already fits a lower tier.
      var size = new Size(Math.Max(16, 2 * (int)Math.Round(width * scale / 2)),
        Math.Max(16, 2 * (int)Math.Round(height * scale / 2)));
      if (size == previous) continue;
      previous = size;
      yield return size;
    }
  }

  // Keep the external SceneViewer and framing preview on their original
  // size contract. The built-in player needs the unrounded projection above.
  public static string ForPackage(string packagePath)
  {
    if (CanvasForPackage(packagePath) is not { } canvas || (long)canvas.Width * 9 == (long)canvas.Height * 16)
    {
      return DefaultResolution;
    }

    var portrait = canvas.Height > canvas.Width;
    var maxWidth = portrait ? ShortEdge : LongEdge;
    var maxHeight = portrait ? LongEdge : ShortEdge;
    var scale = Math.Min(1d, Math.Min((double)maxWidth / canvas.Width, (double)maxHeight / canvas.Height));

    // The H.264 encoder requires even dimensions; round to the nearest even pixel.
    var width = Math.Max(2, 2 * (int)Math.Round(canvas.Width * scale / 2));
    var height = Math.Max(2, 2 * (int)Math.Round(canvas.Height * scale / 2));
    return FormattableString.Invariant($"{width}x{height}");
  }

  private static (int Width, int Height)? ReadCanvas(Stream package)
  {
    // The Workshop package index locates the root scene.json. Only read that
    // entry's metadata; the sidecar still owns loading and rendering the scene.
    using var reader = new BinaryReader(package);
    Span<byte> version = stackalloc byte[8];
    if (reader.ReadInt32() != version.Length)
    {
      return null;
    }
    package.ReadExactly(version);
    if (!version[..4].SequenceEqual("PKGV"u8) || version[4..].IndexOfAnyExceptInRange((byte)'0', (byte)'9') >= 0)
    {
      return null;
    }

    var entryCount = reader.ReadInt32();
    if (entryCount is < 1 or > MaxEntries)
    {
      return null;
    }
    Span<byte> name = stackalloc byte[MaxEntryNameBytes];
    uint? sceneOffset = null;
    uint sceneLength = 0;
    for (var entry = 0; entry < entryCount; entry++)
    {
      var nameLength = reader.ReadInt32();
      if (nameLength is < 1 or > MaxEntryNameBytes)
      {
        return null;
      }
      var entryName = name[..nameLength];
      package.ReadExactly(entryName);
      var offset = reader.ReadUInt32();
      var length = reader.ReadUInt32();
      if (entryName.SequenceEqual("scene.json"u8))
      {
        if (sceneOffset.HasValue || length is < 1 or > MaxSceneJsonBytes)
        {
          return null;
        }
        sceneOffset = offset;
        sceneLength = length;
      }
    }

    var payloadLength = package.Length - package.Position;
    if (!sceneOffset.HasValue || (long)sceneOffset.Value + sceneLength > payloadLength)
    {
      return null;
    }
    package.Seek(sceneOffset.Value, SeekOrigin.Current);
    var sceneJson = new byte[sceneLength];
    package.ReadExactly(sceneJson);
    using var scene = JsonDocument.Parse(sceneJson);
    var root = scene.RootElement;
    if (root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("general", out var general) && general.ValueKind == JsonValueKind.Object &&
        general.TryGetProperty("orthogonalprojection", out var projection) && projection.ValueKind == JsonValueKind.Object &&
        projection.TryGetProperty("width", out var widthValue) && widthValue.ValueKind == JsonValueKind.Number &&
        projection.TryGetProperty("height", out var heightValue) && heightValue.ValueKind == JsonValueKind.Number &&
        widthValue.TryGetInt32(out var width) && width > 0 &&
        heightValue.TryGetInt32(out var height) && height > 0)
    {
      return (width, height);
    }
    return null;
  }
}
