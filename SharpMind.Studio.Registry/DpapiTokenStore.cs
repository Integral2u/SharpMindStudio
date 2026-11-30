using System.Security.Cryptography;
using System.Text.Json;

namespace SharpMind.Studio.Registry;

/// <summary>
/// Persists the session across restarts, DPAPI-protected for the current Windows user.
/// </summary>
/// <remarks>
/// Tokens are encrypted with the OS user key, so another account on the machine cannot read
/// them. On non-Windows platforms it degrades to memory only: the app still runs, the session
/// just does not survive a restart.
/// </remarks>
public sealed class DpapiTokenStore : ITokenStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly InMemoryTokenStore _memory = new();

    /// <summary>Create the store and load any existing session.</summary>
    /// <param name="directory">Override for tests; defaults to LocalAppData.</param>
    public DpapiTokenStore(string? directory = null)
    {
        string root = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SharpMind",
            "Studio");

        _path = Path.Combine(root, "registry.tokens");
        Load();
    }

    /// <inheritdoc />
    public string? AccessToken => _memory.AccessToken;

    /// <inheritdoc />
    public string? RefreshToken => _memory.RefreshToken;

    /// <inheritdoc />
    public void Save(string accessToken, string refreshToken)
    {
        _memory.Save(accessToken, refreshToken);
        Persist();
    }

    /// <inheritdoc />
    public void Clear()
    {
        _memory.Clear();

        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
        }
        catch (IOException)
        {
            // Leaving a stale file is harmless: the next Load cannot decrypt an empty state.
        }
    }

    private void Load()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_path))
            return;

        try
        {
            byte[] protectedBytes = File.ReadAllBytes(_path);
            byte[] plain = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);

            Tokens? tokens = JsonSerializer.Deserialize<Tokens>(plain, Json);

            if (tokens is { Access.Length: > 0, Refresh.Length: > 0 })
                _memory.Save(tokens.Access, tokens.Refresh);
        }
        catch (Exception)
        {
            // Corrupt, or written by another user: start signed out rather than crash.
        }
    }

    private void Persist()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (directory is not null)
                Directory.CreateDirectory(directory);

            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(
                new Tokens(_memory.AccessToken ?? string.Empty, _memory.RefreshToken ?? string.Empty),
                Json);

            byte[] protectedBytes = ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_path, protectedBytes);
        }
        catch (Exception)
        {
            // Best effort. A failed write only costs the user a sign-in next launch.
        }
    }

    private sealed record Tokens(string Access, string Refresh);
}
