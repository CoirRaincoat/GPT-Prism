using CodexDreamSkin.Manager;

internal static class ConnectionTests
{
  // Exercise the real service and pipe, with no installed client or real
  // close requests. The synthetic peer owns a single fake window.
  private const string Start = """
    param([string]$Transparency, [switch]$AllowSeparateWindow, [switch]$ConnectOnly, [switch]$ReleaseBackground, [int]$RestartOwner = 0)
    if (!$ConnectOnly -or !$AllowSeparateWindow -or !$ReleaseBackground) { exit 3 }
    if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'MTA') { exit 9 }
    [Console]::WriteLine('requested')
    if ($RestartOwner) {
      if ($RestartOwner -ne 125) { exit 10 }
      [Console]::WriteLine('restart-ready')
      $permission = [Console]::ReadLine()
      if ($permission -ceq 'stop') { [Console]::WriteLine('restored'); exit 0 }
      if ($permission -cne 'continue' -or !(Test-Path -LiteralPath (Join-Path $PSScriptRoot closed))) { exit 11 }
    }
    [Console]::WriteLine('isolated')
    [Console]::WriteLine('pid 421')
    [Console]::WriteLine('port 19335')

    """;
  private const string Standby = """
    [Console]::WriteLine('owner 421')
    [Console]::WriteLine('standby')

    """;
  private const string Connected = "[Console]::WriteLine('eligible')\n" + Standby;
  private const string Stop = """
    if ([Console]::ReadLine() -cne 'stop') { exit 4 }
    [Console]::WriteLine('restored')
    """;

  private static async Task WaitFor(Func<bool> done)
  {
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    while (!done()) await Task.Delay(20, timeout.Token);
  }

