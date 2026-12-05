using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SharpMind.Studio.Contracts.Instances;
using SharpMind.Studio.Contracts.Presence;

namespace SharpMind.Studio.Registry;

/// <summary>
/// Holds one presence socket while the user is signed in, so the registry can say this
/// instance is running.
/// </summary>
/// <remarks>
/// The socket is the presence: connect, prove the key, stay connected. Nothing is polled and
/// nothing is persisted beyond the instance id and the key. Reconnects back off so a registry
/// restart does not stampede.
/// </remarks>
public sealed class InstancePresenceService : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RegistrySession _session;
    private readonly RegistryClient _client;
    private readonly RegistryOptions _options;
    private readonly InstanceKeyStore _keys;
    private readonly ILogger<InstancePresenceService> _logger;

    /// <summary>Create the service.</summary>
    public InstancePresenceService(
        RegistrySession session,
        RegistryClient client,
        RegistryOptions options,
        InstanceKeyStore keys,
        ILogger<InstancePresenceService> logger)
    {
        _session = session;
        _client = client;
        _options = options;
        _keys = keys;
        _logger = logger;
    }

    /// <summary>True while the registry considers this instance online.</summary>
    public bool IsOnline { get; private set; }

    /// <summary>The registry-assigned instance id, once registered.</summary>
    public string? InstanceId { get; private set; }

    /// <summary>Last connection failure, for the UI to show when the chip is grey.</summary>
    public string? LastError { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan backoff = TimeSpan.FromSeconds(3);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_session.IsSignedIn || _session.Account?.Id is not { Length: > 0 } accountId)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
                    continue;
                }

                await RunConnectedAsync(accountId, stoppingToken).ConfigureAwait(false);
                backoff = TimeSpan.FromSeconds(3);
            }
            catch (OperationCanceledException)
            {
                // Shutting down.
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _logger.LogWarning(ex, "Presence connection ended");
            }
            finally
            {
                IsOnline = false;
            }

            try
            {
                await Task.Delay(backoff, stoppingToken).ConfigureAwait(false);
                backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 60));
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task RunConnectedAsync(string accountId, CancellationToken cancellationToken)
    {
        (string instanceId, byte[] privateKey) = await EnsureRegisteredAsync(accountId, cancellationToken).ConfigureAwait(false);

        using ECDsa key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(privateKey, out _);

        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        await socket.ConnectAsync(PresenceUri(), cancellationToken).ConfigureAwait(false);

        await SendAsync(socket, new { type = "hello", instanceId }, cancellationToken).ConfigureAwait(false);

        using JsonDocument challenge = await ReceiveAsync(socket, cancellationToken).ConfigureAwait(false);
        string nonce = challenge.RootElement.GetProperty("nonce").GetString()!;

        byte[] data = Encoding.UTF8.GetBytes(PresenceProtocol.SigningString(instanceId, nonce));
        string signature = Convert.ToBase64String(key.SignData(
            data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        await SendAsync(socket, new { type = "proof", signature }, cancellationToken).ConfigureAwait(false);

        using JsonDocument ready = await ReceiveAsync(socket, cancellationToken).ConfigureAwait(false);

        if (ready.RootElement.GetProperty("type").GetString() != "ready")
        {
            _logger.LogWarning("Registry refused presence: {Reply}", ready.RootElement.ToString());
            return;
        }

        IsOnline = true;
        LastError = null;
        _logger.LogInformation("Instance {InstanceId} is online", instanceId);

        // Receive and keep-alive run side by side until the server hangs up. They cannot share a
        // loop: cancelling a ReceiveAsync aborts the whole socket in .NET, so a "drain with a
        // timeout" would drop the connection every keep-alive interval.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task keepAlive = KeepAliveAsync(socket, lifetime.Token);
        Task signOutWatch = WatchSignOutAsync(socket, accountId, lifetime);

        try
        {
            await DrainAsync(socket, lifetime.Token).ConfigureAwait(false);
        }
        finally
        {
            lifetime.Cancel();

            foreach (Task task in new[] { keepAlive, signOutWatch })
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Whatever ended the socket will be reported by the receive loop.
                }
            }
        }
    }

    private async Task WatchSignOutAsync(WebSocket socket, string accountId, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), lifetime.Token).ConfigureAwait(false);

                if (string.Equals(_session.Account?.Id, accountId, StringComparison.Ordinal))
                    continue;

                if (socket.State == WebSocketState.Open)
                {
                    try
                    {
                        await socket.CloseOutputAsync(
                            WebSocketCloseStatus.NormalClosure,
                            "signed out or account changed",
                            CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Already gone.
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

    private static async Task DrainAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[1024];

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            WebSocketReceiveResult result = await socket
                .ReceiveAsync(buffer, cancellationToken)
                .ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
                break;
        }
    }

    private static async Task KeepAliveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);

                // The server ignores everything but close; this keeps NAT and proxy paths warm.
                await SendAsync(socket, new { type = "ping" }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception)
        {
            // A failed send means the socket is gone; the receive loop notices it too.
        }
    }

    private async Task<(string InstanceId, byte[] PrivateKey)> EnsureRegisteredAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        if (_keys.Load(accountId) is { } saved)
        {
            InstanceId = saved.InstanceId;
            return saved;
        }

        // The pre-multi-account key belongs to one account. Adopt it only for the account
        // whose instance list contains it, so signing in as someone else never steals it.
        if (_keys.LoadLegacy() is { } legacy &&
            await OwnsInstanceAsync(legacy.InstanceId, cancellationToken).ConfigureAwait(false))
        {
            _keys.Save(accountId, legacy.InstanceId, legacy.PrivateKey);
            InstanceId = legacy.InstanceId;
            return legacy;
        }

        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        byte[] privateKey = key.ExportPkcs8PrivateKey();

        InstanceSummary? registered = await _client
            .RegisterInstanceAsync(Environment.MachineName, PlatformName(), publicKey, cancellationToken)
            .ConfigureAwait(false);

        if (registered is null)
            throw new InvalidOperationException("Instance registration failed. Check the account plan and sign in again.");

        _keys.Save(accountId, registered.Id, privateKey);
        InstanceId = registered.Id;

        return (registered.Id, privateKey);
    }

    private async Task<bool> OwnsInstanceAsync(string instanceId, CancellationToken cancellationToken)
    {
        InstancesResponse? response = await _client
            .GetInstancesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (response is null)
            throw new InvalidOperationException("Could not check which account owns the existing instance key.");

        return response.Instances.Any(instance =>
            string.Equals(instance.Id, instanceId, StringComparison.Ordinal));
    }

    private Uri PresenceUri()
    {
        var baseUri = new Uri(_options.BaseUrl.TrimEnd('/'));
        string scheme = baseUri.Scheme == "https" ? "wss" : "ws";

        return new Uri($"{scheme}://{baseUri.Authority}/v1/presence");
    }

    private static string PlatformName() =>
        OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsMacOS() ? "macos" : "linux";

    private static Task SendAsync(WebSocket socket, object message, CancellationToken cancellationToken) =>
        socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(message, Json),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);

    private static async Task<JsonDocument> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[8192];
        WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);

        return JsonDocument.Parse(buffer.AsMemory(0, result.Count));
    }
}
