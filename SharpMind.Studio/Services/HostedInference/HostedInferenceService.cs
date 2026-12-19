using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SharpMind.Studio.Contracts.Features;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services.HostedInference;

/// <summary>
/// Watches the registry's <c>inference</c> feature and exposes the hosted
/// provider to Chat and Settings. The feature response decides whether the
/// provider exists; the catalog decides which models it offers. Nothing is
/// compiled into the client, and no inference key is stored separately.
/// </summary>
public sealed class HostedInferenceService
{
    /// <summary>The registry feature id that gates the hosted provider.</summary>
    public const string FeatureId = "inference";

    /// <summary>The named <see cref="IHttpClientFactory"/> client used for catalog reads.</summary>
    public const string HttpClientName = "hosted-inference";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RegistryClient _registry;
    private readonly RegistrySession _session;
    private readonly ITokenStore _tokens;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<HostedInferenceService> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string? _fallbackBaseUrl;
    private string? _lastLoggedState;

    /// <summary>Create the service.</summary>
    public HostedInferenceService(
        RegistryClient registry,
        RegistrySession session,
        ITokenStore tokens,
        IHttpClientFactory httpFactory,
        IOptions<HostedInferenceOptions> options,
        IConfiguration configuration,
        ILogger<HostedInferenceService> log)
    {
        _registry = registry;
        _session = session;
        _tokens = tokens;
        _httpFactory = httpFactory;
        _log = log;
        _fallbackBaseUrl = string.IsNullOrWhiteSpace(options.Value.BaseUrl)
            ? configuration["Studio:InferenceUrl"]
            : options.Value.BaseUrl;
    }

    /// <summary>Raised whenever the provider or its model list changes.</summary>
    public event Action? Changed;

    /// <summary>True when the provider is visible and usable.</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>disabled | restricted | available | error.</summary>
    public string State { get; private set; } = "disabled";

    /// <summary>Why the feature is restricted, when the server says.</summary>
    public string? Reason { get; private set; }

    /// <summary>Minimum billing tier, when the server says.</summary>
    public string? RequiresTier { get; private set; }

    /// <summary>The normalized chat/catalog base, e.g. <c>https://host/inference/v1</c>.</summary>
    public string? Endpoint { get; private set; }

    /// <summary>The models the server allows for this account.</summary>
    public IReadOnlyList<HostedModel> Models { get; private set; } = [];

    /// <summary>The server's preferred model, or the first catalog entry.</summary>
    public string? DefaultModel { get; private set; }

    /// <summary>When the feature and catalog were last read.</summary>
    public DateTimeOffset? LastChecked { get; private set; }

    /// <summary>A stable, non-secret description of the last failure.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Refresh the feature and catalog. Safe to call often: an overlapping call
    /// is skipped, and failures are reported through <see cref="State"/> rather
    /// than thrown.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;

        try
        {
            await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown or a superseded poll; state stays as it was.
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Hosted inference refresh failed.");
            SetError("refresh_failed", "Hosted inference could not be refreshed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Make sure the registry access token used for hosted requests is fresh.
    /// The refresh loop already does this, but a chat turn can start between
    /// polls and a fifteen-minute token must not expire mid-conversation.
    /// </summary>
    public Task<bool> EnsureFreshTokenAsync(CancellationToken cancellationToken = default) =>
        _registry.EnsureFreshAccessTokenAsync(cancellationToken);

    private async Task RefreshCoreAsync(CancellationToken cancellationToken)
    {
        LastChecked = DateTimeOffset.UtcNow;

        if (!_session.IsSignedIn || string.IsNullOrWhiteSpace(_tokens.AccessToken))
        {
            Reset("disabled");
            Raise();
            return;
        }

        await _registry.EnsureFreshAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(_tokens.AccessToken))
        {
            Reset("disabled");
            Raise();
            return;
        }

        Dictionary<string, FeatureState> features;
        try
        {
            features = await _registry.GetFeaturesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not read registry features for hosted inference.");
            SetError("features_unavailable", "The account service could not be reached.");
            return;
        }

        if (!features.TryGetValue(FeatureId, out FeatureState? state))
        {
            Reset("disabled");
            Raise();
            return;
        }

        Reason = state.Reason;
        RequiresTier = state.RequiresTier;

        if (!string.Equals(state.State, "available", StringComparison.OrdinalIgnoreCase))
        {
            Reset("restricted");
            Reason = state.Reason;
            RequiresTier = state.RequiresTier;
            Raise();
            return;
        }

        string? endpoint = NormalizeEndpoint(state.Endpoint) ?? NormalizeEndpoint(_fallbackBaseUrl);
        if (endpoint is null)
        {
            // The feature can be visible to internal accounts before an endpoint is
            // deployed. That is staged off, not a failure; an invalid configured
            // endpoint still reports an error below.
            bool configured = !string.IsNullOrWhiteSpace(state.Endpoint)
                || !string.IsNullOrWhiteSpace(_fallbackBaseUrl);
            if (!configured)
            {
                Reset("disabled");
                Reason = "not_configured";
                LogTransition();
                Raise();
                return;
            }

            SetError("no_endpoint", "No https hosted inference endpoint was supplied.");
            return;
        }

        HostedCatalog? catalog = await FetchCatalogAsync(endpoint, cancellationToken).ConfigureAwait(false);
        if (catalog is null)
            return;

        List<HostedModel> models = catalog.Models
            .Where(model => !string.IsNullOrWhiteSpace(model.Id))
            .ToList();

        if (models.Count == 0)
        {
            Endpoint = endpoint;
            SetError("catalog_empty", "The hosted catalog has no models.");
            return;
        }

        Endpoint = endpoint;
        Models = models;
        DefaultModel = !string.IsNullOrWhiteSpace(state.Model)
            && models.Any(model => string.Equals(model.Id, state.Model, StringComparison.OrdinalIgnoreCase))
                ? state.Model
                : models[0].Id;
        State = "available";
        LastError = null;
        IsEnabled = true;
        LogTransition();
        Raise();
    }

    private async Task<HostedCatalog?> FetchCatalogAsync(
        string endpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "/catalog");
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _tokens.AccessToken);

