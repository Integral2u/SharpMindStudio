using System.Security.Cryptography;
using System.Text.Json;

namespace SharpMind.Studio.Registry;

/// <summary>
/// The instance's long-lived ES256 identity, DPAPI-protected for the current Windows user,
/// plus the id the registry assigned it.
/// </summary>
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
    public (string InstanceId, byte[] PrivateKey) ? Load()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_path))
            return null;

        try
        {
            byte[] plain = ProtectedData.Unprotect(
                File.ReadAllBytes(_path), optionalEntropy: null, DataProtectionScope.CurrentUser);

            StoredKey? stored = JsonSerializer.Deserialize<StoredKey>(plain, Json);

            if (stored is null || stored.InstanceId.Length == 0 || stored.PrivateKey.Length == 0)
                return null;

            return (stored.InstanceId, Convert.FromBase64String(stored.PrivateKey));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Persist the identity and the assigned instance id.</summary>
    public void Save(string instanceId, byte[] privateKey)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (directory is not null)
                Directory.CreateDirectory(directory);

            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(
                new StoredKey(instanceId, Convert.ToBase64String(privateKey)), Json);

            File.WriteAllBytes(_path, ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser));
        }
        catch (Exception)
        {
            // Best effort: without it the instance re-registers on the next launch.
        }
    }

    private sealed record StoredKey(string InstanceId, string PrivateKey);
}
