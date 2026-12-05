using SharpMind.Studio.Core.Serialization;

namespace SharpMind.Studio.Core.Sharing;

/// <summary>Resource kinds a share can point at.</summary>
public static class ShareKinds
{
    /// <summary>One Chat conversation, identified by <c>ChatSessionDocument.Id</c>.</summary>
    public const string Chat = "chat";

    /// <summary>One Work project, identified by <c>ProjectDocument.Id</c>. Covers all its chats.</summary>
    public const string WorkProject = "work-project";
}

/// <summary>One guest's grant on one resource.</summary>
public sealed record ShareEntry(
    string ResourceKind,
    string ResourceId,
    string GuestAccountId,
    string GuestHandle,
    string Role,
    DateTimeOffset CreatedUtc);

/// <summary>On-disk shape of the instance's share table.</summary>
public sealed record ShareDocument
{
    public const string CurrentSchema = "studio-shares/1";

    public string Schema { get; init; } = CurrentSchema;

    public List<ShareEntry> Shares { get; set; } = [];
}

/// <summary>
/// The instance's share table. Lives in the owner's profile, not the registry: the instance is
/// the source of truth for what is exposed, and the registry only states who the guest is.
/// </summary>
public sealed class ShareStore
{
    public const string FileName = "shares.json";

    private readonly Lock _gate = new();
    private ShareDocument _document;

    /// <summary>Create the store under a folder, e.g. <see cref="StudioPaths.Projects"/>.</summary>
    public ShareStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        string root = System.IO.Path.GetFullPath(folder);
        Directory.CreateDirectory(root);
        Path = System.IO.Path.Combine(root, FileName);
        _document = Load();
    }

    /// <summary>Raised after any share changes, so the sidebar badges refresh.</summary>
    public event Action? Changed;

    /// <summary>Full path of the JSON file, for diagnostics.</summary>
    public string Path { get; }

    /// <summary>Grants for one resource.</summary>
    public IReadOnlyList<ShareEntry> ForResource(string kind, string id)
    {
        lock (_gate)
        {
            return [.. _document.Shares.Where(entry =>
                string.Equals(entry.ResourceKind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.ResourceId, id, StringComparison.OrdinalIgnoreCase))];
        }
    }

    /// <summary>Every grant held by one guest, across chats and projects.</summary>
    public IReadOnlyList<ShareEntry> ForGuest(string guestAccountId)
    {
        lock (_gate)
        {
            return [.. _document.Shares.Where(entry =>
                string.Equals(entry.GuestAccountId, guestAccountId, StringComparison.Ordinal))];
        }
    }

    /// <summary>True when any guest can see this resource.</summary>
    public bool IsShared(string kind, string id) => Count(kind, id) > 0;

    /// <summary>Number of guests the resource is shared with.</summary>
    public int Count(string kind, string id)
    {
        lock (_gate)
        {
            return _document.Shares.Count(entry =>
                string.Equals(entry.ResourceKind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.ResourceId, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Grant or replace one guest's access to one resource.</summary>
    public void Set(
        string kind,
        string id,
        string guestAccountId,
        string guestHandle,
        string role,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(guestAccountId);

        lock (_gate)
        {
            _document.Shares.RemoveAll(entry =>
                string.Equals(entry.ResourceKind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.ResourceId, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.GuestAccountId, guestAccountId, StringComparison.Ordinal));

            _document.Shares.Add(new ShareEntry(kind, id, guestAccountId, guestHandle, role, now));
            SaveLocked();
        }

        Changed?.Invoke();
    }

    /// <summary>Remove one guest's access to one resource.</summary>
    public void Remove(string kind, string id, string guestAccountId)
    {
        lock (_gate)
        {
            int removed = _document.Shares.RemoveAll(entry =>
                string.Equals(entry.ResourceKind, kind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.ResourceId, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.GuestAccountId, guestAccountId, StringComparison.Ordinal));

            if (removed == 0) return;
            SaveLocked();
        }

        Changed?.Invoke();
    }

    /// <summary>Drop grants for guests that are no longer active (revoked or deleted).</summary>
    public void Prune(IReadOnlySet<string> activeGuestIds)
    {
        lock (_gate)
        {
            int removed = _document.Shares.RemoveAll(entry => !activeGuestIds.Contains(entry.GuestAccountId));

            if (removed == 0) return;
            SaveLocked();
        }

        Changed?.Invoke();
    }

    private ShareDocument Load()
    {
        try
        {
            if (!File.Exists(Path)) return new ShareDocument();
            ShareDocument document = JsonFile.Read<ShareDocument>(Path);

            if (document.Schema != ShareDocument.CurrentSchema)
                return new ShareDocument();

            document.Shares = document.Shares is null ? [] : [.. document.Shares];
            return document;
        }
        catch
        {
            return new ShareDocument();
        }
    }

    private void SaveLocked()
    {
        try
        {
            JsonFile.Write(Path, _document);
        }
        catch
        {
            // A read-only profile must not break sharing UI; the in-memory table still works
            // for this session.
        }
    }
}
