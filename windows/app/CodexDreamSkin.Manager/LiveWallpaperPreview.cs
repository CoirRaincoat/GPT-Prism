using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace CodexDreamSkin.Manager;

// Only the existing wallpaper watcher receives these transient percentages.
// The workbench never opens a second debugging connection during a drag.
internal sealed class LiveWallpaperPreview(RuntimeProvisioner runtime) : IDisposable
{
  [DllImport("kernel32.dll", SetLastError = true)]
  private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

  private readonly object _gate = new();
  private CancellationTokenSource? _lifetime;
  private ChannelWriter<byte[]>? _writer;
  private Guid _binding;
  private bool _disposed;
  private volatile bool _connected;
  public bool Connected => _connected;

  public void Bind(JsonElement state, Process process)
  {
    try
    {
      if (!state.TryGetProperty("prismPreviewId", out var id) ||
          !Guid.TryParseExact(id.GetString(), "N", out var key) || key == Guid.Empty) return;
      lock (_gate) if (_disposed || _binding == key) return;
      var pid = process.Id;
      var started = process.StartTime.ToUniversalTime();
      if (state.GetProperty("injectorPid").GetInt32() != pid ||
          state.GetProperty("injectorStartedAt").GetDateTime().ToUniversalTime() != started ||
          !string.Equals(process.MainModule?.FileName, runtime.NodePath, StringComparison.OrdinalIgnoreCase) ||
          !string.Equals(state.GetProperty("injectorPath").GetString(),
            Path.Combine(runtime.ScriptsRoot, "injector.mjs"), StringComparison.OrdinalIgnoreCase)) return;

      lock (_gate)
      {
        if (_disposed || _binding == key) return;
        Stop();
        _binding = key;
        _lifetime = new CancellationTokenSource();
        var token = _lifetime.Token;
        var pending = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
          { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
        _writer = pending.Writer;
        _ = Task.Run(() => ServeAsync(key, pid, started, pending.Reader, token));
      }
    }
    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException
      or KeyNotFoundException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
    { /* Missing or retired watcher. Saving through the normal command still works. */ }
  }

  private async Task ServeAsync(Guid key, int pid, DateTime started, ChannelReader<byte[]> pending, CancellationToken token)
  {
    try
    {
      using var pipe = new NamedPipeServerStream($"GPT-Prism.Preview.{key:N}", PipeDirection.InOut,
        1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
      await pipe.WaitForConnectionAsync(token);
      if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != pid) return;
      using var watcher = Process.GetProcessById(pid);
      if (watcher.StartTime.ToUniversalTime() != started) return;
      lock (_gate)
      {
        if (_binding != key || token.IsCancellationRequested) return;
        _connected = true;
      }
      // No client requests. Incoming bytes or EOF end this binding.
      var closed = pipe.ReadAsync(new byte[1].AsMemory(), token).AsTask();
      while (!token.IsCancellationRequested)
      {
        var ready = pending.WaitToReadAsync(token).AsTask();
        if (await Task.WhenAny(ready, closed) == closed || !await ready) break;
        if (pending.TryRead(out var packet)) await pipe.WriteAsync(packet, token);
      }
    }
    catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException
      or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { }
    finally
    {
      lock (_gate) if (_binding == key) Stop();
    }
  }

  // Three fixed bytes: operation, image/video visibility, panel transparency.
  // 255 means use the saved value. Commit hands off to the next watcher audit.
  public void Update(int? reveal, int? panel)
  {
    if (reveal is < 0 or > 100 || panel is < 0 or > 100) throw new ArgumentOutOfRangeException();
    var operation = (byte)(reveal == null && panel == null ? 1 : 0);
    lock (_gate) _writer?.TryWrite([operation, (byte)(reveal ?? 255), (byte)(panel ?? 255)]);
  }

  public void Clear()
  {
    lock (_gate) _writer?.TryWrite([2, 255, 255]);
  }

  private void Stop()
  {
    _connected = false;
    _lifetime?.Cancel();
    _lifetime?.Dispose();
    _lifetime = null;
    _writer?.TryComplete();
    _writer = null;
    _binding = Guid.Empty;
  }

  public void Dispose()
  {
    lock (_gate)
    {
      _disposed = true;
      Stop();
    }
  }
}
