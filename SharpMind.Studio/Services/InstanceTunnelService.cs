using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using SharpMind.Studio.Contracts.Tunnel;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services;

/// <summary>
/// Holds an outbound tunnel to the registry while the user is signed in, so
/// <c>&lt;handle&gt;.integral2u.com</c> can reach this instance without a public address.
/// </summary>
/// <remarks>
/// The tunnel only carries traffic. The phone still authenticates at the local gateway with a
/// device cookie; relayed requests are marked so loopback is not mistaken for an administrator.
/// Opening the tunnel requires the phone-access toggle, so remote access is never implicit.
/// </remarks>
public sealed class InstanceTunnelService : BackgroundService
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly HashSet<string> SkipRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Transfer-Encoding",
        "Content-Length", "Upgrade", "Expect", TunnelOrigin.HeaderName,
        "Sec-WebSocket-Key", "Sec-WebSocket-Version", "Sec-WebSocket-Extensions",
        "Sec-WebSocket-Accept", "Sec-WebSocket-Protocol",
    };

    private readonly RegistrySession _session;
    private readonly RegistryOptions _options;
    private readonly InstanceKeyStore _keys;
    private readonly GatewayService _gateway;
    private readonly ILogger<InstanceTunnelService> _logger;

    private readonly ConcurrentDictionary<int, StreamState> _streams = new();

    /// <summary>Create the service.</summary>
    public InstanceTunnelService(
        RegistrySession session,
        RegistryOptions options,
        InstanceKeyStore keys,
        GatewayService gateway,
        ILogger<InstanceTunnelService> logger)
    {
        _session = session;
        _options = options;
        _keys = keys;
        _gateway = gateway;
        _logger = logger;
    }

    /// <summary>True while the registry holds this instance's tunnel.</summary>
    public bool IsConnected { get; private set; }

    /// <summary>Last connection failure, for diagnostics.</summary>
    public string? LastError { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan backoff = TimeSpan.FromSeconds(2);

        while (!stoppingToken.IsCancellationRequested)
        {
            string? accountId = _session.Account?.Id;

            if (!_session.IsSignedIn ||
                !_gateway.LanAllowed ||
                accountId is not { Length: > 0 } ||
                _keys.Load(accountId) is not { } identity)
            {
                await DelayAsync(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                await RunAsync(accountId, identity, stoppingToken).ConfigureAwait(false);
                backoff = TimeSpan.FromSeconds(2);
            }
            catch (OperationCanceledException)
            {
                // Shutting down.
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _logger.LogWarning(ex, "Instance tunnel ended");
            }
            finally
            {
                IsConnected = false;
            }

            await DelayAsync(backoff, stoppingToken).ConfigureAwait(false);
            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 60));
        }
    }

    private async Task RunAsync(
        string accountId,
        (string InstanceId, byte[] PrivateKey) identity,
        CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        var link = new TunnelLink(socket);

        await socket.ConnectAsync(TunnelUri(), cancellationToken).ConfigureAwait(false);
        await link.SendJsonAsync(TunnelFrameType.Hello, 0, new TunnelHello(identity.InstanceId), cancellationToken)
            .ConfigureAwait(false);

        TunnelFrame? challenge = await TunnelProtocol.ReceiveAsync(socket, cancellationToken)
            .ConfigureAwait(false);

        if (challenge is not { Type: TunnelFrameType.Challenge })
            throw new InvalidOperationException(Describe(challenge, "The registry refused the tunnel."));

        string nonce = JsonSerializer.Deserialize<TunnelChallenge>(challenge.Payload, TunnelProtocol.Json)!.Nonce;

        using ECDsa key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(identity.PrivateKey, out _);

        byte[] data = Encoding.UTF8.GetBytes(TunnelProtocol.SigningString(identity.InstanceId, nonce));
        string signature = Convert.ToBase64String(key.SignData(
            data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        await link.SendJsonAsync(TunnelFrameType.Proof, 0, new TunnelProof(signature), cancellationToken)
            .ConfigureAwait(false);

        TunnelFrame? ready = await TunnelProtocol.ReceiveAsync(socket, cancellationToken)
            .ConfigureAwait(false);

        if (ready is not { Type: TunnelFrameType.Ready })
            throw new InvalidOperationException(Describe(ready, "The registry rejected the proof."));

        IsConnected = true;
        LastError = null;
        _logger.LogInformation("Instance tunnel open for {InstanceId}", identity.InstanceId);

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task watchdog = WatchAccessAsync(socket, accountId, lifetime);

        try
        {
            while (socket.State == WebSocketState.Open && !lifetime.IsCancellationRequested)
            {
                TunnelFrame? frame = await TunnelProtocol
                    .ReceiveAsync(socket, lifetime.Token)
                    .ConfigureAwait(false);

                if (frame is null)
                    return;

                await DispatchAsync(frame, link, lifetime.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            lifetime.Cancel();

            try
            {
                await watchdog.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The watchdog exits when the connection ends.
            }

            foreach (StreamState state in _streams.Values)
                state.Abort("The tunnel closed.");

            _streams.Clear();
        }
    }

    /// <summary>
    /// Access is a live decision: signing out or turning phone access off closes the route
    /// instead of leaving the vanity host reachable on a socket that never noticed.
    /// </summary>
    private async Task WatchAccessAsync(WebSocket socket, string accountId, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), lifetime.Token).ConfigureAwait(false);

                if (_gateway.LanAllowed &&
                    string.Equals(_session.Account?.Id, accountId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (socket.State == WebSocketState.Open)
                {
                    try
                    {
                        await socket.CloseOutputAsync(
                            WebSocketCloseStatus.NormalClosure,
                            "access disabled or account changed",
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // The socket is already gone; the read loop will notice.
                    }
                }

                return;
            }
        }
        catch (OperationCanceledException)
        {
            // The connection ended first.
        }
    }

    private async Task DispatchAsync(TunnelFrame frame, TunnelLink link, CancellationToken cancellationToken)
    {
        if (!_streams.TryGetValue(frame.StreamId, out StreamState? state))
        {
            if (frame.Type != TunnelFrameType.Open)
                return;
        }

        switch (frame.Type)
        {
            case TunnelFrameType.Open:
            {
                TunnelOpen? open = JsonSerializer.Deserialize<TunnelOpen>(frame.Payload, TunnelProtocol.Json);

                if (open is null)
                    return;

                var created = new StreamState(open.Kind);
                _streams[frame.StreamId] = created;

                _ = Task.Run(
                    () => HandleOpenAsync(link, frame.StreamId, open, created, cancellationToken),
                    CancellationToken.None);
                break;
            }

            case TunnelFrameType.Data when state is not null:
                try
                {
                    await state.WriteAsync(frame.Payload, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // A frame for a stream the handler already gave up on.
                }
                break;

            case TunnelFrameType.End when state is not null:
                await state.CompleteAsync().ConfigureAwait(false);
                break;

            case TunnelFrameType.Reset when state is not null:
                state.Abort(Encoding.UTF8.GetString(frame.Payload));
                _streams.TryRemove(frame.StreamId, out _);
                break;

            case TunnelFrameType.WsClose when state is not null:
                state.ClientClosed(
                    JsonSerializer.Deserialize<TunnelClose>(frame.Payload, TunnelProtocol.Json)
                    ?? new TunnelClose(1000, null));
                break;
        }
    }

    private async Task HandleOpenAsync(
        TunnelLink link,
        int streamId,
        TunnelOpen open,
        StreamState state,
        CancellationToken connectionToken)
    {
        using var streamLifetime = CancellationTokenSource.CreateLinkedTokenSource(
            connectionToken, state.Cts.Token);

        try
        {
            if (string.Equals(open.Kind, "ws", StringComparison.Ordinal))
                await HandleWebSocketAsync(link, streamId, open, state, streamLifetime.Token).ConfigureAwait(false);
            else
                await HandleHttpAsync(link, streamId, open, state, streamLifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The browser or the tunnel went away.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Tunnel stream {Kind} failed for {Path}",
                open.Kind,
                open.Path);

            await TryResetAsync(link, streamId, ex.Message).ConfigureAwait(false);
        }
        finally
        {
            _streams.TryRemove(streamId, out _);
            state.Dispose();
        }
    }

    private async Task HandleHttpAsync(
        TunnelLink link,
        int streamId,
        TunnelOpen open,
        StreamState state,
        CancellationToken cancellationToken)
    {
        long? length = HeaderValue(open, "Content-Length") is { } raw && long.TryParse(raw, out long parsed)
            ? parsed
            : null;

        bool hasBody = open.Method is not ("GET" or "HEAD") || length is > 0;

        string url = GatewayBase() + (open.Path.StartsWith('/') ? open.Path : "/" + open.Path);
        using var request = new HttpRequestMessage(new HttpMethod(open.Method), url);

        HttpContent? content = null;

        if (hasBody)
        {
            content = new StreamContent(state.Body.Reader.AsStream());

            if (length is > 0)
                content.Headers.ContentLength = length;

            request.Content = content;
        }

        foreach (KeyValuePair<string, string> header in open.Headers)
        {
            if (SkipRequestHeaders.Contains(header.Key))
                continue;

            if (content is not null && content.Headers.TryAddWithoutValidation(header.Key, header.Value))
                continue;

            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        request.Headers.TryAddWithoutValidation(TunnelOrigin.HeaderName, TunnelOrigin.Secret);

        using HttpResponseMessage response = await Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await link.SendJsonAsync(
            TunnelFrameType.Response,
            streamId,
            new TunnelResponse((int)response.StatusCode, ResponseHeaders(response)),
            cancellationToken).ConfigureAwait(false);

        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        byte[] buffer = new byte[32 * 1024];
        int read;

        while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await link.SendAsync(TunnelFrameType.Data, streamId, buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);
        }

        await link.SendAsync(TunnelFrameType.End, streamId, ReadOnlyMemory<byte>.Empty, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task HandleWebSocketAsync(
        TunnelLink link,
        int streamId,
        TunnelOpen open,
        StreamState state,
        CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();

        foreach (string protocol in open.SubProtocols ?? [])
            socket.Options.AddSubProtocol(protocol);

        foreach (KeyValuePair<string, string> header in open.Headers)
        {
            if (SkipRequestHeaders.Contains(header.Key))
                continue;

            try
            {
                socket.Options.SetRequestHeader(header.Key, header.Value);
            }
            catch (ArgumentException)
            {
                // A restricted header; the WebSocket handshake sets it itself.
            }
        }

        socket.Options.SetRequestHeader(TunnelOrigin.HeaderName, TunnelOrigin.Secret);

        string url = $"ws://127.0.0.1:{_gateway.LanPort}" + (open.Path.StartsWith('/') ? open.Path : "/" + open.Path);

        await socket.ConnectAsync(new Uri(url), cancellationToken).ConfigureAwait(false);

        await link.SendJsonAsync(
            TunnelFrameType.OpenAck,
            streamId,
            new TunnelAck(socket.SubProtocol),
            cancellationToken).ConfigureAwait(false);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, state.Cts.Token);

        Task sending = SendWebSocketMessagesAsync(socket, state, streamId, linked.Token);
        Task receiving = ReceiveWebSocketMessagesAsync(socket, link, state, streamId, linked.Token);

        await Task.WhenAny(sending, receiving).ConfigureAwait(false);

        linked.Cancel();

        try
        {
            await Task.WhenAll(sending, receiving).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // One side ended; the other is expected to cancel.
        }
    }

    private static async Task SendWebSocketMessagesAsync(
        ClientWebSocket socket,
        StreamState state,
        int streamId,
        CancellationToken cancellationToken)
    {
        await foreach (byte[] payload in state.Messages.Reader.ReadAllAsync(cancellationToken)
                           .ConfigureAwait(false))
        {
            if (payload.Length == 0)
                continue;

            WebSocketMessageType type = payload[0] == 1
                ? WebSocketMessageType.Text
                : WebSocketMessageType.Binary;

            await socket.SendAsync(payload.AsMemory(1), type, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }

        if (state.Close is { } close && socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await socket.CloseOutputAsync(
                (WebSocketCloseStatus)close.Status,
                close.Description ?? string.Empty,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ReceiveWebSocketMessagesAsync(
        ClientWebSocket socket,
        TunnelLink link,
        StreamState state,
        int streamId,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16 * 1024];
        using var message = new MemoryStream();

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            message.SetLength(0);

            WebSocketReceiveResult result;

            do
            {
                result = await socket
                    .ReceiveAsync(buffer, cancellationToken)
                    .ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await link.SendJsonAsync(
                        TunnelFrameType.WsClose,
                        streamId,
                        new TunnelClose(
                            (int)(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure),
                            result.CloseStatusDescription),
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                message.Write(buffer, 0, result.Count);

                if (message.Length > TunnelProtocol.MaxPayloadBytes)
                    throw new InvalidOperationException("A WebSocket message is larger than the tunnel allows.");
            }
            while (!result.EndOfMessage);

            byte[] payload = new byte[1 + (int)message.Length];
            payload[0] = result.MessageType == WebSocketMessageType.Text ? (byte)1 : (byte)2;
            message.GetBuffer().AsSpan(0, (int)message.Length).CopyTo(payload.AsSpan(1));

            await link.SendAsync(TunnelFrameType.Data, streamId, payload, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task TryResetAsync(TunnelLink link, int streamId, string reason)
    {
        try
        {
            await link.SendAsync(
                TunnelFrameType.Reset,
                streamId,
                Encoding.UTF8.GetBytes(reason),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The tunnel is gone; nothing left to tell it.
        }
    }

    private static string? HeaderValue(TunnelOpen open, string name)
    {
        foreach (KeyValuePair<string, string> header in open.Headers)
        {
            if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase))
                return header.Value;
        }

        return null;
    }

    private static List<KeyValuePair<string, string>> ResponseHeaders(HttpResponseMessage response)
    {
        var headers = new List<KeyValuePair<string, string>>();

        foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
        {
            foreach (string value in header.Value)
                headers.Add(new(header.Key, value));
        }

        foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers)
        {
            foreach (string value in header.Value)
                headers.Add(new(header.Key, value));
        }

        return headers;
    }

    private static string Describe(TunnelFrame? frame, string fallback)
    {
        if (frame is not { Type: TunnelFrameType.Error })
            return fallback;

        try
        {
            using JsonDocument payload = JsonDocument.Parse(frame.Payload);

            string message = payload.RootElement.TryGetProperty("message", out JsonElement value)
                ? value.GetString() ?? fallback
                : fallback;

            string code = payload.RootElement.TryGetProperty("code", out JsonElement codeValue)
                ? codeValue.GetString() ?? "error"
                : "error";

            return $"{message} ({code})";
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private Uri TunnelUri()
    {
        var baseUri = new Uri(_options.BaseUrl.TrimEnd('/'));
        string scheme = baseUri.Scheme == "https" ? "wss" : "ws";

        return new Uri($"{scheme}://{baseUri.Authority}/v1/tunnel");
    }

    private string GatewayBase() => $"http://127.0.0.1:{_gateway.LanPort}";

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down; the outer loop checks the token.
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
        };

        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Send frames on one socket, one at a time.</summary>
    private sealed class TunnelLink(WebSocket socket)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public async Task SendAsync(
            TunnelFrameType type,
            int streamId,
            ReadOnlyMemory<byte> payload,
            CancellationToken cancellationToken)
        {
            byte[] frame = TunnelProtocol.Encode(type, streamId, payload.Span);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await socket
                    .SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task SendJsonAsync<T>(
            TunnelFrameType type,
            int streamId,
            T payload,
            CancellationToken cancellationToken) =>
            SendAsync(
                type,
                streamId,
                JsonSerializer.SerializeToUtf8Bytes(payload, TunnelProtocol.Json),
                cancellationToken);
    }

    /// <summary>Per-stream body or message queue.</summary>
    private sealed class StreamState(string kind) : IDisposable
    {
        private readonly string _kind = kind;

        public Pipe Body { get; } = new();

        public Channel<byte[]> Messages { get; } = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(32)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            });

        public CancellationTokenSource Cts { get; } = new();

        public TunnelClose? Close { get; private set; }

        public Task WriteAsync(byte[] payload, CancellationToken cancellationToken) =>
            string.Equals(_kind, "http", StringComparison.Ordinal)
                ? Body.Writer.WriteAsync(payload, cancellationToken).AsTask()
                : Messages.Writer.WriteAsync(payload, cancellationToken).AsTask();

        public Task CompleteAsync() =>
            string.Equals(_kind, "http", StringComparison.Ordinal)
                ? Body.Writer.CompleteAsync().AsTask()
                : Task.CompletedTask;

        public void ClientClosed(TunnelClose close)
        {
            Close = close;
            Messages.Writer.TryComplete();
        }

        public void Abort(string reason)
        {
            Cts.Cancel();
            Body.Writer.Complete(new IOException(reason));
            Messages.Writer.TryComplete();
        }

        public void Dispose()
        {
            Cts.Cancel();
            Cts.Dispose();
        }
    }
}