  public static async Task RunAsync()
  {
    var folder = Directory.CreateTempSubdirectory("prism-connection-");
    try
    {
      var runtime = new RuntimeProvisioner(folder.FullName);
      Directory.CreateDirectory(runtime.ScriptsRoot);
      Directory.CreateDirectory(Path.GetDirectoryName(runtime.NodePath)!);
      File.WriteAllBytes(runtime.NodePath, []);
      var script = Path.Combine(runtime.ScriptsRoot, "native-glass.ps1");
      bool allow = false, closeAllowed = true;
      int captures = 0, prompts = 0, requests = 0;
      var marker = Path.Combine(runtime.ScriptsRoot, "closed");
      using var service = new DreamSkinService(runtime)
      {
        CaptureRestartWindow = () =>
        {
          captures++;
          return new DreamSkinService.RestartWindow(125, allowed =>
          {
            if (!allow || prompts == 0 || !allowed()) throw new Exception("Unverified window close.");
            requests++;
            return closeAllowed;
          }, () => { if (closeAllowed) File.WriteAllText(marker, "1"); return closeAllowed; });
        },
        ConfirmCodexRestart = _ => { prompts++; return Task.FromResult(allow); },
      };
      async Task ExpectCancellation(Func<Task> action)
      {
        try { await action(); }
        catch (OperationCanceledException) { return; }
        throw new Exception("A declined or failed operation succeeded.");
      }

      await ExpectCancellation(() => service.ConnectWindowAsync(true));
      if (service.GlassActive || prompts != 1 || captures != 1 || requests != 0)
        throw new Exception("Restart cancellation changed client state.");
      Console.WriteLine("PASS Restart declined before launch");

      allow = true;
      File.WriteAllText(script, Start[..Start.IndexOf("if ($RestartOwner)", StringComparison.Ordinal)] + "[Console]::WriteLine('failed')\n[Console]::WriteLine('restored')");
      await ExpectCancellation(() => service.ConnectWindowAsync(true));
      await WaitFor(() => !service.GlassActive);
      if (requests != 0 || service.GlassStatus != GlassState.Failed)
        throw new Exception("Failed replacement affected original.");
      Console.WriteLine("PASS Preflight failure preserves the original window");

      // A fixed profile can be in use before the original window is closed.
      // Refuse a second profile, preserve the original, and allow a retry.
      File.WriteAllText(script, Start[..Start.IndexOf("if ($RestartOwner)", StringComparison.Ordinal)] +
        "[Console]::WriteLine('profile-busy')\n[Console]::WriteLine('restored')\nexit 1");
      using (var busy = new DreamSkinService(runtime)
      {
        CaptureRestartWindow = () => new DreamSkinService.RestartWindow(125, _ =>
          { requests++; return true; }, () => true),
        ConfirmCodexRestart = _ => Task.FromResult(true),
      })
      {
        try { await busy.ConnectWindowAsync(true); throw new Exception("Busy profile was accepted."); }
        catch (OperationCanceledException ex) when (ex.Message == DreamSkinService.ProfileBusyMessage) { }
        await WaitFor(() => !busy.GlassActive);
        if (requests != 0 || busy.GlassStatus != GlassState.ProfileBusy || !busy.GlassSwitch.CanConnect)
          throw new Exception("A profile conflict closed the original or locked the switch.");
      }
      Console.WriteLine("PASS Busy fixed profile leaves original running and permits retry");

      File.WriteAllText(script, Start + Connected + """
        foreach ($v in 0, 100, 67) {
          if ([Console]::ReadLine() -cne "resume $v") { exit 5 }
          [Console]::WriteLine('ready')
          if ([Console]::ReadLine() -cne 'suspend') { exit 6 }
          [Console]::WriteLine('standby')
        }

        """ + Stop);
      await service.ConnectWindowAsync(true);
      if (requests != 1 || prompts != 3 || !service.GlassIsolated || service.GlassEnabled ||
          service.GlassStatus != GlassState.Connected) throw new Exception("Restart did not establish standby.");
      allow = false;
      foreach (int percent in new[] { 0, 100, 67 })
      {
        service.PreviewGlassTransparency(percent);
        await service.EnableGlassAsync();
        await WaitFor(() => service.GlassEnabled);
        await service.TurnOffGlassAsync();
        await WaitFor(() => service.GlassStatus == GlassState.Connected);
        if (service.GlassEnabled || !service.GlassIsolated || prompts != 3 || requests != 1)
          throw new Exception("Appearance change affected the window.");
      }
      await ExpectCancellation(() => service.DisableGlassAsync());
      if (service.GlassStatus != GlassState.Connected) throw new Exception("Declined disconnect lost the window.");
      allow = true;
      await service.DisableGlassAsync();
      if (service.GlassActive || service.GlassStatus != GlassState.Off || prompts != 5)
        throw new Exception("Disconnect did not finish.");
      Console.WriteLine("PASS Original closed and verified before launch, three toggles, declined and confirmed disconnect");

      File.WriteAllText(script, Start + Connected + Stop);
      File.Delete(marker);
      closeAllowed = false;
      try { await service.ConnectWindowAsync(true); throw new Exception("Changed original reported closed."); }
      catch (InvalidOperationException) when (requests == 2) { }
      await WaitFor(() => !service.GlassActive);
      if (File.Exists(marker) || service.GlassStatus != GlassState.Off) throw new Exception("Unconfirmed close launched a window.");
      var prior = captures;
      await service.ConnectWindowAsync(false);
      if (prior != captures || requests != 2 || service.GlassStatus != GlassState.Connected)
        throw new Exception("Separate launch used a restart target.");
      await service.DisableGlassAsync();
      Console.WriteLine("PASS Changed original vetoes close, separate launch never requests close");

      File.WriteAllText(script, Start + Standby + """
        if ([Console]::ReadLine() -cne 'resume 67') { exit 7 }
        [Console]::WriteLine('retry')
        if ([Console]::ReadLine() -cne 'resume 67') { exit 8 }
        [Console]::WriteLine('ready')

        """ + Stop);
      await service.ConnectWindowAsync(false);
      if (service.GlassStatus != GlassState.Connected) throw new Exception("Missing standby.");
      await service.EnableGlassAsync();
      await WaitFor(() => service.RetryGlass);
      await service.EnableGlassAsync();
      await WaitFor(() => service.GlassEnabled);
      await service.DisableGlassAsync();
      if (service.GlassStatus != GlassState.Off) throw new Exception("Recovery failed.");
      Console.WriteLine("PASS Separate standby retries after clean refusal");

      if (service.GlassSwitch.CanToggle(false) || !service.GlassSwitch.CanAdjust ||
          !service.GlassSwitch.CanConnect || !service.GlassSwitch.CanToggle(true) || service.SetConnectedGlass(true))
        throw new Exception("Offline adjustment or connection requirement changed.");
      Console.WriteLine("PASS Offline switch requires a connection but transparency stays available");

      File.WriteAllText(script, Start + Connected + Stop);
      await service.ConnectWindowAsync(false);
      int beforeExit = prompts;
      allow = false;
      await service.RequestManagerExitAsync();
      await service.RequestManagerExitAsync();
      await ExpectCancellation(() => service.EnableGlassAsync());
      await WaitFor(() => !service.GlassActive);
      if (prompts != beforeExit || requests != 2 || service.GlassStatus != GlassState.Off)
        throw new Exception("Exit prompted again or affected an unrelated window.");
      Console.WriteLine("PASS Direct exit requests verified cleanup once without a second confirmation");

      // The desktop can change after the initial restart decision but before
      // the final HWND check. Exiting during that interval must veto the post.
      var inspecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      using var release = new ManualResetEventSlim();
      using var race = new DreamSkinService(runtime)
      {
        CaptureRestartWindow = () => new DreamSkinService.RestartWindow(125, connected =>
        {
          inspecting.SetResult();
          if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
          if (!connected()) return false;
          requests++;
          return true;
        }, () => true),
        ConfirmCodexRestart = _ => Task.FromResult(true),
      };
      var restarting = race.ConnectWindowAsync(true);
      await inspecting.Task.WaitAsync(TimeSpan.FromSeconds(10));
      var drain = race.RequestManagerExitAsync();
      if (drain.IsCompleted) throw new Exception("Exit abandoned the pending operation.");
      release.Set();
      try { await restarting; throw new Exception("Exit failed to veto restart."); }
      catch (InvalidOperationException) when (requests == 2) { }
      await drain.WaitAsync(TimeSpan.FromSeconds(10));
      await WaitFor(() => !race.GlassActive);
      if (race.GlassStatus != GlassState.Off) throw new Exception("Replacement was not cleaned up.");
      Console.WriteLine("PASS Exit during restart inspection drains the operation and preserves the original");

      // No restoration message is sent. A real live port must veto local
      // recovery even for an absent PID. No unrelated instance is touched.
      using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
      listener.Start();
      int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
      var peer = (Start + Standby + "if ([Console]::ReadLine() -cne 'stop') { exit 4 }")
        .Replace("421", "2147483646").Replace("19335", port.ToString());
      File.WriteAllText(script, peer);
      using var retry = new DreamSkinService(runtime) { ConfirmCodexRestart = _ => Task.FromResult(true) };
      await retry.ConnectWindowAsync(false);
      await ExpectCancellation(() => retry.DisableGlassAsync());
      if (retry.GlassStatus != GlassState.Unconfirmed) throw new Exception("Lost receipt was ignored.");
      try { await retry.RecheckGlassAsync(); throw new Exception("Live endpoint was ignored."); }
      catch (InvalidOperationException) when (retry.GlassStatus == GlassState.Unconfirmed) { }
      listener.Stop();
      await retry.RecheckGlassAsync();
      if (retry.GlassStatus != GlassState.Off || !retry.GlassSwitch.CanConnect)
        throw new Exception("Clean recheck did not unlock connection.");
      Console.WriteLine("PASS Unconfirmed isolated app stays locked until its process and endpoint are gone");

      File.WriteAllText(script, peer + "\nStart-Sleep -Milliseconds 1600\n");
      var late = new GlassController(runtime, _ => Task.CompletedTask, () => { },
        exitTimeout: TimeSpan.FromMilliseconds(120), allowSeparateWindow: true, connectOnly: true);
      await late.Connection.WaitAsync(TimeSpan.FromSeconds(10));
      late.RequestStop();
      if (await late.Completion != GlassState.Unconfirmed || !late.CanRecheck || late.IsReleased())
        throw new Exception("Late worker was not guarded.");
      await WaitFor(late.IsReleased);
      Console.WriteLine("PASS Delayed worker remains guarded while running and permits verification after exit");

      File.WriteAllText(script, Start + Connected + """
        if ([Console]::ReadLine() -cne 'resume 75') { exit 12 }
        [Console]::WriteLine('ready')

        """ + Stop);
      await retry.ConnectWindowAsync(false, enableGlass: true);
      await WaitFor(() => retry.GlassEnabled);
      await retry.DisableGlassAsync();
      if (retry.GlassStatus != GlassState.Off) throw new Exception("One-click appearance failed.");
      Console.WriteLine("PASS Confirming the offline switch connects and then enables the effect");
    }
    finally { folder.Delete(recursive: true); }
  }
}
