namespace SharpMind.Studio.Registry;

/// <summary>Where the account service lives.</summary>
public sealed class RegistryOptions
{
    /// <summary>Base address, no trailing slash. Defaults to production.</summary>
    public string BaseUrl { get; set; } = "https://app.integral2u.com";

    /// <summary>Override for staging or a local instance.</summary>
    public static RegistryOptions ForBaseUrl(string baseUrl) => new() { BaseUrl = baseUrl.TrimEnd('/') };

    /// <summary>The account's vanity host, e.g. <c>https://bob.integral2u.com</c>.</summary>
    public string VanityUrl(string handle)
    {
        var uri = new Uri(BaseUrl);
        string host = uri.Host;

        // app.example.com → example.com; the handle replaces the first label.
        if (host.StartsWith("app.", StringComparison.OrdinalIgnoreCase))
            host = host[4..];

        return $"{uri.Scheme}://{handle.ToLowerInvariant()}.{host}";
    }
}

/// <summary>
/// Holds the session tokens. Implementations must persist them in OS-protected storage;
/// the in-memory store exists for tests and for the very first run before a keystore exists.
/// </summary>
public interface ITokenStore
{
    /// <summary>Current access token, or null.</summary>
    string? AccessToken { get; }

    /// <summary>Current refresh token, or null.</summary>
    string? RefreshToken { get; }

    /// <summary>Replace both tokens.</summary>
    void Save(string accessToken, string refreshToken);

    /// <summary>Remove both tokens.</summary>
    void Clear();
}

/// <summary>Process-lifetime token store. Not for production use.</summary>
public sealed class InMemoryTokenStore : ITokenStore
{
    /// <inheritdoc />
    public string? AccessToken { get; private set; }

    /// <inheritdoc />
    public string? RefreshToken { get; private set; }

    /// <inheritdoc />
    public void Save(string accessToken, string refreshToken)
    {
        AccessToken = accessToken;
        RefreshToken = refreshToken;
    }

    /// <inheritdoc />
    public void Clear()
    {
        AccessToken = null;
        RefreshToken = null;
    }
}
