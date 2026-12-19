namespace SharpMind.Studio.Services.HostedInference;

/// <summary>
/// Settings for the SharpMind hosted provider. The registry's feature response
/// normally supplies the endpoint; <see cref="BaseUrl"/> is the offline fallback.
/// </summary>
public sealed class HostedInferenceOptions
{
    /// <summary>Fallback endpoint when the feature response has no endpoint.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>How often to re-read the feature and catalog. Default five minutes.</summary>
    public int PollMinutes { get; set; } = 5;
}
