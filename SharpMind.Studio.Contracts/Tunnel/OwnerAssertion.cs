namespace SharpMind.Studio.Contracts.Tunnel;

/// <summary>
/// The registry's assertion that this browser was sent by the owner of the host. It is only
/// trusted over the instance tunnel, and only when the account id matches the instance's
/// signed-in account.
/// </summary>
public sealed record OwnerAssertion(
    string AccountId,
    string Handle,
    DateTimeOffset ExpiresAt);
