using System.Net;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Tests;

public sealed class RegistryClientMetadataTests
{
    private const string SignedIn = """
        {
          "accessToken": "access-1",
          "refreshToken": "refresh-1",
          "expiresIn": 900,
          "account": {
            "id": "a1",
            "handle": "alice",
            "email": "alice@example.test",
            "displayName": null,
            "tier": "free",
            "role": "owner"
          }
        }
        """;

    [Fact]
    public async Task Login_sends_user_agent_and_stable_client_key()
    {
        var handler = new CaptureHandler();
        var client = new RegistryClient(
            new HttpClient(handler),
            RegistryOptions.ForBaseUrl("https://registry.test"),
            new InMemoryTokenStore());

        await client.LoginAsync("alice@example.test", "password");

        Assert.Equal("/v1/auth/login", handler.LastPath);
        Assert.Contains("SharpMind-Studio/", handler.UserAgent, StringComparison.Ordinal);
        Assert.NotNull(handler.ClientKey);
        Assert.StartsWith("studio-", handler.ClientKey!, StringComparison.Ordinal);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? LastPath { get; private set; }
        public string? UserAgent { get; private set; }
        public string? ClientKey { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastPath = request.RequestUri?.AbsolutePath;
            UserAgent = request.Headers.UserAgent.ToString();
            ClientKey = request.Headers.TryGetValues("X-SharpMind-Client", out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SignedIn, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
