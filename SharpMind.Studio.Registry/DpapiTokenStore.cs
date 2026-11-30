using System.Text.Json;

namespace SharpMind.Studio.Registry;

/// <summary>
/// Persists the session across restarts.
/// </summary>
/// <remarks>
/// Stored through <see cref="ProtectedFile"/>: DPAPI on Windows, a <c>0600</c> file elsewhere.
/// A corrupt or foreign file simply means "signed out", never a crash.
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
            // A stale file is harmless: the next Load cannot decrypt an empty state.
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
            return;

        try
        {
            Tokens? tokens = JsonSerializer.Deserialize<Tokens>(ProtectedFile.Read(_path), Json);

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
        try
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(
                new Tokens(_memory.AccessToken ?? string.Empty, _memory.RefreshToken ?? string.Empty),
                Json);

            ProtectedFile.Write(_path, plain);
        }
        catch (Exception)
        {
            // Best effort. A failed write only costs the user a sign-in next launch.
        }
    }

    private sealed record Tokens(string Access, string Refresh);
}
