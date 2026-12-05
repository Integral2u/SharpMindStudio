using System.Text.Json;
using SharpMind.Studio.Contracts.Tunnel;

namespace SharpMind.Studio.Services;

/// <summary>
/// The registry's assertion that this browser was sent by the owner of the host. Honoured only
/// over the instance tunnel, and only when the account matches this instance's own account.
/// </summary>
public sealed record GatewayOwner(string AccountId, string Handle, DateTimeOffset ExpiresAt)
{
    /// <summary>Header set by the relay after stripping any client-supplied copy.</summary>
    public const string HeaderName = "X-SharpMind-Owner";

    /// <summary>Request item holding the parsed assertion.</summary>
    public const string ItemKey = "sharpMind.owner";

    /// <summary>Parse and validate the assertion header.</summary>
    public static bool TryFrom(HttpRequest request, out GatewayOwner owner)
    {
        owner = null!;

        string raw = request.Headers[HeaderName].ToString();

        if (raw.Length == 0)
            return false;

        try
        {
            OwnerAssertion? assertion = JsonSerializer.Deserialize<OwnerAssertion>(
                Convert.FromBase64String(raw),
                TunnelProtocol.Json);

            if (assertion is null || assertion.ExpiresAt <= DateTimeOffset.UtcNow)
                return false;

            owner = new GatewayOwner(assertion.AccountId, assertion.Handle, assertion.ExpiresAt);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
