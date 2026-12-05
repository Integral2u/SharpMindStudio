using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

namespace SharpMind.Studio.Services;

/// <summary>
/// Marks a request that came through the instance tunnel rather than from a local process.
/// </summary>
/// <remarks>
/// The gateway treats a loopback peer as an administrator. Relayed requests also arrive from
/// loopback, so without a marker a phone could reach the admin surface without pairing. The
/// marker is a per-process secret: a local app cannot forge it, and even if it could, it only
/// skips the admin shortcut and falls through to normal device-cookie authentication.
/// </remarks>
public static class TunnelOrigin
{
    /// <summary>Header the tunnel agent adds to every relayed request.</summary>
    public const string HeaderName = "X-SharpMind-Tunnel";

    /// <summary>Random per-process value, never persisted or logged.</summary>
    public static string Secret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>True when the request carries this process's tunnel marker.</summary>
    public static bool IsTunneled(HttpRequest request)
    {
        string supplied = request.Headers[HeaderName].ToString();

        if (supplied.Length != Secret.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(supplied),
            System.Text.Encoding.ASCII.GetBytes(Secret));
    }
}
