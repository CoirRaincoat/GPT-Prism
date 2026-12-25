using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Automation;
using Prism.Glass;

internal static class PageMaterialTests
{
  internal static void Run()
  {
    TestProcessIdentity();
    TestFrameSignal();
    TestListener();
    TestNavigation();
    using var output = new AnonymousPipeServerStream(PipeDirection.Out);
    using var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle);
    var commands = new CommandPipe(input);
    Check(commands.MarkReady(true, () => { }));
    foreach (var marked in new[] { false, true })
    foreach (var changed in new[] { false, true })
    foreach (var original in new[] { -1, 0, 1, 2, 3, 4, 5 })
    foreach (var current in new[] { -1, 0, 1, 2, 3, 4, 5 })
    {
      bool active = marked && changed && original == 2;
      Check(PageMaterial.IsReset(marked, changed, original, current) == (active && current == 2));
      int writes = 0, reads = 0, material = current;
      void Repair() => PageMaterial.Repair(marked, changed, original, commands,
        () => { reads++; return material; }, () => { writes++; material = 3; });
      if (active && current is 2 or 3)
      {
        Repair();
        Repair();
        Check(material == 3 && reads == 4 && writes == (current == 2 ? 1 : 0));
      }
      else
      {
        Reject(Repair);
        Check(material == current && writes == 0);
      }
    }
    Console.WriteLine("PASS Page material repair requires an active pin, baseline 2 and an exact reset; 3 is idempotent");

    // The original probe passed, but an intervening window or material
    // change must veto repair. Never retry a failed readback or write.
    Check(PageMaterial.IsReset(true, true, 2, 2));
    int attempts = 0;
    Reject(() => PageMaterial.Repair(true, true, 2, commands, () => throw new InvalidOperationException(), () => attempts++));
    Reject(() => PageMaterial.Repair(true, true, 2, commands, () => 4, () => attempts++));
    Check(attempts == 0);
    Reject(() => PageMaterial.Repair(true, true, 2, commands, () => 2, () => attempts++));
    Check(attempts == 1);
    Reject(() => PageMaterial.Repair(true, true, 2, commands, () => 2, () => { attempts++; throw new InvalidOperationException(); }));
    Check(attempts == 2);
    output.Dispose();
    Check(commands.Stopped.Wait(3000));
    Console.WriteLine("PASS Page repair rechecks after the probe and fails closed on conflicts, lost identity or failed readback");

