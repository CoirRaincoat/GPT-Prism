using System.Reflection;

namespace CodexDreamSkin.Manager;

internal static class Program
{
  private const string MutexName = @"Local\CodexDreamSkin.Manager";
  private const string ShowEventName = @"Local\GPT-Prism.Manager.Show";

  [STAThread]
  private static int Main(string[] args)
  {
    var stage = "WinForms";
    try
    {
      // Fallback if the host ignores the manifest. Set DPI before any window.
      Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
      Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);

      if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
      {
        // A local build can share a version with an installed runtime. Never
        // extract the test payload into the user's installation.
        return SelfTest.Run();
      }

      stage = "single-instance";
      var minimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
      // Open the event first so requests during startup survive until Shown.
      using var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
      using var mutex = new Mutex(true, MutexName, out var createdNew);
      if (!createdNew)
      {
        if (!minimized) showRequest.Set();
        return 0;
      }

      stage = "runtime";
      var runtime = new RuntimeProvisioner();
      runtime.EnsureExtracted();

      stage = "workbench";
      var settings = new SettingsStore();
      using var service = new DreamSkinService(runtime);
      Rectangle? previousBounds = null;
      var previousState = FormWindowState.Normal;
      var searchText = string.Empty;
      string? selectedWallpaper = null;
      var showParameters = false;
      while (true)
      {
        using var form = new MainForm(service, settings, minimized)
        {
          RestoreSceneOnShow = previousBounds is null,
          SearchText = searchText,
          InitialWallpaperPath = selectedWallpaper,
          OpenParameters = showParameters,
        };
        if (previousBounds is { } bounds)
        {
          form.StartPosition = FormStartPosition.Manual;
          form.Bounds = bounds;
          form.WindowState = previousState;
        }
        var reopenBounds = form.Bounds;
        var reopenState = form.WindowState;
        form.FormClosing += (_, _) =>
        {
          reopenState = form.WindowState;
          reopenBounds = reopenState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
          searchText = form.SearchText;
          selectedWallpaper = form.SelectedWallpaperPath;
          showParameters = form.ParametersOpen;
        };
        RunForm(form, showRequest);
        if (form.RequestedLanguage is not { } language)
        {
          break;
        }
        ManagerLanguage.RefreshSelection(language);
        previousBounds = reopenBounds;
        previousState = reopenState;
        minimized = false;
      }
      return 0;
    }
    catch (Exception exception)
    {
      LogFailure(stage, exception);
      return 1;
    }
  }

  private static void RunForm(MainForm form, EventWaitHandle showRequest)
  {
    void OnShowRequest(object? state, bool timedOut)
    {
      try
      {
        form.BeginInvoke((Action)(() =>
        {
          if (!form.IsDisposed && !form.Disposing) form.ShowManager();
        }));
      }
      catch (InvalidOperationException)
      {
        // A callback already queued at shutdown can outlive the window handle.
      }
    }

    // Keep the session event across language changes, but only dispatch to
    // the current window. A hidden tray window still pumps UI messages.
    RegisteredWaitHandle? listener = null;
    form.Shown += (_, _) => listener = ThreadPool.RegisterWaitForSingleObject(
      showRequest, OnShowRequest, null, Timeout.Infinite, executeOnlyOnce: false);
    try
    {
      Application.Run(form);
    }
    finally
    {
      listener?.Unregister(null);
    }
  }

  private static void LogFailure(string stage, Exception exception)
  {
    try
    {
      var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      if (!Path.IsPathFullyQualified(local)) return;
      var directory = Path.Combine(local, "GPT-Prism");
      var logPath = Path.Combine(directory, "manager-error.log");
      RuntimeProvisioner.RejectRedirection(logPath);
      Directory.CreateDirectory(directory);
      RuntimeProvisioner.RejectRedirection(logPath);
      // Messages and stack traces can contain private paths or user input.
      File.AppendAllText(logPath,
        $"[{DateTimeOffset.Now:O}] {stage} {exception.GetType().Name} 0x{exception.HResult:X8}\r\n");
    }
    catch
    {
      // A missing or unsafe log destination must not change the exit code.
    }
  }
}

internal static class SelfTest
{
  public static int Run()
  {
    try
    {
      var directory = Directory.CreateTempSubdirectory("gpt-prism-self-test-");
      try
      {
        var runtime = new RuntimeProvisioner(directory.FullName);
        runtime.EnsureExtracted();
        if (!WallpaperCatalog.IsSupported("sample.mp4") ||
            !WallpaperCatalog.IsSupported("sample.webp") ||
            WallpaperCatalog.IsSupported("sample.exe"))
        {
          return 2;
        }

        if (Assembly.GetExecutingAssembly().GetName().Version is null)
        {
          return 3;
        }
        if (!RunnerReportsSafeErrors(runtime)) return 6;
        return RunnerReturnsAfterParentExit(runtime) ? 0 : 5;
      }
      finally
      {
        directory.Delete(recursive: true);
      }
    }
    catch
    {
      return 4;
    }
  }

