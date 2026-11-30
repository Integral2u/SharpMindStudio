using System.Text.Json;

namespace SharpMind.Studio.Registry;

/// <summary>
/// The instance's long-lived ES256 identity, plus the id the registry assigned it.
/// </summary>
/// <remarks>
/// Stored through <see cref="ProtectedFile"/>: DPAPI on Windows, a <c>0600</c> file elsewhere.
/// Losing this file costs one re-registration, which consumes a plan slot until the old
/// instance is revoked.
/// </remarks>
public sealed class InstanceKeyStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _path;

    /// <summary>Create the store.</summary>
    /// <param name="directory">Override for tests; defaults to LocalAppData.</param>
    public InstanceKeyStore(string? directory = null)
    {
        string root = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SharpMind",
            "Studio");

        _path = Path.Combine(root, "instance.key");
    }

    /// <summary>Read the saved identity, or null when there is none yet.</summary>
    public (string InstanceId, byte[] PrivateKey)? Load()
    {
        if (!File.Exists(_path))
            return null;

        try
        {
            StoredKey? stored = JsonSerializer.Deserialize<StoredKey>(ProtectedFile.Read(_path), Json);

            if (stored is null || stored.InstanceId.Length == 0 || stored.PrivateKey.Length == 0)
                return null;

            return (stored.InstanceId, Convert.FromBase64String(stored.PrivateKey));
        }
        catch (Exception)
        {
            // Corrupt or written by another user: register again.
            return null;
        }
    }

    /// <summary>Persist the identity and the assigned instance id.</summary>
    public void Save(string instanceId, byte[] privateKey)
    {
        try
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(
                new StoredKey(instanceId, Convert.ToBase64String(privateKey)), Json);

            ProtectedFile.Write(_path, plain);
        }
        catch (Exception)
        {
            // Best effort: without it the instance re-registers on the next launch.
        }
    }

    private sealed record StoredKey(string InstanceId, string PrivateKey);
}
