using System.Diagnostics;

namespace Ungenuity.Audio.Linux;

internal readonly record struct LinuxCommandResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Runs <c>pactl</c> (pipewire-pulse client tools) for endpoint discovery and control.
/// </summary>
internal static class LinuxPactl
{
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(5);

    public static async Task<LinuxCommandResult> RunAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default)
    {
        string pactlPath = LinuxAudioEnvironment.PactlPath
            ?? throw new InvalidOperationException("pactl was not found. Install PipeWire's pulseaudio compatibility tools (pulseaudio or pipewire package).");

        var startInfo = new ProcessStartInfo
        {
            FileName = pactlPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultCommandTimeout);

        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to start pactl.");
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process already exited.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"pactl {string.Join(' ', arguments)} timed out.");
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        return new LinuxCommandResult(process.ExitCode, stdout, stderr);
    }

    public static async Task<string?> GetDefaultSinkAsync(CancellationToken cancellationToken = default) =>
        await GetDefaultAsync("get-default-sink", cancellationToken).ConfigureAwait(false);

    public static async Task<string?> GetDefaultSourceAsync(CancellationToken cancellationToken = default) =>
        await GetDefaultAsync("get-default-source", cancellationToken).ConfigureAwait(false);

    private static async Task<string?> GetDefaultAsync(string verb, CancellationToken cancellationToken)
    {
        try
        {
            LinuxCommandResult result = await RunAsync([verb], cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return null;
            }

            string name = result.StandardOutput.Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public static async Task SetDefaultSinkAsync(string name, CancellationToken cancellationToken = default)
    {
        LinuxCommandResult result = await RunAsync(["set-default-sink", name], cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new IOException($"pactl set-default-sink {name} failed: {result.StandardError.Trim()}");
        }
    }

    public static async Task SetDefaultSourceAsync(string name, CancellationToken cancellationToken = default)
    {
        LinuxCommandResult result = await RunAsync(["set-default-source", name], cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new IOException($"pactl set-default-source {name} failed: {result.StandardError.Trim()}");
        }
    }

    public static async Task<string> ListSinksJsonAsync(CancellationToken cancellationToken = default)
    {
        LinuxCommandResult result = await RunAsync(["-f", "json", "list", "sinks"], cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? result.StandardOutput : "[]";
    }

    public static async Task<string> ListSourcesJsonAsync(CancellationToken cancellationToken = default)
    {
        LinuxCommandResult result = await RunAsync(["-f", "json", "list", "sources"], cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? result.StandardOutput : "[]";
    }

    public static async Task<bool> HasNodeAsync(string nodeName, bool isCapture, CancellationToken cancellationToken = default)
    {
        try
        {
            string json = isCapture
                ? await ListSourcesJsonAsync(cancellationToken).ConfigureAwait(false)
                : await ListSinksJsonAsync(cancellationToken).ConfigureAwait(false);
            return json.Contains($"\"name\":\"{nodeName}\"", StringComparison.Ordinal) ||
                   json.Contains($"\"name\": \"{nodeName}\"", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
