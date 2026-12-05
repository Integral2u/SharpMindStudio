using SharpMind.Studio.Contracts.Guests;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services;

/// <summary>
/// Guest-facing account actions routed through the owner's registry session. The
/// instance holds the owner account, not the guest bearer, so opt-out and leave are
/// performed on the guest credential the gateway asserted for this circuit.
/// </summary>
public sealed class GuestSettingsService(RegistrySession session, StudioDeviceAccess device)
{
    public bool Available =>
        device.IsGuest && device.GuestAccountId.Length > 0 && session.IsSignedIn;

    public Task<InvitationPreference?> GetInvitationPreferenceAsync(CancellationToken cancellationToken = default) =>
        Available ? session.GetGuestInvitationPreferenceAsync(device.GuestAccountId, cancellationToken) : Task.FromResult<InvitationPreference?>(null);

    public Task<bool> SetInvitationPreferenceAsync(bool optOut, CancellationToken cancellationToken = default) =>
        Available
            ? session.SetGuestInvitationPreferenceAsync(device.GuestAccountId, optOut, cancellationToken)
            : Task.FromResult(false);

    /// <summary>Revoke this guest credential. The tunnel closes on the next request.</summary>
    public Task<bool> LeaveAsync(CancellationToken cancellationToken = default) =>
        Available
            ? session.RevokeGuestAsync(device.GuestAccountId, cancellationToken)
            : Task.FromResult(false);
}
