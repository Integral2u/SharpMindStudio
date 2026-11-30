namespace SharpMind.Studio.Contracts.Presence;

/// <summary>
/// The exact bytes an instance signs to prove it holds its private key.
/// </summary>
/// <remarks>
/// Shared by the registry and the instance so the two cannot drift. The nonce is per-connection,
/// so a captured signature is useless on the next handshake.
/// </remarks>
public static class PresenceProtocol
{
    /// <summary>Domain separator, so this signature can never be replayed as another kind.</summary>
    public const string Prefix = "sharpmind-instance-v1";

    /// <summary>Canonical string to sign with ES256/SHA-256.</summary>
    public static string SigningString(string instanceId, string nonceBase64) =>
        $"{Prefix}|{instanceId}|{nonceBase64}";
}
