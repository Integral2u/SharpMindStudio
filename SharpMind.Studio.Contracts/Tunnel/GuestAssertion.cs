namespace SharpMind.Studio.Contracts.Tunnel;

/// <summary>
/// What the registry asserts about a signed-in guest. It is only trusted when it arrives through
/// the instance tunnel, and the registry strips any client-supplied copy before adding it.
/// </summary>
public sealed record GuestAssertion(
    string GuestAccountId,
    string GuestHandle,
    string MembershipId,
    string OwnerAccountId,
    string OwnerHandle,
    string Role,
    bool AllowWorkCreate,
    DateTimeOffset ExpiresAt);