            HttpClient client = _httpFactory.CreateClient(HttpClientName);
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _log.LogWarning(
                    "Hosted catalog returned {Status}.",
                    (int)response.StatusCode);
                Endpoint = endpoint;

                if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    string body = await response.Content
                        .ReadAsStringAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (body.Contains("inference_disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        // The feature is visible internally while the hosted worker is still
                        // switched off. That is staged-off, not a client error.
                        Reset("disabled");
                        Reason = "not_enabled";
                        LogTransition();
                        Raise();
                        return null;
                    }
                }

                SetError(
                    StatusFor(response.StatusCode),
                    StatusFor(response.StatusCode) switch
                    {
                        "unauthorized" => "Sign in again to use hosted inference.",
                        "forbidden" => "Hosted inference is not available for this account.",
                        _ => "The hosted catalog is not available right now.",
                    });
                return null;
            }

            await using Stream stream = await response.Content
                .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            HostedCatalog? catalog = await JsonSerializer
                .DeserializeAsync<HostedCatalog>(stream, Json, cancellationToken)
                .ConfigureAwait(false);

            if (catalog is null)
            {
                Endpoint = endpoint;
                SetError("catalog_invalid", "The hosted catalog could not be read.");
                return null;
            }

            return catalog;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Hosted catalog request failed.");
            Endpoint = endpoint;
            SetError("catalog_unavailable", "The hosted catalog is not available right now.");
            return null;
        }
    }

    private static string StatusFor(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "unauthorized",
        HttpStatusCode.Forbidden => "forbidden",
        HttpStatusCode.ServiceUnavailable => "unavailable",
        HttpStatusCode.BadGateway => "unavailable",
        HttpStatusCode.GatewayTimeout => "unavailable",
        _ => "catalog_unavailable",
    };

    /// <summary>
    /// Accept an absolute https endpoint with or without a trailing <c>/v1</c>.
    /// Chat and catalog both live under <c>/v1</c>.
    /// </summary>
    internal static string? NormalizeEndpoint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri))
            return null;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return null;

        string path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            path += "/v1";

        var builder = new UriBuilder(uri)
        {
            Path = path,
            Query = "",
            Fragment = "",
        };

        return builder.Uri.ToString().TrimEnd('/');
    }

    private void Reset(string state)
    {
        IsEnabled = false;
        State = state;
        Reason = null;
        RequiresTier = null;
        LastError = null;
        Models = [];
        DefaultModel = null;
        Endpoint = null;
        LogTransition();
    }

    private void SetError(string code, string message)
    {
        IsEnabled = false;
        State = "error";
        LastError = code + ": " + message;
        Models = [];
        DefaultModel = null;
        LogTransition();
        Raise();
    }

    private void LogTransition()
    {
        string summary = State + "|" + LastError;
        if (string.Equals(summary, _lastLoggedState, StringComparison.Ordinal))
            return;

        _lastLoggedState = summary;
        if (State == "available")
        {
            _log.LogInformation(
                "Hosted inference available at {Endpoint} with {Count} model(s).",
                Endpoint,
                Models.Count);
        }
        else
        {
            _log.LogInformation(
                "Hosted inference {State}. {Reason}",
                State,
                LastError ?? Reason ?? "");
        }
    }

    private void Raise() => Changed?.Invoke();
}
