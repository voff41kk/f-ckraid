using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RaidCommand.Services;

public sealed class SquadRelayService : IDisposable
{
    private const string NtfyBase = "https://ntfy.sh";
    private const string NtfyWsBase = "wss://ntfy.sh";
    private static readonly HttpClient PostHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private HttpListener? _listener;
    private CancellationTokenSource? _hostCts;
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, WebSocket>> _rooms = new();

    private ClientWebSocket? _client;
    private CancellationTokenSource? _clientCts;
    private string _connectedUrl = "";
    private string _roomCode = "";
    private string _mode = "off"; // off | cloud | ws
    private string _cloudTopic = "";
    private byte[]? _cloudKey;
    private byte[]? _cloudLegacyKey;
    private readonly string _peerId = Guid.NewGuid().ToString("N")[..8];
    private static readonly TimeSpan ReplayWindow = TimeSpan.FromMinutes(15);
    private const int Pbkdf2Iterations = 10_000;
    private const int MaxWsMessageBytes = 256 * 1024;

    public bool IsHosting => _listener is { IsListening: true };
    public bool IsConnected => _client is { State: WebSocketState.Open };
    public string RoomCode => _roomCode;
    public string ConnectedUrl => _connectedUrl;
    public string Mode => _mode;
    public string PeerId => _peerId;

    public event Action<string>? MessageReceived;
    public event Action<string>? StatusChanged;

    public object GetState() => new
    {
        hosting = IsHosting,
        connected = IsConnected,
        mode = _mode,
        roomCode = _roomCode,
        url = _connectedUrl,
        peerId = _peerId,
        localIps = GetLocalIps()
    };

