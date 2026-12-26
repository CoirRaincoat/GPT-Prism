using System.Diagnostics;
using System.Text;

namespace CodexDreamSkin.Manager;

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
  public void ThrowIfFailed(string operation)
  {
    if (ExitCode == 0)
    {
      return;
    }

    var detail = FailureHint(StandardError);
    throw new InvalidOperationException(ManagerLanguage.Text(
      $"{operation}失败（退出码 {ExitCode}）。{detail}",
      $"{operation} failed (exit code {ExitCode}). {detail}".TrimEnd()));
  }

  private static string FailureHint(string error)
  {
    // Windows PowerShell -File appends localized source locations, paths and
    // script fragments to terminating errors. Only classify known first lines.
    // Never display either raw stream: stdout can contain private JSON fields.
    using var reader = new StringReader(error.TrimStart());
    var line = reader.ReadLine() ?? "";
    bool Starts(string prefix) => line.StartsWith(prefix, StringComparison.Ordinal);
    return line switch
    {
      "The official OpenAI.Codex Store package is not installed or its identity cannot be validated." or
        "No unique Store registration." or "Unverified Store package." =>
        ManagerLanguage.Text("未找到或无法验证官方 OpenAI.Codex 应用包。请在 Microsoft Store 检查安装和更新。",
          "The official OpenAI.Codex package is missing or could not be verified. Check installation and updates in Microsoft Store."),
      "Another Codex Dynamic Skin install, start, restore, or verify operation is already running." =>
        ManagerLanguage.Text("另一个壁纸操作正在进行，请稍后重试。", "Another wallpaper operation is in progress. Try again shortly."),
      "Prism profile is busy." =>
        ManagerLanguage.Text("Prism 独立配置正在使用中。请保存工作，关闭现有的 Prism 独立窗口后重试。",
          "The Prism profile is in use. Save your work, close the separate Prism window and try again."),
      "Unverified wallpaper state." or "Unverified wallpaper watcher." or
        "Unable to verify and pause the wallpaper session safely." =>
        ManagerLanguage.Text("无法验证现有壁纸会话。请检查是否仍有其他壁纸管理器在运行。",
          "The wallpaper session could not be verified. Check whether another wallpaper manager is running."),
      "Oversized wallpaper state." =>
        ManagerLanguage.Text("壁纸状态文件超过 64 KiB，已停止读取。", "The wallpaper state file exceeds the 64 KiB limit."),
      "Wallpaper activation did not create a new client." or "Could not verify the separate wallpaper window." or
        "Wallpaper window changed." =>
        ManagerLanguage.Text("未能确认独立壁纸窗口。请检查 ChatGPT 窗口后重试。",
          "The separate wallpaper window could not be verified. Check your ChatGPT windows and try again."),
      "Wallpaper window did not close safely." =>
        ManagerLanguage.Text("无法确认壁纸窗口已关闭。请保存工作并检查该窗口是否有待确认的提示。",
          "Wallpaper window closure could not be verified. Save your work and check the window for prompts."),
      _ when Starts("No free loopback port was found between ") =>
        ManagerLanguage.Text("没有可用的本机端口，请稍后重试。", "No local port is available. Try again shortly."),
      _ when Starts("The injector exited during startup.") || Starts("Dream Skin verification failed.") =>
        ManagerLanguage.Text("未能验证壁纸已生效。请检查客户端窗口后重试。", "The wallpaper could not be verified. Check the client window and try again."),
      "Theme image exceeds the 10 MiB limit." =>
        ManagerLanguage.Text("请选择不超过 10 MiB 的图片。", "Choose an image no larger than 10 MiB."),
      "Theme video exceeds the 128 MB limit." =>
        ManagerLanguage.Text("请选择不超过 128 MB 的视频。", "Choose a video no larger than 128 MB."),
      _ when Starts("Image metadata is invalid or exceeds the 16384px / 50MP safety limit:") =>
        ManagerLanguage.Text("图片无效或超过 16384 像素边长或 5000 万像素上限。", "The image is invalid or exceeds 16,384 pixels per side or 50 megapixels."),
      _ when Starts("Image does not exist:") || Starts("Video does not exist:") || Starts("Saved theme was not found:") =>
        ManagerLanguage.Text("找不到所选壁纸或主题，请重新选择。", "The selected wallpaper or theme could not be found. Select it again."),
      _ when Starts("场景流不可用：") =>
        ManagerLanguage.Text("场景流不可用，请重新应用场景壁纸。", "The scene stream is unavailable. Reapply the scene wallpaper."),
      _ => "",
    };
  }
}

// Accumulates partial stream output so a killed or pipe-leaked child still
// yields whatever was written before the failure instead of nothing.
internal sealed class OutputCaptureBuffer(int maxLength = int.MaxValue)
{
  private readonly StringBuilder _builder = new();
  private readonly object _gate = new();

  public void Append(char[] buffer, int count)
  {
    lock (_gate)
    {
      _builder.Append(buffer, 0, Math.Min(count, maxLength - _builder.Length));
    }
  }

  public override string ToString()
  {
    lock (_gate)
    {
      return _builder.ToString();
    }
  }
}

internal sealed class PowerShellRunner
{
  // Manager commands (SetWallpaper/UseTheme/…) are quick file operations.
  public const int DefaultTimeoutMilliseconds = 120_000;
  // Start/restore may close and relaunch Codex plus run renderer verification.
  public const int StartTimeoutMilliseconds = 420_000;
  public const int RestoreTimeoutMilliseconds = 300_000;
  private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(10);

  private readonly RuntimeProvisioner _runtime;
  private readonly string _powershellPath;

