using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using CodexDreamSkin.Manager;

internal static class ScenePipelineTests
{
  public static async Task RunAsync(Action<bool, string> check)
  {
    CheckQuality(check);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = timeout.Token;
    var pending = new SceneLoopbackServer();
    pending.Dispose();
    check(pending.Ready.IsCanceled, "Closing a scene before its first frame cancels readiness");

    using var server = new SceneLoopbackServer();
    check(server.Uri.Scheme == "http" && server.Uri.Host == "127.0.0.1" &&
      server.Uri.AbsolutePath.Length == 60 && server.Uri.AbsolutePath.EndsWith("/stream.mp4", StringComparison.Ordinal),
      "Scene endpoint is private IPv4 loopback with a per-session token");

    // Run the actual OS encoder on a worker, with no desktop, GPU capture,
    // external renderer, Workshop project or on-disk movie.
    var init = Array.Empty<byte>();
    var fragments = new List<byte[]>();
    await Task.Run(() =>
    {
      using var frame = new Bitmap(320, 240, PixelFormat.Format32bppArgb);
      using var painter = Graphics.FromImage(frame);
      using var encoder = new SceneMp4Encoder(320, 240, 15, bytes =>
      {
        init = bytes;
        server.SetInit(bytes);
      }, fragments.Add);
      for (int i = 0; i < 46; ++i)
      {
        token.ThrowIfCancellationRequested();
        painter.Clear(Color.FromArgb(2 * i, 32, 192 - i));
        painter.FillRectangle(Brushes.Red, i * 4, 12, 80, 60);
        encoder.Write(frame);
      }
    }, token);

    check(init.AsSpan().IndexOf("avcC"u8) is > 0 and < 1016 && !server.Ready.IsCompleted,
      "MP4 carries H.264 decoder configuration in the probe window and waits for actual frames");
    check(fragments.Count >= 3 && fragments.All(StartsWithIdr),
      "Real scene encoder produces independently decodable H.264 GOPs");
    server.Publish(fragments[0]);
    await server.Ready.WaitAsync(token);
    server.Publish(fragments[1]);
    bool rejected = false;
    try { server.Publish(fragments[0]); }
    catch (InvalidOperationException) { rejected = true; }
    check(rejected, "A stale scene fragment cannot rewind the stream");

    using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
    foreach (var kind in new[] { "token", "origin", "range", "method" })
    {
      using var bad = new HttpRequestMessage(kind == "method" ? HttpMethod.Post : HttpMethod.Get,
        kind == "token" ? new Uri(server.Uri, "/wrong/stream.mp4") : server.Uri);
      if (kind == "origin") bad.Headers.Add("Origin", "https://example.invalid");
      if (kind == "range") bad.Headers.Range = new RangeHeaderValue(5, null);
      using var refused = await client.SendAsync(bad, HttpCompletionOption.ResponseHeadersRead, token);
      check(refused.StatusCode == HttpStatusCode.NotFound && refused.Content.Headers.ContentLength == 0,
        $"Scene server rejects an invalid {kind} without streaming data");
    }

    using var request = new HttpRequestMessage(HttpMethod.Get, server.Uri);
    request.Headers.Range = new RangeHeaderValue(0, 1023);
    using var probe = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    check(probe.StatusCode == HttpStatusCode.PartialContent && probe.Content.Headers.ContentLength == 1024,
      "Scene liveness probe returns a bounded 1024-byte prefix");
    var prefix = new byte[1024];
    await (await probe.Content.ReadAsStreamAsync(token)).ReadExactlyAsync(prefix, token);
    check(prefix.AsSpan().StartsWith(init), "Scene liveness probe exposes the real encoder configuration");

    using var direct = new HttpRequestMessage(HttpMethod.Get, server.Uri);
    direct.Headers.Add("Origin", "app://-");
    direct.Headers.Range = new RangeHeaderValue(0, null);
    using var response = await client.SendAsync(direct, HttpCompletionOption.ResponseHeadersRead, token);
    check(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentType?.MediaType == "video/mp4",
      "The desktop renderer can open a continuous MP4 response");
    await using var stream = await response.Content.ReadAsStreamAsync(token);
    var header = new byte[init.Length];
    await stream.ReadExactlyAsync(header, token);
    check(header.SequenceEqual(init), "A late scene client receives the full initialization segment");
    var first = new byte[fragments[1].Length];
    await stream.ReadExactlyAsync(first, token);
    server.Publish(fragments[2]);
    var next = new byte[fragments[2].Length];
    await stream.ReadExactlyAsync(next, token);
    check(DecodeTime(first) == 0 && DecodeTime(next) == DecodeTime(fragments[2]) - DecodeTime(fragments[1]) &&
      DecodeTime(next) > 0 && first.AsSpan(Mdat(first)).SequenceEqual(fragments[1].AsSpan(Mdat(fragments[1]))) &&
      next.AsSpan(Mdat(next)).SequenceEqual(fragments[2].AsSpan(Mdat(fragments[2]))),
      "Late join starts from the latest keyframe at time zero and preserves the next GOP's bytes and timing");

    server.Dispose();
    bool closed;
    try { closed = await stream.ReadAsync(new byte[1], token) == 0; }
    catch (IOException) { closed = true; } // A TCP close may also reset the connection.
    check(closed, "Disposing the scene closes an active renderer connection");
  }

