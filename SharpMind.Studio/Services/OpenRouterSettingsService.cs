using System.Collections.Concurrent;
using SharpMind.Studio.Core.OpenRouter;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Core.Vault;
using SharpMind.Studio.Registry;
using SharpMind.Studio.Services.HostedInference;

namespace SharpMind.Studio.Services;

/// <summary>
/// Owns the remote provider settings and exposes each provider as one immutable
/// snapshot for request building. The API keys are decrypted only when read.
/// The parameterless members keep addressing OpenRouter for existing callers;
/// the <c>*For</c> members take a <see cref="RemoteProviderPreset.Id"/>.
/// </summary>
public sealed class OpenRouterSettingsService
{
    private readonly OpenRouterSettingsStore _store;
    private readonly OpenRouterClient _client;
    private readonly ITokenStore _tokens;
    private readonly HostedInferenceService _hosted;
    private readonly ConcurrentDictionary<string, IReadOnlyList<OpenRouterModel>> _catalog =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _catalogGate = new(1, 1);

    public OpenRouterSettingsService(
        OpenRouterClient client,
        ISecretResolver secrets,
        ITokenStore tokens,
        HostedInferenceService hosted)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _tokens = tokens;
        _hosted = hosted;
        StudioPaths.EnsureCreated();
        _store = new OpenRouterSettingsStore(
            StudioPaths.OpenRouterFile,
            StudioPaths.OpenRouterKeyFile,
            secrets);

