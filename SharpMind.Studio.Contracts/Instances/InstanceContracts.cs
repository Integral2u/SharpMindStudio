namespace SharpMind.Studio.Contracts.Instances;

/// <summary>Register a running instance. Idempotent by public key.</summary>
/// <param name="Label">Human name, usually the machine name.</param>
/// <param name="Platform">windows | linux | macos.</param>
/// <param name="PublicKey">Base64 SubjectPublicKeyInfo, ES256.</param>
public sealed record InstanceRegistration(string Label, string Platform, string PublicKey);

/// <summary>An instance as the owner sees it.</summary>
/// <param name="Online">True while a live presence socket exists.</param>
public sealed record InstanceSummary(
    string Id,
    string Label,
    string Platform,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    bool Online);

/// <summary>Instances plus the plan ceiling, so the UI can show "3 of 10".</summary>
public sealed record InstancesResponse(IReadOnlyList<InstanceSummary> Instances, int MaxInstances);
