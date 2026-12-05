namespace SharpMind.Studio.Core.Sharing;

/// <summary>
/// Whether a guest may start a new conversation in the current project. A guest can
/// start Work chats only when the owner shared that project and allowed Work-create.
/// Chat conversations are owner-only.
/// </summary>
public static class GuestConversationPolicy
{
    public static bool CanStart(
        bool isGuest,
        string mode,
        bool allowWorkCreate,
        string? guestId,
        string? projectId,
        IEnumerable<ShareEntry> grants,
        out string error)
    {
        error = "";

        if (!isGuest)
            return true;

        if (!string.Equals(mode, "work", StringComparison.OrdinalIgnoreCase))
        {
            error = "Guests cannot start new Chat conversations.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(guestId))
        {
            error = "This guest session is not linked to a guest account.";
            return false;
        }

        bool shared = grants.Any(entry =>
            string.Equals(entry.ResourceKind, ShareKinds.WorkProject, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.ResourceId, projectId, StringComparison.OrdinalIgnoreCase));

        if (!shared)
        {
            error = "This Work project is not shared with you.";
            return false;
        }

        if (!allowWorkCreate)
        {
            error = "The owner has not allowed new Work chats for this guest.";
            return false;
        }

        return true;
    }
}