  private static void CheckQuality(Action<bool, string> check)
  {
    var qhd = new Size(2560, 1440);
    var hd = new Size(1280, 720);
    var full = new Size(1920, 1080);
    check(SceneStreamResolution.StreamSizes((3840, 2160), [hd, new Size(3840, 2160)])
      .SequenceEqual([qhd, full, hd]), "4K displays get bounded QHD with lower encoder negotiation tiers");
    check(SceneStreamResolution.StreamSizes((1920, 1080), [full]).SequenceEqual([full, hd]) &&
      SceneStreamResolution.StreamSizes(null, [hd]).SequenceEqual([hd]),
      "Display-aware scene rendering avoids redundant encode tiers on lower-resolution displays");
    check(SceneStreamResolution.StreamSizes((1080, 1920), [new Size(1440, 2560)]).First() == new Size(1440, 2560) &&
      SceneStreamResolution.StreamSizes((5120, 1440), [qhd]).First() == new Size(2560, 720) &&
      SceneStreamResolution.StreamSizes((4, 3), [qhd]).First() == new Size(1920, 1440),
      "The built-in renderer preserves portrait, ultrawide and non-widescreen projections");
    check(SceneStreamResolution.StreamSizes((int.MaxValue, 1), [Size.Empty]).SequenceEqual([hd]) &&
      SceneStreamResolution.StreamSizes((1366, 768), [new Size(1366, 768)]).First() == new Size(1366, 768),
      "Invalid projections and unavailable displays have a usable fallback without rounding the source twice");
    check(SceneMp4Encoder.BitRate(1280, 720, 15) == 3_456_000 &&
      SceneMp4Encoder.BitRate(1920, 1080, 15) == 7_776_000 &&
      SceneMp4Encoder.BitRate(2560, 1440, 15) == 13_824_000 &&
      SceneMp4Encoder.BitRate(2560, 1440, 60) == 16_000_000,
      "H.264 bitrate follows rendered pixels and frame rate within a bounded local budget");
  }

  private static int Mdat(byte[] fragment) => BinaryPrimitives.ReadInt32BigEndian(fragment);

  private static ulong DecodeTime(byte[] fragment)
  {
    int box = fragment.AsSpan(0, Mdat(fragment)).IndexOf("tfdt"u8);
    if (box < 0 || fragment[box + 4] != 1) throw new InvalidDataException("Missing 64-bit decode timestamp.");
    return BinaryPrimitives.ReadUInt64BigEndian(fragment.AsSpan(box + 8));
  }

  private static bool StartsWithIdr(byte[] fragment)
  {
    int mdat = Mdat(fragment);
    int trun = fragment.AsSpan(0, mdat).IndexOf("trun"u8);
    if (trun < 0 || BinaryPrimitives.ReadInt32BigEndian(fragment.AsSpan(trun + 12)) != mdat + 8) return false;
    int firstSize = BinaryPrimitives.ReadInt32BigEndian(fragment.AsSpan(trun + 20));
    var sample = fragment.AsSpan(mdat + 8, firstSize);
    while (sample.Length >= 5)
    {
      int length = BinaryPrimitives.ReadInt32BigEndian(sample);
      if (length <= 0 || length > sample.Length - 4) return false;
      int kind = sample[4] & 31;
      if (kind is 1 or 5) return kind == 5;
      sample = sample[(length + 4)..];
    }
    return false;
  }
}