    foreach (var fullScreen in new[] { false, true })
    {
      TestCommands(true, "suspend", fullScreen);
      TestCommands(false, "stop", fullScreen);
      TestCommands(true, "invalid", fullScreen);
      TestCommands(true, null, fullScreen);
      Console.WriteLine($"PASS {(fullScreen ? "Full-screen" : "Page")} repair preserves previews and cancels before writing on mid-read suspend, stop, EOF or invalid commands");
    }
  }

  private static void TestNavigation()
  {
    // Run the native decision path with a deterministic clock, real command
    // pipe and a synthetic material. No timers or desktop access required.
    void Trial(string scenario, int expectedWrites, int cancelAt = 0, string? command = null, bool conflict = false)
    {
      using var output = new AnonymousPipeServerStream(PipeDirection.Out);
      using var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle);
      var commands = new CommandPipe(input);
      Check(commands.MarkReady(true, () => { }));
      double elapsed = scenario == "expired" ? 1200 : 1;
      int iterations = 0, writes = 0, validations = 0, proofs = 0;
      int value = scenario == "no-edge" ? 2 : 3;
      bool Tick()
      {
        Check(++iterations <= 5);
        elapsed += proofs > 0 ? (scenario == "cold-timeout" ? 900 : 812) :
          scenario == "late" && writes > 0 ? 40 : 1;
        value = scenario == "changed" || (scenario == "second-poll" && writes == 1) ? 4 : 2;
        return scenario != "timer";
      }
      bool Validate()
      {
        if (++validations == cancelAt)
        {
          if (command == null) output.Dispose();
          else output.Write(Encoding.ASCII.GetBytes(command + "\n"));
          Check(commands.Available.Wait(3000) && !commands.CanRepairPage);
        }
        if (scenario == "race" || (scenario == "second-race" && writes == 1)) value = 1;
        if (scenario == "overrun") elapsed = 1201;
        return scenario != "binding";
      }
      void Write()
      {
        Check(commands.CanRepairPage && value == 2);
        writes++;
        if (scenario != "miss") value = 3;
        if ((scenario == "readback" && writes == 1) || (scenario == "second-readback" && writes == 2))
          value = 4;
      }
      int baseline = scenario == "initial" ? -1 : value;
      if (scenario == "first-poll") value = 0;
      if (scenario is "during-binding" or "input-during-binding") value = 2;
      bool cold = scenario.StartsWith("cold", StringComparison.Ordinal);
      bool Run() => NavigationRepair.Run(commands, baseline, () => elapsed, Tick,
        () => scenario != "input-during-binding" && (scenario != "deactivate" || writes == 0) &&
          (scenario != "cold-reply" || proofs == 0),
        () => value, Validate, Write, cold ? () => { Check(writes == 1); proofs++; } : null);
      if (conflict)
      {
        Reject(() => Run());
        Check(scenario == "initial" || value is not (2 or 3));
      }
      else Check(Run() == (expectedWrites > 0));
      Check(writes == expectedWrites);
      Check(proofs == (cold ? 1 : 0));
      if (scenario == "miss") Check(iterations == 1); // no timer between the lost write and retry
      if (cancelAt > 0) Check(!commands.CanRepairPage);
      output.Dispose();
      Check(commands.Stopped.Wait(3000));
    }
    Trial("double", 2);
    Trial("cold", 2);
    Trial("cold-timeout", 1);
    Trial("cold-reply", 1);
    Trial("cold", 1, 2, "suspend");
    long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    Check(Desktop.NavigationAge(stamp - 60000) > 1200);
    Check(Desktop.NavigationAge(stamp + 60000) < -1);
    Trial("during-binding", 2);
    Trial("input-during-binding", 0);
    Trial("miss", 2);
    Trial("miss", 1, 2, "suspend");
    foreach (string s in new[] { "initial", "first-poll", "changed", "race" })
      Trial(s, 0, conflict: true);
    foreach (string s in new[] { "readback", "second-poll", "second-race" })
      Trial(s, 1, conflict: true);
    Trial("second-readback", 2, conflict: true);
    Console.WriteLine("PASS Conflicting material aborts navigation at baseline, poll, locked check and either readback");
    foreach (string s in new[] { "expired", "binding", "no-edge", "timer", "overrun" })
      Trial(s, 0);
    foreach (string s in new[] { "late", "deactivate" }) Trial(s, 1);
    foreach (string? end in new string?[] { "stop", "suspend", "invalid", null })
    {
      Trial("cancel", 0, 1, end);
      Trial("cancel", 1, 2, end);
    }
    Console.WriteLine("PASS Trusted navigation requires a fresh 3 to 2 edge, at most two writes, cancellation wins at both edges");
  }

  private static void TestProcessIdentity()
  {
    // Check only this fixture. No discovery of user processes or windows.
    using var process = Process.GetCurrentProcess();
    var image = process.MainModule!.FileName;
    var created = process.StartTime.ToFileTimeUtc();
    var handle = process.SafeHandle;
    Check(Desktop.MatchesProcessImage(handle, created, image));
    Check(Desktop.MatchesProcessImage(handle, created, image.ToUpperInvariant()));
    Check(!Desktop.MatchesProcessImage(handle, created + 1, image));
    Check(!Desktop.MatchesProcessImage(handle, created, image[..^1]));
    Check(!Desktop.MatchesProcessImage(handle, created, image + ".other"));
    Check(!Desktop.MatchesProcessImage(handle, created, image[..^1] + "?"));
    Check(!Desktop.IsOriginalProcess(process.Id, created, "unrelated", image));
    Check(!Desktop.IsOriginalProcess(0, created, "unrelated", image));
    process.Dispose();
    Check(!Desktop.MatchesProcessImage(handle, created, image));
    Console.WriteLine("PASS Process image, creation time and package must all match on a live handle");
  }

  private static void TestFrameSignal()
  {
    // Synthetic property changes only. Never subscribe to desktop UIA here.
    using var signals = new FrameSignal();
    var first = signals.Pending;
    signals.Notify(AutomationElement.HasKeyboardFocusProperty, false);
    signals.Notify(AutomationElement.IsOffscreenProperty, true);
    signals.Notify(AutomationElement.IsOffscreenProperty, null!);
    Check(!first.IsCompleted);
    signals.Notify(AutomationElement.HasKeyboardFocusProperty, true);
    signals.Notify(AutomationElement.IsOffscreenProperty, false);
    Check(first.IsCompleted && signals.ConsumeActivation() && !signals.ConsumeActivation());
    Check(!signals.Pending.IsCompleted);
    signals.Notify(AutomationElement.IsOffscreenProperty, false);
    Check(signals.ConsumeActivation());

    var resizing = signals.Pending;
    signals.Notify(AutomationElement.BoundingRectangleProperty, default(System.Windows.Rect));
    signals.Notify(AutomationElement.HasKeyboardFocusProperty, true);
    Check(!resizing.IsCompleted);
    signals.Notify(WindowPattern.WindowVisualStateProperty, WindowVisualState.Maximized);
    signals.Notify(AutomationElement.IsOffscreenProperty, false);
    Check(!resizing.IsCompleted && resizing.Wait(3000) && !signals.ConsumeActivation());
    Check(!signals.Pending.IsCompleted);
    var cancelled = signals.Pending;
    signals.Notify(WindowPattern.WindowVisualStateProperty, WindowVisualState.Normal);
    signals.Dispose();
    signals.Notify(AutomationElement.HasKeyboardFocusProperty, true);
    Check(!cancelled.Wait(400));
    Console.WriteLine("PASS Frame activation wakes once, defers to geometry and stays silent after disposal");
  }

  private static void TestListener()
  {
    using var local = new TcpListener(IPAddress.Loopback, 0);
    local.Start();
    var port = ((IPEndPoint)local.LocalEndpoint).Port;
    int owner = Environment.ProcessId;
    bool Owns() => Desktop.OwnsOnlyLoopbackListener(port, owner);
    var clock = Stopwatch.StartNew();
    Check(Owns());
    double cold = clock.Elapsed.TotalMilliseconds;
    var samples = new double[31];
    for (int i = 0; i < samples.Length; i++)
    {
      clock.Restart();
      Check(Owns());
      samples[i] = clock.Elapsed.TotalMilliseconds;
    }
    Array.Sort(samples);
    Check(!Desktop.OwnsOnlyLoopbackListener(port, owner + 1) && !Desktop.OwnsOnlyLoopbackListener(port, 0));
    Check(!Desktop.OwnsOnlyLoopbackListener(0, owner) && !Desktop.OwnsOnlyLoopbackListener(port + 65536, owner));
    Console.WriteLine(FormattableString.Invariant(
      $"PASS Pinned loopback owner only, cold {cold:F3} ms, 31 checks median {samples[15]:F3} ms, max {samples[^1]:F3} ms"));
    using (var duplicate = new TcpListener(IPAddress.Parse("127.0.0.2"), port))
    {
      duplicate.Start();
      Check(!Owns());
      local.Stop();
      Check(!Owns());
    }
    Check(!Owns());
    using var ipv6 = new TcpListener(IPAddress.IPv6Loopback, port);
    ipv6.Server.DualMode = false;
    ipv6.Start();
    Check(!Owns());
    using var again = new TcpListener(IPAddress.Loopback, port);
    again.Start();
    Check(!Owns());
    ipv6.Stop();
    Check(Owns());
    Console.WriteLine("PASS Reject missing listener, other loopback address, duplicate IPv4 and overlapping IPv6 listener");
  }

  private static void TestCommands(bool isolated, string? final, bool fullScreen)
  {
    using var output = new AnonymousPipeServerStream(PipeDirection.Out);
    using var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle);
    var pipe = new CommandPipe(input);
    Check(!pipe.CanRepairPage && pipe.MarkReady(isolated, () => { }) && pipe.CanRepairPage);
    output.Write(Encoding.ASCII.GetBytes("reveal 0\n"));
    int writes = 0, reads = 0;
    Check(pipe.Available.Wait(3000) && pipe.CanRepairPage);
    if (fullScreen)
    {
      Reject(() => PageMaterial.RepairMode(2, pipe, () => 4, () => writes++));
      Check(PageMaterial.RepairMode(2, pipe, () => 2, () => writes++));
    }
    else Check(pipe.TryRepairPage(() => writes++));
    Check(writes == 1 && pipe.Take() == "reveal 0");
    int ReadDuringCancellation()
    {
      Check(++reads == 1);
      if (final == null) output.Dispose();
      else output.Write(Encoding.ASCII.GetBytes(final + "\n"));
      Check(pipe.Available.Wait(3000) && !pipe.CanRepairPage);
      return 2;
    }
    if (fullScreen) Check(!PageMaterial.RepairMode(2, pipe, ReadDuringCancellation, () => writes++));
    else PageMaterial.Repair(true, true, 2, pipe, ReadDuringCancellation, () => writes++);
    Check(reads == 1 && writes == 1 && pipe.Take() == (final ?? "stop"));
    if (final == "suspend") Check(!pipe.CanRepairPage && pipe.MarkStandby(() => { }) && !pipe.CanRepairPage);
    output.Dispose();
    Check(pipe.Stopped.Wait(3000) && !pipe.CanRepairPage);
  }

  private static void Check(bool ok)
  {
    if (!ok) throw new Exception("Page material assertion failed.");
  }

  private static void Reject(Action action)
  {
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new Exception("Unsafe material repair accepted.");
  }
}
