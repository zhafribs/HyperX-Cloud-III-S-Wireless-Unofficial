using System.Diagnostics;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Owns one long-lived <c>pipewire -c &lt;filter-chain.conf&gt;</c> child process.
/// </summary>
internal sealed class PipeWireFilterProcess : IAsyncDisposable
{
    private readonly bool _expectCaptureNode;
    private Process? _process;
    private string? _configPath;
    private string? _pidFilePath;

    public PipeWireFilterProcess(string displayName, string nodeName, bool expectCaptureNode)
    {
        DisplayName = displayName;
        NodeName = nodeName;
        _expectCaptureNode = expectCaptureNode;
    }

    public static string GetPidFilePath(string configPath) =>
        Path.Combine(
            LinuxAudioEnvironment.RuntimeDirectory,
            $"{Path.GetFileNameWithoutExtension(configPath)}.pid");

    /// <summary>
    /// Kills a leftover filter-chain process from an earlier crashed session of this app.
    /// </summary>
    public static void KillOrphanedProcess(string configPath)
    {
        string pidFilePath = GetPidFilePath(configPath);
        try
        {
            if (!File.Exists(pidFilePath))
            {
                return;
            }

            string raw = File.ReadAllText(pidFilePath).Trim();
            File.Delete(pidFilePath);
            if (!int.TryParse(raw, out int pid) || pid <= 1 || pid == Environment.ProcessId)
            {
                return;
            }

            string cmdlinePath = $"/proc/{pid}/cmdline";
            if (!File.Exists(cmdlinePath))
            {
                return;
            }

            string cmdline = File.ReadAllText(cmdlinePath).Replace('\0', ' ');
            if (!cmdline.Contains("pipewire", StringComparison.OrdinalIgnoreCase) ||
                !cmdline.Contains(configPath, StringComparison.Ordinal))
            {
                return;
            }

            using Process orphan = Process.GetProcessById(pid);
            if (!orphan.HasExited)
            {
                orphan.Kill(entireProcessTree: true);
                orphan.WaitForExit(1500);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Best-effort orphan cleanup.
        }
    }

    public string DisplayName { get; }

    public string NodeName { get; }

    public bool IsRunning => _process is { HasExited: false };

    public async Task StartAsync(string configPath, string configContent, CancellationToken cancellationToken = default)
    {
        await StopAsync().ConfigureAwait(false);

        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        Directory.CreateDirectory(LinuxAudioEnvironment.RuntimeDirectory);
        await File.WriteAllTextAsync(configPath, configContent, cancellationToken).ConfigureAwait(false);
        _configPath = configPath;
        _pidFilePath = GetPidFilePath(configPath);

        string pipewirePath = LinuxAudioEnvironment.PipewirePath
            ?? throw new IOException("pipewire was not found in PATH. Install PipeWire to enable PC-side DSP.");

        var startInfo = new ProcessStartInfo
        {
            FileName = pipewirePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(configPath);

        Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new IOException($"Failed to launch {pipewirePath} -c {configPath}.");
        }

        // Drain pipes so the child never blocks on a full stdio buffer.
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        string? stderrTail = null;
        _ = process.StandardError.ReadToEndAsync().ContinueWith(
            task => stderrTail = task.IsCompletedSuccessfully ? task.Result : null,
            TaskScheduler.Default);

        _process = process;
        try
        {
            await File.WriteAllTextAsync(_pidFilePath, process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // PID file is only used for crash cleanup; process still works without it.
        }

        await WaitForNodeOrExitAsync(process, stderrTail, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        Process? process = _process;
        _process = null;
        DeletePidFile();
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Best-effort shutdown.
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Process already gone.
        }
        finally
        {
            process.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private void DeletePidFile()
    {
        string? pidFilePath = _pidFilePath;
        _pidFilePath = null;
        if (pidFilePath is null)
        {
            return;
        }

        try
        {
            if (File.Exists(pidFilePath))
            {
                File.Delete(pidFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private async Task WaitForNodeOrExitAsync(Process process, string? stderrTail, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (process.HasExited)
            {
                throw new IOException(
                    $"PipeWire filter chain '{DisplayName}' exited during startup (code {process.ExitCode}). " +
                    $"{(string.IsNullOrWhiteSpace(stderrTail) ? string.Empty : stderrTail.Trim())}");
            }

            if (await LinuxPactl.HasNodeAsync(NodeName, _expectCaptureNode, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(75, cancellationToken).ConfigureAwait(false);
        }

        await StopAsync().ConfigureAwait(false);
        throw new IOException(
            $"PipeWire filter chain '{DisplayName}' did not register virtual node '{NodeName}' within 3 seconds.");
    }
}
