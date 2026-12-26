using CodexDreamSkin.Manager;

internal static class GlassControllerTests
{
  // Exercise the production launch flags and pipes with a synthetic PowerShell
  // peer. All scripts are generated in a new fixture, without an app profile.
  private const string Ready = "[Console]::WriteLine('ready')\n";
  private const string Isolated = "[Console]::WriteLine('isolated')\n";
  private const string Owner = "[Console]::WriteLine('owner 2147483647')\n";
  private const string Standby = "[Console]::WriteLine('standby')\n";
  private const string NoWindow = "[Console]::WriteLine('no-window')\n";
  private const string Requested = "[Console]::WriteLine('requested')\n";
  private const string Restored = "[Console]::WriteLine('restored')\n";
  private const string WaitForStop = "if ([Console]::ReadLine() -cne 'stop') { exit 3 }\n";
  private const string Wallpaper = "[Console]::WriteLine('wallpaper')\n" +
    "if ([Console]::ReadLine() -cne 'continue') { exit 4 }\n";
  private const string Mixing = "[Console]::WriteLine('mixing')\n";

  private static string ExpectInitial(int value, bool allowSeparateWindow = false, bool connectOnly = false) =>
    "param([Parameter(Mandatory=$true)][string]$Transparency, [switch]$AllowSeparateWindow, [switch]$ConnectOnly, [switch]$ReleaseBackground)\n" +
    (connectOnly
      ? "if (!$ConnectOnly.IsPresent -or !$ReleaseBackground.IsPresent) { exit 17 }\n"
      : "if ($PSBoundParameters.ContainsKey('ConnectOnly') -or $PSBoundParameters.ContainsKey('ReleaseBackground')) { exit 17 }\n") +
    (allowSeparateWindow
      ? "if (!$AllowSeparateWindow.IsPresent) { exit 18 }\n"
      : "if ($PSBoundParameters.ContainsKey('AllowSeparateWindow')) { exit 18 }\n") +
    FormattableString.Invariant($"if ($Transparency -cne '{value}' -or $args.Count -ne 0) {{ exit 19 }}\n");