  private static bool RunnerReportsSafeErrors(RuntimeProvisioner runtime)
  {
    // Exercise Windows PowerShell's real -File error formatter with no Appx
    // discovery or client startup. All files are in the temporary payload.
    var script = Path.Combine(runtime.ScriptsRoot, "runner-error.ps1");
    File.WriteAllText(script, """
      param([string]$Title)
      $ErrorActionPreference = 'Stop'
      [Console]::OutputEncoding = $OutputEncoding = [Text.UTF8Encoding]::new($false)
      . (Join-Path $PSScriptRoot 'common-windows.ps1')
      function Get-DreamSkinRegisteredCodexInstalls { @() }
      [pscustomobject]@{ title = $Title } | ConvertTo-Json -Compress
      Get-DreamSkinCodexInstall
      """, new System.Text.UTF8Encoding(false));
    const string title = "测试壁纸 $name & 'private'";
    var result = new PowerShellRunner(runtime)
      .RunScriptAsync(script, new[] { "-Title", title }, timeoutMilliseconds: 10_000)
      .GetAwaiter().GetResult();
    if (result.ExitCode != 1 || result.StandardError.Contains('\uFFFD') ||
        string.IsNullOrEmpty(result.StandardOutput)) return false;
    using var json = System.Text.Json.JsonDocument.Parse(result.StandardOutput);
    if (json.RootElement.GetProperty("title").GetString() != title) return false;

    static string Message(ProcessResult result)
    {
      try { result.ThrowIfFailed("Test"); }
      catch (InvalidOperationException error) { return error.Message; }
      return "";
    }

    var previous = ManagerLanguage.Selection;
    try
    {
      ManagerLanguage.RefreshSelection(LanguagePreference.Chinese);
      var chinese = Message(result);
      ManagerLanguage.RefreshSelection(LanguagePreference.English);
      var english = Message(result);
      const string trace = "private\\path.ps1\r\n+ CategoryInfo : private";
      return chinese.Contains("无法验证官方 OpenAI.Codex") && english.Contains("could not be verified") &&
        !new[] { chinese, english }.Any(text => text.Contains('\n') || text.Contains("private") || text.Contains(".ps1")) &&
        Message(new ProcessResult(1, title, "Prism profile is busy.\r\n" + trace)).Contains("profile is in use") &&
        Message(new ProcessResult(7, title, trace)) == "Test failed (exit code 7)." &&
        Message(new ProcessResult(7, title, "")) == "Test failed (exit code 7)." &&
        Message(new ProcessResult(0, title, trace)) == "";
    }
    finally
    {
      ManagerLanguage.RefreshSelection(previous);
    }
  }

  private static bool RunnerReturnsAfterParentExit(RuntimeProvisioner runtime)
  {
    var temporary = Path.Combine(
      Path.GetTempPath(),
      "codex-dream-skin-runner-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temporary);
    var script = Path.Combine(temporary, "parent-exits-first.ps1");
    int? childProcessId = null;
    try
    {
      File.WriteAllText(
        script,
        """
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $stdout = Join-Path $PSScriptRoot 'child-stdout.log'
        $stderr = Join-Path $PSScriptRoot 'child-stderr.log'
        $pidFile = Join-Path $PSScriptRoot 'child.pid'
        $child = Start-Process -FilePath $powershell -ArgumentList @(
          '-NoProfile', '-Command', 'Start-Sleep -Seconds 5'
        ) -WindowStyle Hidden -PassThru `
          -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        Set-Content -LiteralPath $pidFile -Value $child.Id -Encoding Ascii
        """,
        new System.Text.UTF8Encoding(false));

      using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(8));
      var stopwatch = System.Diagnostics.Stopwatch.StartNew();
      var result = new PowerShellRunner(runtime)
        .RunScriptAsync(
          script,
          Array.Empty<string>(),
          cancellation.Token,
          captureOutput: false)
        .GetAwaiter()
        .GetResult();
      stopwatch.Stop();

      var pidFile = Path.Combine(temporary, "child.pid");
      if (File.Exists(pidFile) &&
          int.TryParse(File.ReadAllText(pidFile).Trim(), out var parsedProcessId))
      {
        childProcessId = parsedProcessId;
      }

      return result.ExitCode == 0 &&
        childProcessId.HasValue &&
        stopwatch.Elapsed < TimeSpan.FromSeconds(3);
    }
    finally
    {
      if (childProcessId.HasValue)
      {
        try
        {
          using var child = System.Diagnostics.Process.GetProcessById(childProcessId.Value);
          if (!child.HasExited &&
              child.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
          {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(1000);
          }
        }
        catch
        {
          // The short-lived test child may have already exited.
        }
      }
      Directory.Delete(temporary, true);
    }
  }
}
