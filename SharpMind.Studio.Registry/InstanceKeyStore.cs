using System.Text.Json;

namespace SharpMind.Studio.Registry;

/// <summary>
/// One long-lived ES256 identity per signed-in account, plus the id the registry assigned it.
/// </summary>
/// <remarks>
/// Stored through <see cref="ProtectedFile"/>: DPAPI on Windows, a <c>0600</c> file elsewhere.
/// A machine can be enrolled under more than one account, so each account gets its own file.
/// The old single <c>instance.key</c> is kept as a migration source: it belongs to whichever
/// account the registry lists that instance under, and is copied into that account's file the
/// first time that account signs in.
/// </remarks>
public sealed class InstanceKeyStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _directory;
    private readonly string _legacyPath;

    /// <summary>Create the store.</summary>
    /// <param name="directory">Override for tests; defaults to LocalAppData.</param>
    public InstanceKeyStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SharpMind",
            "Studio");

        _legacyPath = Path.Combine(_directory, "instance.key");
    }

    /// <summary>Read the saved identity for one account, or null when that account has none yet.</summary>
    public (string InstanceId, byte[] PrivateKey)? Load(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return Read(AccountPath(accountId));
    }

    /// <summary>Read the original single-account key, when it still exists.</summary>
    public (string InstanceId, byte[] PrivateKey)? LoadLegacy() => Read(_legacyPath);

    /// <summary>Persist one account's identity.</summary>
    public void Save(string accountId, string instanceId, byte[] privateKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(privateKey);

        try
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(
                new StoredKey(instanceId, Convert.ToBase64String(privateKey)), Json);

            ProtectedFile.Write(AccountPath(accountId), plain);
        }
        catch (Exception)
        {
            // Best effort: without it the instance re-registers on the next launch.
        }
    }

    private string AccountPath(string accountId) =>
        Path.Combine(_directory, $"instance.{Safe(accountId)}.key");

    private static (string InstanceId, byte[] PrivateKey)? Read(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            StoredKey? stored = JsonSerializer.Deserialize<StoredKey>(ProtectedFile.Read(path), Json);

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

    private static string Safe(string accountId)
    {
        Span<char> buffer = stackalloc char[accountId.Length];
        int count = 0;

        foreach (char c in accountId)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
                buffer[count++] = c;
        }

        return count == 0 ? "account" : new string(buffer[..count]);
    }

    private sealed record StoredKey(string InstanceId, string PrivateKey);
}