  public PowerShellRunner(RuntimeProvisioner runtime)
  {
    _runtime = runtime;
    _powershellPath = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.Windows),
      "System32",
      "WindowsPowerShell",
      "v1.0",
      "powershell.exe");
    if (!File.Exists(_powershellPath))
    {
      throw new FileNotFoundException(
        ManagerLanguage.Text("找不到 Windows PowerShell 5.1。", "Windows PowerShell 5.1 could not be found."),
        _powershellPath);
    }
  }

  public async Task<ProcessResult> RunScriptAsync(
    string script,
    IEnumerable<string> arguments,
    CancellationToken cancellationToken = default,
    bool captureOutput = true,
    int timeoutMilliseconds = DefaultTimeoutMilliseconds)
  {
    var startInfo = new ProcessStartInfo
    {
      FileName = _powershellPath,
      WorkingDirectory = _runtime.PayloadRoot,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    if (captureOutput)
    {
      startInfo.RedirectStandardOutput = true;
      startInfo.RedirectStandardError = true;
      startInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
      startInfo.StandardErrorEncoding = System.Text.Encoding.UTF8;
    }
    startInfo.ArgumentList.Add("-NoProfile");
    startInfo.ArgumentList.Add("-ExecutionPolicy");
    startInfo.ArgumentList.Add("RemoteSigned");
    startInfo.ArgumentList.Add("-File");
    startInfo.ArgumentList.Add(script);
    foreach (var argument in arguments)
    {
      startInfo.ArgumentList.Add(argument);
    }

    startInfo.Environment["DREAMSKIN_LANG"] = ManagerLanguage.EnvironmentValue;
    var nodeDirectory = Path.GetDirectoryName(_runtime.NodePath)!;
    startInfo.Environment["PATH"] = nodeDirectory + Path.PathSeparator +
      (startInfo.Environment.TryGetValue("PATH", out var path) ? path : Environment.GetEnvironmentVariable("PATH"));

    using var process = new Process { StartInfo = startInfo };
    var outputBuffer = new OutputCaptureBuffer();
    // Drain the entire pipe, retaining only the prefix needed for diagnostics.
    var errorBuffer = new OutputCaptureBuffer(512);
    try
    {
      process.Start();
    }
    catch (System.ComponentModel.Win32Exception error)
    {
      // Win32Exception includes the private working directory.
      throw new InvalidOperationException(ManagerLanguage.Text(
        $"无法启动 Windows PowerShell（错误码 {error.NativeErrorCode}）。",
        $"Windows PowerShell could not start (error code {error.NativeErrorCode})."));
    }
    var outputTask = captureOutput
      ? PumpAsync(process.StandardOutput, outputBuffer)
      : Task.CompletedTask;
    var errorTask = captureOutput
      ? PumpAsync(process.StandardError, errorBuffer)
      : Task.CompletedTask;
    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeoutCts.CancelAfter(timeoutMilliseconds);
    var timedOut = false;
    try
    {
      await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      await KillProcessTreeAsync(process).ConfigureAwait(false);
      throw;
    }
    catch (OperationCanceledException)
    {
      timedOut = true;
    }

    if (timedOut)
    {
      await KillProcessTreeAsync(process).ConfigureAwait(false);
      await AwaitDrain(outputTask, errorTask).ConfigureAwait(false);
      var timeoutSeconds = TimeSpan.FromMilliseconds(timeoutMilliseconds).TotalSeconds;
      throw new InvalidOperationException(ManagerLanguage.Text(
        $"PowerShell 未在 {timeoutSeconds:0} 秒内退出，已请求停止。",
        $"PowerShell did not exit within {timeoutSeconds:0} seconds. A stop was requested."));
    }

    // The child exited; its streams normally reach EOF immediately. If some
    // long-lived grandchild still holds the redirected pipe, waiting forever
    // would hang the Manager, so bail out with the partial output instead.
    if (!await AwaitDrain(outputTask, errorTask).ConfigureAwait(false))
    {
      await KillProcessTreeAsync(process).ConfigureAwait(false);
      await AwaitDrain(outputTask, errorTask).ConfigureAwait(false);
    }

    var exitCode = process.HasExited ? SafeExitCode(process) : -1;
    return new ProcessResult(
      exitCode,
      outputBuffer.ToString(),
      errorBuffer.ToString());
  }

  private static int SafeExitCode(Process process)
  {
    try
    {
      return process.ExitCode;
    }
    catch
    {
      return -1;
    }
  }

  // Returns true when both pumps finished (EOF reached), false when abandoned.
  private static async Task<bool> AwaitDrain(Task outputTask, Task errorTask)
  {
    var drain = Task.WhenAll(outputTask, errorTask);
    var finished = await Task.WhenAny(drain, Task.Delay(DrainGrace)).ConfigureAwait(false);
    return finished == drain;
  }

  private static async Task KillProcessTreeAsync(Process process)
  {
    try
    {
      if (!process.HasExited)
      {
        process.Kill(entireProcessTree: true);
      }
    }
    catch
    {
      // Already gone or access denied; nothing further to reclaim here.
    }
    try
    {
      await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
    }
    catch
    {
      // WaitForExitAsync on a killed process should return promptly.
    }
  }

  private static async Task PumpAsync(StreamReader reader, OutputCaptureBuffer buffer)
  {
    var chunk = new char[4096];
    try
    {
      while (true)
      {
        var read = await reader.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
        if (read <= 0)
        {
          return;
        }
        buffer.Append(chunk, read);
      }
    }
    catch
    {
      // The stream died with the process (kill/pipe break); keep what we have.
    }
  }
}