        // The hosted models live in the registry catalog, not the local store.
        _hosted.Changed += () =>
        {
            _catalog.TryRemove(RemoteProviders.SharpMind, out _);
            Changed?.Invoke();
        };
    }

    public event Action? Changed;

    public IReadOnlyList<RemoteProviderPreset> Providers => RemoteProviders.All;

    public RemoteProviderPreset Preset(string? providerId) => RemoteProviders.Find(providerId);

    private bool IsHosted(string? providerId) => RemoteProviders.IsSharpMind(providerId);

    // OpenRouter defaults, kept for the existing chat and settings callers.
    public string BaseUrl => BaseUrlFor(RemoteProviders.OpenRouter);
    public string? DefaultModel => DefaultModelFor(RemoteProviders.OpenRouter);
    public IReadOnlyList<string> ActiveModels => ActiveModelsFor(RemoteProviders.OpenRouter);
    public IReadOnlyList<string> RecentModels => RecentModelsFor(RemoteProviders.OpenRouter);
    public bool FreeModelsSeeded => FreeModelsSeededFor(RemoteProviders.OpenRouter);
    public bool HasApiKey => HasApiKeyFor(RemoteProviders.OpenRouter);
    public bool IsConfigured => IsConfiguredFor(RemoteProviders.OpenRouter);
    public string? ApiKey => ApiKeyFor(RemoteProviders.OpenRouter);
    public OpenRouterConnection Connection => ConnectionFor(RemoteProviders.OpenRouter);

    public string BaseUrlFor(string? providerId) =>
        IsHosted(providerId) ? _hosted.Endpoint ?? "" : _store.Profile(providerId).BaseUrl;

    public string? DefaultModelFor(string? providerId) =>
        IsHosted(providerId) ? _hosted.DefaultModel : _store.Profile(providerId).DefaultModel;

    public IReadOnlyList<string> ActiveModelsFor(string? providerId) =>
        IsHosted(providerId)
            ? _hosted.Models.Select(model => model.Id).ToList()
            : _store.Profile(providerId).ActiveModels;

    public IReadOnlyList<string> RecentModelsFor(string? providerId) =>
        IsHosted(providerId) ? [] : _store.Profile(providerId).RecentModels;

    public bool FreeModelsSeededFor(string? providerId) =>
        IsHosted(providerId) || _store.Profile(providerId).FreeModelsSeeded;

    public bool HasApiKeyFor(string? providerId) =>
        IsHosted(providerId)
            ? _hosted.IsEnabled && _tokens.AccessToken is { Length: > 0 }
            : !string.IsNullOrWhiteSpace(ApiKeyFor(providerId));

    public bool IsConfiguredFor(string? providerId) =>
        IsHosted(providerId) ? _hosted.IsEnabled : _store.IsConfigured(providerId);

    public string? ApiKeyFor(string? providerId) =>
        IsHosted(providerId)
            ? _hosted.IsEnabled ? _tokens.AccessToken : null
            : _store.GetApiKey(providerId);

    public string? ApiKeySecretFor(string? providerId) =>
        IsHosted(providerId) ? null : _store.ApiKeySecret(providerId);

    /// <summary>Uses a named Vault secret for this provider, dropping any inline key.</summary>
    public void UseSecretFor(string? providerId, string? secretName)
    {
        if (IsHosted(providerId)) return;
        _store.SetApiKeySecret(providerId, secretName);
        Changed?.Invoke();
    }

    public OpenRouterConnection ConnectionFor(string? providerId)
    {
        if (IsHosted(providerId))
        {
            return new OpenRouterConnection(
                ApiKeyFor(providerId) ?? "",
                BaseUrlFor(providerId),
                Referer: null,
                Title: null);
        }

        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        return new OpenRouterConnection(
            ApiKeyFor(preset.Id) ?? "",
            BaseUrlFor(preset.Id),
            preset.AttributionHeaders ? OpenRouterSettingsDocument.AttributionReferer : null,
            preset.AttributionHeaders ? OpenRouterSettingsDocument.AttributionTitle : null,
            SessionHeader: preset.SessionHeader);
    }

    public void Save(string? apiKey, string? baseUrl, string? defaultModel) =>
        SaveFor(RemoteProviders.OpenRouter, apiKey, baseUrl, defaultModel);

    public void SaveFor(
        string? providerId,
        string? apiKey,
        string? baseUrl,
        string? defaultModel)
    {
        if (IsHosted(providerId)) return;
        if (apiKey is not null)
            _store.SetApiKey(providerId, apiKey);
        _store.SetDefaults(providerId, baseUrl, defaultModel);
        Changed?.Invoke();
    }

    public void SetDefaultModel(string? model) =>
        SetDefaultModelFor(RemoteProviders.OpenRouter, model);

    public void SetDefaultModelFor(string? providerId, string? model)
    {
        if (IsHosted(providerId)) return;
        _store.SetDefaultModel(providerId, model);
        Changed?.Invoke();
    }

    public bool AddActiveModel(string? model) =>
        AddActiveModelFor(RemoteProviders.OpenRouter, model);

    public bool AddActiveModelFor(string? providerId, string? model)
    {
        if (IsHosted(providerId)) return false;
        bool added = _store.AddActiveModel(providerId, model);
        if (added) Changed?.Invoke();
        return added;
    }

    public int AddActiveModels(IEnumerable<string> models) =>
        AddActiveModelsFor(RemoteProviders.OpenRouter, models);

    public int AddActiveModelsFor(string? providerId, IEnumerable<string> models)
    {
        if (IsHosted(providerId)) return 0;
        int added = _store.AddActiveModels(providerId, models);
        if (added > 0) Changed?.Invoke();
        return added;
    }

    public bool RemoveActiveModel(string? model) =>
        RemoveActiveModelFor(RemoteProviders.OpenRouter, model);

    public bool RemoveActiveModelFor(string? providerId, string? model)
    {
        if (IsHosted(providerId)) return false;
        bool removed = _store.RemoveActiveModel(providerId, model);
        if (removed) Changed?.Invoke();
        return removed;
    }

    public void MarkFreeModelsSeeded() =>
        MarkFreeModelsSeededFor(RemoteProviders.OpenRouter);

    public void MarkFreeModelsSeededFor(string? providerId)
    {
        if (IsHosted(providerId)) return;
        _store.MarkFreeModelsSeeded(providerId);
        Changed?.Invoke();
    }

    public void ClearApiKey() => ClearApiKeyFor(RemoteProviders.OpenRouter);

    public void ClearApiKeyFor(string? providerId)
    {
        if (IsHosted(providerId)) return;
        _store.ClearApiKey(providerId);
        Changed?.Invoke();
    }

    public void RememberModel(string? model) =>
        RememberModelFor(RemoteProviders.OpenRouter, model);

    public void RememberModelFor(string? providerId, string? model)
    {
        if (IsHosted(providerId)) return;
        _store.RememberModel(providerId, model);
        Changed?.Invoke();
    }

    /// <summary>Fetches the public model catalog. Works before an API key is saved.</summary>
    public Task<IReadOnlyList<OpenRouterModel>> FetchModelsAsync(
        CancellationToken cancellationToken = default) =>
        FetchModelsForAsync(RemoteProviders.OpenRouter, cancellationToken);

    public async Task<IReadOnlyList<OpenRouterModel>> FetchModelsForAsync(
        string? providerId,
        CancellationToken cancellationToken = default)
    {
        if (IsHosted(providerId))
            return HostedModelList();

        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        IReadOnlyList<OpenRouterModel> models = await _client
            .ListModelsAsync(ConnectionFor(preset.Id), cancellationToken)
            .ConfigureAwait(false);
        _catalog[preset.Id] = models;
        return models;
    }

    /// <summary>
    /// The model catalog, fetched once per provider per app session. The Chat
    /// header uses it for per-model reasoning efforts without another round trip
    /// every time the picker changes.
    /// </summary>
    public async Task<IReadOnlyList<OpenRouterModel>> CatalogForAsync(
        string? providerId,
        CancellationToken cancellationToken = default)
    {
        if (IsHosted(providerId))
            return HostedModelList();

        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        if (_catalog.TryGetValue(preset.Id, out IReadOnlyList<OpenRouterModel>? cached))
            return cached;

        await _catalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_catalog.TryGetValue(preset.Id, out cached)) return cached;
            OpenRouterConnection connection = ConnectionFor(preset.Id);
            IReadOnlyList<OpenRouterModel> models;
            try
            {
                // Model metadata is public on OpenRouter and OpenCode. Prefer the
                // public catalog so a stale or restricted key cannot hide the
                // reasoning menu; fall back to the authenticated list when the
                // provider requires it.
                models = await _client
                    .ListModelsAsync(connection with { ApiKey = "" }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch when (!string.IsNullOrWhiteSpace(connection.ApiKey))
            {
                models = await _client
                    .ListModelsAsync(connection, cancellationToken)
                    .ConfigureAwait(false);
            }

            _catalog[preset.Id] = models;
            return models;
        }
        finally
        {
            _catalogGate.Release();
        }
    }

    /// <summary>One catalog entry for a model id, or null when it is unavailable.</summary>
    public async Task<OpenRouterModel?> DescribeModelAsync(
        string? providerId,
        string? modelId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return null;
        IReadOnlyList<OpenRouterModel> models =
            await CatalogForAsync(providerId, cancellationToken).ConfigureAwait(false);
        return models.FirstOrDefault(model =>
            string.Equals(model.Id, modelId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds every free model in the catalog to the active list.</summary>
    public Task<int> AddAllFreeAsync(CancellationToken cancellationToken = default) =>
        AddAllFreeForAsync(RemoteProviders.OpenRouter, cancellationToken);

    public async Task<int> AddAllFreeForAsync(
        string? providerId,
        CancellationToken cancellationToken = default)
    {
        if (IsHosted(providerId)) return 0;
        IReadOnlyList<OpenRouterModel> models =
            await FetchModelsForAsync(providerId, cancellationToken).ConfigureAwait(false);
        int added = AddActiveModelsFor(providerId,
            models.Where(model => model.IsFree).Select(model => model.Id));
        _store.MarkFreeModelsSeeded(providerId);
        Changed?.Invoke();
        return added;
    }

    /// <summary>
    /// First-run helper for an empty chooser: adds the provider's default model
    /// (when it has one) and every free model.
    /// </summary>
    public Task<int> SeedDefaultModelsAsync(CancellationToken cancellationToken = default) =>
        SeedDefaultModelsForAsync(RemoteProviders.OpenRouter, cancellationToken);

    public async Task<int> SeedDefaultModelsForAsync(
        string? providerId,
        CancellationToken cancellationToken = default)
    {
        if (IsHosted(providerId)) return 0;
        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        IReadOnlyList<OpenRouterModel> models =
            await FetchModelsForAsync(providerId, cancellationToken).ConfigureAwait(false);

        var ids = new List<string>();
        if (preset.DefaultModelId is { } defaultId) ids.Add(defaultId);
        ids.AddRange(models.Where(model => model.IsFree).Select(model => model.Id));

        int added = AddActiveModelsFor(providerId, ids);
        _store.MarkFreeModelsSeeded(providerId);
        Changed?.Invoke();
        return added;
    }

    private IReadOnlyList<OpenRouterModel> HostedModelList() =>
        [.. _hosted.Models.Select(model => new OpenRouterModel(
            model.Id,
            model.Name,
            model.Limits?.ContextTokens,
            IsFree: false,
            SupportsTools: model.SupportsTools))];

    /// <summary>
    /// Validates the saved key against the provider without spending credit.
    /// Providers without a <c>/key</c> endpoint fall back to the model catalog.
    /// </summary>
    public async Task<RemoteKeyInfo> TestKeyAsync(
        string? providerId,
        CancellationToken cancellationToken = default)
    {
        if (IsHosted(providerId))
        {
            return new RemoteKeyInfo(
                "hosted",
                "SharpMind",
                null,
                null,
                null,
                "USD");
        }

        RemoteProviderPreset preset = RemoteProviders.Find(providerId);
        if (!preset.KeyTestUsesModels)
            return await _client.GetKeyInfoAsync(ConnectionFor(preset.Id), cancellationToken)
                .ConfigureAwait(false);

        IReadOnlyList<OpenRouterModel> models = await _client
            .ListModelsAsync(ConnectionFor(preset.Id), cancellationToken)
            .ConfigureAwait(false);
        return new RemoteKeyInfo(
            $"{models.Count:N0} models",
            null,
            null,
            null,
            null,
            preset.Currency);
    }
}
