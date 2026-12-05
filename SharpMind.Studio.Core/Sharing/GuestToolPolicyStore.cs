using SharpMind.Studio.Core.Serialization;
using SharpMind.Studio.Core.Work;

namespace SharpMind.Studio.Core.Sharing;

/// <summary>On-disk shape of the per-guest tool ceilings.</summary>
public sealed record GuestToolPoliciesDocument
{
    public const string CurrentSchema = "studio-guest-tools/1";

    public string Schema { get; init; } = CurrentSchema;

    /// <summary>Tool overrides keyed by the guest credential id.</summary>
    public Dictionary<string, ToolPermissionSet> Guests { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A guest's tool policy. An empty set means inherit: the guest follows the
/// owner's resolved permission for each chat. A value caps the owner's value,
/// it never grants more.
/// </summary>
public sealed class GuestToolPolicyStore
{
    public const string FileName = "guest-tools.json";

    private readonly Lock _gate = new();
    private GuestToolPoliciesDocument _document;

    public GuestToolPolicyStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        string root = System.IO.Path.GetFullPath(folder);
        Directory.CreateDirectory(root);
        Path = System.IO.Path.Combine(root, FileName);
        _document = Load();
    }

    /// <summary>Full path of the JSON file, for diagnostics.</summary>
    public string Path { get; }

    /// <summary>The guest's policy, or an empty set when it inherits everything.</summary>
    public ToolPermissionSet For(string? guestAccountId)
    {
        if (string.IsNullOrWhiteSpace(guestAccountId)) return new ToolPermissionSet();

        lock (_gate)
        {
            return _document.Guests.TryGetValue(guestAccountId, out ToolPermissionSet? value)
                ? new ToolPermissionSet
                {
                    Tools = new Dictionary<string, WorkToolPermission>(
                        value.Tools, StringComparer.OrdinalIgnoreCase),
                    Groups = new Dictionary<string, WorkToolPermission>(
                        value.Groups, StringComparer.OrdinalIgnoreCase),
                }
                : new ToolPermissionSet();
        }
    }

    /// <summary>Replace one guest's policy. An empty set removes the file entry.</summary>
    public void Save(string guestAccountId, ToolPermissionSet permissions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(guestAccountId);
        ArgumentNullException.ThrowIfNull(permissions);

        lock (_gate)
        {
            if (permissions.IsEmpty) _document.Guests.Remove(guestAccountId);
            else _document.Guests[guestAccountId] = permissions;
            SaveLocked();
        }
    }

    /// <summary>Drop policies for guests that are no longer active.</summary>
    public void Prune(IReadOnlySet<string> activeGuestIds)
    {
        lock (_gate)
        {
            List<string> stale = [.. _document.Guests.Keys
                .Where(id => !activeGuestIds.Contains(id))];

            if (stale.Count == 0) return;
            foreach (string id in stale) _document.Guests.Remove(id);
            SaveLocked();
        }
    }

    private GuestToolPoliciesDocument Load()
    {
        try
        {
            if (!File.Exists(Path)) return new GuestToolPoliciesDocument();
            GuestToolPoliciesDocument document = JsonFile.Read<GuestToolPoliciesDocument>(Path);

            if (document.Schema != GuestToolPoliciesDocument.CurrentSchema)
                return new GuestToolPoliciesDocument();

            document.Guests = document.Guests is null
                ? new Dictionary<string, ToolPermissionSet>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ToolPermissionSet>(
                    document.Guests, StringComparer.OrdinalIgnoreCase);
            return document;
        }
        catch
        {
            return new GuestToolPoliciesDocument();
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
            // A read-only profile must not break the guest panel.
        }
    }
}
