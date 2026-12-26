using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexDreamSkin.Manager;

// One writer on a worker thread. The in-box synchronous Microsoft H.264
// encoder takes NV12; the browser receives a silent, baseline AVC track.
// No filesystem, command-line tools, audio capture or third-party codecs.
internal sealed class SceneMp4Encoder : IDisposable
{
  private readonly int _width, _height, _fps;
  private readonly Action<byte[]> _onInit, _onFragment;
  private readonly byte[] _row, _nv12;
  private nint _encoder;
  private int _maxEncodedBytes;
  private long _frames;
  private bool _started;

  public SceneMp4Encoder(int width, int height, int fps, Action<byte[]> onInit, Action<byte[]> onFragment)
  {
    if (width is < 16 or > 2560 || height is < 16 or > 2560 ||
        (width | height) % 2 != 0 || width * height > 2560 * 1440 || fps is < 1 or > 60)
      throw new ArgumentOutOfRangeException(nameof(width));
    _width = width;
    _height = height;
    _fps = fps;
    _onInit = onInit ?? throw new ArgumentNullException(nameof(onInit));
    _onFragment = onFragment ?? throw new ArgumentNullException(nameof(onFragment));
    _row = new byte[width * 8];
    _nv12 = new byte[width * height * 3 / 2];

    Check(MFStartup(0x20070, 0));
    _started = true;
    try
    {
      Check(CoCreateInstance(new Guid("6ca50344-051a-4ded-9779-a43305165e35"), 0, 1,
        new Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), out _encoder));
      // The low latency option must precede negotiation; setting it later
      // makes the encoder buffer an entire additional GOP.
      ConfigureCodec();
      SetTypes();
      Check(Method<GetInfo>(_encoder, 7)(_encoder, 0, out var info));
      if ((info.Flags & 0x100) != 0 || info.Size is < 0 or > (8 << 20))
        throw new InvalidOperationException("Unsupported H.264 output buffer.");
      _maxEncodedBytes = Math.Max(info.Size, 256 << 10);
      Message(0x10000000); // MFT_MESSAGE_NOTIFY_BEGIN_STREAMING
      Message(0x10000003); // MFT_MESSAGE_NOTIFY_START_OF_STREAM
    }
    catch
    {
      Dispose();
      throw;
    }
  }

  // Target a quarter bit per pixel per frame for this local-only stream.
  // Keep the encoder's default automatic AVC level selection for each size.
  internal static int BitRate(int width, int height, int fps) =>
    Math.Clamp(width * height * fps / 4, 300_000, 16_000_000);

  public Size FrameSize => new(_width, _height);

  private void SetTypes()
  {
    // H.264 requires output type negotiation before the input is set.
    foreach (var output in new[] { true, false })
    {
      Check(MFCreateMediaType(out var type));
      try
      {
        var guid = Method<SetGuid>(type, 24);
        var number = Method<SetUInt>(type, 21);
        var pair = Method<SetPair>(type, 22);
        Check(guid(type, new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
          new Guid("73646976-0000-0010-8000-00aa00389b71"))); // Video
        Check(guid(type, new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
          new Guid(output ? "34363248-0000-0010-8000-00aa00389b71" : "3231564e-0000-0010-8000-00aa00389b71")));
        Check(pair(type, new Guid("1652c33d-d6b2-4012-b834-72030849a37d"), ((long)_width << 32) | (uint)_height));
        Check(pair(type, new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), ((long)_fps << 32) | 1));
        Check(pair(type, new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), (1L << 32) | 1));
        Check(number(type, new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), 2)); // progressive
        if (output)
        {
          Check(number(type, new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),
            BitRate(_width, _height, _fps)));
          Check(number(type, new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036"), 66)); // baseline, no B frames
        }
        Check(Method<SetMediaType>(_encoder, output ? 16 : 15)(_encoder, 0, type, 0));
      }
      finally { Marshal.Release(type); }
    }
  }

  private void ConfigureCodec()
  {
    var iid = new Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    Check(Marshal.QueryInterface(_encoder, ref iid, out var codec));
    try
    {
      var set = Method<SetOption>(codec, 9); // ICodecAPI::SetValue
      Check(set(codec, new Guid("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
        new Variant { Type = 19, Value = _fps })); // AVEncMPVGOPSize, VT_UI4
      Check(set(codec, new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee"),
        new Variant { Type = 11, Value = 0xffff })); // AVLowLatencyMode, VT_BOOL
      _ = set(codec, new Guid("98332df8-03cd-476b-89fa-3f9e442dec9f"),
        new Variant { Type = 19, Value = 20 }); // AVEncCommonQualityVsSpeed
    }
    finally { Marshal.Release(codec); }
  }

  public void Write(Bitmap frame)
  {
    ObjectDisposedException.ThrowIf(!_started, this);
    if (frame.Width != _width || frame.Height != _height || frame.PixelFormat != PixelFormat.Format32bppArgb)
      throw new ArgumentException("Expected a matching 32-bit ARGB scene frame.", nameof(frame));
    ConvertFrame(frame);
    var sample = NewSample(_nv12.Length, _nv12);
    try
    {
      var start = _frames * TimeSpan.TicksPerSecond / _fps;
      var end = (_frames + 1) * TimeSpan.TicksPerSecond / _fps;
      Check(Method<SetTime>(sample, 36)(sample, start));
      Check(Method<SetTime>(sample, 38)(sample, end - start));
      Check(Method<Input>(_encoder, 24)(_encoder, 0, sample, 0));
      _frames++;
    }
    finally { Marshal.Release(sample); }
    // The synchronous encoder emits at most one picture per input. Keep a
    // fixed upper bound even if a driver returns unexpected output.
    for (int pending = 0; pending < 128; pending++)
      if (!TryRead()) return;
    throw new InvalidDataException("Excessive H.264 output.");
  }

  private void ConvertFrame(Bitmap frame)
  {
    // Limited-range BT.601, 2x2 chroma subsampling. Read two rows at a time
    // so the conversion also handles a negative source stride.
    var data = frame.LockBits(new Rectangle(0, 0, _width, _height), ImageLockMode.ReadOnly, frame.PixelFormat);
    try
    {
      int uv = _width * _height, stride = _width * 4;
      for (int y = 0; y < _height; y += 2)
      {
        Marshal.Copy(data.Scan0 + y * data.Stride, _row, 0, stride);
        Marshal.Copy(data.Scan0 + (y + 1) * data.Stride, _row, stride, stride);
        int target = y * _width;
        for (int x = 0; x < _width; x += 2)
        {
          int b = 0, g = 0, r = 0;
          for (int i = 0; i < 4; ++i)
          {
            int delta = (i & 1) + (i >> 1) * _width;
            int src = (x + delta) * 4;
            var blue = _row[src];
            var green = _row[src + 1];
            var red = _row[src + 2];
            _nv12[target + x + delta] = (byte)(16 + ((66 * red + 129 * green + 25 * blue + 128) >> 8));
            b += blue;
            g += green;
            r += red;
          }
          _nv12[uv++] = (byte)(128 + ((-38 * r - 74 * g + 112 * b + 512) >> 10));
          _nv12[uv++] = (byte)(128 + ((112 * r - 94 * g - 18 * b + 512) >> 10));
        }
      }
    }
    finally { frame.UnlockBits(data); }
  }

  private static nint NewSample(int size, byte[]? pixels = null)
  {
    Check(MFCreateSample(out var sample));
    try
    {
      Check(MFCreateMemoryBuffer(size, out var buffer));
      try
      {
        if (pixels != null)
        {
          Check(Method<Lock>(buffer, 3)(buffer, out var pointer, out _, out _));
          try { Marshal.Copy(pixels, 0, pointer, size); }
          finally { Check(Method<Unlock>(buffer, 4)(buffer)); }
          Check(Method<SetLength>(buffer, 6)(buffer, size));
        }
        Check(Method<AddBuffer>(sample, 42)(sample, buffer));
        return sample;
      }
      finally { Marshal.Release(buffer); }
    }
    catch { Marshal.Release(sample); throw; }
  }

  private bool TryRead()
  {
    var sample = NewSample(_maxEncodedBytes);
    var output = new OutputData { Sample = sample };
    try
    {
      var hr = Method<Output>(_encoder, 25)(_encoder, 0, 1, ref output, out _);
      if (hr == unchecked((int)0xc00d6d72)) return false; // MF_E_TRANSFORM_NEED_MORE_INPUT
      Check(hr);
      Check(Method<GetBuffer>(sample, 41)(sample, out var buffer));
      byte[] bytes;
      try
      {
        Check(Method<Lock>(buffer, 3)(buffer, out var ptr, out var capacity, out var length));
        try
        {
          if (length <= 0 || length > capacity || length > _maxEncodedBytes)
            throw new InvalidDataException("Invalid H.264 access unit size.");
          bytes = new byte[length];
          Marshal.Copy(ptr, bytes, 0, length);
        }
        finally { Check(Method<Unlock>(buffer, 4)(buffer)); }
      }
      finally { Marshal.Release(buffer); }
      AddFrame(bytes);
      return true;
    }
    finally
    {
      if (output.Events != 0) Marshal.Release(output.Events);
      Marshal.Release(sample);
    }
  }

  public void Dispose()
  {
    if (!_started) return;
    _started = false;
    _samples.Clear();
    if (_encoder != 0)
    {
      Marshal.Release(_encoder);
      _encoder = 0;
    }
    MFShutdown();
  }

  // Native IMFTransform / IMFAttributes / IMFSample / IMFMediaBuffer slots,
  // using the order in the Windows SDK headers mftransform.h and mfobjects.h.
  private void Message(int code) => Check(Method<SendMessage>(_encoder, 23)(_encoder, code, 0));
  private static T Method<T>(nint obj, int slot) where T : Delegate =>
    Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));
  private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr, -1);

  [StructLayout(LayoutKind.Sequential)]
  private struct StreamInfo { public int Flags, Size, Alignment; }
  [StructLayout(LayoutKind.Sequential)]
  private struct OutputData { public int Stream; public nint Sample; public int Status; public nint Events; }
  [StructLayout(LayoutKind.Explicit, Size = 24)]
  private struct Variant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public int Value; }
  private delegate int GetInfo(nint self, int stream, out StreamInfo info);
  private delegate int SetMediaType(nint self, int stream, nint type, int flags);
  private delegate int SetOption(nint self, in Guid key, in Variant value);
  private delegate int SetGuid(nint self, in Guid key, in Guid value);
  private delegate int SetUInt(nint self, in Guid key, int value);
  private delegate int SetPair(nint self, in Guid key, long value);
  private delegate int SendMessage(nint self, int code, nint value);
  private delegate int Input(nint self, int stream, nint sample, int flags);
  private delegate int Output(nint self, int flags, int count, ref OutputData data, out int status);
  private delegate int GetBuffer(nint self, out nint buffer);
  private delegate int Lock(nint self, out nint bytes, out int capacity, out int length);
  private delegate int Unlock(nint self);
  private delegate int SetLength(nint self, int length);
  private delegate int AddBuffer(nint self, nint buffer);
  private delegate int SetTime(nint self, long ticks);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid clsid, nint outer, int context, in Guid iid, out nint obj);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [DllImport("mfplat.dll")] private static extern int MFShutdown();
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [DllImport("mfplat.dll")] private static extern int MFCreateSample(out nint sample);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(int size, out nint buffer);

  // Translate Annex B into AVCC. Baseline has no B frames, so decode time
  // equals presentation time. Retain one independently decodable GOP at most.
  private readonly List<byte[]> _samples = new();
  private byte[]? _sps, _pps;
  private int _pendingBytes;
  private long _decodeTime;
  private uint _sequence;

  private void AddFrame(byte[] bytes)
  {
    bool idr = false, picture = false;
    using var accessUnit = new MemoryStream(bytes.Length + 32);
    ReadOnlySpan<byte> data = bytes;
    ReadOnlySpan<byte> prefix = [0, 0, 1];
    int first = data.IndexOf(prefix);
    if (first < 0) throw new InvalidDataException("Expected Annex B H.264.");
    data = data[(first + prefix.Length)..];
    while (!data.IsEmpty)
    {
      int next = data.IndexOf(prefix);
      var nal = (next < 0 ? data : data[..next]).TrimEnd((byte)0);
      data = next < 0 ? default : data[(next + prefix.Length)..];
      if (nal.IsEmpty) continue;
      switch (nal[0] & 31)
      {
        case 7: SaveParameter(ref _sps, nal); break;
        case 8: SaveParameter(ref _pps, nal); break;
        case 9: break; // access-unit delimiter
        default:
          idr |= (nal[0] & 31) == 5;
          picture |= (nal[0] & 31) is 1 or 5;
          UInt(accessUnit, (uint)nal.Length);
          accessUnit.Write(nal);
          break;
      }
    }
    if (!picture || _sps is not { Length: >= 4 } || _pps is null)
      throw new InvalidDataException("Incomplete H.264 picture.");
    if (idr && _samples.Count != 0) EmitFragment();
    if (_samples.Count == 0 && !idr)
      throw new InvalidDataException("Expected an IDR at the start of the H.264 stream.");
    if (_samples.Count >= 2 * _fps || _pendingBytes + accessUnit.Length > (12 << 20))
      throw new InvalidDataException("H.264 keyframe interval exceeded the live stream limit.");
    if (_sequence == 0 && _samples.Count == 0) _onInit(InitSegment(_sps, _pps));
    _samples.Add(accessUnit.ToArray());
    _pendingBytes += (int)accessUnit.Length;
  }

  private static void SaveParameter(ref byte[]? field, ReadOnlySpan<byte> nal)
  {
    if (nal.Length > ushort.MaxValue || (field != null && !nal.SequenceEqual(field)))
      throw new InvalidDataException("Invalid or changing H.264 parameter set.");
    field ??= nal.ToArray();
  }

  private void EmitFragment()
  {
    using var stream = new MemoryStream(_pendingBytes + 2048);
    long offset = 0;
    Box(stream, "moof", () =>
    {
      FullBox(stream, "mfhd", 0, () => UInt(stream, ++_sequence));
      Box(stream, "traf", () =>
      {
        FullBox(stream, "tfhd", 0x020000, () => UInt(stream, 1)); // default-base-is-moof
        FullBox(stream, "tfdt", 0x01000000, () =>
        {
          UInt(stream, (uint)(_decodeTime >> 32));
          UInt(stream, (uint)_decodeTime);
        });
        FullBox(stream, "trun", 0x000701, () =>
        {
          UInt(stream, (uint)_samples.Count);
          offset = stream.Position;
          UInt(stream, 0);
          for (int i = 0; i < _samples.Count; i++)
          {
            UInt(stream, 1); // one tick at the track's timescale (fps)
            UInt(stream, (uint)_samples[i].Length);
            UInt(stream, i == 0 ? 0x02000000u : 0x01010000u);
          }
        });
      });
    });
    var end = stream.Position;
    stream.Position = offset;
    UInt(stream, (uint)(end + 8)); // first byte following mdat header
    stream.Position = end;
    Box(stream, "mdat", () =>
    {
      foreach (var sample in _samples) stream.Write(sample);
    });
    _decodeTime += _samples.Count;
    _samples.Clear();
    _pendingBytes = 0;
    _onFragment(stream.ToArray());
  }

  private byte[] InitSegment(byte[] sps, byte[] pps)
  {
    using var stream = new MemoryStream(1024);
    void Zero(int count) => stream.Write(new byte[count]);
    void Matrix()
    {
      UInt(stream, 0x10000); Zero(12);
      UInt(stream, 0x10000); Zero(12);
      UInt(stream, 0x40000000);
    }
    Box(stream, "ftyp", () =>
    {
      stream.Write("iso6"u8);
      UInt(stream, 1);
      stream.Write("iso6isomavc1mp41"u8);
    });
    Box(stream, "moov", () =>
    {
      FullBox(stream, "mvhd", 0, () =>
      {
        Zero(8);
        UInt(stream, (uint)_fps); UInt(stream, 0);
        UInt(stream, 0x10000); Short(stream, 0x100);
        Zero(10); Matrix(); Zero(24); UInt(stream, 2);
      });
      Box(stream, "trak", () =>
      {
        FullBox(stream, "tkhd", 7, () =>
        {
          Zero(8); UInt(stream, 1); Zero(24);
          Matrix();
          UInt(stream, (uint)_width << 16);
          UInt(stream, (uint)_height << 16);
        });
        Box(stream, "mdia", () =>
        {
          FullBox(stream, "mdhd", 0, () =>
          {
            Zero(8); UInt(stream, (uint)_fps); UInt(stream, 0);
            Short(stream, 0x55c4); Short(stream, 0); // und
          });
          FullBox(stream, "hdlr", 0, () =>
          {
            Zero(4); stream.Write("vide"u8); Zero(12);
            stream.Write("VideoHandler\0"u8);
          });
          Box(stream, "minf", () =>
          {
            FullBox(stream, "vmhd", 1, () => Zero(8));
            Box(stream, "dinf", () => FullBox(stream, "dref", 0, () =>
            {
              UInt(stream, 1);
              FullBox(stream, "url ", 1, () => { });
            }));
            Box(stream, "stbl", () =>
            {
              FullBox(stream, "stsd", 0, () =>
              {
                UInt(stream, 1);
                Box(stream, "avc1", () =>
                {
                  Zero(6); Short(stream, 1); Zero(16);
                  Short(stream, _width); Short(stream, _height);
                  UInt(stream, 72 << 16); UInt(stream, 72 << 16); UInt(stream, 0);
                  Short(stream, 1); Zero(32); Short(stream, 24); Short(stream, 0xffff);
                  Box(stream, "avcC", () =>
                  {
                    stream.WriteByte(1);
                    stream.Write(sps.AsSpan(1, 3));
                    stream.WriteByte(0xff); // 4-byte NAL lengths
                    stream.WriteByte(0xe1); // one SPS
                    Short(stream, sps.Length); stream.Write(sps);
                    stream.WriteByte(1);
                    Short(stream, pps.Length); stream.Write(pps);
                  });
                });
              });
              FullBox(stream, "stts", 0, () => Zero(4));
              FullBox(stream, "stsc", 0, () => Zero(4));
              FullBox(stream, "stsz", 0, () => Zero(8));
              FullBox(stream, "stco", 0, () => Zero(4));
            });
          });
        });
      });
      Box(stream, "mvex", () => FullBox(stream, "trex", 0, () =>
      {
        UInt(stream, 1); UInt(stream, 1); UInt(stream, 1); Zero(8);
      }));
    });
    return stream.ToArray();
  }

  private static void UInt(Stream stream, uint value)
  {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    stream.Write(bytes);
  }

  private static void Short(Stream stream, int value)
  {
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(bytes, checked((ushort)value));
    stream.Write(bytes);
  }

  private static void Box(Stream stream, string name, Action write)
  {
    long start = stream.Position;
    UInt(stream, 0);
    stream.Write(Encoding.ASCII.GetBytes(name));
    write();
    long end = stream.Position;
    stream.Position = start;
    UInt(stream, checked((uint)(end - start)));
    stream.Position = end;
  }

  private static void FullBox(Stream stream, string name, uint versionFlags, Action write) =>
    Box(stream, name, () => { UInt(stream, versionFlags); write(); });
}