  internal static async Task RunAsync(Action<string, string> createDirectoryLink)
  {
    CheckSceneBinding();
    var fixture = Directory.CreateTempSubdirectory("prism-glass-tests-");
    try
    {
      var runtime = new RuntimeProvisioner(fixture.FullName);
      Directory.CreateDirectory(runtime.ScriptsRoot);
      Directory.CreateDirectory(Path.GetDirectoryName(runtime.NodePath)!);
      File.WriteAllBytes(runtime.NodePath, []); // The peer must never invoke Node.

      async Task Test(string name, string body, GlassState expected, Func<DreamSkinService, Task>? action = null,
        bool allowSeparateWindow = false, bool includeRequested = true)
      {
        File.WriteAllText(Path.Combine(runtime.ScriptsRoot, "native-glass.ps1"),
          ExpectInitial(75, allowSeparateWindow) + "$ErrorActionPreference = 'Stop'\n" +
          (includeRequested ? Requested : "") + body);
        using var service = new DreamSkinService(runtime) { ConfirmCodexRestart = _ => Task.FromResult(true) };
        await service.EnableGlassAsync(allowSeparateWindow: allowSeparateWindow);
        if (action != null) await action(service);
        await WaitAsync(() => !service.GlassActive);
        if (service.GlassStatus != expected)
          throw new InvalidOperationException($"Glass {name} expected {expected}, got {service.GlassStatus}.");
        Console.WriteLine($"PASS Glass {name}");
      }

      await Test("no window found", NoWindow + Restored, GlassState.NoWindow);
      await Test("no window still requires restoration", NoWindow, GlassState.Unconfirmed);
      await Test("no window still requires clean exit", NoWindow + Restored + "exit 1", GlassState.Unconfirmed);
      await Test("no window cannot follow ready", Ready + NoWindow + Restored, GlassState.Unconfirmed);
      await Test("no window cannot follow wallpaper", Wallpaper + NoWindow + Restored, GlassState.Unconfirmed);
      await Test("no window cannot follow isolated", Isolated + NoWindow + Restored, GlassState.Unconfirmed,
        allowSeparateWindow: true);
      foreach (var (line, status) in new[]
      {
        ("unmanaged", GlassState.Unmanaged),
        ("multiple-windows", GlassState.MultipleWindows),
      })
      {
        var frame = $"[Console]::WriteLine('{line}')\n";
        await Test(line + " reported after clean exit", frame + Restored, status);
        await Test(line + " requires requested", frame + Restored, GlassState.Unconfirmed, includeRequested: false);
        await Test(line + " requires restoration", frame, GlassState.Unconfirmed);
        await Test(line + " requires clean exit", frame + Restored + "exit 1", GlassState.Unconfirmed);
        await Test(line + " cannot follow restored", Restored + frame, GlassState.Unconfirmed);
        await Test(line + " cannot be repeated", frame + frame + Restored, GlassState.Unconfirmed);
        await Test(line + " cannot override no-window", NoWindow + frame + Restored, GlassState.Unconfirmed);
        await Test(line + " cannot follow ready", Ready + frame + Restored, GlassState.Unconfirmed);
        await Test(line + " cannot follow wallpaper", Wallpaper + frame + Restored, GlassState.Unconfirmed);
        await Test(line + " cannot follow isolated", Isolated + frame + Restored, GlassState.Unconfirmed,
          allowSeparateWindow: true);
        await Test(line + " cannot precede ready", frame + Ready + Restored, GlassState.Unconfirmed);
        await Test(line + " cannot precede wallpaper", frame + Wallpaper + Restored, GlassState.Unconfirmed);
        await Test(line + " cannot precede isolated", frame + Isolated + Restored, GlassState.Unconfirmed,
          allowSeparateWindow: true);
      }
      await Test("unauthorized isolated session", Isolated + Ready + Restored, GlassState.Unconfirmed);
      await CheckConnectionAsync(runtime);
      await CheckWindowRetryAsync(runtime);
      await Test("enable, repeat and stop", Isolated + Ready + WaitForStop + Restored, GlassState.Off, async service =>
      {
        await WaitReadyAsync(service);
        await service.EnableGlassAsync();
        if (service.GlassStatus != GlassState.Ready) throw new InvalidOperationException("Duplicate worker.");
        await service.DisableGlassAsync();
      }, allowSeparateWindow: true);
      await Test("wallpaper handoff", Wallpaper + Ready + WaitForStop + Restored, GlassState.Off, async service =>
      {
        await WaitReadyAsync(service);
        // No manager-command script exists here. A generic Resume would fail.
        await service.SetPausedAsync(false);
      });
      await Test("mixing does not pause the watcher or override untouched values",
        Mixing + Ready + WaitForStop + Restored, GlassState.Off, async service =>
        {
          await WaitReadyAsync(service);
          if (!service.MixingWallpaper || service.RestoreGlassOnly || service.GlassIsolated)
            throw new InvalidOperationException("Managed blend scope not established.");
          await service.TurnOffGlassAsync();
        });
      await Test("mixed previews preserve channels, clear and never commit during a drag",
        Mixing + Ready + """
          $expected = @('reveal 75 0 -', 'reveal 75 100 0', 'reveal 0 100 0', 'reveal 0 - 100', 'reveal 0 - -')
          foreach ($line in $expected) {
            if ([Console]::ReadLine() -cne $line) { exit 8 }
            [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, $line), 'ok')
          }
          """ + "\n" + WaitForStop + Restored, GlassState.Off, async service =>
        {
          await WaitReadyAsync(service);
          Task Seen(string frame) => WaitAsync(() => File.Exists(Path.Combine(runtime.ScriptsRoot, frame)));
          service.PreviewWallpaper(0, null);
          await Seen("reveal 75 0 -");
          service.PreviewWallpaper(0, null);
          service.PreviewWallpaper(100, 0);
          await Seen("reveal 75 100 0");
          service.PreviewGlassTransparency(0);
          await Seen("reveal 0 100 0");
          service.PreviewWallpaper(null, 100);
          await Seen("reveal 0 - 100");
          try { service.PreviewWallpaper(-1, 0); throw new InvalidOperationException("Negative mix."); }
          catch (ArgumentOutOfRangeException) { }
          try { service.PreviewWallpaper(0, 101); throw new InvalidOperationException("Invalid panel value."); }
          catch (ArgumentOutOfRangeException) { }
          service.ClearWallpaperPreview();
          await Seen("reveal 0 - -");
          await service.TurnOffGlassAsync();
        });
      await Test("mixing conflicts with a pause lease", Mixing + Wallpaper, GlassState.Unconfirmed);
      await Test("mixing cannot follow a pause lease", Wallpaper + Mixing, GlassState.Unconfirmed);
      await Test("mixing conflicts with a separate connection", Isolated + Mixing, GlassState.Unconfirmed,
        allowSeparateWindow: true);
      await Test("mixing must precede ready", Ready + Mixing, GlassState.Unconfirmed);
      await Test("duplicate mixing refused", Mixing + Mixing, GlassState.Unconfirmed);
      await Test("cancel leaves session running", Isolated + Ready + WaitForStop + Restored, GlassState.Off, async service =>
      {
        await WaitReadyAsync(service);
        service.ConfirmCodexRestart = _ => Task.FromResult(false);
        try
        {
          await service.DisableGlassAsync();
          throw new InvalidOperationException("Missing stop confirmation.");
        }
        catch (OperationCanceledException) when (service.GlassStatus == GlassState.Ready) { }
        service.ConfirmCodexRestart = _ => Task.FromResult(true);
        await service.DisableGlassAsync();
      }, allowSeparateWindow: true);
      await Test("stop during startup", WaitForStop + Restored, GlassState.Off,
        service =>
        {
          service.ConfirmCodexRestart = _ => throw new InvalidOperationException("Unexpected separate window prompt.");
          return service.DisableGlassAsync();
        });
      // No legacy restore script exists yet. Falling through to -RestoreBaseTheme
      // would fail these checks and could touch unrelated wallpaper state.
      await Test("isolated restore only stops glass", Isolated + Ready + WaitForStop + Restored, GlassState.Off,
        async service =>
        {
          await WaitReadyAsync(service);
          if (!service.RestoreGlassOnly) throw new InvalidOperationException("Missing isolated restore scope.");
          await service.RestoreAsync();
        }, allowSeparateWindow: true);
      await Test("pending restore only stops glass", WaitForStop + Restored, GlassState.Off,
        service => service.RestoreAsync());
      foreach (var (line, status) in new[] { ("lost", GlassState.Lost), ("unsupported", GlassState.Unsupported) })
      {
        await Test("isolated " + line + " waits for confirmed shutdown",
          Isolated + Ready + $"[Console]::WriteLine('{line}')\n" + WaitForStop + Restored, status, async service =>
          {
            await WaitAsync(() => !service.GlassActive || service.GlassStatus == status);
            if (!service.GlassIsolated) throw new InvalidOperationException("Degradation closed the independent window.");
            service.ConfirmCodexRestart = _ => Task.FromResult(false);
            try
            {
              await service.DisableGlassAsync();
              throw new InvalidOperationException("Missing confirmation after degradation.");
            }
            catch (OperationCanceledException) when (service.GlassIsolated && service.GlassStatus == status) { }
            service.ConfirmCodexRestart = _ => Task.FromResult(true);
            await service.RestoreAsync();
          }, allowSeparateWindow: true);
      }
      await Test("lost target", Ready + "[Console]::WriteLine('lost')\n" + Restored, GlassState.Lost);
      await Test("unsupported system", "[Console]::WriteLine('unsupported')\n" + Restored + "exit 1", GlassState.Unsupported);
      await Test("runtime degradation", Ready + "[Console]::WriteLine('unsupported')\n" + Restored, GlassState.Unsupported);
      await Test("startup failure", "[Console]::WriteLine('failed')\n" + Restored + "exit 1", GlassState.Failed);
      await Test("startup cleanup missing", "[Console]::WriteLine('failed')\nexit 1", GlassState.Unconfirmed);
      await Test("wallpaper rollback", Wallpaper + "[Console]::WriteLine('failed')\n" + Restored + "exit 1", GlassState.Failed);
      await Test("out of order protocol", Ready + Ready + Restored, GlassState.Unconfirmed);
      await Test("oversized reply", Ready + "[Console]::WriteLine('extra-output-too-long')", GlassState.Unconfirmed);
      await Test("isolated and wallpaper cannot overlap", Isolated + Wallpaper, GlassState.Unconfirmed,
        allowSeparateWindow: true);
      var image = Path.Combine(fixture.FullName, "fixture.png");
      File.WriteAllBytes(image, []);
      const string unexpected = "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'unexpected'), '1')";
      File.WriteAllText(runtime.StartScript, unexpected);
      File.WriteAllText(runtime.RestoreScript, unexpected);
      File.WriteAllText(runtime.ManagerCommandScript, unexpected);
      await Test("deferred refusal preserves the isolated session and wallpaper",
        Isolated + Ready + WaitForStop + Restored, GlassState.Off, async service =>
        {
          await WaitReadyAsync(service);
          async Task ExpectCancelledAsync(Task operation)
          {
            try { await operation.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) when (service.GlassIsolated && service.GlassStatus == GlassState.Ready &&
              !File.Exists(Path.Combine(runtime.ScriptsRoot, "unexpected"))) { return; }
            throw new InvalidOperationException("Wallpaper changed without consent.");
          }

          service.ConfirmCodexRestart = null;
          await ExpectCancelledAsync(service.SetPausedAsync(true));
          var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
          service.ConfirmCodexRestart = _ => decision.Task;
          var pending = service.SetPausedAsync(true);
          if (pending.IsCompleted || service.GlassStatus != GlassState.Ready)
            throw new InvalidOperationException("The operation did not wait for a decision.");
          decision.SetResult(false);
          await ExpectCancelledAsync(pending);

          using var lifetime = new CancellationTokenSource();
          var lateDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
          service.ConfirmCodexRestart = _ => lateDecision.Task;
          var interrupted = service.SetPausedAsync(true, lifetime.Token);
          if (interrupted.IsCompleted) throw new InvalidOperationException("Missing second prompt.");
          lifetime.Cancel();
          await ExpectCancelledAsync(interrupted);
          lateDecision.SetResult(true);
          service.ConfirmCodexRestart = _ => Task.FromResult(true);
          await service.DisableGlassAsync();
        }, allowSeparateWindow: true);
      await Test("missing restoration blocks new sessions and all wallpaper mutations", Isolated + Ready + "exit 1", GlassState.Unconfirmed,
        async service =>
        {
          await WaitAsync(() => !service.GlassActive);
          foreach (var operation in new Func<Task>[]
          {
            () => service.RestoreAsync(),
            () => service.EnableGlassAsync(),
            () => service.StartAsync(),
            () => service.SetPausedAsync(false),
            () => service.SetPausedAsync(true),
            () => service.ApplyWallpaperAsync(image),
            () => service.ApplySavedThemeAsync("fixture"),
            () => service.RestoreActiveSceneAsync(),
            () => service.SaveCurrentThemeAsync("fixture"),
            () => service.SetRevealAsync(50),
            () => service.SetPanelTransparencyAsync(50),
          })
          {
            try
            {
              await operation();
              throw new InvalidOperationException("Unconfirmed cleanup was ignored.");
            }
            catch (InvalidOperationException e) when (e.Message == DreamSkinService.UnconfirmedMessage) { }
          }
          await service.DisableGlassAsync();
          service.Dispose();
        }, allowSeparateWindow: true);
      await Test("stop without acknowledgement blocks the pending wallpaper change",
        Isolated + Ready + WaitForStop + "exit 1", GlassState.Unconfirmed, async service =>
        {
          await WaitReadyAsync(service);
          try
          {
            await service.ApplyWallpaperAsync(image);
            throw new InvalidOperationException("Wallpaper changed despite failed restoration.");
          }
          catch (OperationCanceledException e) when (e.Message == DreamSkinService.UnconfirmedMessage) { }
        }, allowSeparateWindow: true);
      if (File.Exists(Path.Combine(runtime.ScriptsRoot, "unexpected")))
        throw new InvalidOperationException("A wallpaper script ran before restoration was confirmed.");
      await Test("manager disposal", Ready + WaitForStop + Restored, GlassState.Off, async service =>
      {
        await WaitReadyAsync(service);
        service.Dispose();
      });
      await Test("managed wallpaper disposal", Wallpaper + Ready + WaitForStop + Restored, GlassState.Off,
        async service =>
        {
          await WaitReadyAsync(service);
          service.Dispose();
        });

      // A wallpaper command must not run until restoration is acknowledged.
      const string afterRestoration = "if (!(Test-Path (Join-Path $PSScriptRoot 'done'))) {exit 5}";
      File.WriteAllText(runtime.ManagerCommandScript, afterRestoration);
      File.WriteAllText(runtime.StartScript, afterRestoration);
      File.WriteAllText(runtime.RestoreScript, afterRestoration);
      async Task TestSwitch(string name, Func<DreamSkinService, Task> action)
      {
        File.Delete(Path.Combine(runtime.ScriptsRoot, "done"));
        await Test("restore before " + name, Ready + WaitForStop +
          "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'done'), '1')\n" + Restored,
          GlassState.Off, async service =>
          {
            await WaitReadyAsync(service);
            await action(service);
          });
      }
      await TestSwitch("wallpaper pause", service => service.SetPausedAsync(true));
      await TestSwitch("wallpaper switch", service => service.ApplyWallpaperAsync(image));
      await TestSwitch("reapply", service => service.StartAsync());
      await TestSwitch("official appearance", service => service.RestoreAsync());

      var exitMarker = Path.Combine(runtime.ScriptsRoot, "helper-finished");
      File.WriteAllText(Path.Combine(runtime.ScriptsRoot, "native-glass.ps1"),
        ExpectInitial(75, true) + Requested + Isolated +
        "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'helper-id'), [string]$PID)\n" + Ready + WaitForStop +
        "[Threading.Thread]::Sleep(1500)\n[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'helper-finished'), '1')");
      var slow = new GlassController(runtime, _ => Task.CompletedTask, () => { }, TimeSpan.FromMilliseconds(100),
        allowSeparateWindow: true);
      await WaitAsync(() => slow.State == GlassState.Ready);
      using var helper = System.Diagnostics.Process.GetProcessById(
        int.Parse(File.ReadAllText(Path.Combine(runtime.ScriptsRoot, "helper-id"))));
      _ = helper.Handle;
      slow.RequestStop();
      if (await slow.Completion.WaitAsync(TimeSpan.FromSeconds(3)) != GlassState.Unconfirmed || File.Exists(exitMarker))
        throw new InvalidOperationException("The manager waited for late cleanup or incorrectly reported success.");
      await WaitAsync(() => File.Exists(exitMarker));
      // The helper may still hold its working directory after writing the marker.
      await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
      if (helper.ExitCode != 0) throw new InvalidOperationException("The late helper did not exit cleanly.");
      Console.WriteLine("PASS Glass bounded exit leaves the helper free to finish");

      await CheckSceneStartupAsync(fixture.FullName, createDirectoryLink);
      CheckStatusPolling(fixture.FullName, createDirectoryLink);
      await CheckPreferencesAsync(fixture.FullName, createDirectoryLink);
      CheckGlassPreferences(fixture.FullName, createDirectoryLink);
      await CheckPreviewAsync(runtime);
    }
    finally
    {
      // Windows can briefly retain a handle to the helper's working directory
      // after WaitForExitAsync. Only retry ERROR_SHARING_VIOLATION. Persistent
      // locks and all other errors must still fail the test process.
      const int sharingViolation = unchecked((int)0x80070020);
      for (var attempt = 1; ; attempt++)
      {
        try
        {
          fixture.Delete(recursive: true);
          break;
        }
        catch (IOException error) when (error.HResult == sharingViolation && attempt <= 10)
        {
          Console.WriteLine($"Glass fixture cleanup retry {attempt} after a sharing violation.");
          await Task.Delay(TimeSpan.FromMilliseconds(attempt * 100));
        }
      }
    }
  }

