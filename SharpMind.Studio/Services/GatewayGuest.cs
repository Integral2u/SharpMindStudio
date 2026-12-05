using System.Text.Json;
using SharpMind.Studio.Contracts.Tunnel;

namespace SharpMind.Studio.Services;

/// <summary>
/// A registry-asserted guest. The assertion is base64 JSON in a header added by the relay; it is
/// only honoured when the request also carries the tunnel marker, so a LAN client cannot forge it.
/// </summary>
public sealed record GatewayGuest(
    string GuestAccountId,
    string GuestHandle,
    string MembershipId,
    string OwnerAccountId,
    string OwnerHandle,
    string Role,
    bool AllowWorkCreate,
    DateTimeOffset ExpiresAt)
{
    /// <summary>Header set by the relay after stripping any client-supplied copy.</summary>
    public const string HeaderName = "X-SharpMind-Guest";

    /// <summary>Request item holding the parsed assertion.</summary>
    public const string ItemKey = "sharpMind.guest";

    /// <summary>Parse and validate the assertion header.</summary>
    public static bool TryFrom(HttpRequest request, out GatewayGuest guest)
    {
        guest = null!;

        string raw = request.Headers[HeaderName].ToString();

        if (raw.Length == 0)
            return false;

        try
        {
            GuestAssertion? assertion = JsonSerializer.Deserialize<GuestAssertion>(
                Convert.FromBase64String(raw),
                TunnelProtocol.Json);

            if (assertion is null || assertion.ExpiresAt <= DateTimeOffset.UtcNow)
                return false;

            guest = new GatewayGuest(
                assertion.GuestAccountId,
                assertion.GuestHandle,
                assertion.MembershipId,
                assertion.OwnerAccountId,
                assertion.OwnerHandle,
                assertion.Role,
                assertion.AllowWorkCreate,
                assertion.ExpiresAt);

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Guests see Chat and Work; settings, training, tests, compute, labs and admin APIs are owner-only.</summary>
    public static bool AllowsPath(string path) =>
        !Under(path, "/settings") &&
        !Under(path, "/gateway") &&
        !Under(path, "/pair") &&
        !Under(path, "/api") &&
        !Under(path, "/training") &&
        !Under(path, "/lab") &&
        !Under(path, "/test") &&
        !Under(path, "/compute") &&
        !Under(path, "/welcome") &&
        !Under(path, "/runs") &&
        !Under(path, "/run");

    private static bool Under(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        (path.Length == prefix.Length || path[prefix.Length] is '/' or '?');
}
