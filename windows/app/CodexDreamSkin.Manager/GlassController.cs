using System.Diagnostics;
using System.Text;
using System.Threading.Channels;

namespace CodexDreamSkin.Manager;

internal enum GlassState
{
  Off, Requested, Ready, Restoring, Lost, Failed, Unsupported, Unconfirmed, SceneFailed, NoWindow,
  Unmanaged, MultipleWindows, Connected, Suspending, ProfileBusy,
}

// The switch can acknowledge a click immediately without claiming that the
// material has changed. The actual result still comes from the worker.
internal readonly record struct GlassSwitchState(
  GlassState Status, bool Live, bool Isolated, bool Retained, bool Target, bool CanCancelStartup)
{
  public bool Pending => Live && Status is GlassState.Requested or GlassState.Suspending or GlassState.Restoring;
  public bool CanToggle(bool watcher) => Live
    ? Status is GlassState.Connected or GlassState.Ready ||
      (Retained && Status is GlassState.Requested or GlassState.Suspending) || CanCancelStartup
    : watcher && Status != GlassState.Unconfirmed;
  public bool CanConnect => !Live && Status != GlassState.Unconfirmed;
  public bool CanAdjust => CanConnect || CanToggle(false);
}

// One controller owns exactly one helper. The helper owns the verified HWNDs,
// the wallpaper pause marker and recovery on EOF, including manager crashes.
internal sealed class GlassController
{
  private enum Command { Continue, Reveal, Suspend, Resume }
  // One coalesced slider notification and one handshake can be pending.
  // A new handshake requires the previous reply. Never drop a control frame.
  private readonly object _gate = new();
  private bool _previewQueued;
  private (int? Reveal, int? Panel) _mix;
  // Shared by the previews for one activation. Suspending wakes the writer
  // without cancelling the connection or running pipe I/O on the UI thread.
  private TaskCompletionSource _suspending = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly Func<CancellationToken, Task> _previewDelay;
  private Command? _awaiting;
  private bool? _nextEffect;
  private readonly Channel<Command> _commands = Channel.CreateBounded<Command>(new BoundedChannelOptions(2)
  {
    SingleReader = true,
    AllowSynchronousContinuations = false,
  });
  private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(120));
  private readonly TaskCompletionSource _stopRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly TaskCompletionSource<int> _connection = new(TaskCreationOptions.RunContinuationsAsynchronously);
  private readonly Func<CancellationToken, Task> _pauseScene;
  private readonly Func<int> _transparency;
  private readonly Action _changed;
  private readonly TimeSpan _exitTimeout;
  private readonly bool _allowSeparateWindow;
  private readonly bool _connectOnly;
  private readonly Uri? _ownedStream;
  private readonly DreamSkinService.RestartWindow? _restart;
  private readonly CancellationToken _restartCancellation;
  private int _processId, _port, _workerPid;
  private int _owner;
  private volatile bool _eligible;
  private volatile bool _retry;
  private volatile bool _established;
  private volatile bool _wallpaper;
  private volatile bool _mixing;
  private volatile bool _isolated;
  private volatile GlassState _state = GlassState.Requested;

  public bool PausedWallpaper => _wallpaper;
  private bool ManagedWallpaper => _wallpaper || _mixing;
  public bool Mixing => _mixing && State == GlassState.Ready;
  public bool Isolated => _isolated;
  // Until the helper has reported a verified managed window, restoration
  // must not fall through to the upstream wallpaper/backup recovery scripts.
  public bool RestoreGlassOnly => _isolated || !_established;
  public bool MayCloseSeparateWindow => _allowSeparateWindow && RestoreGlassOnly;
  public GlassState State => _stopRequest.Task.IsCompleted || _stop.IsCancellationRequested
    ? GlassState.Restoring : _state;
  public GlassSwitchState Switch
  {
    get
    {
      lock (_gate)
      {
        var state = State;
        bool retained = _isolated && _established;
        bool applying = state == GlassState.Requested && (!_connectOnly || retained);
        bool pending = retained && state is GlassState.Requested or GlassState.Suspending;
        bool target = pending ? _nextEffect ?? applying : state == GlassState.Ready || applying;
        return new(state, true, _isolated, retained, target, applying && !_allowSeparateWindow);
      }
    }
  }
  public int ConnectedOwner => State == GlassState.Connected ? _owner : 0;
  public bool CanReplaceWindow => _eligible && ConnectedOwner > 0;
  public bool RetryGlass => _retry && State == GlassState.Connected;
  public Task<int> Connection => _connection.Task;
  public Task<GlassState> Completion { get; }

  // A lost renderer may never send a restoration receipt. Only a verified,
  // isolated process can prove its temporary changes vanished on exit.
  public bool CanRecheck => _workerPid > 0 && _isolated && !_wallpaper && _processId > 0 && _port > 0;
  public bool IsReleased()
  {
    if (!CanRecheck) return false;
    try
    {
      var processes = Process.GetProcesses();
      // The helper can exit after our bounded wait. Check both IDs afresh
      // on each explicit retry. Reused IDs deliberately veto the retry too.
      try { if (processes.Any(process => process.Id == _processId || process.Id == _workerPid)) return false; }
      finally { foreach (var process in processes) process.Dispose(); }
      var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
      return !listeners.Any(item => item.Port == _port);
    }
    catch { return false; }
  }

  public GlassController(RuntimeProvisioner runtime, Func<CancellationToken, Task> pauseScene, Action changed,
    TimeSpan? exitTimeout = null, Func<int>? transparency = null, bool allowSeparateWindow = false,
    bool connectOnly = false, DreamSkinService.RestartWindow? restart = null,
    CancellationToken restartCancellation = default, Func<CancellationToken, Task>? previewDelay = null,
    Uri? ownedStream = null)
  {
    if (connectOnly && !allowSeparateWindow)
      throw new ArgumentException("Connecting requires permission to open a separate window.", nameof(connectOnly));
    _pauseScene = pauseScene;
    _changed = changed;
    _transparency = transparency ?? (() => GlassPreferences.DefaultTransparency);
    _previewDelay = previewDelay ?? (token => Task.Delay(_mixing ? 8 : 50, token));
    _exitTimeout = exitTimeout ?? TimeSpan.FromSeconds(25);
    _allowSeparateWindow = allowSeparateWindow;
    _connectOnly = connectOnly;
    _ownedStream = ownedStream;
    if (restart != null && (!connectOnly || restart.OriginalPid <= 0)) throw new ArgumentException(nameof(restart));
    _restart = restart;
    _restartCancellation = restartCancellation;
    Completion = Task.Run(() => RunAsync(runtime));
  }

  // No cancellation callbacks or pipe writes on the caller's UI thread.
  public void RequestStop() => _stopRequest.TrySetResult();

  public void RequestPreview()
  {
    lock (_gate) QueuePreview();
  }

  // A null channel follows the current theme. A visit to the drawer alone
  // must never replace a saved panel preference with the thumb's default.
  public void RequestMixPreview(int? reveal, int? panel)
  {
    if (reveal is < 0 or > 100 || panel is < 0 or > 100) throw new ArgumentOutOfRangeException();
    lock (_gate)
    {
      if (!Mixing) return;
      _mix = (reveal, panel);
      QueuePreview();
    }
  }

  private void QueuePreview()
  {
    if (State == GlassState.Ready && !_previewQueued)
      _previewQueued = _commands.Writer.TryWrite(Command.Reveal);
  }

  public bool TrySuspend() => TrySwitch(GlassState.Ready, Command.Suspend);
  public bool TryResume() => TrySwitch(GlassState.Connected, Command.Resume);

  // Coalesce reversals *before* the pipe. A second control frame before the
  // first receipt would violate the worker's restoration and binding checks.
  public bool SetConnectedEffect(bool enabled)
  {
    lock (_gate)
    {
      if (!_isolated || !_established) return false;
      switch (State)
      {
        case GlassState.Requested:
        case GlassState.Suspending:
          _nextEffect = enabled;
          break;
        case GlassState.Connected:
        case GlassState.Ready:
          if ((_state == GlassState.Ready) == enabled) return true;
          if (!QueueSwitch(enabled ? Command.Resume : Command.Suspend)) return false;
          break;
        default: return false;
      }
    }
    _changed();
    return true;
  }

  private bool QueueSwitch(Command command)
  {
    if (!_commands.Writer.TryWrite(command)) return false;
    _state = command == Command.Resume ? GlassState.Requested : GlassState.Suspending;
    if (command == Command.Suspend) _suspending.TrySetResult();
    else _suspending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    return true;
  }

  private bool TrySwitch(GlassState from, Command command)
  {
    lock (_gate)
    {
      if (!_isolated || State != from || !QueueSwitch(command)) return false;
    }
    _changed();
    return true;
  }

  private int ReadTransparency()
  {
    var value = _transparency();
    return value is >= 0 and <= 100 ? value : throw new InvalidDataException();
  }

  private ProcessStartInfo StartInfo(RuntimeProvisioner runtime, int transparency)
  {
    var script = Path.Combine(runtime.ScriptsRoot, "native-glass.ps1");
    foreach (var file in new[] { script, runtime.NodePath })
    {
      for (string? path = file; path != null; path = Path.GetDirectoryName(path))
      {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
          throw new InvalidOperationException();
      }
    }
    var info = new ProcessStartInfo
    {
      FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
      WorkingDirectory = runtime.PayloadRoot,
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      StandardInputEncoding = Encoding.ASCII,
      StandardOutputEncoding = Encoding.ASCII,
    };
    // The worker registers and removes UI Automation callbacks on this
    // thread. An STA without a message loop can stall each switch for seconds.
    foreach (var arg in new[] { "-Mta", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File", script })
      info.ArgumentList.Add(arg);
    info.ArgumentList.Add("-Transparency");
    info.ArgumentList.Add(transparency.ToString(System.Globalization.CultureInfo.InvariantCulture));
    if (_allowSeparateWindow) info.ArgumentList.Add("-AllowSeparateWindow");
    if (_connectOnly)
    {
      // Only the explicit ConnectWindowAsync confirmation grants permission
      // to release a verified, hidden owner of the fixed Prism profile.
      info.ArgumentList.Add("-ConnectOnly");
      info.ArgumentList.Add("-ReleaseBackground");
    }
    if (_restart != null)
    {
      info.ArgumentList.Add("-RestartOwner");
      info.ArgumentList.Add(_restart.OriginalPid.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    info.Environment["PATH"] = Path.GetDirectoryName(runtime.NodePath) + Path.PathSeparator +
      info.Environment["PATH"];
    BindScene(info, _ownedStream);
    return info;
  }

  internal static void BindScene(ProcessStartInfo info, Uri? stream)
  {
    const string port = "GPT_PRISM_SCENE_PORT", digest = "GPT_PRISM_SCENE_URL_SHA256";
    // Do not inherit a stale endpoint or expose the bearer URL to the worker.
    info.Environment.Remove(port);
    info.Environment.Remove(digest);
    if (stream is null) return;
    if (!stream.IsAbsoluteUri || stream.Scheme != Uri.UriSchemeHttp || stream.Host != "127.0.0.1" ||
        stream.Port < 1024 || stream.UserInfo.Length != 0 || stream.Query.Length != 0 || stream.Fragment.Length != 0 ||
        !System.Text.RegularExpressions.Regex.IsMatch(stream.AbsolutePath, @"\A/[a-f0-9]{48}/stream\.mp4\z"))
      throw new InvalidDataException();
    info.Environment[port] = stream.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    info.Environment[digest] = Convert.ToHexString(
      System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(stream.AbsoluteUri)));
  }

  private async Task<GlassState> RunAsync(RuntimeProvisioner runtime)
  {
    var started = false;
    try
    {
      if (_stopRequest.Task.IsCompleted) return GlassState.Off;
      var initialTransparency = ReadTransparency();
      using var process = new Process { StartInfo = StartInfo(runtime, initialTransparency) };
      if (!process.Start()) return GlassState.Failed;
      started = true;
      _workerPid = process.Id;
      // Never retain stderr, which may contain local paths or personal data.
      var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
      var exited = process.WaitForExitAsync();
      var commands = SendCommandsAsync(process, initialTransparency);
      var responses = ReceiveAsync(process);
      var stopping = Task.Delay(Timeout.Infinite, _stop.Token);
      await Task.WhenAny(exited, responses, commands, stopping, _stopRequest.Task);
      _stop.Cancel();
      if (!exited.IsCompleted)
      {
        _changed();
        if (responses.IsFaulted) process.StandardOutput.Close();
      }
      // Never kill an app or a process tree on timeout. EOF has already
      // requested cleanup. Report uncertainty and let the manager exit.
      await exited.WaitAsync(_exitTimeout);
      // An inherited pipe must not delay the manager forever after helper exit.
      await Task.WhenAll(responses, errors, commands).WaitAsync(TimeSpan.FromSeconds(3));
      var result = await responses;
      if (process.ExitCode != 0 && result is GlassState.NoWindow or GlassState.Unmanaged or GlassState.MultipleWindows)
        return GlassState.Unconfirmed;
      if (result == GlassState.Failed && !_established && _stopRequest.Task.IsCompleted) return GlassState.Off;
      if (result == GlassState.Off && (!_stopRequest.Task.IsCompleted || process.ExitCode != 0))
        return process.ExitCode == 0 ? GlassState.Failed : GlassState.Unconfirmed;
      return result;
    }
    catch
    {
      return started ? GlassState.Unconfirmed : GlassState.Failed;
    }
    finally
    {
      _connection.TrySetResult(0);
      _commands.Writer.TryComplete();
      _stop.Dispose();
    }
  }

  // The UI only signals this bounded queue. A single background writer owns
  // stdin. Stop cancels the throttle and bypasses any pending slider update.
  private async Task SendCommandsAsync(Process process, int initialTransparency)
  {
    var cancellation = _stop.Token;
    var writer = process.StandardInput;
    // Reconcile a custom first frame with the latest slider position on
    // ready, even if the user moved back to the default during startup.
    int? sent = initialTransparency == GlassPreferences.DefaultTransparency ? initialTransparency : null;
    (int? Reveal, int? Panel) sentMix = default;
    static string ChannelValue(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-";
    try
    {
      while (!cancellation.IsCancellationRequested)
      {
        var command = await _commands.Reader.ReadAsync(cancellation);
        if (cancellation.IsCancellationRequested || _stopRequest.Task.IsCompleted) break;
        if (command != Command.Reveal)
        {
          string line;
          if (command == Command.Resume)
          {
            var value = ReadTransparency();
            sent = value;
            line = FormattableString.Invariant($"resume {value}");
          }
          else line = command == Command.Suspend ? "suspend" : "continue";
          lock (_gate)
          {
            if (State != (command == Command.Suspend ? GlassState.Suspending : GlassState.Requested)) continue;
            _awaiting = command;
          }
          writer.WriteLine(line);
          continue;
        }
        Task suspending;
        (int? Reveal, int? Panel) mix;
        lock (_gate)
        {
          _previewQueued = false;
          if (State != GlassState.Ready) continue;
          suspending = _suspending.Task;
          mix = _mix;
        }
        var percent = ReadTransparency();
        if ((percent == sent && mix == sentMix) || State != GlassState.Ready) continue;
        writer.WriteLine(_mixing
          ? FormattableString.Invariant($"reveal {percent} {ChannelValue(mix.Reveal)} {ChannelValue(mix.Panel)}")
          : FormattableString.Invariant($"reveal {percent}"));
        sent = percent;
        sentMix = mix;
        var next = await Task.WhenAny(_previewDelay(cancellation), suspending);
        await next;
      }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    catch (IOException) { } // ReceiveAsync still requires restoration evidence.
    finally
    {
      try
      {
        using (writer)
        {
          if (!process.HasExited) writer.WriteLine("stop");
        }
      }
      catch (IOException) { } // The helper may have closed its end first.
    }
  }

  private void AcceptMode(bool standby, bool retry)
  {
    lock (_gate)
    {
      if (!_established)
      {
        if (retry || standby != _connectOnly || (standby && (!_isolated || _owner == 0)) ||
            (_wallpaper && _awaiting != Command.Continue))
          throw new InvalidDataException();
        // The deadline covers startup only. A connected app may have unsaved
        // work even if it never requests glass or an appearance change stalls.
        _stop.CancelAfter(Timeout.Infinite);
        _established = true;
      }
      else
      {
        if (!_isolated || _awaiting != (standby && !retry ? Command.Suspend : Command.Resume))
          throw new InvalidDataException();
      }
      _awaiting = null;
      _retry = retry;
      _state = standby ? GlassState.Connected : GlassState.Ready;
      var next = _nextEffect;
      _nextEffect = null;
      if (!retry && next is bool target && target == standby && State != GlassState.Restoring &&
          !QueueSwitch(target ? Command.Resume : Command.Suspend))
        throw new InvalidDataException();
    }
    if (!standby) RequestPreview();
    // Queue the status before the operation can display a more specific
    // outcome, e.g. "connected, original window kept".
    _changed();
    if (standby && _connectOnly && State == GlassState.Connected) _connection.TrySetResult(_owner);
  }

  // A rejected navigation preview has already released the native effect.
  // Use the normal suspend handshake before showing an idle connection. A
  // user-initiated suspend may already be queued or on its way to the helper.
  private void WithdrawPreview()
  {
    lock (_gate)
    {
      if (!_isolated || !_established || _state is not (GlassState.Ready or GlassState.Suspending))
        throw new InvalidDataException();
      if (State == GlassState.Restoring || _state == GlassState.Suspending) return;
      if (!QueueSwitch(Command.Suspend)) throw new InvalidDataException();
    }
    _changed();
  }

  private async Task<GlassState> ReceiveAsync(Process process)
  {
    var requested = false;
    var restored = false;
    var withdrawing = false;
    var result = GlassState.Off;
    var input = process.StandardOutput;
    while (await NextLineAsync(input) is { } line)
    {
      switch (line)
      {
        case "requested" when !requested && !restored && result == GlassState.Off:
          requested = true;
          break;
        case "no-window" or "unmanaged" or "multiple-windows"
            when requested && !_connectOnly && !_isolated && !ManagedWallpaper && !_established && !restored && result == GlassState.Off:
          result = line switch
          {
            "unmanaged" => GlassState.Unmanaged,
            "multiple-windows" => GlassState.MultipleWindows,
            _ => GlassState.NoWindow,
          };
          break;
        case "restart-ready" when _restart != null && !_restart.Attempted && requested && !_isolated &&
            !_established && !restored && result == GlassState.Off:
          // The original process must exit. Closing to the tray is insufficient.
          bool Allowed() => !_stopRequest.Task.IsCompleted && !_stop.IsCancellationRequested &&
            !_restartCancellation.IsCancellationRequested && !process.HasExited;
          if (!await _restart.CloseAsync(Allowed, _stop.Token).ConfigureAwait(false) || !Allowed())
          {
            RequestStop();
            break;
          }
          if (!_commands.Writer.TryWrite(Command.Continue)) throw new InvalidDataException();
          break;
        case "profile-busy" when _allowSeparateWindow && requested && !_isolated && !ManagedWallpaper &&
            !_established && !restored && result == GlassState.Off:
          result = GlassState.ProfileBusy;
          break;
        case "isolated" when _allowSeparateWindow && requested && !_isolated && !ManagedWallpaper &&
            (_restart == null || (_restart.ConfirmedClosed && _awaiting == Command.Continue)) &&
            !_established && !restored && result == GlassState.Off:
          _isolated = true;
          break;
        case string proof when _isolated && !_established && !restored && result == GlassState.Off &&
            _owner == 0 && _processId == 0 && proof.StartsWith("pid ", StringComparison.Ordinal):
          if (!int.TryParse(proof.AsSpan(4), out var launched) || launched <= 0 || launched == _restart?.OriginalPid ||
              proof != FormattableString.Invariant($"pid {launched}")) throw new InvalidDataException();
          _processId = launched;
          break;
        case string endpoint when _isolated && !_established && !restored && result == GlassState.Off &&
            _owner == 0 && _processId > 0 && _port == 0 && endpoint.StartsWith("port ", StringComparison.Ordinal):
          if (!int.TryParse(endpoint.AsSpan(5), out var port) || port is < 1 or > 65535 ||
              endpoint != FormattableString.Invariant($"port {port}")) throw new InvalidDataException();
          _port = port;
          break;
        case "eligible" when _connectOnly && _isolated && !_established && !_eligible && _owner == 0 &&
            !restored && result == GlassState.Off:
          _eligible = true;
          break;
        case string owner when _connectOnly && _isolated && !_established && _owner == 0 && !restored &&
            result == GlassState.Off && owner.StartsWith("owner ", StringComparison.Ordinal):
          if (!int.TryParse(owner.AsSpan(6), out var pid) || pid <= 0 || pid == _restart?.OriginalPid ||
              (_processId > 0 && (_processId != pid || _port == 0)) || (_restart != null && _processId == 0) ||
              owner != FormattableString.Invariant($"owner {pid}"))
            throw new InvalidDataException();
          _owner = pid;
          break;
        case "mixing" when requested && !_connectOnly && !_isolated && !ManagedWallpaper &&
            !_established && !restored && result == GlassState.Off:
          // An authenticated active wallpaper remains live throughout. There
          // is no pause lease or scene handoff to acknowledge in this mode.
          _mixing = true;
          break;
        case "wallpaper" when requested && !_connectOnly && !_isolated && !ManagedWallpaper &&
            !_established && !restored && result == GlassState.Off:
          _wallpaper = true;
          try { await _pauseScene(_stop.Token); }
          catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
          if (!_stop.IsCancellationRequested && !_commands.Writer.TryWrite(Command.Continue))
            throw new InvalidDataException();
          break;
        case "withdraw" when requested && !restored && !withdrawing && result == GlassState.Off:
          WithdrawPreview();
          withdrawing = true;
          break;
        case "ready" or "standby" or "retry" when requested && !restored && result == GlassState.Off:
          if (withdrawing && line != "standby") throw new InvalidDataException();
          AcceptMode(line != "ready", line == "retry");
          withdrawing = false;
          break;
        case "unsupported" when !restored && result == GlassState.Off:
          result = GlassState.Unsupported;
          break;
        case "lost" when !restored && result == GlassState.Off:
          result = GlassState.Lost;
          break;
        case "failed" when !restored && result == GlassState.Off:
          result = GlassState.Failed;
          break;
        case "restored" when !restored:
          restored = true;
          break;
        default:
          throw new InvalidDataException();
      }
      if (restored || result != GlassState.Off)
      {
        // A degraded isolated session still owns the debugging endpoint.
        // Keep its input open and allow the user to save work before stop.
        var degraded = !restored && _isolated && _established &&
          result is GlassState.Lost or GlassState.Unsupported or GlassState.Failed;
        lock (_gate)
        {
          _nextEffect = null;
          _state = degraded ? result : GlassState.Restoring;
        }
        _changed();
      }
    }
    if (requested && !restored) return GlassState.Unconfirmed;
    return !restored && result == GlassState.Off ? GlassState.Failed : result;
  }

  // Bounded ASCII protocol, independent of PowerShell's locale. Do not put
  // arbitrary child output into UI messages, logs or an unbounded ReadLine.
  private static async Task<string?> NextLineAsync(StreamReader input)
  {
    var line = new char[18]; // "multiple-windows" or "owner 2147483647" plus CRLF
    for (var i = 0; i < line.Length; i++)
    {
      if (await input.ReadAsync(line.AsMemory(i, 1)) == 0)
        return i == 0 ? null : throw new InvalidDataException();
      if (line[i] == '\n')
        return new string(line, 0, i > 0 && line[i - 1] == '\r' ? i - 1 : i);
    }
    throw new InvalidDataException();
  }
}
