using System.Reflection;
using SharpMind.Core;
using SharpMind.Studio.Core.Serialization;

namespace SharpMind.Studio.Core.Vault;

/// <summary>One plugin parameter that asks the host for a secret by logical key.</summary>
public sealed record ToolSecretRequest(
    string Tool,
    string Parameter,
    string KeyName,
    string? Source = null);

public sealed record ToolSecretDiscoveryResult(
    IReadOnlyList<ToolSecretRequest> Requests,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Reflects plugin tool classes for [ToolSecret] parameters. Only string/string?
/// parameters with a non-empty key are accepted; invalid declarations are
/// reported as diagnostics and never exposed to the model schema.
/// </summary>
public static class ToolSecretDiscovery
{
    public static ToolSecretDiscoveryResult Discover(Type type, string? source = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        var requests = new List<ToolSecretRequest>();
        var warnings = new List<string>();
        var nullability = new NullabilityInfoContext();

        foreach (MethodInfo method in type.GetMethods(
                     BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
        {
            ParameterInfo[] parameters = method.GetParameters();
            bool anySecret = parameters.Any(p => p.GetCustomAttribute<ToolSecretAttribute>() is not null);
            if (!anySecret) continue;

            foreach (ParameterInfo parameter in parameters)
            {
                ToolSecretAttribute? secret = parameter.GetCustomAttribute<ToolSecretAttribute>();
                if (secret is null) continue;

                if (parameter.ParameterType != typeof(string))
                {
                    warnings.Add(
                        $"Tool '{method.Name}' marks parameter '{parameter.Name}' with [ToolSecret], " +
                        "but only string and string? parameters are supported.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(secret.KeyName))
                {
                    warnings.Add(
                        $"Tool '{method.Name}' marks parameter '{parameter.Name}' with [ToolSecret] " +
                        "but does not name a key.");
                    continue;
                }

                string key = secret.KeyName.Trim();
                if (key.Length > 128)
                {
                    warnings.Add(
                        $"Tool '{method.Name}' marks parameter '{parameter.Name}' with a [ToolSecret] key " +
                        "longer than 128 characters.");
                    continue;
                }

                if (!parameter.HasDefaultValue && parameter.ParameterType == typeof(string))
                {
                    NullabilityInfo info = nullability.Create(parameter);
                    if (info.WriteState == NullabilityState.NotNull)
                    {
                        warnings.Add(
                            $"Tool '{method.Name}' marks non-nullable parameter '{parameter.Name}' with " +
                            "[ToolSecret]; use string? so the tool can fall back when the secret is not granted.");
                    }
                }

                requests.Add(new ToolSecretRequest(method.Name, parameter.Name ?? "", key, source));
            }
        }

        return new ToolSecretDiscoveryResult(requests, warnings);
    }
}

public sealed record ToolSecretGrant
{
    public string KeyName { get; init; } = "";
    public string VaultEntry { get; init; } = "";
}

public sealed record ToolSecretGrantDocument
{
    public const string CurrentSchema = "studio-tool-secrets/1";
    public string Schema { get; init; } = CurrentSchema;
    public List<ToolSecretGrant> Grants { get; init; } = [];
}

/// <summary>
/// Persists the mapping from logical plugin secret keys to Vault entry names.
/// Only the mapping is stored here; names are never logged with values.
/// </summary>
public sealed class ToolSecretGrantStore
{
    public const int MaxKeyLength = 128;
    private readonly Lock _gate = new();
    private readonly string _path;
    private List<ToolSecretGrant> _grants;

    public ToolSecretGrantStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        _grants = Load();
    }

    public string Path => _path;

    public IReadOnlyList<ToolSecretGrant> Grants
    {
        get
        {
            lock (_gate)
            {
                return [.. _grants
                    .OrderBy(grant => grant.KeyName, StringComparer.OrdinalIgnoreCase)
                    .Select(grant => grant with { })];
            }
        }
    }

    public string? VaultEntryFor(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return null;
        string key = keyName.Trim();
        lock (_gate)
        {
            return _grants.FirstOrDefault(grant =>
                grant.KeyName.Equals(key, StringComparison.OrdinalIgnoreCase))?.VaultEntry;
        }
    }

    public void Grant(string keyName, string vaultEntry)
    {
        string key = ValidateKey(keyName);
        string entry = ValidateVaultEntry(vaultEntry);
        lock (_gate)
        {
            int index = _grants.FindIndex(grant =>
                grant.KeyName.Equals(key, StringComparison.OrdinalIgnoreCase));
            var stored = new ToolSecretGrant { KeyName = key, VaultEntry = entry };
            if (index >= 0) _grants[index] = stored;
            else _grants.Add(stored);
            SaveLocked();
        }
    }

    public bool Revoke(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return false;
        string key = keyName.Trim();
        lock (_gate)
        {
            int removed = _grants.RemoveAll(grant =>
                grant.KeyName.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;
            SaveLocked();
            return true;
        }
    }

    /// <summary>
    /// Resolver for IAgentBuilder.ToolSecretResolver: a granted key reads its
    /// mapped Vault entry; an ungranted or missing entry returns null so the
    /// plugin parameter falls back to its declared default.
    /// </summary>
    public Func<string, string?> CreateResolver(ISecretResolver? vault)
    {
        return key =>
        {
            string? entry = VaultEntryFor(key);
            if (entry is null || vault is null) return null;
            try { return vault.Resolve(entry); }
            catch { return null; }
        };
    }

    public static string ValidateKey(string keyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        string key = keyName.Trim();
        if (key.Length > MaxKeyLength)
            throw new ArgumentException($"A secret key can be at most {MaxKeyLength} characters.", nameof(keyName));
        if (key.Any(char.IsControl))
            throw new ArgumentException("A secret key cannot contain control characters.", nameof(keyName));
        return key;
    }

    public static string ValidateVaultEntry(string vaultEntry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultEntry);
        string entry = vaultEntry.Trim();
        if (!VaultStore.IsValidName(entry))
            throw new ArgumentException(
                "Pick a Vault entry name (letters, digits and underscores, starting with a letter or underscore).",
                nameof(vaultEntry));
        return entry;
    }

    private List<ToolSecretGrant> Load()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            ToolSecretGrantDocument document = JsonFile.Read<ToolSecretGrantDocument>(_path);
            if (document.Schema != ToolSecretGrantDocument.CurrentSchema) return [];
            var seen = new Dictionary<string, ToolSecretGrant>(StringComparer.OrdinalIgnoreCase);
            foreach (ToolSecretGrant grant in document.Grants ?? [])
            {
                if (string.IsNullOrWhiteSpace(grant.KeyName) || string.IsNullOrWhiteSpace(grant.VaultEntry))
                    continue;
                string key = grant.KeyName.Trim();
                string entry = grant.VaultEntry.Trim();
                if (key.Length > MaxKeyLength || !VaultStore.IsValidName(entry)) continue;
                seen[key] = new ToolSecretGrant { KeyName = key, VaultEntry = entry };
            }
            return [.. seen.Values];
        }
        catch
        {
            return [];
        }
    }

    private void SaveLocked()
    {
        string? folder = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
        JsonFile.Write(_path, new ToolSecretGrantDocument
        {
            Grants = [.. _grants],
        });
    }
}
