using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
// Disambiguate from System.Windows.Forms.Timer (pulled in by UseWindowsForms).
using Timer = System.Threading.Timer;

namespace MyFreeBikeControlApp.Obc;

/// <summary>
/// A raw <see cref="TcpListener"/>-based OpenBikeControl server (US-103). Each
/// connected app gets its own bounded send queue drained by a dedicated writer
/// task, so a single slow or blocked client can never stall delivery to the
/// others (non-blocking per-client broadcast). Inbound haptic (0x03) and
/// app-info (0x04) messages are parsed and surfaced as events. A periodic
/// device-status heartbeat is sent to every client.
/// </summary>
public sealed class ObcTcpServer : IDisposable
{
    /// <summary>Default TCP port advertised via the mDNS SRV record.</summary>
    public const ushort DefaultPort = 26499;

    private readonly ushort _port;
    private readonly TimeSpan _heartbeatInterval;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private Timer? _heartbeat;

    private readonly ConcurrentDictionary<Guid, ClientConnection> _clients = new();

    /// <summary>Raised when a client sends a haptic command (0x03). Software-only device ignores it.</summary>
    public event Action<HapticCommand>? HapticReceived;

    /// <summary>Raised when a client sends app info (0x04).</summary>
    public event Action<AppInfo>? AppInfoReceived;

    /// <summary>Raised when the number of connected clients changes.</summary>
    public event Action<int>? ClientCountChanged;

    public ObcTcpServer(ushort port = DefaultPort, TimeSpan? heartbeatInterval = null)
    {
        _port = port;
        _heartbeatInterval = heartbeatInterval ?? TimeSpan.FromSeconds(45);
    }

    public ushort Port => _port;
    public int ClientCount => _clients.Count;

    /// <summary>
    /// Binds the listener and begins accepting. Throws <see cref="SocketException"/>
    /// if the port is already in use — the caller reports it as a status message
    /// rather than crashing (US-304).
    /// </summary>
    public void Start()
    {
        if (_listener is not null) return;

        var listener = new TcpListener(IPAddress.Any, _port);
        listener.Start(); // may throw SocketException on port conflict
        _listener = listener;
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _heartbeat = new Timer(_ => SendHeartbeat(), null, _heartbeatInterval, _heartbeatInterval);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _heartbeat?.Dispose();
        _heartbeat = null;

        try { _listener?.Stop(); } catch { }
        _listener = null;

        foreach (var client in _clients.Values) client.Dispose();
        _clients.Clear();
        ClientCountChanged?.Invoke(0);

        try { _acceptLoop?.Wait(500); } catch { }
        _acceptLoop = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    /// <summary>Queues a message to every connected client (non-blocking).</summary>
    public void Broadcast(byte[] message)
    {
        foreach (var client in _clients.Values)
            client.Enqueue(message);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            var id = Guid.NewGuid();
            var conn = new ClientConnection(tcp, token, OnInbound, () => RemoveClient(id));
            _clients[id] = conn;
            ClientCountChanged?.Invoke(_clients.Count);

            // Greet the client with a device-status message so it knows we're ready.
            conn.Enqueue(ObcMessage.BuildDeviceStatus(ObcMessage.NoBattery, connected: true));
            conn.Start();
        }
    }

    private void RemoveClient(Guid id)
    {
        if (_clients.TryRemove(id, out var conn))
        {
            conn.Dispose();
            ClientCountChanged?.Invoke(_clients.Count);
        }
    }

    private void OnInbound(InboundMessage message)
    {
        switch (message)
        {
            case InboundMessage.Haptic h:
                HapticReceived?.Invoke(h.Command);
                break;
            case InboundMessage.Info info:
                AppInfoReceived?.Invoke(info.AppInfo);
                break;
            // Unknown types are ignored; the client's read loop closes the connection.
        }
    }

    private void SendHeartbeat()
    {
        if (_clients.IsEmpty) return;
        Broadcast(ObcMessage.BuildDeviceStatus(ObcMessage.NoBattery, connected: true));
    }

    /// <summary>One connected app: a bounded send queue + a writer task + a reader task.</summary>
    private sealed class ClientConnection : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly Channel<byte[]> _outbound;
        private readonly CancellationTokenSource _cts;
        private readonly Action<InboundMessage> _onInbound;
        private readonly Action _onClosed;
        private Task? _writer;
        private Task? _reader;
        private int _closed;

        public ClientConnection(TcpClient tcp, CancellationToken parent,
            Action<InboundMessage> onInbound, Action onClosed)
        {
            _tcp = tcp;
            _tcp.NoDelay = true; // low latency: don't coalesce our tiny messages
            _stream = tcp.GetStream();
            _onInbound = onInbound;
            _onClosed = onClosed;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(parent);

            // Bounded queue: if an app stalls, we drop the oldest queued frames rather
            // than growing memory unbounded or blocking the broadcaster.
            _outbound = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        public void Start()
        {
            _writer = Task.Run(() => WriteLoopAsync(_cts.Token));
            _reader = Task.Run(() => ReadLoopAsync(_cts.Token));
        }

        public void Enqueue(byte[] message) => _outbound.Writer.TryWrite(message);

        private async Task WriteLoopAsync(CancellationToken token)
        {
            try
            {
                await foreach (var msg in _outbound.Reader.ReadAllAsync(token))
                {
                    await _stream.WriteAsync(msg, token);
                    await _stream.FlushAsync(token);
                }
            }
            catch { /* fall through to close */ }
            finally { Close(); }
        }

        private async Task ReadLoopAsync(CancellationToken token)
        {
            try
            {
                await Task.Yield();
                while (!token.IsCancellationRequested)
                {
                    // ReadInbound blocks on the stream; a null result means the peer closed.
                    var msg = ObcMessage.ReadInbound(_stream);
                    if (msg is null) break;
                    if (msg is InboundMessage.Unknown) break; // desync: close defensively
                    _onInbound(msg);
                }
            }
            catch { /* fall through to close */ }
            finally { Close(); }
        }

        private void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _outbound.Writer.TryComplete();
            try { _cts.Cancel(); } catch { }
            _onClosed();
        }

        public void Dispose()
        {
            _outbound.Writer.TryComplete();
            try { _cts.Cancel(); } catch { }
            try { _stream.Dispose(); } catch { }
            try { _tcp.Close(); } catch { }
            _cts.Dispose();
        }
    }
}
