using System.Net;
using System.Text;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Tests;

public sealed class AccountDeletionTests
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

    private const string Plan = """
        { "tier": "free", "maxInstances": 1, "maxGuests": 0, "guestsUsed": 0, "emailVerified": true }
        """;

    private const string Contexts = """
        { "contexts": [ { "id": "self", "kind": "personal", "label": "Personal", "ownerHandle": null, "role": "owner" } ] }
        """;

    [Fact]
    public async Task Delete_account_sends_the_password_and_clears_the_local_session()
    {
        (RegistrySession session, InMemoryTokenStore tokens, StubHandler handler) = await CreateAsync(
            (HttpStatusCode.NoContent, ""));

        await session.DeleteAccountAsync("secret-password");

        Assert.False(session.IsSignedIn);
        Assert.Null(session.Plan);
        Assert.Empty(session.Contexts);
        Assert.Null(tokens.AccessToken);
        Assert.Null(tokens.RefreshToken);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/v1/me/delete", handler.LastPath);
        Assert.Contains("secret-password", handler.LastBody);
    }

    [Fact]
    public async Task Wrong_password_surfaces_the_server_message_and_keeps_the_session()
    {
        (RegistrySession session, InMemoryTokenStore tokens, _) = await CreateAsync(
            (HttpStatusCode.Unauthorized,
             """{ "code": "invalid_credentials", "message": "Password is incorrect." }"""));

        RegistryException error = await Assert.ThrowsAsync<RegistryException>(
            () => session.DeleteAccountAsync("wrong-password"));

        Assert.Equal("Password is incorrect.", error.Message);
        Assert.Equal("invalid_credentials", error.Code);
        Assert.True(session.IsSignedIn);
        Assert.Equal("access-1", tokens.AccessToken);
    }

    [Fact]
    public async Task Paid_subscription_conflict_surfaces_the_server_message()
    {
        (RegistrySession session, _, _) = await CreateAsync(
            (HttpStatusCode.Conflict,
             """{ "code": "forbidden", "message": "Cancel the Stripe subscription first, then delete the account." }"""));

        RegistryException error = await Assert.ThrowsAsync<RegistryException>(
            () => session.DeleteAccountAsync("secret-password"));

        Assert.Equal(
            "Cancel the Stripe subscription first, then delete the account.",
            error.Message);
        Assert.True(session.IsSignedIn);
    }

    private static async Task<(RegistrySession Session, InMemoryTokenStore Tokens, StubHandler Handler)>
        CreateAsync((HttpStatusCode Status, string Body) deleteResponse)
    {
        var handler = new StubHandler();
        handler.Responses["/v1/auth/login"] = (HttpStatusCode.OK, SignedIn);
        handler.Responses["/v1/me/plan"] = (HttpStatusCode.OK, Plan);
        handler.Responses["/v1/contexts"] = (HttpStatusCode.OK, Contexts);
        handler.Responses["/v1/me/delete"] = deleteResponse;

        var tokens = new InMemoryTokenStore();
        var client = new RegistryClient(
            new HttpClient(handler),
            RegistryOptions.ForBaseUrl("https://registry.test"),
            tokens);
        var session = new RegistrySession(client);
        await session.SignInAsync("alice@example.test", "password");

        return (session, tokens, handler);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Responses { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public HttpMethod? LastMethod { get; private set; }
        public string LastPath { get; private set; } = "";
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastMethod = request.Method;
            LastPath = request.RequestUri?.AbsolutePath ?? "";
            LastBody = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);

            if (!Responses.TryGetValue(LastPath, out (HttpStatusCode Status, string Body) response))
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            if ((int)response.Status == 204)
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            return new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