    // ---------- 1. ZERO-CONFIG ENCRYPTED CLOUD ROOM (ntfy.sh + AES-256-GCM / FR2 PBKDF2) ----------
    public async Task<object> JoinCloudRoomAsync(string? roomCode = null)
    {
        await LeaveAllAsync();

        var code = string.IsNullOrWhiteSpace(roomCode) ? GenerateRoomCode(3) : NormalizeCode(roomCode);
        if (code.Length < 6)
        {
            StatusChanged?.Invoke("Слишком короткий код комнаты (минимум 6 символов)");
            return new { ok = false, error = "Код комнаты должен быть не короче 6 символов", state = GetState() };
        }

        _roomCode = code;
        _mode = "cloud";
        _cloudTopic = DeriveTopic(code);
        _cloudKey = DeriveKeyV2(code);
        _cloudLegacyKey = DeriveKeyV1(code);
        _connectedUrl = $"{NtfyWsBase}/{_cloudTopic}/ws";

        var ws = new ClientWebSocket();
        var cts = new CancellationTokenSource();
        _client = ws;
        _clientCts = cts;

        try
        {
            await ws.ConnectAsync(new Uri(_connectedUrl), cts.Token);

            StatusChanged?.Invoke($"Комната {_roomCode} активна (E2E шифрование AES-256-GCM FR2)");
            _ = ReceiveLoopAsync(ws, cts.Token, isNtfy: true);
            return new { ok = true, roomCode = _roomCode, state = GetState() };
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_client, ws)) _client = null;
            if (ReferenceEquals(_clientCts, cts)) _clientCts = null;
            try { ws.Dispose(); } catch { }
            try { cts.Dispose(); } catch { }
            _mode = "off";
            _cloudTopic = "";
            ClearCloudKeys();
            StatusChanged?.Invoke($"Не удалось подключиться к облачной комнате: {ex.Message}");
            return new { ok = false, error = ex.Message, state = GetState() };
        }
    }

    // ---------- 2. OPTIONAL LAN / SELF-HOSTED WEBSOCKET ----------
    public async Task<object> StartHostAsync(int port = 47651, string? room = null)
    {
        await LeaveAllAsync();
        _roomCode = string.IsNullOrWhiteSpace(room) ? GenerateRoomCode(2) : NormalizeCode(room);
        _hostCts = new CancellationTokenSource();

        bool allInterfaces = false;
        _listener = new HttpListener();
        try
        {
            _listener.Prefixes.Add($"http://+:{port}/ws/");
            _listener.Start();
            allInterfaces = true;
        }
        catch
        {
            _listener.Close();
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{port}/ws/");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/ws/");
            _listener.Start();
        }

        _ = AcceptLoopAsync(_listener, _hostCts.Token);

        var localUrl = $"ws://127.0.0.1:{port}/ws/?room={_roomCode}";
        await ConnectAsync(localUrl, _roomCode);

        var ips = GetLocalIps();
        var shareUrls = allInterfaces
            ? ips.Select(ip => $"ws://{ip}:{port}/ws/?room={_roomCode}").ToList()
            : new List<string> { localUrl };

        StatusChanged?.Invoke(allInterfaces
            ? $"LAN-комната {_roomCode} открыта (порт {port})"
            : $"Комната {_roomCode} запущена локально");

        return new
        {
            ok = true,
            allInterfaces,
            port,
            roomCode = _roomCode,
            shareUrls,
            state = GetState()
        };
    }

    public static bool IsValidWsUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
               && (uri.Scheme == "ws" || uri.Scheme == "wss")
               && !string.IsNullOrWhiteSpace(uri.Host);
    }

    public async Task<bool> ConnectAsync(string url, string roomCode)
    {
        await DisconnectAsync();
        if (!IsValidWsUrl(url))
        {
            StatusChanged?.Invoke("Некорректный адрес WS (разрешены только ws:// или wss://)");
            return false;
        }

        ClientWebSocket? ws = null;
        CancellationTokenSource? cts = null;
        try
        {
            _roomCode = string.IsNullOrWhiteSpace(roomCode) ? "DEFAULT" : NormalizeCode(roomCode);
            _mode = "ws";
            _cloudTopic = "";
            ClearCloudKeys();
            _connectedUrl = url.Trim();

            ws = new ClientWebSocket();
            cts = new CancellationTokenSource();
            _client = ws;
            _clientCts = cts;

            var uri = new Uri(_connectedUrl.Contains("room=")
                ? _connectedUrl
                : (_connectedUrl.Contains('?') ? $"{_connectedUrl}&room={_roomCode}" : $"{_connectedUrl}?room={_roomCode}"));

            await ws.ConnectAsync(uri, cts.Token);
            StatusChanged?.Invoke($"Подключено к отряду ({_roomCode})");

            _ = ReceiveLoopAsync(ws, cts.Token, isNtfy: false);
            return true;
        }
        catch (Exception ex)
        {
            if (ws != null && ReferenceEquals(_client, ws)) _client = null;
            if (cts != null && ReferenceEquals(_clientCts, cts)) _clientCts = null;
            try { ws?.Dispose(); } catch { }
            try { cts?.Dispose(); } catch { }
            _mode = "off";
            StatusChanged?.Invoke($"Ошибка подключения: {ex.Message}");
            return false;
        }
    }

    public async Task LeaveAllAsync()
    {
        await DisconnectAsync();
        StopHost();
        _mode = "off";
        _cloudTopic = "";
        ClearCloudKeys();
    }

    private void ClearCloudKeys()
    {
        if (_cloudKey != null)
        {
            CryptographicOperations.ZeroMemory(_cloudKey);
            _cloudKey = null;
        }
        if (_cloudLegacyKey != null)
        {
            CryptographicOperations.ZeroMemory(_cloudLegacyKey);
            _cloudLegacyKey = null;
        }
    }

    public void StopHost()
    {
        var cts = _hostCts;
        var listener = _listener;
        _hostCts = null;
        _listener = null;

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        try { listener?.Close(); } catch { }
        try { cts?.Dispose(); } catch { }
        _rooms.Clear();
    }

    public async Task DisconnectAsync()
    {
        var ws = _client;
        var cts = _clientCts;
        _client = null;
        _clientCts = null;

        try { cts?.Cancel(); } catch { }
        if (ws != null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            }
            catch { }
            try { ws.Dispose(); } catch { }
        }
        try { cts?.Dispose(); } catch { }
    }

    public async Task BroadcastAsync(object payload)
    {
        if (!IsConnected && _mode != "cloud") return;
        try
        {
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

            if (_mode == "cloud" && !string.IsNullOrEmpty(_cloudTopic) && _cloudKey != null)
            {
                var sealedMsg = EncryptAesGcm(json, _cloudKey);
                using var content = new StringContent(sealedMsg, Encoding.UTF8, "text/plain");
                using var resp = await PostHttp.PostAsync($"{NtfyBase}/{_cloudTopic}", content);
                return;
            }

            if (_client is { State: WebSocketState.Open } ws)
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SquadRelay broadcast error: {ex.Message}");
        }
    }

    // ---------- AES-256-GCM Helpers ----------
    private static string DeriveTopic(string code)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("fuckraid:topic:v1:" + code));
        return "fr_" + Convert.ToHexString(hash)[..22].ToLowerInvariant();
    }

    private static byte[] DeriveKeyV2(string code)
    {
        var norm = NormalizeCode(code);
        var salt = SHA256.HashData(Encoding.UTF8.GetBytes("FuckRaid-v2:" + norm));
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(norm),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            32);
    }

    private static byte[] DeriveKeyV1(string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("fuckraid:aeskey:v1:" + code));

    public static string EncryptAesGcm(string plaintext, byte[] key)
    {
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }
        var packed = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, 12);
        Buffer.BlockCopy(tag, 0, packed, 12, 16);
        Buffer.BlockCopy(cipher, 0, packed, 28, cipher.Length);
        return "FR2:" + Convert.ToBase64String(packed);
    }

    public static string? DecryptAesGcm(string sealedMsg, byte[] key, byte[]? legacyKey = null)
    {
        try
        {
            byte[] useKey;
            string b64;
            if (sealedMsg.StartsWith("FR2:", StringComparison.Ordinal))
            {
                useKey = key;
                b64 = sealedMsg[4..];
            }
            else if (sealedMsg.StartsWith("FR1:", StringComparison.Ordinal) && legacyKey != null)
            {
                useKey = legacyKey;
                b64 = sealedMsg[4..];
            }
            else if (sealedMsg.StartsWith("FR1:", StringComparison.Ordinal))
            {
                useKey = key;
                b64 = sealedMsg[4..];
            }
            else
            {
                return null;
            }

            var packed = Convert.FromBase64String(b64);
            if (packed.Length < 28) return null;
            var nonce = packed[..12];
            var tag = packed[12..28];
            var cipher = packed[28..];
            var plain = new byte[cipher.Length];
            using (var aes = new AesGcm(useKey, 16))
            {
                aes.Decrypt(nonce, cipher, tag, plain);
            }
            return Encoding.UTF8.GetString(plain);
        }
        catch { return null; }
    }

    private static bool IsWithinReplayWindow(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("ts", out var tsEl) && tsEl.ValueKind == JsonValueKind.Number)
            {
                var tsMs = tsEl.GetInt64();
                var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (Math.Abs(nowMs - tsMs) > ReplayWindow.TotalMilliseconds)
                    return false;
            }
        }
        catch { return false; }
        return true;
    }

    // ---------- Socket Loops ----------
    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                var ctx = await listener.GetContextAsync();
                if (!ctx.Request.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 200;
                    var okBytes = Encoding.UTF8.GetBytes("F*CK RAID Squad Relay OK");
                    await ctx.Response.OutputStream.WriteAsync(okBytes, ct);
                    ctx.Response.Close();
                    continue;
                }

                var room = NormalizeCode(ctx.Request.QueryString["room"] ?? "DEFAULT");
                var wsCtx = await ctx.AcceptWebSocketAsync(null);
                _ = HandleServerSocketAsync(room, wsCtx.WebSocket, ct);
            }
            catch { if (ct.IsCancellationRequested) break; }
        }
    }

    private async Task HandleServerSocketAsync(string room, WebSocket ws, CancellationToken ct)
    {
        var sid = Guid.NewGuid().ToString("N");
        var members = _rooms.GetOrAdd(room, _ => new ConcurrentDictionary<string, WebSocket>());
        members[sid] = ws;
        var buf = new byte[16 * 1024];

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new System.IO.MemoryStream();
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(buf, ct);
                    if (res.MessageType == WebSocketMessageType.Close) return;
                    if (ms.Length + res.Count > MaxWsMessageBytes) return;
                    ms.Write(buf, 0, res.Count);
                } while (!res.EndOfMessage);

                var data = ms.ToArray();
                foreach (var kv in members)
                {
                    if (kv.Key == sid || kv.Value.State != WebSocketState.Open) continue;
                    try { await kv.Value.SendAsync(data, WebSocketMessageType.Text, true, ct); } catch { }
                }
            }
        }
        catch { }
        finally
        {
            members.TryRemove(sid, out _);
            try { ws.Dispose(); } catch { }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct, bool isNtfy)
    {
        var buf = new byte[24 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new System.IO.MemoryStream();
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(buf, ct);
                    if (res.MessageType == WebSocketMessageType.Close) return;
                    if (ms.Length + res.Count > MaxWsMessageBytes) return;
                    ms.Write(buf, 0, res.Count);
                } while (!res.EndOfMessage);

                var raw = Encoding.UTF8.GetString(ms.ToArray());
                if (!isNtfy)
                {
                    MessageReceived?.Invoke(raw);
                    continue;
                }

                // Parse ntfy JSON envelope and decrypt inner FR2:/FR1: payload
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("event", out var evEl) && evEl.GetString() == "message" &&
                        doc.RootElement.TryGetProperty("message", out var msgEl) &&
                        msgEl.GetString() is string body && _cloudKey != null)
                    {
                        var plain = DecryptAesGcm(body, _cloudKey, _cloudLegacyKey);
                        if (!string.IsNullOrEmpty(plain) && IsWithinReplayWindow(plain))
                            MessageReceived?.Invoke(plain);
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            if (ReferenceEquals(_client, ws))
            {
                _client = null;
                var cts = _clientCts;
                _clientCts = null;
                try { cts?.Dispose(); } catch { }
                if (_mode != "off")
                {
                    _mode = "off";
                    ClearCloudKeys();
                    StatusChanged?.Invoke("Отключено от отряда");
                }
            }
            try { ws.Dispose(); } catch { }
        }
    }

    private static string NormalizeCode(string raw) =>
        new string((raw ?? "").ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()).Trim('-');

    private static string GenerateRoomCode(int groups)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Join("-", Enumerable.Range(0, groups).Select(_ =>
            new string(Enumerable.Range(0, 4).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray())));
    }

    private static List<string> GetLocalIps()
    {
        var ips = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        ips.Add(ua.Address.ToString());
                }
            }
        }
        catch { }
        return ips;
    }

    public void Dispose()
    {
        var ws = _client;
        var cts = _clientCts;
        _client = null;
        _clientCts = null;
        try { cts?.Cancel(); } catch { }
        try { ws?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
        StopHost();
        _mode = "off";
        _cloudTopic = "";
        ClearCloudKeys();
    }
}
