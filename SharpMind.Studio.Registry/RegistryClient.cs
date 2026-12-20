using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SharpMind.Studio.Contracts.Auth;
using SharpMind.Studio.Contracts.Billing;
using SharpMind.Studio.Contracts.Contexts;
using SharpMind.Studio.Contracts.Errors;
using SharpMind.Studio.Contracts.Guests;
using SharpMind.Studio.Contracts.Inference;
using SharpMind.Studio.Contracts.Instances;
using SharpMind.Studio.Contracts.Invitations;

namespace SharpMind.Studio.Registry;

/// <summary>Typed client for the account service. One instance per process is fine.</summary>
public sealed class RegistryClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly ITokenStore _tokens;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private DateTimeOffset? _accessExpiresAt;

    /// <summary>Create the client.</summary>
    public RegistryClient(HttpClient http, RegistryOptions options, ITokenStore tokens)
    {
        _http = http;
        _tokens = tokens;
        _http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SharpMind-Studio/1.1.4");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-SharpMind-Client", StableClientKey());
    }

    private static string StableClientKey()
    {
        string seed = $"{Environment.MachineName}|{Environment.UserName}|SharpMind.Studio";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return "studio-" + Convert.ToHexString(hash.AsSpan(0, 24)).ToLowerInvariant();
    }

    /// <summary>Sign in with email and password. Throws <see cref="RegistryException"/> on failure.</summary>
    public async Task<TokenResponse> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _http
            .PostAsJsonAsync("v1/auth/login", new LoginRequest(email, password), Json, cancellationToken)
            .ConfigureAwait(false);

        TokenResponse tokens = await ReadAsync<TokenResponse>(response, cancellationToken).ConfigureAwait(false);
        SaveTokens(tokens);
        return tokens;
    }

    /// <summary>
    /// Exchange the refresh token. Returns false when the session is over.
    /// Refreshes are serialized so a rotated refresh token is never replayed by
    /// two overlapping calls.
    /// </summary>
    public async Task<bool> TryRefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? refresh = _tokens.RefreshToken;
            if (string.IsNullOrEmpty(refresh))
                return false;

            using HttpResponseMessage response = await _http
                .PostAsJsonAsync("v1/auth/refresh", new RefreshRequest(refresh), Json, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _tokens.Clear();
                _accessExpiresAt = null;
                return false;
            }

            TokenResponse tokens = (await ReadAsync<TokenResponse>(response, cancellationToken).ConfigureAwait(false))!;
            SaveTokens(tokens);
            return true;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>
    /// Ensure the access token will outlive the next few minutes. Hosted
    /// inference sends this token directly, so a chat turn must not start on a
    /// token that is about to expire. On first use in a process the expiry is
    /// unknown, so the token is refreshed once.
    /// </summary>
    public async Task<bool> EnsureFreshAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_tokens.AccessToken))
            return false;

        if (_accessExpiresAt is { } expires
            && expires - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(2))
        {
            return true;
        }

        return await TryRefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sign out on the server and forget the tokens locally.</summary>
    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using HttpResponseMessage response = await SendAsync(HttpMethod.Post, "v1/auth/logout", null, cancellationToken)
                .ConfigureAwait(false);

            _ = response.IsSuccessStatusCode;
        }
        finally
        {
            _tokens.Clear();
        }
    }

    /// <summary>
    /// Close the signed-in account after re-entering the password. Clears local tokens on
    /// success and throws <see cref="RegistryException"/> with the server's message otherwise.
    /// </summary>
    public async Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            "v1/me/delete",
            new DeleteAccountRequest(password),
            cancellationToken,
            refreshOnUnauthorized: false).ConfigureAwait(false);

        try
        {
            if (response.IsSuccessStatusCode)
            {
                _tokens.Clear();
                _accessExpiresAt = null;
                return;
            }

            ApiError? error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);

            // A wrong password is also a 401; only refresh when the access token expired.
            if (response.StatusCode == HttpStatusCode.Unauthorized
                && string.Equals(error?.Code, ErrorCodes.Unauthorized, StringComparison.OrdinalIgnoreCase)
                && await TryRefreshAsync(cancellationToken).ConfigureAwait(false))
            {
                response.Dispose();
                response = await SendAsync(
                    HttpMethod.Post,
                    "v1/me/delete",
                    new DeleteAccountRequest(password),
                    cancellationToken,
                    refreshOnUnauthorized: false).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    _tokens.Clear();
                    _accessExpiresAt = null;
                    return;
                }

                error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
            }

            throw new RegistryException(
                error?.Code ?? "http_" + (int)response.StatusCode,
                error?.Message ?? "Could not delete the account.",
                response.StatusCode);
        }
        finally
        {
            response.Dispose();
        }
    }

    private static async Task<ApiError?> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content
                .ReadFromJsonAsync<ApiError>(Json, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Non-JSON error bodies are fine; callers fall back to the status code.
            return null;
        }
    }

    /// <summary>Current account, or null when not signed in.</summary>
    public Task<AccountSummary?> GetMeAsync(CancellationToken cancellationToken = default) =>
        GetAsync<AccountSummary>("v1/me", cancellationToken);

    /// <summary>Plan and usage for the signed-in account.</summary>
    public Task<PlanSummary?> GetPlanAsync(CancellationToken cancellationToken = default) =>
        GetAsync<PlanSummary>("v1/me/plan", cancellationToken);

    /// <summary>Personal plus guest contexts.</summary>
    public Task<ContextsResponse?> GetContextsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ContextsResponse>("v1/contexts", cancellationToken);

    /// <summary>Register this machine as an instance. Idempotent by public key.</summary>
    public async Task<InstanceSummary?> RegisterInstanceAsync(
        string label,
        string platform,
        string publicKey,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            "v1/instances",
            new InstanceRegistration(label, platform, publicKey),
            cancellationToken).ConfigureAwait(false);

        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<InstanceSummary>(Json, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Instances on this account, with the plan ceiling.</summary>
    public Task<InstancesResponse?> GetInstancesAsync(CancellationToken cancellationToken = default) =>
        GetAsync<InstancesResponse>("v1/instances", cancellationToken);

    /// <summary>Revoke an instance, freeing its plan slot. Returns false when it is already gone.</summary>
    public async Task<bool> RevokeInstanceAsync(string id, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Delete,
            "v1/instances/" + Uri.EscapeDataString(id),
            null,
            cancellationToken).ConfigureAwait(false);

        return response.IsSuccessStatusCode;
    }

    /// <summary>Guests on this owner's account, including revoked ones.</summary>
    public Task<List<GuestSummary>?> GetGuestsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<List<GuestSummary>>("v1/owner/guests", cancellationToken);

    /// <summary>Invite a guest and return the one-time link (also emailed).</summary>
    public async Task<InvitationCreated?> InviteGuestAsync(
        string guestHandle,
        string email,
        string role,
        int expiresInHours = 72,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            "v1/owner/invitations",
            new CreateInvitationRequest(guestHandle, email, role, expiresInHours),
            cancellationToken).ConfigureAwait(false);

        return await ReadAsync<InvitationCreated>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Revoke a guest credential by its id.</summary>
    public async Task<bool> RevokeGuestAsync(string guestId, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Delete,
            "v1/owner/guests/" + Uri.EscapeDataString(guestId),
            null,
            cancellationToken).ConfigureAwait(false);

        return response.IsSuccessStatusCode;
    }

    /// <summary>Change an active guest's role; editor may create Work chats.</summary>
    public async Task<bool> UpdateGuestRoleAsync(
        string guestId,
        string role,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Patch,
            "v1/owner/guests/" + Uri.EscapeDataString(guestId),
            new UpdateGuestRequest(role),
            cancellationToken).ConfigureAwait(false);

        return response.IsSuccessStatusCode;
    }

    /// <summary>Read a guest's invitation opt-out preference.</summary>
    public Task<InvitationPreference?> GetGuestInvitationPreferenceAsync(
        string guestId,
        CancellationToken cancellationToken = default) =>
        GetAsync<InvitationPreference>(
            "v1/owner/guests/" + Uri.EscapeDataString(guestId) + "/invitation-opt-out",
            cancellationToken);

    /// <summary>Set a guest's invitation opt-out preference.</summary>
    public async Task<bool> SetGuestInvitationPreferenceAsync(
        string guestId,
        bool optOut,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            "v1/owner/guests/" + Uri.EscapeDataString(guestId) + "/invitation-opt-out",
            new InvitationPreference(optOut),
            cancellationToken).ConfigureAwait(false);

        return response.IsSuccessStatusCode;
    }

    /// <summary>Feature map, hidden entries already omitted by the server.</summary>
    public async Task<Dictionary<string, Contracts.Features.FeatureState>> GetFeaturesAsync(
        CancellationToken cancellationToken = default)
    {
        Contracts.Features.FeaturesResponse? payload =
            await GetAsync<Contracts.Features.FeaturesResponse>("v1/features", cancellationToken).ConfigureAwait(false);

        return payload is null
            ? new Dictionary<string, Contracts.Features.FeatureState>(StringComparer.Ordinal)
            : new Dictionary<string, Contracts.Features.FeatureState>(payload.Features, StringComparer.Ordinal);
    }

    /// <summary>Hosted inference balance, or null when unavailable.</summary>
    public async Task<decimal?> GetInferenceBalanceAsync(CancellationToken cancellationToken = default) =>
        (await GetInferenceBalanceInfoAsync(cancellationToken).ConfigureAwait(false))?.Balance;

    /// <summary>Hosted inference credit and tier, or null when unavailable.</summary>
    public async Task<HostedBalance?> GetInferenceBalanceInfoAsync(
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Get, "inference/v1/me/balance", null, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content
            .ReadFromJsonAsync<HostedBalance>(Json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Recent hosted inference usage, or null when unavailable.</summary>
    public async Task<HostedUsageResponse?> GetInferenceUsageAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        int safeLimit = Math.Clamp(limit, 1, 500);
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Get,
            $"inference/v1/me/usage?limit={safeLimit}",
            null,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content
            .ReadFromJsonAsync<HostedUsageResponse>(Json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Monthly hosted inference usage, or null when unavailable.</summary>
    public async Task<HostedMonthlyUsageResponse?> GetInferenceMonthlyUsageAsync(
        int months = 6,
        CancellationToken cancellationToken = default)
    {
        int safeMonths = Math.Clamp(months, 1, 24);
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Get,
            $"inference/v1/me/usage/monthly?months={safeMonths}",
            null,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content
            .ReadFromJsonAsync<HostedMonthlyUsageResponse>(Json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Start a Stripe checkout for inference credit and return the URL.</summary>
    public async Task<string?> CreateInferenceTopUpAsync(
        decimal amount,
        CancellationToken cancellationToken = default) =>
        (await CreateInferenceTopUpResultAsync(amount, cancellationToken).ConfigureAwait(false))?.Url;

    /// <summary>Start a top-up and report whether it was a simulated test credit.</summary>
    public async Task<HostedTopUpResult?> CreateInferenceTopUpResultAsync(
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post, "inference/v1/me/topup", new { amount }, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content
            .ReadFromJsonAsync<HostedTopUpResult>(Json, cancellationToken).ConfigureAwait(false);
    }

    private sealed record TopUpResponse(string Url);

    /// <summary>Start a Stripe checkout; returns the URL to open.</summary>
    public Task<string?> CreateCheckoutAsync(CancellationToken cancellationToken = default) =>
        CreateCheckoutAsync(null, cancellationToken);

    /// <summary>Start a Stripe checkout for a plan (remote, starter, standard or pro).</summary>
    public Task<string?> CreateCheckoutAsync(string? plan, CancellationToken cancellationToken = default) =>
        PostForUrlAsync(
            string.IsNullOrWhiteSpace(plan)
                ? "v1/billing/checkout"
                : $"v1/billing/checkout?plan={Uri.EscapeDataString(plan.Trim().ToLowerInvariant())}",
            cancellationToken);

    /// <summary>Change the subscription to another plan; null on failure.</summary>
    public async Task<BillingChangeResponse?> ChangePlanAsync(
        string plan,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            "v1/billing/change-plan",
            new ChangePlanRequest(plan),
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<BillingChangeResponse>(Json, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Schedule or resume cancellation at period end; null on failure.</summary>
    public async Task<BillingChangeResponse?> CancelPlanAsync(
        bool cancel = true,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            "v1/billing/cancel",
            new CancelPlanRequest(cancel),
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<BillingChangeResponse>(Json, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Open the billing portal; returns the URL to open.</summary>
    public Task<string?> CreatePortalAsync(CancellationToken cancellationToken = default) =>
        PostForUrlAsync("v1/billing/portal", cancellationToken);

    private async Task<string?> PostForUrlAsync(string path, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, path, null, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            return null;

        CheckoutResponse? payload = await response.Content
            .ReadFromJsonAsync<CheckoutResponse>(Json, cancellationToken)
            .ConfigureAwait(false);

        // The portal endpoint returns PortalResponse; both carry a url field, so read it loosely.
        if (payload?.Url is { Length: > 0 } url)
            return url;

        PortalResponse? portal = await response.Content
            .ReadFromJsonAsync<PortalResponse>(Json, cancellationToken)
            .ConfigureAwait(false);

        return portal?.Url;
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, path, null, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized && await TryRefreshAsync(cancellationToken).ConfigureAwait(false))
        {
            using HttpResponseMessage retry = await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
            return retry.IsSuccessStatusCode
                ? await retry.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
                : null;
        }

        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken,
        bool refreshOnUnauthorized = true)
    {
        var request = new HttpRequestMessage(method, path);

        if (_tokens.AccessToken is { Length: > 0 } access)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);

        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);

        HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);

        // One transparent refresh for expired access tokens.
        if (refreshOnUnauthorized && response.StatusCode == HttpStatusCode.Unauthorized && _tokens.RefreshToken is { Length: > 0 })
        {
            response.Dispose();

            if (!await TryRefreshAsync(cancellationToken).ConfigureAwait(false))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            var retry = new HttpRequestMessage(method, path);
            retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.AccessToken);

            if (body is not null)
                retry.Content = JsonContent.Create(body, options: Json);

            return await _http.SendAsync(retry, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }

    private void SaveTokens(TokenResponse tokens)
    {
        _tokens.Save(tokens.AccessToken, tokens.RefreshToken);
        _accessExpiresAt = DateTimeOffset.UtcNow.AddSeconds(
            Math.Max(tokens.ExpiresIn, 60));
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
                   ?? throw new RegistryException("empty_response", "The server returned no data.", response.StatusCode);
        }

        ApiError? error = null;

        try
        {
            error = await response.Content.ReadFromJsonAsync<ApiError>(Json, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Non-JSON error bodies are fine; fall back to the status code.
        }

        throw new RegistryException(
            error?.Code ?? "http_" + (int)response.StatusCode,
            error?.Message ?? "The request failed.",
            response.StatusCode);
    }
}

/// <summary>A failed registry call with the server's stable error code.</summary>
public sealed class RegistryException : Exception
{
    /// <summary>Create the exception.</summary>
    public RegistryException(string code, string message, HttpStatusCode status)
        : base(message)
    {
        Code = code;
        Status = status;
    }

    /// <summary>Machine-readable code, e.g. <c>invalid_credentials</c>.</summary>
    public string Code { get; }

    /// <summary>HTTP status.</summary>
    public HttpStatusCode Status { get; }
}
