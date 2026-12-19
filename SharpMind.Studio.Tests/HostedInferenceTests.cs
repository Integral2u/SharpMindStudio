using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharpMind.Studio.Core.OpenRouter;
using SharpMind.Studio.Registry;
using SharpMind.Studio.Services.HostedInference;

namespace SharpMind.Studio.Tests;

public sealed class HostedInferenceTests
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
            "tier": "internal",
            "role": "owner"
          }
        }
        """;

    private const string Plan = """
        { "tier": "internal", "maxInstances": 2, "maxGuests": 0, "guestsUsed": 0, "emailVerified": true }
        """;

    private const string Contexts = """
        { "contexts": [ { "id": "self", "kind": "personal", "label": "Personal", "ownerHandle": null, "role": "owner" } ] }
        """;

    private const string Available = """
        {
          "features": {
            "inference": {
              "state": "available",
              "endpoint": "https://host.test/inference",
              "model": "model-b"
            }
          }
        }
        """;

    private const string Catalog = """
        {
          "tier": "Low",
          "models": [
            {
              "id": "model-a",
              "displayName": "Model A",
              "capabilities": [ "chat", "streaming", "tools" ],
              "limits": { "contextTokens": 8192, "maxOutputTokens": 4096 }
            },
            {
              "id": "model-b",
              "displayName": "Model B",
              "capabilities": [ "chat", "streaming" ],
              "limits": { "contextTokens": 4096, "maxOutputTokens": 2048 }
            }
          ]
        }
        """;

    [Fact]
    public async Task Signed_out_account_never_enables_the_provider()
    {
        (_, RegistrySession session, HostedInferenceService hosted) = await CreateAsync(signIn: false);

        await hosted.RefreshAsync();

        Assert.False(session.IsSignedIn);
        Assert.False(hosted.IsEnabled);
        Assert.Equal("disabled", hosted.State);
        Assert.Empty(hosted.Models);
    }

    [Fact]
    public async Task Missing_feature_leaves_the_provider_hidden()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync(
            features: """{ "features": {} }""");

        await hosted.RefreshAsync();

        Assert.False(hosted.IsEnabled);
        Assert.Equal("disabled", hosted.State);
        Assert.Null(hosted.Endpoint);
    }

    [Fact]
    public async Task Restricted_feature_keeps_the_reason_and_stays_hidden()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync(
            features: """
                {
                  "features": {
                    "inference": {
                      "state": "restricted",
                      "reason": "tier",
                      "requiresTier": "paid"
                    }
                  }
                }
                """);

        await hosted.RefreshAsync();

        Assert.False(hosted.IsEnabled);
        Assert.Equal("restricted", hosted.State);
        Assert.Equal("tier", hosted.Reason);
        Assert.Equal("paid", hosted.RequiresTier);
    }

    [Fact]
    public async Task Available_feature_loads_the_catalog_and_default_model()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync();

        await hosted.RefreshAsync();

        Assert.True(hosted.IsEnabled);
        Assert.Equal("available", hosted.State);
        Assert.Equal("https://host.test/inference/v1", hosted.Endpoint);
        Assert.Equal(["model-a", "model-b"], hosted.Models.Select(model => model.Id));
        Assert.Equal("model-b", hosted.DefaultModel);
        Assert.NotNull(hosted.LastChecked);
        Assert.Null(hosted.LastError);
    }

    [Fact]
    public async Task Catalog_failure_is_reported_without_throwing()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync(
            catalogStatus: HttpStatusCode.InternalServerError);

        await hosted.RefreshAsync();

        Assert.False(hosted.IsEnabled);
        Assert.Equal("error", hosted.State);
        Assert.Contains("catalog_unavailable", hosted.LastError);
        Assert.Empty(hosted.Models);
    }

    [Fact]
    public async Task Endpoint_without_v1_is_normalized_for_catalog_and_chat()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync();

        await hosted.RefreshAsync();

        Assert.Equal("https://host.test/inference/v1", hosted.Endpoint);
    }

    [Fact]
    public async Task Available_feature_without_endpoint_is_staged_off()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync(
            features: """
                {
                  "features": {
                    "inference": {
                      "state": "available"
                    }
                  }
                }
                """);

        await hosted.RefreshAsync();

        Assert.False(hosted.IsEnabled);
        Assert.Equal("disabled", hosted.State);
        Assert.Equal("not_configured", hosted.Reason);
        Assert.Null(hosted.LastError);
    }

    [Fact]
    public async Task Disabled_catalog_reports_hosted_inference_as_not_enabled()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync(
            catalogStatus: HttpStatusCode.ServiceUnavailable,
            catalogBody: """
                { "error": { "message": "Hosted inference is not enabled yet.", "type": "inference_disabled" } }
                """);

        await hosted.RefreshAsync();

        Assert.False(hosted.IsEnabled);
        Assert.Equal("disabled", hosted.State);
        Assert.Equal("not_enabled", hosted.Reason);
        Assert.Null(hosted.LastError);
    }

    [Fact]
    public async Task Non_https_endpoint_is_rejected()
    {
        (_, _, HostedInferenceService hosted) = await CreateAsync(
            features: """
                {
                  "features": {
                    "inference": {
                      "state": "available",
                      "endpoint": "http://host.test/inference"
                    }
                  }
                }
                """);

        await hosted.RefreshAsync();

        Assert.False(hosted.IsEnabled);
        Assert.Equal("error", hosted.State);
        Assert.Contains("no_endpoint", hosted.LastError);
    }

    [Fact]
    public void KeyBased_excludes_the_hosted_provider_but_all_includes_it()
    {
        Assert.DoesNotContain(
            RemoteProviders.KeyBased,
            preset => preset.Id == RemoteProviders.SharpMind);
        Assert.Contains(
            RemoteProviders.All,
            preset => preset.Id == RemoteProviders.SharpMind);
        Assert.True(RemoteProviders.IsRemote(RemoteProviders.SharpMind));
        Assert.True(RemoteProviders.IsSharpMind("SHARPMIND"));
    }

    private static async Task<(StubHandler Handler, RegistrySession Session, HostedInferenceService Hosted)>
        CreateAsync(
            bool signIn = true,
            string? features = null,
            HttpStatusCode catalogStatus = HttpStatusCode.OK,
            string? catalogBody = null)
    {
        var handler = new StubHandler();
        handler.Responses["/v1/auth/login"] = (HttpStatusCode.OK, SignedIn);
        handler.Responses["/v1/me/plan"] = (HttpStatusCode.OK, Plan);
        handler.Responses["/v1/contexts"] = (HttpStatusCode.OK, Contexts);
        handler.Responses["/v1/features"] = (HttpStatusCode.OK, features ?? Available);
        handler.Responses["/inference/v1/catalog"] = (catalogStatus, catalogBody ?? Catalog);

        var tokens = new InMemoryTokenStore();
        var http = new HttpClient(handler);
        var client = new RegistryClient(
            http,
            RegistryOptions.ForBaseUrl("https://registry.test"),
            tokens);
        var session = new RegistrySession(client);

        if (signIn)
            await session.SignInAsync("alice@example.test", "password");

        var hosted = new HostedInferenceService(
            client,
            session,
            tokens,
            new StubHttpClientFactory(new HttpClient(handler)),
            Options.Create(new HostedInferenceOptions()),
            new ConfigurationBuilder().Build(),
            NullLogger<HostedInferenceService>.Instance);

        return (handler, session, hosted);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Responses { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? "";
            if (!Responses.TryGetValue(path, out (HttpStatusCode Status, string Body) response))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            return Task.FromResult(new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StubHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
