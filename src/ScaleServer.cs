using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SanalTerazi;

/// <summary>
/// Ethernet terazi gibi davranan basit TCP sunucu. Bağlanan her istemciye
/// "1.250 kg\r" biçiminde ASCII tartım satırı gönderir.
/// </summary>
public sealed class ScaleServer
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly List<TcpClient> _clients = new();
    private readonly object _lock = new();

    /// <summary>Gönderilecek güncel satırı üretir (UI thread dışından çağrılır).</summary>
    public Func<string>? FrameProvider { get; set; }
    /// <summary>true ise istemci herhangi bir veri gönderdiğinde cevap verilir.</summary>
    public bool ReplyOnRequest { get; set; } = true;

    public event Action<string>? Log;
    public event Action<int>? ClientCountChanged;

    public bool IsRunning => _listener != null;

    public int ClientCount { get { lock (_lock) return _clients.Count; } }

    public void Start(int port)
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        Log?.Invoke($"Sunucu dinliyor: 0.0.0.0:{port}");
        _ = AcceptLoop(_listener, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        lock (_lock)
        {
            foreach (var c in _clients) { try { c.Close(); } catch { } }
            _clients.Clear();
        }
        ClientCountChanged?.Invoke(0);
        Log?.Invoke("Sunucu durduruldu");
    }

    private async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { break; }

            client.NoDelay = true;
            int count;
            lock (_lock) { _clients.Add(client); count = _clients.Count; }
            Log?.Invoke($"Bağlandı: {client.Client.RemoteEndPoint}");
            ClientCountChanged?.Invoke(count);
            _ = ReadLoop(client, ct);
        }
    }

    private async Task ReadLoop(TcpClient client, CancellationToken ct)
    {
        var ep = client.Client.RemoteEndPoint?.ToString();
        var buf = new byte[256];
        try
        {
            var stream = client.GetStream();
            while (!ct.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buf, ct);
                if (n <= 0) break;
                if (ReplyOnRequest && FrameProvider != null)
                    Send(client, FrameProvider());
            }
        }
        catch { }
        Remove(client);
        Log?.Invoke($"Ayrıldı: {ep}");
    }

    private void Remove(TcpClient client)
    {
        int count;
        lock (_lock) { if (!_clients.Remove(client)) return; count = _clients.Count; }
        try { client.Close(); } catch { }
        ClientCountChanged?.Invoke(count);
    }

    public void Broadcast(string frame)
    {
        TcpClient[] snapshot;
        lock (_lock) snapshot = _clients.ToArray();
        foreach (var c in snapshot) Send(c, frame);
    }

    private void Send(TcpClient client, string frame)
    {
        try
        {
            var bytes = Encoding.ASCII.GetBytes(frame);
            client.GetStream().Write(bytes, 0, bytes.Length);
        }
        catch { Remove(client); }
    }
}
