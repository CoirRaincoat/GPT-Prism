using System.Text.Json;

namespace CodexDreamSkin.Manager;

// Independent from the upstream theme store, including its paused marker.
internal sealed class GlassPreferences
{
  internal const int DefaultTransparency = 75;
  internal const string FileName = "native-glass.json";
  private const int MaxBytes = 1024;
  private static readonly object SaveGate = new();
  private readonly string _directory;
  private readonly string _path;
  private byte[]? _original;
  private readonly bool _invalid;

  public int InitialTransparency { get; } = DefaultTransparency;

  public GlassPreferences(RuntimeProvisioner runtime)
  {
    // RuntimeRoot is <Prism root>/manager-runtime/<version>. A self-test
    // runtime uses its own temporary root instead of LocalAppData.
    _directory = Directory.GetParent(runtime.RuntimeRoot)!.Parent!.FullName;
    _path = Path.Combine(_directory, FileName);
    try
    {
      _original = Read();
      if (_original == null) return;
      using var document = JsonDocument.Parse(_original, new JsonDocumentOptions { MaxDepth = 1 });
      var root = document.RootElement;
      if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
          !root.TryGetProperty("schemaVersion", out var schema) || schema.GetRawText() != "1" ||
          !root.TryGetProperty("transparency", out var value) || value.ValueKind != JsonValueKind.Number ||
          !value.TryGetInt32(out var percent) || percent is < 0 or > 100 ||
          value.GetRawText() != percent.ToString(System.Globalization.CultureInfo.InvariantCulture))
        throw new InvalidDataException();
      InitialTransparency = percent;
    }
    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
    {
      // A damaged or redirected preference must neither block startup nor
      // become permission to replace that file with a default.
      _invalid = true;
    }
  }

  public void Save(int percent)
  {
    if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent));
    try
    {
      lock (SaveGate)
      {
        if (_invalid) throw new InvalidDataException();
        CheckPath(_path);
        Directory.CreateDirectory(_directory);
        var temporary = Path.Combine(_directory, $"{FileName}.{Guid.NewGuid():N}.tmp");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, transparency = percent });
        var created = false;
        try
        {
          CheckPath(temporary);
          using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 4096, FileOptions.WriteThrough))
          {
            created = true;
            stream.Write(bytes);
            stream.Flush(true);
          }
          // Do not discard another writer's edits since this manager loaded.
          var current = Read();
          if (_original == null ? current != null : current == null || !_original.AsSpan().SequenceEqual(current))
            throw new InvalidDataException();
          CheckPath(temporary);
          CheckPath(_path);
          File.Move(temporary, _path, overwrite: current != null);
          created = false;
          _original = bytes;
        }
        finally
        {
          if (created)
          {
            CheckPath(temporary);
            File.Delete(temporary);
          }
        }
      }
    }
    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
    {
      throw new InvalidOperationException(ManagerLanguage.Text(
        "无法安全保存毛玻璃透明度。请检查配置文件是否已更改、损坏或被占用。",
        "Cannot safely save Native Glass transparency. Check for changed, damaged or locked settings."));
    }
  }

  private byte[]? Read()
  {
    CheckPath(_path);
    try
    {
      using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
      var length = stream.Length;
      if (length is < 1 or > MaxBytes) throw new InvalidDataException();
      var bytes = new byte[(int)length];
      stream.ReadExactly(bytes);
      if (stream.ReadByte() != -1) throw new InvalidDataException();
      return bytes;
    }
    catch (FileNotFoundException) { return null; }
    catch (DirectoryNotFoundException) { return null; }
  }

  private static void CheckPath(string path)
  {
    if (Path.GetDirectoryName(path) is { } parent) CheckPath(parent);
    try
    {
      if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        throw new InvalidDataException();
    }
    catch (FileNotFoundException) { }
    catch (DirectoryNotFoundException) { }
  }
}
