using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text.Json;

namespace SharpMind.Studio.Contracts.Tunnel;

/// <summary>
/// Frames carried by the instance tunnel: one binary WebSocket message per frame.
/// </summary>
/// <remarks>
/// The tunnel is a tiny multiplexer. The registry opens a stream per browser connection and
/// forwards bytes; the instance dials its own gateway on loopback and answers. HTTP is raw
/// request/response bytes; WebSockets carry a one-byte message-kind prefix so text and binary
/// frames survive the hop. Nothing is persisted: the socket is the route.
/// </remarks>
public enum TunnelFrameType : byte
{
    /// <summary>Instance → registry: <c>{"instanceId": "..."}</c>.</summary>
    Hello = 1,

    /// <summary>Registry → instance: <c>{"nonce": "..."}</c>.</summary>
    Challenge = 2,

    /// <summary>Instance → registry: <c>{"signature": "..."}</c>.</summary>
    Proof = 3,

    /// <summary>Registry → instance: handshake accepted.</summary>
    Ready = 4,

    /// <summary>Either side: control message, payload is JSON.</summary>
    Error = 5,

    /// <summary>Registry → instance: open a stream. Payload is a <see cref="TunnelOpen"/>.</summary>
    Open = 16,

    /// <summary>Instance → registry: the upstream connection is ready. Payload is a <see cref="TunnelAck"/>.</summary>
    OpenAck = 17,

    /// <summary>Either direction: stream bytes.</summary>
    Data = 18,

    /// <summary>Registry → instance: the request body is complete.</summary>
    End = 19,

    /// <summary>Either side: abort a stream. Payload is a UTF-8 reason.</summary>
    Reset = 20,

    /// <summary>Instance → registry: HTTP status and headers. Payload is a <see cref="TunnelResponse"/>.</summary>
    Response = 21,

    /// <summary>Either side: close a WebSocket stream. Payload is a <see cref="TunnelClose"/>.</summary>
    WsClose = 22,
}

/// <summary>One decoded frame.</summary>
public sealed record TunnelFrame(TunnelFrameType Type, int StreamId, byte[] Payload);

/// <summary>First message on the tunnel.</summary>
public sealed record TunnelHello(string InstanceId);

/// <summary>The registry's one-time nonce.</summary>
public sealed record TunnelChallenge(string Nonce);

/// <summary>ES256 signature over <see cref="TunnelProtocol.SigningString"/>.</summary>
public sealed record TunnelProof(string Signature);

/// <summary>Open a stream. <paramref name="Kind"/> is <c>http</c> or <c>ws</c>.</summary>
public sealed record TunnelOpen(
    string Kind,
    string Method,
    string Path,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    IReadOnlyList<string>? SubProtocols = null);

/// <summary>The upstream accepted the stream. <paramref name="Protocol"/> is the selected subprotocol.</summary>
public sealed record TunnelAck(string? Protocol);

/// <summary>An HTTP response head. Body bytes follow as <see cref="TunnelFrameType.Data"/>.</summary>
public sealed record TunnelResponse(int Status, IReadOnlyList<KeyValuePair<string, string>> Headers);

/// <summary>A WebSocket close, forwarded verbatim.</summary>
public sealed record TunnelClose(int Status, string? Description);

/// <summary>Encoding, signing strings and WebSocket message helpers.</summary>
public static class TunnelProtocol
{
    /// <summary>Wire header: type (1) + stream id (4) + payload length (4).</summary>
    public const int HeaderBytes = 9;

    /// <summary>Largest message either side will accept, so a bad frame cannot exhaust memory.</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    /// <summary>Largest payload a single frame can carry.</summary>
    public const int MaxPayloadBytes = MaxMessageBytes - HeaderBytes;

    /// <summary>Prefix that keeps a tunnel proof from being replayed as a presence proof.</summary>
    public const string SigningPrefix = "sharpmind-tunnel-v1";

    /// <summary>What the instance signs: protocol, instance and nonce, pipe separated.</summary>
    public static string SigningString(string instanceId, string nonce) =>
        $"{SigningPrefix}|{instanceId}|{nonce}";

    /// <summary>Serialize a frame for one WebSocket message.</summary>
    public static byte[] Encode(TunnelFrameType type, int streamId, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), "Frame payload is too large.");

        byte[] frame = new byte[HeaderBytes + payload.Length];
        frame[0] = (byte)type;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), streamId);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(5), payload.Length);
        payload.CopyTo(frame.AsSpan(HeaderBytes));

        return frame;
    }

    /// <summary>Parse one message. Throws on a malformed or oversized frame.</summary>
    public static TunnelFrame Decode(ReadOnlySpan<byte> message)
    {
        if (message.Length < HeaderBytes)
            throw new InvalidOperationException("Tunnel frame is shorter than its header.");

        var type = (TunnelFrameType)message[0];
        int streamId = BinaryPrimitives.ReadInt32BigEndian(message[1..]);
        int length = BinaryPrimitives.ReadInt32BigEndian(message[5..]);

        if (length < 0 || length != message.Length - HeaderBytes)
            throw new InvalidOperationException("Tunnel frame length does not match its payload.");

        return new TunnelFrame(type, streamId, message[HeaderBytes..].ToArray());
    }

    /// <summary>Read one complete message, or null when the peer closed the socket.</summary>
    public static async Task<TunnelFrame?> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[64 * 1024];
        using var message = new MemoryStream();

        WebSocketReceiveResult result;

        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            message.Write(buffer, 0, result.Count);

            if (message.Length > MaxMessageBytes)
                throw new InvalidOperationException("Tunnel message is too large.");
        }
        while (!result.EndOfMessage);

        return Decode(message.GetBuffer().AsSpan(0, (int)message.Length));
    }

    /// <summary>JSON used for control payloads.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
