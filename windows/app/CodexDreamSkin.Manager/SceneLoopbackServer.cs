using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace CodexDreamSkin.Manager;

// A private, non-seekable live stream. Only the latest keyframe-aligned
// fragment is retained for new clients. No recording or HTTP.sys URL ACL.
internal sealed class SceneLoopbackServer : IDisposable
{
  private const int MaxClients = 8;
  private readonly TcpListener _listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
  private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly object _gate = new();
  private readonly HashSet<TcpClient> _clients = new();
  private readonly HashSet<Channel<Segment>> _readers = new();
  private bool _disposed;
  private byte[]? _init;
  private Segment? _latest;

  public Uri Uri { get; }
  public Task Ready => _ready.Task;

  public SceneLoopbackServer()
  {
    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    _listener.Start(MaxClients);
    Uri = new Uri($"http://{_listener.LocalEndpoint}/{token}/stream.mp4");
    _ = AcceptAsync();
  }

  public void SetInit(byte[] init)
  {
    if (init.Length > 1024 * 1024) throw new InvalidDataException("Oversized scene header.");
    var boxes = init.AsSpan();
    Take(ref boxes, "ftyp"u8);
    Take(ref boxes, "moov"u8);
    if (!boxes.IsEmpty) throw new InvalidDataException("Unexpected scene header.");
    lock (_gate)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      if (_init is not null) throw new InvalidOperationException("Duplicate scene header.");
      _init = (byte[])init.Clone();
    }
  }

  // Parse only the fixed box layout produced by the local single-track muxer.
  // A late subscriber needs its own time zero, even after hours of playback.
  private static Span<byte> Take(ref Span<byte> data, ReadOnlySpan<byte> tag)
  {
    if (data.Length < 8 || !data.Slice(4, 4).SequenceEqual(tag))
      throw new InvalidDataException("Unexpected scene box.");
    var size = BinaryPrimitives.ReadUInt32BigEndian(data);
    if (size <= 8 || size > data.Length) throw new InvalidDataException("Invalid scene box size.");
    var body = data[8..(int)size];
    data = data[(int)size..];
    return body;
  }

  private sealed record Segment(byte[] Bytes, int HeaderLength, int TimeOffset, ulong DecodeTime);

  public void Publish(byte[] fragment)
  {
    if (fragment.Length > 16 * 1024 * 1024) throw new InvalidDataException("Oversized scene fragment.");
    var boxes = fragment.AsSpan();
    var moof = Take(ref boxes, "moof"u8);
    var headerLength = fragment.Length - boxes.Length;
    Take(ref boxes, "mdat"u8);
    Take(ref moof, "mfhd"u8);
    var traf = Take(ref moof, "traf"u8);
    Take(ref traf, "tfhd"u8);
    var tfdt = Take(ref traf, "tfdt"u8);
    var offset = headerLength - traf.Length - sizeof(ulong);
    Take(ref traf, "trun"u8);
    if (!boxes.IsEmpty || !moof.IsEmpty || !traf.IsEmpty || tfdt.Length != 12 || tfdt[0] != 1)
      throw new InvalidDataException("Invalid scene fragment.");
    var time = BinaryPrimitives.ReadUInt64BigEndian(tfdt[4..]);
    lock (_gate)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      if (_init is null || (_latest is not null && time <= _latest.DecodeTime))
        throw new InvalidOperationException("Out-of-order scene fragment.");
      _latest = new Segment((byte[])fragment.Clone(), headerLength, offset, time);
      // A stalled consumer must neither block the encoder nor introduce holes
      // in another consumer's timeline. Let the renderer reconnect live.
      foreach (var reader in _readers)
        if (!reader.Writer.TryWrite(_latest)) reader.Writer.TryComplete();
      _ready.TrySetResult();
    }
  }

  private async Task AcceptAsync()
  {
    while (true)
    {
      TcpClient client;
      try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
      catch (SocketException)
      {
        lock (_gate) { if (_disposed) return; }
        // Back off on transient socket exhaustion instead of spinning.
        await Task.Delay(100).ConfigureAwait(false);
        continue;
      }
      catch (InvalidOperationException) { return; }
      lock (_gate)
      {
        if (_disposed || _clients.Count >= MaxClients)
        {
          client.Dispose();
          if (_disposed) return;
          continue;
        }
        _clients.Add(client);
      }
      _ = ServeAsync(client);
    }
  }

  private sealed record Request(string Method, int Prefix);

  private async Task<Request?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellation)
  {
    var buffer = new byte[8192];
    int used = 0;
    do
    {
      if (used == buffer.Length) return null;
      var count = await stream.ReadAsync(buffer.AsMemory(used), cancellation).ConfigureAwait(false);
      if (count == 0) return null;
      used += count;
    } while (buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8) < 0);

    for (var i = 0; i < used; ++i)
      if (buffer[i] is not (>= 32 and <= 126 or 13 or 10 or 9)) return null;
    var lines = Encoding.ASCII.GetString(buffer, 0, used).Split("\r\n");
    var request = lines[0].Split(' ');
    if (request.Length != 3 || request[0] is not ("GET" or "HEAD" or "OPTIONS") ||
        request[1] != Uri.AbsolutePath || request[2] is not ("HTTP/1.1" or "HTTP/1.0") ||
        lines.Length is < 4 or > 64 || lines[^1] != "" || lines[^2] != "") return null;
    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var line in lines[1..^2])
    {
      int split = line.IndexOf(':');
      if (split <= 0 || line.Contains('\r') || line.Contains('\n')) return null;
      var key = line[..split];
      if (key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
          !headers.TryAdd(key, line[(split + 1)..].Trim())) return null;
    }
    if (headers.GetValueOrDefault("Host") != Uri.Authority || headers.ContainsKey("Transfer-Encoding") ||
        headers.GetValueOrDefault("Content-Length", "0") != "0" ||
        headers.GetValueOrDefault("Origin", "app://-") != "app://-") return null;

    // Chromium requests bytes=0- for direct video. A live stream cannot
    // seek, so return the full 200 response without claiming a file length.
    // Support the manager's bounded bytes=0-1023 liveness probe as well.
    int prefix = 0;
    if (headers.TryGetValue("Range", out var range) && range != "bytes=0-")
    {
      if (!range.StartsWith("bytes=0-", StringComparison.Ordinal) ||
          !int.TryParse(range.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var end) ||
          end >= 65536) return null;
      prefix = end + 1;
    }
    return new Request(request[0], prefix);
  }

  private async Task ServeAsync(TcpClient client)
  {
    Channel<Segment>? queue = null;
    try
    {
      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
      var ct = timeout.Token;
      using var stream = client.GetStream();
      var request = await ReadRequestAsync(stream, ct).ConfigureAwait(false);
      if (request is null)
      {
        await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
        return;
      }
      const string headers = "Connection: close\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: app://-\r\n";
      if (request.Method == "OPTIONS")
      {
        const string preflight = "HTTP/1.1 204 No Content\r\n" + headers +
          "Access-Control-Allow-Methods: GET, HEAD\r\nAccess-Control-Allow-Headers: Range, Cache-Control, Pragma\r\n" +
          "Access-Control-Allow-Private-Network: true\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(preflight), ct).ConfigureAwait(false);
        return;
      }
      await Ready.WaitAsync(ct).ConfigureAwait(false);
      byte[] init;
      Segment first;
      lock (_gate)
      {
        if (_disposed) return;
        init = _init!;
        first = _latest!;
        if (request is { Method: "GET", Prefix: 0 })
        {
          queue = Channel.CreateBounded<Segment>(2);
          _readers.Add(queue);
        }
      }
      int length = Math.Min(request.Prefix, init.Length + first.Bytes.Length);
      string status = length == 0 ? "HTTP/1.1 200 OK\r\nAccept-Ranges: none\r\n" :
        $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 0-{length - 1}/*\r\nContent-Length: {length}\r\n";
      await stream.WriteAsync(Encoding.ASCII.GetBytes(status + headers + "Content-Type: video/mp4\r\n\r\n"), ct).ConfigureAwait(false);
      if (request.Method == "HEAD") return;
      if (length > 0 && length <= init.Length)
      {
        await stream.WriteAsync(init.AsMemory(0, length), ct).ConfigureAwait(false);
        return;
      }
      await stream.WriteAsync(init, ct).ConfigureAwait(false);
      var baseTime = first.DecodeTime;
      var current = first;
      do
      {
        var header = current.Bytes[..current.HeaderLength];
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(current.TimeOffset), current.DecodeTime - baseTime);
        var count = length == 0 ? current.Bytes.Length : length - init.Length;
        await stream.WriteAsync(header.AsMemory(0, Math.Min(count, header.Length)), ct).ConfigureAwait(false);
        if (count > header.Length)
          await stream.WriteAsync(current.Bytes.AsMemory(header.Length, count - header.Length), ct).ConfigureAwait(false);
        if (queue is null) return;
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
      } while (await queue.Reader.WaitToReadAsync(ct).ConfigureAwait(false) && queue.Reader.TryRead(out current));
    }
    catch (Exception e) when (e is IOException or SocketException or InvalidOperationException or OperationCanceledException)
    {
      // Disconnected, idle or timed out. Do not log request headers or URLs.
    }
    finally
    {
      lock (_gate)
      {
        if (queue is not null) _readers.Remove(queue);
        _clients.Remove(client);
      }
      client.Dispose();
    }
  }

  public void Dispose()
  {
    lock (_gate)
    {
      if (_disposed) return;
      _disposed = true;
      _ready.TrySetCanceled();
      _listener.Stop();
      foreach (var reader in _readers) reader.Writer.TryComplete();
      foreach (var client in _clients) client.Dispose();
      _latest = null;
      _init = null;
    }
  }
}
