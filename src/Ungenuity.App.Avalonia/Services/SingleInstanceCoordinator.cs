using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Ungenuity.Presentation.Services;

namespace Ungenuity.App.Avalonia.Services;

/// <summary>
/// Command bytes used by the Unix single-instance control socket.
/// </summary>
public static class SingleInstanceCommands
{
    public const byte Activate = 0x01;
    public const byte ToggleMicMute = 0x10;
    public const byte ToggleSidetone = 0x11;
    public const byte ToggleEqBypass = 0x12;
    public const byte ToggleRnNoise = 0x13;
    public const byte Quit = 0x15;
    public const byte Ack = 0x06;
}

/// <summary>
/// Coordinates single-instance ownership across Windows (named <see cref="Mutex"/> +
/// <see cref="EventWaitHandle"/>) and Unix/Linux (exclusive lock file + Unix domain socket IPC).
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    public const string DefaultChannelName = "Ungenuity.SingleInstance";
    public static readonly TimeSpan DefaultSignalTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly ISingleInstanceBackend _backend;
    private int _disposed;

    private SingleInstanceCoordinator(ISingleInstanceBackend backend)
    {
        _backend = backend;
    }

    public bool IsPrimaryInstance => _backend.IsPrimaryInstance;

    public static SingleInstanceCoordinator Acquire(string channelName = DefaultChannelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);

        return OperatingSystem.IsWindows()
            ? AcquireWindows(channelName)
            : AcquireUnixIpc(channelName);
    }

    [SupportedOSPlatform("windows")]
    internal static SingleInstanceCoordinator AcquireWindows(string channelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        return new SingleInstanceCoordinator(new WindowsSingleInstanceBackend(channelName));
    }

    internal static SingleInstanceCoordinator AcquireUnixIpc(string channelName, string? baseDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        return new SingleInstanceCoordinator(new UnixIpcSingleInstanceBackend(channelName, baseDirectory));
    }

    public bool TrySignalPrimary(TimeSpan? timeout = null) =>
        TrySendCommand(SingleInstanceCommands.Activate, timeout);

    public bool TrySendCommand(byte command, TimeSpan? timeout = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        TimeSpan effectiveTimeout = timeout ?? DefaultSignalTimeout;
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Signal timeout must be positive.");
        }

        return _backend.TrySendCommand(command, effectiveTimeout);
    }

    public void StartListening(IUiDispatcher uiDispatcher, Action onActivateOnUiThread, Action<byte>? onCommandOnUiThread = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(onActivateOnUiThread);

        StartListening(
            () => uiDispatcher.Invoke(onActivateOnUiThread),
            onCommandOnUiThread is null ? null : command => uiDispatcher.Invoke(() => onCommandOnUiThread(command)));
    }

    public void StartListening(Action onActivateRequested, Action<byte>? onCommandRequested = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(onActivateRequested);

        if (!IsPrimaryInstance)
        {
            return;
        }

        _backend.StartListening(onActivateRequested, onCommandRequested);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _backend.Dispose();
    }

    private interface ISingleInstanceBackend : IDisposable
    {
        bool IsPrimaryInstance { get; }
        bool TrySendCommand(byte command, TimeSpan timeout);
        void StartListening(Action onActivateRequested, Action<byte>? onCommandRequested);
    }

    [SupportedOSPlatform("windows")]
    private sealed class WindowsSingleInstanceBackend : ISingleInstanceBackend
    {
        private static readonly Lock InProcessLock = new();
        private static readonly HashSet<string> ActiveProcessMutexes = new(StringComparer.Ordinal);

        private readonly string _mutexName;
        private readonly Mutex? _mutex;
        private readonly EventWaitHandle _activateEvent;
        private readonly EventWaitHandle _ackEvent;
        private readonly ManualResetEventSlim _shutdownEvent = new(initialState: false);
        private readonly bool _ownsMutex;

        private Thread? _listenerThread;
        private int _disposed;

        public WindowsSingleInstanceBackend(string channelName)
        {
            string normalized = channelName.Trim();
            _mutexName = $@"Local\{normalized}.Mutex";
            string activateEventName = $@"Local\{normalized}.ActivateEvent";
            string ackEventName = $@"Local\{normalized}.AckEvent";

            bool alreadyHeldInProcess;
            lock (InProcessLock)
            {
                alreadyHeldInProcess = ActiveProcessMutexes.Contains(_mutexName);
            }

            if (!alreadyHeldInProcess)
            {
                var mutex = new Mutex(initiallyOwned: true, _mutexName, out bool createdNew);
                bool acquired = createdNew;
                if (!createdNew)
                {
                    try
                    {
                        acquired = mutex.WaitOne(0);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }
                }

                if (acquired)
                {
                    lock (InProcessLock)
                    {
                        if (ActiveProcessMutexes.Add(_mutexName))
                        {
                            _mutex = mutex;
                            _ownsMutex = true;
                        }
                        else
                        {
                            try
                            {
                                mutex.ReleaseMutex();
                            }
                            catch (ApplicationException)
                            {
                                // Ignore release mismatch when another thread just claimed ownership.
                            }

                            mutex.Dispose();
                        }
                    }
                }
                else
                {
                    mutex.Dispose();
                }
            }

            IsPrimaryInstance = _ownsMutex;
            _activateEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, activateEventName);
            _ackEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, ackEventName);
        }

        public bool IsPrimaryInstance { get; }

        public bool TrySendCommand(byte command, TimeSpan timeout)
        {
            if (Volatile.Read(ref _disposed) != 0 || command != SingleInstanceCommands.Activate)
            {
                return false;
            }

            _ackEvent.Reset();
            _activateEvent.Set();
            return _ackEvent.WaitOne(timeout);
        }

        public void StartListening(Action onActivateRequested, Action<byte>? onCommandRequested)
        {
            _ = onCommandRequested;
            if (!IsPrimaryInstance || _listenerThread is not null || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _listenerThread = new Thread(() =>
            {
                WaitHandle[] handles = [_activateEvent, _shutdownEvent.WaitHandle];
                while (Volatile.Read(ref _disposed) == 0)
                {
                    int signaledIndex;
                    try
                    {
                        signaledIndex = WaitHandle.WaitAny(handles);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    if (signaledIndex != 0 || Volatile.Read(ref _disposed) != 0)
                    {
                        break;
                    }

                    try
                    {
                        onActivateRequested();
                    }
                    catch (Exception ex)
                    {
                        StartupLogger.LogException("SingleInstanceActivateCallback", ex);
                    }

                    if (Volatile.Read(ref _disposed) == 0)
                    {
                        try
                        {
                            _ackEvent.Set();
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "Ungenuity.SingleInstanceListener",
            };

            _listenerThread.Start();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _shutdownEvent.Set();

            if (_listenerThread is not null && _listenerThread.IsAlive)
            {
                _listenerThread.Join(TimeSpan.FromSeconds(1));
            }

            if (_ownsMutex && _mutex is not null)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Ignore if disposed from a non-owning thread.
                }
                finally
                {
                    lock (InProcessLock)
                    {
                        ActiveProcessMutexes.Remove(_mutexName);
                    }
                }
            }

            _ackEvent.Dispose();
            _activateEvent.Dispose();
            _shutdownEvent.Dispose();
            _mutex?.Dispose();
        }
    }

    private sealed class UnixIpcSingleInstanceBackend : ISingleInstanceBackend
    {
        private readonly string _lockFilePath;
        private readonly string _socketPath;
        private readonly FileStream? _lockStream;
        private readonly Socket? _listenerSocket;
        private readonly CancellationTokenSource _cts = new();

        private Task? _acceptTask;
        private int _disposed;

        public UnixIpcSingleInstanceBackend(string channelName, string? baseDirectory)
        {
            string directory = ResolveRuntimeDirectory(baseDirectory);
            Directory.CreateDirectory(directory);

            string slug = BuildChannelSlug(channelName);
            _lockFilePath = Path.Combine(directory, $"{slug}.lock");
            _socketPath = Path.Combine(directory, $"{slug}.sock");

            try
            {
                _lockStream = new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                IsPrimaryInstance = false;
                return;
            }
            catch (UnauthorizedAccessException)
            {
                IsPrimaryInstance = false;
                return;
            }

            IsPrimaryInstance = true;

            try
            {
                TryDeleteFile(_socketPath);
                var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
                listener.Listen(8);
                _listenerSocket = listener;
            }
            catch (Exception ex)
            {
                StartupLogger.LogException("SingleInstanceUnixSocketBind", ex);
                _listenerSocket?.Dispose();
                _listenerSocket = null;
            }
        }

        public bool IsPrimaryInstance { get; }

        public bool TrySendCommand(byte command, TimeSpan timeout)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && Volatile.Read(ref _disposed) == 0)
            {
                try
                {
                    using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    {
                        break;
                    }

                    int remainingMs = Math.Clamp((int)remaining.TotalMilliseconds, 50, int.MaxValue);
                    client.ReceiveTimeout = remainingMs;
                    client.SendTimeout = remainingMs;
                    client.Connect(new UnixDomainSocketEndPoint(_socketPath));

                    byte[] request = [command];
                    client.Send(request, SocketFlags.None);

                    byte[] ack = new byte[1];
                    int read = client.Receive(ack, SocketFlags.None);
                    return read == 1 && ack[0] == SingleInstanceCommands.Ack;
                }
                catch (SocketException)
                {
                    Thread.Sleep(25);
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }

            return false;
        }

        public void StartListening(Action onActivateRequested, Action<byte>? onCommandRequested)
        {
            if (!IsPrimaryInstance ||
                _listenerSocket is null ||
                _acceptTask is not null ||
                Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _acceptTask = Task.Run(() => AcceptLoopAsync(_listenerSocket, onActivateRequested, onCommandRequested, _cts.Token));
        }

        private static async Task AcceptLoopAsync(
            Socket listener,
            Action onActivateRequested,
            Action<byte>? onCommandRequested,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[1];
            byte[] ack = [SingleInstanceCommands.Ack];

            while (!cancellationToken.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                try
                {
                    using (client)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        readCts.CancelAfter(TimeSpan.FromMilliseconds(500));

                        int read = await client.ReceiveAsync(buffer, SocketFlags.None, readCts.Token).ConfigureAwait(false);
                        if (read == 1)
                        {
                            byte request = buffer[0];
                            try
                            {
                                if (request == SingleInstanceCommands.Activate)
                                {
                                    onActivateRequested();
                                }
                                else if (onCommandRequested is not null)
                                {
                                    onCommandRequested(request);
                                }
                            }
                            catch (Exception ex)
                            {
                                StartupLogger.LogException("SingleInstanceUnixActivateCallback", ex);
                            }

                            await client.SendAsync(ack, SocketFlags.None, readCts.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Ignore transient client disconnects and keep accepting future launches.
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _cts.Cancel();
            try
            {
                _listenerSocket?.Dispose();
            }
            catch
            {
                // Ignore socket dispose exceptions during shutdown.
            }

            if (_acceptTask is not null)
            {
                try
                {
                    _acceptTask.Wait(TimeSpan.FromSeconds(1));
                }
                catch
                {
                    // Ignore wait cancellation/aggregate exceptions during shutdown.
                }
            }

            if (IsPrimaryInstance)
            {
                TryDeleteFile(_socketPath);
            }

            _lockStream?.Dispose();

            if (IsPrimaryInstance)
            {
                TryDeleteFile(_lockFilePath);
            }

            _cts.Dispose();
        }

        private static string ResolveRuntimeDirectory(string? baseDirectory)
        {
            if (!string.IsNullOrWhiteSpace(baseDirectory))
            {
                return Path.GetFullPath(baseDirectory.Trim());
            }

            string? xdgRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(xdgRuntimeDir) && Directory.Exists(xdgRuntimeDir))
            {
                return Path.Combine(xdgRuntimeDir, "ungenuity");
            }

            string userSlug = SanitizeToken(Environment.UserName, maxLength: 16);
            if (string.IsNullOrEmpty(userSlug))
            {
                userSlug = "user";
            }

            return Path.Combine(Path.GetTempPath(), $"ungenuity-{userSlug}");
        }

        private static string BuildChannelSlug(string channelName)
        {
            string prefix = SanitizeToken(channelName, maxLength: 12);
            if (string.IsNullOrEmpty(prefix))
            {
                prefix = "app";
            }

            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(channelName.Trim()));
            string hex = Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
            return $"{prefix}-{hex}";
        }

        private static string SanitizeToken(string? input, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(Math.Min(input.Length, maxLength));
            foreach (char c in input)
            {
                if (sb.Length >= maxLength)
                {
                    break;
                }

                if (char.IsAsciiLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            return sb.ToString();
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup of stale IPC socket or lock files.
            }
        }
    }
}
