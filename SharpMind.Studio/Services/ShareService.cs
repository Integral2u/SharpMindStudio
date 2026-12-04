using SharpMind.Studio.Contracts.Invitations;
using SharpMind.Studio.Core.Sharing;
using SharpMind.Studio.Core.Work;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services;

/// <summary>
/// Owner-facing share operations plus the guest view of them. The instance owns the table;
/// the registry only supplies the list of guests and their identity.
/// </summary>
public sealed class ShareService(
    ShareStore store,
    GuestToolPolicyStore guestToolPolicies,
    RegistrySession session)
{
    /// <summary>Raised whenever a share is added, removed, or pruned.</summary>
    public event Action? Changed
    {
        add => store.Changed += value;
        remove => store.Changed -= value;
    }

    /// <summary>Grants on one resource.</summary>
    public IReadOnlyList<ShareEntry> ForResource(string kind, string id) => store.ForResource(kind, id);

    /// <summary>Grants held by the signed-in guest.</summary>
    public IReadOnlyList<ShareEntry> ForGuest(string guestAccountId) => store.ForGuest(guestAccountId);

    /// <summary>True when any guest has access.</summary>
    public bool IsShared(string kind, string id) => store.IsShared(kind, id);

    /// <summary>How many guests have access.</summary>
    public int Count(string kind, string id) => store.Count(kind, id);

    /// <summary>
    /// The active guests on the owner's account. Also prunes shares for guests that were
    /// revoked or deleted, so the badges and the picker stay truthful.
    /// </summary>
    public async Task<List<GuestSummary>> GetOwnerGuestsAsync(CancellationToken cancellationToken = default)
    {
        List<GuestSummary>? guests = await session.GetGuestsAsync(cancellationToken).ConfigureAwait(false);

        if (guests is null)
            return [];

        List<GuestSummary> active = [.. guests.Where(guest =>
            string.Equals(guest.State, "active", StringComparison.Ordinal))];

        HashSet<string> activeIds = active.Select(guest => guest.AccountId).ToHashSet(StringComparer.Ordinal);
        store.Prune(activeIds);
        guestToolPolicies.Prune(activeIds);
        return active;
    }

    /// <summary>A guest's tool ceiling; empty means inherit the owner's permissions.</summary>
    public ToolPermissionSet GuestTools(string guestAccountId) =>
        guestToolPolicies.For(guestAccountId);

    /// <summary>Replace a guest's tool ceiling.</summary>
    public void SetGuestTools(string guestAccountId, ToolPermissionSet permissions) =>
        guestToolPolicies.Save(guestAccountId, permissions);

    /// <summary>Grant one guest access to one resource.</summary>
    public void Share(string kind, string id, GuestSummary guest) =>
        store.Set(kind, id, guest.AccountId, guest.Handle, guest.Role, DateTimeOffset.UtcNow);

    /// <summary>Remove one guest's access.</summary>
    public void Unshare(string kind, string id, string guestAccountId) =>
        store.Remove(kind, id, guestAccountId);
}