  private static void CheckSceneBinding()
  {
    const string port = "GPT_PRISM_SCENE_PORT", hash = "GPT_PRISM_SCENE_URL_SHA256";
    var info = new System.Diagnostics.ProcessStartInfo();
    info.Environment[port] = "1234";
    info.Environment[hash] = "leftover";
    GlassController.BindScene(info, null);
    if (info.Environment.ContainsKey(port) || info.Environment.ContainsKey(hash))
      throw new InvalidOperationException("Inherited a stale scene binding.");
    var source = $"http://127.0.0.1:2345/{new string('a', 48)}/stream.mp4";
    GlassController.BindScene(info, new Uri(source));
    if (info.Environment[port] != "2345" || info.Environment[hash] !=
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(source))) ||
        info.ArgumentList.Count != 0)
      throw new InvalidOperationException("Scene binding must use the port and a digest only.");
    foreach (var invalid in new[] { source.Replace("127.0.0.1", "localhost"), source + "?query",
      source.Replace("2345", "80"), source.Replace("/stream.mp4", "/wrong.mp4") })
    {
      try { GlassController.BindScene(info, new Uri(invalid)); throw new InvalidOperationException("Invalid scene accepted."); }
      catch (InvalidDataException) { }
      if (info.Environment.ContainsKey(port) || info.Environment.ContainsKey(hash))
        throw new InvalidOperationException("Invalid scene kept a previous binding.");
    }
    Console.WriteLine("PASS Glass workers bind only manager scene streams without inheriting endpoints");
  }

  private static async Task CheckConnectionAsync(RuntimeProvisioner runtime)
  {
    const string connected = Requested + Isolated + Owner + Standby;
    const string suspend = "if ([Console]::ReadLine() -cne 'suspend') { exit 20 }\n";
    const string resume = "if ([Console]::ReadLine() -cne 'resume 0') { exit 21 }\n";
    const string sync = """
      function Wait-Marker([string]$Name) {
        [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, "seen-$Name"), '1')
        $wait = [Diagnostics.Stopwatch]::StartNew()
        while (![IO.File]::Exists([IO.Path]::Combine($PSScriptRoot, "release-$Name"))) {
          if ($wait.ElapsedMilliseconds -gt 5000) { exit 22 }
          [Threading.Thread]::Sleep(10)
        }
      }
      """ + "\n";
    var percent = 75;
    var timeout = TimeSpan.FromSeconds(15);
    Task Seen(string marker) => WaitAsync(() => File.Exists(Path.Combine(runtime.ScriptsRoot, "seen-" + marker)));
    void Release(string marker) => File.WriteAllText(Path.Combine(runtime.ScriptsRoot, "release-" + marker), "1");
    static void ExpectBlocked(GlassController controller, GlassState expected)
    {
      if (controller.State != expected || controller.ConnectedOwner != 0 || controller.TryResume() || controller.TrySuspend())
        throw new InvalidOperationException($"Unexpected controller state or command accepted during {expected}.");
    }
    async Task Check(string name, string body, GlassState expected, Func<GlassController, Task>? action = null,
      bool connectOnly = true, Func<CancellationToken, Task>? previewDelay = null)
    {
      Volatile.Write(ref percent, 75);
      File.WriteAllText(Path.Combine(runtime.ScriptsRoot, "native-glass.ps1"),
        ExpectInitial(75, true, connectOnly) + "$ErrorActionPreference = 'Stop'\n" + body);
      var controller = new GlassController(runtime, _ => Task.CompletedTask, () => { },
        transparency: () => Volatile.Read(ref percent), allowSeparateWindow: true, connectOnly: connectOnly,
        previewDelay: previewDelay);
      try
      {
        if (action != null) await action(controller);
        var result = await controller.Completion.WaitAsync(timeout);
        if (result != expected || controller.PausedWallpaper || controller.ConnectedOwner != 0 ||
            !controller.Connection.IsCompletedSuccessfully ||
            ((!connectOnly || action == null) && await controller.Connection != 0))
          throw new InvalidOperationException($"Glass {name} expected {expected} with no active owner, got {result}.");
        Console.WriteLine($"PASS Glass {name}");
      }
      finally
      {
        controller.RequestStop();
        await controller.Completion.WaitAsync(timeout);
      }
    }

    try
    {
      var invalid = new GlassController(runtime, _ => Task.CompletedTask, () => { }, connectOnly: true);
      invalid.RequestStop();
      await invalid.Completion.WaitAsync(timeout);
      throw new InvalidOperationException("Connect-only startup accepted without separate window consent.");
    }
    catch (ArgumentException e) when (e.ParamName == "connectOnly") { }
    await Check("connect-only requires requested", Isolated + Owner + Standby + Restored, GlassState.Unconfirmed);
    await Check("busy before launch", Requested + "[Console]::WriteLine('profile-busy')\n" + Restored, GlassState.ProfileBusy);
    await Check("rejects profile conflict after launch", Requested + Isolated + "[Console]::WriteLine('profile-busy')\n" + Restored, GlassState.Unconfirmed);
    await Check("connect-only requires isolated", Requested + Owner + Standby + Restored, GlassState.Unconfirmed);
    await Check("connect-only rejects wallpaper", Requested + Wallpaper + Ready + Restored, GlassState.Unconfirmed);
    await Check("connect-only rejects reuse failure hints", Requested + NoWindow + Restored, GlassState.Unconfirmed);
    await Check("connect-only requires owner", Requested + Isolated + Standby + Restored, GlassState.Unconfirmed);
    await Check("connect-only rejects duplicate owner", Requested + Isolated + Owner + Owner + Standby + Restored,
      GlassState.Unconfirmed);
    foreach (var id in new[] { "0", "-1", "+1", "01", " 1", "1 ", "2147483648" })
      await Check($"connect-only rejects owner '{id}'",
        Requested + Isolated + $"[Console]::WriteLine('owner {id}')\n" + Standby + Restored, GlassState.Unconfirmed);
    await Check("connect-only cannot start with glass", Requested + Isolated + Owner + Ready + Restored, GlassState.Unconfirmed);
    await Check("connection failure never publishes an owner",
      Requested + Isolated + Owner + "[Console]::WriteLine('failed')\n" + Restored + "exit 1", GlassState.Failed);
    await Check("owner requires connect-only", connected + Restored, GlassState.Unconfirmed, connectOnly: false);
    await Check("ordinary startup rejects standby", Requested + Isolated + Standby + Restored,
      GlassState.Unconfirmed, connectOnly: false);
    await Check("ready cannot report standby without suspend", Requested + Isolated + Ready + Standby + Restored,
      GlassState.Unconfirmed, connectOnly: false);
    await Check("stop before standby withholds the owner",
      sync + Requested + Isolated + Owner + "Wait-Marker stopping\n" + WaitForStop + Standby + Restored,
      GlassState.Off, async c =>
      {
        await Seen("stopping");
        c.RequestStop();
        Release("stopping");
        if (await c.Connection.WaitAsync(timeout) != 0) throw new InvalidOperationException("Exposed an exiting window.");
      });
    await Check("standby cannot report ready without resume",
      sync + connected + "Wait-Marker unsolicited\n" + Ready + Restored, GlassState.Unconfirmed, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        Release("unsolicited");
      });
    await Check("a second standby cannot acknowledge resume",
      connected + resume + Standby + Restored, GlassState.Unconfirmed, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        Volatile.Write(ref percent, 0);
        if (!c.TryResume()) throw new InvalidOperationException("Missing resume request.");
      });
    await Check("stop takes priority during resume",
      connected + resume + "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-pending'), '1')\n" +
      WaitForStop + Restored, GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        Volatile.Write(ref percent, 0);
        if (!c.TryResume()) throw new InvalidOperationException("Missing resume request.");
        await Seen("pending");
        c.RequestStop();
      });
    await Check("managed ready cannot suspend", Requested + Ready + WaitForStop + Restored, GlassState.Off, async c =>
    {
      await WaitAsync(() => c.State == GlassState.Ready);
      ExpectBlocked(c, GlassState.Ready);
      c.RequestStop();
    }, connectOnly: false);
    await Check("ordinary isolated ready can suspend and resume",
      Requested + Isolated + Ready + suspend + Standby + resume + Ready + WaitForStop + Restored, GlassState.Off, async c =>
      {
        await WaitAsync(() => c.State == GlassState.Ready);
        if (!c.TrySuspend()) throw new InvalidOperationException("Could not suspend the isolated window.");
        await WaitAsync(() => c.State == GlassState.Connected);
        Volatile.Write(ref percent, 0);
        if (c.ConnectedOwner != 0 || !c.TryResume()) throw new InvalidOperationException("Unexpected isolated owner or mode.");
        await WaitAsync(() => c.State == GlassState.Ready);
        c.RequestStop();
      }, connectOnly: false);

    const string resume75 = "if ([Console]::ReadLine() -cne 'resume 75') { exit 21 }\n";
    const string eligible = "[Console]::WriteLine('eligible')\n";
    const string withdraw = "[Console]::WriteLine('withdraw')\n";
    await Check("withdraw before ready is invalid", Requested + Isolated + withdraw + Restored,
      GlassState.Unconfirmed);
    await Check("managed helper cannot withdraw", Requested + Ready + withdraw + Restored,
      GlassState.Unconfirmed, connectOnly: false);
    await Check("standby cannot withdraw", connected + withdraw + Restored, GlassState.Unconfirmed,
      async c => { await c.Connection.WaitAsync(timeout); });
    await Check("duplicate withdraw cannot acknowledge suspend",
      Requested + Isolated + Ready + withdraw + suspend + withdraw + Restored,
      GlassState.Unconfirmed, connectOnly: false);
    await Check("withdraw awaits suspend and retains the same connection until explicit resume",
      sync + connected + resume75 + Ready + withdraw + suspend + "Wait-Marker withdraw\n" + Standby +
      resume75 + Ready + WaitForStop + Restored, GlassState.Off, async c =>
      {
        var owner = await c.Connection.WaitAsync(timeout);
        if (owner == 0 || !c.SetConnectedEffect(true)) throw new InvalidOperationException("Resume failed.");
        await Seen("withdraw");
        ExpectBlocked(c, GlassState.Suspending);
        Release("withdraw");
        await WaitAsync(() => c.State == GlassState.Connected);
        if (c.ConnectedOwner != owner || c.Switch.Target || c.RetryGlass || !c.SetConnectedEffect(true))
          throw new InvalidOperationException("Withdrawal lost the connection or left glass on.");
        await WaitAsync(() => c.State == GlassState.Ready);
        c.RequestStop();
      });
    await Check("withdraw does not duplicate the user's suspend",
      connected + resume75 + Ready + suspend + withdraw + Standby + WaitForStop + Restored,
      GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        if (!c.SetConnectedEffect(true)) throw new InvalidOperationException("Resume failed.");
        await WaitAsync(() => c.State == GlassState.Ready);
        if (!c.SetConnectedEffect(false)) throw new InvalidOperationException("Suspend failed.");
        await WaitAsync(() => c.State == GlassState.Connected);
        c.RequestStop();
      });
    await Check("exit wins over withdraw",
      sync + connected + resume75 + Ready + "Wait-Marker withdraw-stop\n" + withdraw + WaitForStop + Restored,
      GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        if (!c.SetConnectedEffect(true)) throw new InvalidOperationException("Resume failed.");
        await Seen("withdraw-stop");
        await WaitAsync(() => c.State == GlassState.Ready);
        c.RequestStop();
        Release("withdraw-stop");
      });
    // Freeze the slider throttle rather than depending on a 50 ms scheduling
    // window. Both control frames must arrive while a preview is queued.
    var delayed = new[]
    {
      new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
      new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
    };
    int delays = 0;
    await Check("suspend and stop preempt a blocked slider throttle across resume",
      connected + resume75 + Ready + "if ([Console]::ReadLine() -cne 'reveal 76') { exit 25 }\n" +
      suspend + Standby + resume75 + Ready + "if ([Console]::ReadLine() -cne 'reveal 77') { exit 26 }\n" +
      WaitForStop + Restored, GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        for (int cycle = 0; cycle < delayed.Length; cycle++)
        {
          Volatile.Write(ref percent, 75);
          if (!c.SetConnectedEffect(true)) throw new InvalidOperationException("Resume failed.");
          await WaitAsync(() => c.State == GlassState.Ready);
          Volatile.Write(ref percent, 76 + cycle);
          c.RequestPreview();
          await delayed[cycle].Task.WaitAsync(timeout);
          Volatile.Write(ref percent, 99);
          c.RequestPreview();
          if (cycle == 0)
          {
            if (!c.SetConnectedEffect(false)) throw new InvalidOperationException("Suspend failed.");
            await WaitAsync(() => c.State == GlassState.Connected);
          }
          else c.RequestStop();
        }
      }, previewDelay: token =>
      {
        delayed[delays++].SetResult();
        return Task.Delay(Timeout.Infinite, token);
      });
    await Check("duplicate surface receipt is invalid",
      Requested + Isolated + eligible + eligible + Owner + Standby + Restored,
      GlassState.Unconfirmed);
    await Check("obsolete compact receipt is invalid",
      Requested + Isolated + "[Console]::WriteLine('compact')\n" + Owner + Standby + Restored,
      GlassState.Unconfirmed);
    await Check("obsolete size retry is invalid",
      connected + resume75 + "[Console]::WriteLine('retry-small')\n" + Restored, GlassState.Unconfirmed, async c =>
      {
        if (await c.Connection.WaitAsync(timeout) == 0 || !c.SetConnectedEffect(true))
          throw new InvalidOperationException("Missing initial resume.");
      });
    await Check("first switch request applies immediately on an eligible window",
      Requested + Isolated + eligible + Owner + Standby + resume75 + Ready + WaitForStop + Restored,
      GlassState.Off, async c =>
      {
        var owner = await c.Connection.WaitAsync(timeout);
        if (owner == 0 || !c.CanReplaceWindow || c.Switch.Target || !c.SetConnectedEffect(true))
          throw new InvalidOperationException("Eligible window did not accept the first request.");
        await WaitAsync(() => c.State == GlassState.Ready);
        if (c.RetryGlass || !c.Switch.Target) throw new InvalidOperationException("Unexpected retry after activation.");
        c.RequestStop();
      });
    await Check("switch reversals coalesce until the previous receipt in both directions",
      sync + connected + resume75 + "Wait-Marker on1\n" + Ready + suspend + "Wait-Marker off1\n" +
      Standby + resume75 + "Wait-Marker on2\n" + Ready + WaitForStop + Restored, GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        if (c.Switch.Target || !c.Switch.CanToggle(false) || !c.SetConnectedEffect(true))
          throw new InvalidOperationException("Connected switch was not available.");
        await Seen("on1");
        foreach (bool value in new[] { false, true, false })
          if (!c.SetConnectedEffect(value) || c.Switch.Target != value || !c.Switch.CanToggle(false) ||
              !c.Switch.Pending || !c.Switch.CanAdjust || c.State != GlassState.Requested)
            throw new InvalidOperationException("Resume lost the user's last selection.");
        Release("on1");
        await Seen("off1");
        if (!c.SetConnectedEffect(true) || !c.Switch.Target || c.State != GlassState.Suspending)
          throw new InvalidOperationException("Suspend could not be reversed.");
        Release("off1");
        await Seen("on2");
        if (!c.SetConnectedEffect(false) || !c.SetConnectedEffect(true))
          throw new InvalidOperationException("Repeated reversals blocked.");
        Release("on2");
        await WaitAsync(() => c.State == GlassState.Ready);
        if (c.Switch.Pending || !c.Switch.Target) throw new InvalidOperationException("Switch did not settle.");
        c.RequestStop();
      });
    await Check("refusal clears pending selections without retrying implicitly",
      sync + connected + resume75 + "Wait-Marker refusal\n[Console]::WriteLine('retry')\n" +
      WaitForStop + Restored, GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        c.SetConnectedEffect(true);
        await Seen("refusal");
        c.SetConnectedEffect(false);
        c.SetConnectedEffect(true);
        Release("refusal");
        await WaitAsync(() => c.RetryGlass);
        if (c.Switch.Pending || c.Switch.Target || !c.Switch.CanToggle(false))
          throw new InvalidOperationException("Refused change left an active switch.");
        c.RequestStop();
      });
    await Check("exit preempts a queued switch reversal",
      sync + connected + resume75 + "Wait-Marker quit\n" + Ready + WaitForStop + Restored,
      GlassState.Off, async c =>
      {
        await c.Connection.WaitAsync(timeout);
        c.SetConnectedEffect(true);
        await Seen("quit");
        c.SetConnectedEffect(false);
        c.RequestStop();
        if (c.Switch.Target || c.Switch.CanToggle(false) || c.SetConnectedEffect(true))
          throw new InvalidOperationException("Stopping controller accepted a new switch.");
        Release("quit");
      });

    await Check("standby, slider reconciliation and two appearance cycles share one helper",
      sync + Requested + Isolated + Owner + "Wait-Marker owner\n" + Standby + resume + "Wait-Marker resume\n" + Ready +
      "if ([Console]::ReadLine() -cne 'reveal 100') { exit 23 }\n" +
      "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-reveal'), '1')\n" +
      suspend + "Wait-Marker suspend\n" + Standby +
      "if ([Console]::ReadLine() -cne 'resume 75') { exit 24 }\n" + Ready + suspend + Standby + WaitForStop + Restored,
      GlassState.Off, async c =>
      {
        await Seen("owner");
        ExpectBlocked(c, GlassState.Requested);
        if (c.Connection.IsCompleted) throw new InvalidOperationException("An owner alone completed the handshake.");
        Release("owner");
        if (await c.Connection.WaitAsync(timeout) != int.MaxValue || c.ConnectedOwner != int.MaxValue || !c.Isolated ||
            !c.MayCloseSeparateWindow || !c.RestoreGlassOnly || c.PausedWallpaper || c.TrySuspend())
          throw new InvalidOperationException("Unexpected standalone connection.");
        Volatile.Write(ref percent, 0);
        c.RequestPreview();
        if (!c.TryResume()) throw new InvalidOperationException("Could not enable glass.");
        ExpectBlocked(c, GlassState.Requested);
        await Seen("resume");
        Volatile.Write(ref percent, 100);
        c.RequestPreview();
        Release("resume");
        await WaitAsync(() => c.State == GlassState.Ready);
        if (c.ConnectedOwner != 0 || c.TryResume()) throw new InvalidOperationException("Duplicate resume accepted.");
        // Queue an update behind the in-flight reveal. It must not crowd out suspend.
        await Seen("reveal");
        Parallel.For(0, 4096, _ => c.RequestPreview());
        if (!c.TrySuspend()) throw new InvalidOperationException("Dropped suspend during drag.");
        ExpectBlocked(c, GlassState.Suspending);
        await Seen("suspend");
        Volatile.Write(ref percent, 75);
        c.RequestPreview();
        Release("suspend");
        await WaitAsync(() => c.State == GlassState.Connected);
        if (c.ConnectedOwner != int.MaxValue || !c.TryResume()) throw new InvalidOperationException("Missing second resume.");
        await WaitAsync(() => c.State == GlassState.Ready);
        if (!c.TrySuspend()) throw new InvalidOperationException("Missing second suspend.");
        await WaitAsync(() => c.State == GlassState.Connected);
        c.RequestStop();
        ExpectBlocked(c, GlassState.Restoring);
      });
    foreach (var (line, state) in new[] { ("lost", GlassState.Lost), ("unsupported", GlassState.Unsupported) })
      await Check($"standby {line} waits for explicit stop", connected + $"[Console]::WriteLine('{line}')\n" +
        WaitForStop + Restored, state, async c =>
        {
          await WaitAsync(() => c.State == state);
          ExpectBlocked(c, state);
          if (await c.Connection.WaitAsync(timeout) != int.MaxValue || !c.MayCloseSeparateWindow)
            throw new InvalidOperationException("Connection history was lost after degradation.");
          c.RequestPreview();
          c.RequestStop();
        });
  }

  private static async Task CheckWindowRetryAsync(RuntimeProvisioner runtime)
  {
    var script = Path.Combine(runtime.ScriptsRoot, "native-glass.ps1");
    var confirmations = 0;
    using var service = new DreamSkinService(runtime) { ConfirmCodexRestart = _ => Task.FromResult(++confirmations == 1) };
    File.WriteAllText(script, ExpectInitial(75) + Requested + NoWindow + Restored);
    await service.EnableGlassAsync();
    await WaitAsync(() => !service.GlassActive);
    if (service.GlassStatus != GlassState.NoWindow || service.GlassIsolated || confirmations != 0)
      throw new InvalidOperationException("The default request did not finish in reuse-only mode.");

    File.WriteAllText(script, ExpectInitial(75, true) + Requested + Isolated + Ready + WaitForStop + Restored);
    await service.EnableGlassAsync(allowSeparateWindow: true);
    await WaitReadyAsync(service);
    if (!service.GlassIsolated) throw new InvalidOperationException("The retry did not allow a separate window.");
    await service.DisableGlassAsync();
    if (service.GlassStatus != GlassState.Off || confirmations != 1)
      throw new InvalidOperationException("Missing confirmation on shutdown of the separate window.");

    File.WriteAllText(script, ExpectInitial(75) + Requested + Ready + WaitForStop + Restored);
    await service.EnableGlassAsync();
    await WaitReadyAsync(service);
    if (service.GlassIsolated) throw new InvalidOperationException("Separate window consent persisted.");
    await service.DisableGlassAsync();
    if (service.GlassStatus != GlassState.Off || confirmations != 1)
      throw new InvalidOperationException("The next request did not revert to reuse-only mode.");
    Console.WriteLine("PASS Glass no-window permits retry and separate window consent applies only once");
  }

  private static void CheckGlassPreferences(string fixture, Action<string, string> createDirectoryLink)
  {
    var directory = Path.Combine(fixture, "glass-settings");
    var path = Path.Combine(directory, GlassPreferences.FileName);
    var runtime = new RuntimeProvisioner(directory);
    using var service = new DreamSkinService(runtime);
    if (service.GlassTransparency != 75) throw new InvalidOperationException("Unexpected glass default.");
    foreach (var invalid in new[] { -1, 101, int.MinValue, int.MaxValue })
    {
      try
      {
        service.PreviewGlassTransparency(invalid);
        throw new InvalidOperationException("Invalid glass transparency accepted.");
      }
      catch (ArgumentOutOfRangeException) { }
    }
    service.PreviewGlassTransparency(0);
    if (service.GlassTransparency != 0 || Directory.Exists(directory) || service.GlassActive)
      throw new InvalidOperationException("A preview changed disk or started a session.");
    Console.WriteLine("PASS Glass defaults and bounded preview without wallpaper, helper or writes");

    service.SaveGlassTransparency();
    using var previous = new DreamSkinService(runtime);
    if (previous.GlassTransparency != 0) throw new InvalidOperationException("Zero did not round-trip.");
    service.PreviewGlassTransparency(35);
    var snapshot = service.GlassTransparency;
    service.PreviewGlassTransparency(100);
    service.SaveGlassTransparency(snapshot);
    using (var saved = new DreamSkinService(runtime))
    {
      if (saved.GlassTransparency != 35 || service.GlassTransparency != 100)
        throw new InvalidOperationException("A later preview replaced a captured slider value.");
    }
    Console.WriteLine("PASS Glass saving a captured slider value leaves the current preview untouched");
    service.SaveGlassTransparency();
    using var reopened = new DreamSkinService(runtime);
    if (reopened.GlassTransparency != 100 || Directory.GetFileSystemEntries(directory).Length != 1)
      throw new InvalidOperationException("Saved glass settings leaked to wallpaper state.");
    Console.WriteLine("PASS Glass explicit save persists 0 and 100 in a single independent file");

    void ExpectSaveFailure(DreamSkinService candidate)
    {
      try { candidate.SaveGlassTransparency(); }
      catch (InvalidOperationException e) when (!e.Message.Contains(fixture, StringComparison.OrdinalIgnoreCase)) { return; }
      throw new InvalidOperationException("An unsafe glass settings write succeeded.");
    }

    var original = File.ReadAllBytes(path);
    previous.PreviewGlassTransparency(33);
    ExpectSaveFailure(previous);
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
      ExpectSaveFailure(service);
    if (!original.SequenceEqual(File.ReadAllBytes(path)) || Directory.GetFileSystemEntries(directory).Length != 1)
      throw new InvalidOperationException("Conflicting save replaced the original or left a temporary file.");
    Console.WriteLine("PASS Glass stale and locked writes preserve the original settings");

    var linked = Path.Combine(fixture, "linked-glass");
    using var redirected = new DreamSkinService(new RuntimeProvisioner(linked));
    createDirectoryLink(linked, directory);
    try
    {
      using var reader = new DreamSkinService(new RuntimeProvisioner(linked));
      if (reader.GlassTransparency != 75) throw new InvalidOperationException("Loaded redirected settings.");
      ExpectSaveFailure(reader);
      ExpectSaveFailure(redirected);
      if (!original.SequenceEqual(File.ReadAllBytes(path))) throw new InvalidOperationException("Modified linked target.");
      Console.WriteLine("PASS Glass settings reject redirected directories on load and save");
    }
    finally { Directory.Delete(linked); }

    foreach (var invalid in new[]
    {
      "", "{", new string(' ', 1025),
      """{"schemaVersion":2,"transparency":10}""",
      """{"schemaVersion":1,"transparency":0,"extra":1}""",
      """{"schemaVersion":1,"transparency":0,"transparency":25}""",
      """{"schemaVersion":1,"transparency":101}""",
      """{"schemaVersion":1,"transparency":-1}""",
      """{"schemaVersion":1,"transparency":"7"}""",
      """{"schemaVersion":1,"transparency":1.5}""",
    })
    {
      File.WriteAllText(path, invalid);
      using var malformed = new DreamSkinService(runtime);
      if (malformed.GlassTransparency != 75) throw new InvalidOperationException("Malformed settings accepted.");
      ExpectSaveFailure(malformed);
      if (File.ReadAllText(path) != invalid) throw new InvalidOperationException("Malformed settings overwritten.");
    }
    Console.WriteLine("PASS Glass invalid, oversized or ambiguous settings are preserved and ignored");
  }

  private static async Task CheckPreviewAsync(RuntimeProvisioner runtime)
  {
    var script = Path.Combine(runtime.ScriptsRoot, "native-glass.ps1");
    var preferences = Path.Combine(runtime.StateRoot, GlassPreferences.FileName);
    using (var initial = new DreamSkinService(runtime))
    {
      initial.PreviewGlassTransparency(0);
      initial.SaveGlassTransparency();
    }
    var saved = File.ReadAllBytes(preferences);
    var marker = Path.Combine(runtime.ScriptsRoot, "seen-");
    // Test-only marker files record what the real stdin pipe delivered. The
    // helper never sends acknowledgements or assumes a wallpaper is present.
    File.WriteAllText(script, ExpectInitial(0, true) + Requested + Isolated + Ready + """
      $ErrorActionPreference = 'Stop'
      $received = [Collections.Generic.List[string]]::new()
      while ($true) {
        $line = [Console]::ReadLine()
        if ($line -ceq 'stop') { break }
        if ($null -eq $line -or $line -cnotmatch '\Areveal (?:0|[1-9][0-9]?|100)\z') { exit 7 }
        $received.Add($line)
        [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-' + $line.Substring(7)), '1')
      }
      if ($null -ne [Console]::ReadLine()) { exit 8 }
      [IO.File]::WriteAllLines([IO.Path]::Combine($PSScriptRoot, 'received'), $received.ToArray())
      [Console]::WriteLine('restored')
      """);
    using var service = new DreamSkinService(runtime) { ConfirmCodexRestart = _ => Task.FromResult(true) };
    await service.EnableGlassAsync(allowSeparateWindow: true);
    await WaitAsync(() => File.Exists(marker + "0"));
    Parallel.For(0, 4096, i => service.PreviewGlassTransparency(1 + i % 70));
    service.PreviewGlassTransparency(100);
    await WaitAsync(() => File.Exists(marker + "100"));
    service.PreviewGlassTransparency(100);
    service.PreviewGlassTransparency(75);
    await WaitAsync(() => File.Exists(marker + "75"));
    await service.DisableGlassAsync();
    var lines = File.ReadAllLines(Path.Combine(runtime.ScriptsRoot, "received"));
    if (lines.Length is < 3 or > 64 || lines[0] != "reveal 0" || lines[^2] != "reveal 100" ||
        lines[^1] != "reveal 75" || lines.Zip(lines.Skip(1)).Any(pair => pair.First == pair.Second) ||
        !saved.SequenceEqual(File.ReadAllBytes(preferences)) || service.GlassStatus != GlassState.Off)
      throw new InvalidOperationException("The glass preview queue lost its latest update or wrote preferences.");
    Console.WriteLine($"PASS Glass isolated preview merged 4096 concurrent changes into {lines.Length} commands including endpoints");

    // The ready-time update follows continue, never preceding it.
    File.WriteAllText(script, ExpectInitial(42) + Requested + Wallpaper + Ready +
      "if ([Console]::ReadLine() -cne 'reveal 42') { exit 9 }\n" +
      "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-ack'), '1')\n" + WaitForStop + Restored);
    service.PreviewGlassTransparency(42);
    await service.EnableGlassAsync();
    await WaitAsync(() => File.Exists(marker + "ack"));
    await service.DisableGlassAsync();
    if (service.GlassStatus != GlassState.Off) throw new InvalidOperationException("Wallpaper handshake overlapped preview.");
    Console.WriteLine("PASS Glass re-enable sends current value only after wallpaper handoff and ready");

    File.WriteAllText(script, ExpectInitial(42, true) + Requested + Isolated + Ready +
      "if ([Console]::ReadLine() -cne 'reveal 42') { exit 10 }\n" +
      "[Console]::WriteLine('lost')\n" + WaitForStop + Restored);
    await service.EnableGlassAsync(allowSeparateWindow: true);
    await WaitAsync(() => service.GlassStatus == GlassState.Lost && service.GlassIsolated);
    service.PreviewGlassTransparency(23);
    await Task.Delay(150);
    await service.DisableGlassAsync();
    if (service.GlassStatus != GlassState.Lost || service.GlassTransparency != 23)
      throw new InvalidOperationException("An inactive preview was sent or lost its in-memory value.");
    Console.WriteLine("PASS Glass degraded session accepts stop and retains subsequent previews only in memory");

    const string delayedReady = """
      $ErrorActionPreference = 'Stop'
      [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-start'), '1')
      $wait = [Diagnostics.Stopwatch]::StartNew()
      while (![IO.File]::Exists([IO.Path]::Combine($PSScriptRoot, 'release'))) {
        if ($wait.ElapsedMilliseconds -gt 5000) { exit 14 }
        [Threading.Thread]::Sleep(20)
      }
      [Console]::WriteLine('ready')
      """ + "\n";
    File.WriteAllText(script, ExpectInitial(23, true) + Requested + Isolated + delayedReady + """
      if ([Console]::ReadLine() -cne 'reveal 99') { exit 11 }
      [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-ready'), '1')
      do {
        $line = [Console]::ReadLine()
        if ($line -ceq 'stop') { break }
        if ($null -eq $line -or $line -cnotmatch '\Areveal (?:0|[1-9][0-9]?|100)\z') { exit 12 }
      } while ($true)
      if ($null -ne [Console]::ReadLine()) { exit 13 }
      [Console]::WriteLine('restored')
      """);
    await service.EnableGlassAsync(allowSeparateWindow: true);
    await WaitAsync(() => File.Exists(marker + "start"));
    service.PreviewGlassTransparency(12);
    await Task.Delay(100);
    service.PreviewGlassTransparency(99);
    File.WriteAllText(Path.Combine(runtime.ScriptsRoot, "release"), "1");
    await WaitAsync(() => File.Exists(marker + "ready"));
    var drag = Task.Run(() => Parallel.For(0, 16384, i => service.PreviewGlassTransparency(i % 101)));
    await Task.WhenAll(drag, service.DisableGlassAsync()).WaitAsync(TimeSpan.FromSeconds(10));
    if (service.GlassStatus != GlassState.Off || !saved.SequenceEqual(File.ReadAllBytes(preferences)))
      throw new InvalidOperationException("Concurrent previews interfered with stop.");
    Console.WriteLine("PASS Glass startup uses the latest preview and concurrent dragging cannot suppress stop");

    File.Delete(marker + "start");
    File.Delete(Path.Combine(runtime.ScriptsRoot, "release"));
    File.WriteAllText(script, ExpectInitial(100, true) + Requested + Isolated + delayedReady +
      "if ([Console]::ReadLine() -cne 'reveal 75') { exit 15 }\n" +
      "[IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'seen-default'), '1')\n" + WaitForStop + Restored);
    service.PreviewGlassTransparency(100);
    await service.EnableGlassAsync(allowSeparateWindow: true);
    await WaitAsync(() => File.Exists(marker + "start"));
    service.PreviewGlassTransparency(75);
    File.WriteAllText(Path.Combine(runtime.ScriptsRoot, "release"), "1");
    await WaitAsync(() => File.Exists(marker + "default"));
    await service.DisableGlassAsync();
    if (service.GlassStatus != GlassState.Off || !saved.SequenceEqual(File.ReadAllBytes(preferences)))
      throw new InvalidOperationException("Reverting to the default during startup failed.");
    Console.WriteLine("PASS Glass starts at the requested transparency and replays a return to 75 during startup");
  }

  private static async Task CheckSceneStartupAsync(string fixture, Action<string, string> createDirectoryLink)
  {
    var root = Directory.CreateDirectory(Path.Combine(fixture, "scene-startup"));
    var runtime = new RuntimeProvisioner(root.FullName);
    Directory.CreateDirectory(runtime.ScriptsRoot);
    var marker = Path.Combine(runtime.ScriptsRoot, "resolved");
    File.WriteAllText(runtime.ManagerCommandScript, """
      param([string]$Action)
      if ($Action -cne 'ResolveScene' -or $args.Count) { exit 7 }
      [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'resolved'), '1')
      [Console]::WriteLine('{"scenePath":null}')
      """);
    using var service = new DreamSkinService(runtime);
    async Task CheckAsync(bool expectedResolver)
    {
      File.Delete(marker);
      if (await service.RestoreActiveSceneAsync() || File.Exists(marker) != expectedResolver)
        throw new InvalidOperationException("Unexpected scene resolution at startup.");
    }

    await CheckAsync(false);
    var directory = root.CreateSubdirectory("active-theme");
    await CheckAsync(false);
    var path = Path.Combine(directory.FullName, "theme.json");
    const string image = """{"schemaVersion":1,"appearance":"none","image":"blank.png"}""";
    const int maxBytes = 1024 * 1024;
    foreach (var theme in new[]
    {
      image, "\uFEFF" + image, image.PadRight(maxBytes),
      """{"schemaVersion":1,"image":"art.JPG","media":{"type":"image"}}""",
      """{"schemaVersion":1,"image":"clip.webm","media":{"type":"video"}}""",
    })
    {
      File.WriteAllText(path, theme);
      await CheckAsync(false);
    }
    Console.WriteLine("PASS startup skips ResolveScene for missing, blank, image and video themes");

    var paused = Path.Combine(root.FullName, "paused");
    File.WriteAllText(path, """{"schemaVersion":1,"image":"cover.png","media":{"type":"scene"}}""");
    File.WriteAllText(paused, "user");
    await CheckAsync(false);
    if (File.ReadAllText(paused) != "user") throw new InvalidOperationException("Pause marker changed.");
    File.Delete(paused);
    await CheckAsync(true);
    Console.WriteLine("PASS startup leaves paused scenes idle and preserves the user pause");

    foreach (var theme in new[]
    {
      """{"schemaVersion":1,"image":"workshop/SCENE.PKG"}""",
      """{"schemaVersion":1,"image":"blank.png","media":{"type":"scene"}}""",
      """{"schemaVersion":1,"image":"art.png","Media":{"Type":"scene"}}""",
      """{"schemaVersion":1,"image":"scene.pkg","image":"blank.png"}""",
      """{"schemaVersion":1,"image":"art.png","media":{"Type":"scene","type":"image"}}""",
      """{"schemaVersion":2,"image":"art.png"}""",
      """{"schemaVersion":1,"image":"art.png","media":[]}""", "{",
    })
    {
      File.WriteAllText(path, theme);
      await CheckAsync(true);
    }
    Console.WriteLine("PASS startup preserves ResolveScene for legacy packages, scene previews and ambiguous themes");

    async Task ExpectRejectedAsync()
    {
      File.Delete(marker);
      try { await service.RestoreActiveSceneAsync(); }
      catch (InvalidOperationException) when (!File.Exists(marker)) { return; }
      throw new InvalidOperationException("Unsafe scene metadata was accepted or passed to PowerShell.");
    }
    File.WriteAllText(path, image.PadRight(maxBytes + 1));
    await ExpectRejectedAsync();
    File.WriteAllText(path, image);
    using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
      await ExpectRejectedAsync();
    var target = root.CreateSubdirectory("other-theme");
    File.WriteAllText(Path.Combine(target.FullName, "theme.json"), image);
    File.Delete(path);
    directory.Delete();
    createDirectoryLink(directory.FullName, target.FullName);
    try { await ExpectRejectedAsync(); }
    finally { Directory.Delete(directory.FullName); }
    Console.WriteLine("PASS startup rejects oversized, locked and redirected scene metadata");
  }

  private static void CheckStatusPolling(string fixture, Action<string, string> createDirectoryLink)
  {
    var root = Directory.CreateDirectory(Path.Combine(fixture, "status-polling"));
    var active = root.CreateSubdirectory("active-theme");
    var path = Path.Combine(active.FullName, "theme.json");
    var state = Path.Combine(root.FullName, "state.json");
    File.WriteAllText(Path.Combine(root.FullName, "paused"), "test");
    File.WriteAllText(Path.Combine(root.FullName, "theme-preferences.json"),
      """{"schemaVersion":1,"themes":{"sample":{"transparency":27}}}""");
    using var service = new DreamSkinService(new RuntimeProvisioner(root.FullName));
    const string theme = """{"schemaVersion":1,"id":"sample","name":"Example","image":"sample.webm","media":{"type":"video","opacity":0.68}}""";
    void ExpectTheme()
    {
      var status = service.GetStatus();
      if (!status.Paused || status.WatcherRunning || status.ActiveTheme != "Example" ||
          status.MediaKind != WallpaperKind.Video || status.MediaPath != Path.Combine(active.FullName, "sample.webm") ||
          status.RevealPercent != 68 || status.PanelTransparencyPercent != 27)
        throw new InvalidOperationException("Unavailable watcher state suppressed a valid active theme.");
    }
    void ExpectNoTheme()
    {
      var status = service.GetStatus();
      if (!status.Paused || status.ActiveTheme != null || status.MediaPath != null || status.MediaKind != null ||
          status.PanelTransparencyPercent != null || status.RevealPercent != 100)
        throw new InvalidOperationException("An invalid or partial theme appeared in status.");
    }

    File.WriteAllText(path, "\uFEFF" + theme);
    foreach (var invalid in new[] { "{", "[]", "{}".PadRight(64 * 1024 + 1) })
    {
      File.WriteAllText(state, invalid);
      ExpectTheme();
    }
    File.WriteAllText(state, "{}");
    using (File.Open(state, FileMode.Open, FileAccess.Read, FileShare.None)) ExpectTheme();
    Console.WriteLine("PASS status keeps the active theme and pause marker when watcher metadata is unavailable");

    File.WriteAllText(path, theme.PadRight(1024 * 1024));
    ExpectTheme();
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) ExpectNoTheme();
    foreach (var invalid in new[]
    {
      "{", theme.PadRight(1024 * 1024 + 1),
      """{"id":"sample","name":"Example","image":"sample.webm","media":{"opacity":"invalid"}}""",
      """{"id":"sample","name":"Example","image":"sample.webm","IMAGE":"wrong.png"}""",
      """{"id":"sample","name":"Example","image":"sample.webm","media":{"type":"image","type":"video"}}""",
    })
    {
      File.WriteAllText(path, invalid);
      ExpectNoTheme();
    }
    var target = root.CreateSubdirectory("other");
    File.WriteAllText(Path.Combine(target.FullName, "theme.json"), theme);
    File.Delete(path);
    active.Delete();
    createDirectoryLink(active.FullName, target.FullName);
    try { ExpectNoTheme(); }
    finally { Directory.Delete(active.FullName); }
    Console.WriteLine("PASS status rejects oversized, ambiguous, locked and redirected themes without partial fields");
  }

  private static async Task CheckPreferencesAsync(string fixture, Action<string, string> createDirectoryLink)
  {
    var settings = Directory.CreateDirectory(Path.Combine(fixture, "sample-state"));
    var active = settings.CreateSubdirectory("active-theme");
    File.WriteAllText(Path.Combine(active.FullName, "theme.json"), """{"id":"sample"}""");
    var path = Path.Combine(settings.FullName, "theme-preferences.json");
    using var normal = new DreamSkinService(new RuntimeProvisioner(settings.FullName));
    await normal.SetPanelTransparencyAsync(64);
    var original = File.ReadAllBytes(path);
    using var preferences = System.Text.Json.JsonDocument.Parse(original);
    if (preferences.RootElement.GetProperty("themes").GetProperty("sample").GetProperty("transparency").GetInt32() != 64)
      throw new InvalidOperationException("Panel transparency was not saved.");
    Console.WriteLine("PASS panel transparency persists in the original state directory");

    const string multiple = """{"schemaVersion":1,"meta":{"test":true},"themes":{"sample":{"transparency":55,"tag":"first"},"other":{"transparency":18.5,"tag":"second"}}}""";
    File.WriteAllText(path, multiple);
    await normal.SetPanelTransparencyAsync(0);
    using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path)))
    {
      var root = saved.RootElement;
      var themes = root.GetProperty("themes");
      if (!root.GetProperty("meta").GetProperty("test").GetBoolean() ||
          themes.GetProperty("sample").GetProperty("transparency").GetInt32() != 0 ||
          themes.GetProperty("sample").GetProperty("tag").GetString() != "first" ||
          themes.GetProperty("other").GetProperty("transparency").GetDouble() != 18.5 ||
          themes.GetProperty("other").GetProperty("tag").GetString() != "second")
        throw new InvalidOperationException("Other theme preferences were overwritten.");
    }
    Console.WriteLine("PASS panel transparency retains other themes, fractional values and extra fields");

    async Task ExpectRejectedAsync()
    {
      try { await normal.SetPanelTransparencyAsync(100); }
      catch (InvalidOperationException) { return; }
      throw new InvalidOperationException("An unsafe preference update succeeded.");
    }
    const int limit = 256 * 1024;
    const string valid = """{"schemaVersion":1,"themes":{}}""";
    const string padded = """{"schemaVersion":1,"themes":{},"extra":""}""";
    foreach (var damaged in new[]
    {
      "", "{", "null", "[]", "{}", """{"schemaVersion":2,"themes":{}}""",
      """{"schemaVersion":1,"schemaVersion":1,"themes":{}}""",
      """{"schemaVersion":1,"themes":[]}""", """{"schemaVersion":1,"themes":{"sample":null}}""",
      """{"schemaVersion":1,"themes":{"sample":{"transparency":1,"transparency":4}}}""",
      """{"schemaVersion":1,"themes":{"sample":{"transparency":"8"}}}""",
      """{"schemaVersion":1,"themes":{"other":{}}}""", """{"schemaVersion":1,"themes":{"other":{"transparency":101}}}""",
      """{"schemaVersion":1,"themes":{"sample":{"transparency":-1}}}""",
      valid.PadRight(limit + 1), padded.Insert(padded.Length - 2, new string('a', limit - padded.Length)),
    })
    {
      File.WriteAllText(path, damaged);
      var before = File.ReadAllBytes(path);
      await ExpectRejectedAsync();
      if (!before.SequenceEqual(File.ReadAllBytes(path))) throw new InvalidOperationException("Invalid settings changed.");
    }
    Console.WriteLine("PASS panel transparency refuses damaged, ambiguous, future and oversized input or output");
    File.WriteAllText(path, valid.PadRight(limit));
    await normal.SetPanelTransparencyAsync(100);
    original = File.ReadAllBytes(path);
    if (!File.ReadAllText(path).Contains("\"transparency\":100", StringComparison.Ordinal))
      throw new InvalidOperationException("A valid 256 KiB preferences file was rejected.");
    using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
      await ExpectRejectedAsync();
    if (!original.SequenceEqual(File.ReadAllBytes(path)) || settings.GetFiles("theme-preferences.json.*.tmp").Length != 0)
      throw new InvalidOperationException("Locked settings changed or staging files were left behind.");
    Console.WriteLine("PASS panel transparency accepts the exact byte limit and refuses locked state");

    var redirected = Path.Combine(fixture, "replaced-state");
    var runtime = new RuntimeProvisioner(redirected);
    runtime.CheckStatePath(runtime.StateRoot);
    using var manager = new DreamSkinService(runtime);
    createDirectoryLink(redirected, settings.FullName);
    try
    {
      var rejected = false;
      try { await manager.SetPanelTransparencyAsync(12); }
      catch (InvalidOperationException) { rejected = true; }
      if (!rejected || !File.ReadAllBytes(path).SequenceEqual(original))
        throw new InvalidOperationException("Redirected preferences were not protected.");
      Console.WriteLine("PASS a redirected manager state directory cannot overwrite preferences");
    }
    finally
    {
      Directory.Delete(redirected);
    }
  }

  private static async Task WaitReadyAsync(DreamSkinService service)
  {
    await WaitAsync(() => service.GlassStatus == GlassState.Ready || !service.GlassActive);
    if (!service.GlassActive) throw new InvalidOperationException("The synthetic helper exited before ready.");
  }

  private static async Task WaitAsync(Func<bool> done)
  {
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (!done()) await Task.Delay(30, timeout.Token);
  }
}
