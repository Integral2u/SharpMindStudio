namespace SharpMind.Studio.Core.OpenRouter;

/// <summary>
/// A remote model provider the app can talk to. The wire protocol is the
/// OpenAI-compatible chat-completions API, so a new provider is usually just a
/// preset and a sign-up link.
/// </summary>
public sealed record RemoteProviderPreset(
    string Id,
    string Name,
    string DefaultBaseUrl,
    string KeyHint,
    string? SignupUrl = null,
    bool Beta = false,
    bool AttributionHeaders = false,
    string? DefaultModelId = null,
    string Currency = "USD",
    string? SessionHeader = null,
    bool KeyTestUsesModels = false,
    bool AppendsApiV1 = true,
    ReasoningRequestStyle ReasoningStyle = ReasoningRequestStyle.OpenRouter)
{
    public bool HasSignup => !string.IsNullOrWhiteSpace(SignupUrl);
}

/// <summary>The remote providers Studio ships with.</summary>
public static class RemoteProviders
{
    public const string OpenRouter = "openrouter";
    public const string EuroRouter = "eurouter";
    public const string OpenCodeGo = "opencode-go";
    public const string SharpMind = "sharpmind";
    public const string OpenRouterDefaultBaseUrl = "https://openrouter.ai/api/v1";
    public const string EuroRouterDefaultBaseUrl = "https://api.eurouter.ai";
    public const string OpenCodeGoDefaultBaseUrl = "https://opencode.ai/inference/go/openai/v1";

    public static readonly RemoteProviderPreset OpenRouterPreset = new(
        OpenRouter,
        "OpenRouter",
        OpenRouterDefaultBaseUrl,
        "sk-or-...",
        SignupUrl: "https://openrouter.ai/",
        AttributionHeaders: true,
        DefaultModelId: "openrouter/free",
        Currency: "USD");

    public static readonly RemoteProviderPreset EuroRouterPreset = new(
        EuroRouter,
        "EuroRouter",
        EuroRouterDefaultBaseUrl,
        "eur_...",
        SignupUrl: "https://www.eurouter.ai?ref=ZLSG4A2M",
        Beta: true,
        Currency: "EUR");

    public static readonly RemoteProviderPreset OpenCodeGoPreset = new(
        OpenCodeGo,
        "OpenCode Go",
        OpenCodeGoDefaultBaseUrl,
        "Console API key",
        SignupUrl: "https://opencode.ai/console",
        DefaultModelId: "deepseek-v4.1-flash",
        Currency: "USD",
        SessionHeader: "x-opencode-session",
        KeyTestUsesModels: true,
        AppendsApiV1: false,
        ReasoningStyle: ReasoningRequestStyle.OpenAiEffort);

    /// <summary>
    /// The SharpMind hosted provider. It has no base URL or key of its own: the
    /// registry feature supplies the endpoint and the signed-in session is the
    /// credential. It is only offered when the feature is available.
    /// </summary>
    public static readonly RemoteProviderPreset SharpMindPreset = new(
        SharpMind,
        "SharpMind",
        "",
        "Registry session",
        SignupUrl: null,
        Beta: false,
        AttributionHeaders: false,
        DefaultModelId: null,
        Currency: "USD",
        SessionHeader: null,
        KeyTestUsesModels: false,
        AppendsApiV1: false);

    /// <summary>The providers that keep an API key and model list in Settings.</summary>
    public static IReadOnlyList<RemoteProviderPreset> KeyBased { get; } =
        [OpenRouterPreset, EuroRouterPreset, OpenCodeGoPreset];

    public static IReadOnlyList<RemoteProviderPreset> All { get; } =
        [OpenRouterPreset, EuroRouterPreset, OpenCodeGoPreset, SharpMindPreset];

    public static RemoteProviderPreset Default => OpenRouterPreset;

    /// <summary>True when the id is the hosted SharpMind provider.</summary>
    public static bool IsSharpMind(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Equals(SharpMind, StringComparison.OrdinalIgnoreCase);

    public static bool IsRemote(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && All.Any(preset => preset.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static RemoteProviderPreset Find(string? id) =>
        All.FirstOrDefault(preset => preset.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? Default;

    public static string NormalizeId(string? id) => Find(id).Id;
}
