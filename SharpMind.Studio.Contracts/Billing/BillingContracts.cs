namespace SharpMind.Studio.Contracts.Billing;

/// <summary>Where to send the browser to complete a subscription.</summary>
/// <param name="Url">Provider-hosted checkout page.</param>
public sealed record CheckoutResponse(string Url);
