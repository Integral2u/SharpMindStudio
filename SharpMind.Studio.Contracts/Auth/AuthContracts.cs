namespace SharpMind.Studio.Contracts.Auth;

/// <summary>Self-service registration for a top-level account.</summary>
/// <param name="Email">Login identifier. Lower-cased and trimmed by the server.</param>
/// <param name="Handle">Public name used in URLs.</param>
/// <param name="Password">Plain text, over TLS only. Never logged or stored.</param>
/// <param name="DisplayName">Optional friendly name.</param>
public sealed record RegisterRequest(string Email, string Handle, string Password, string? DisplayName = null);

/// <summary>Result of a successful registration.</summary>
public sealed record RegisterResponse(string AccountId, string Handle, string Email);

/// <summary>Password login. Guests use their own email, never the owner's.</summary>
/// <param name="Email">
/// Email address or handle. Anything containing <c>@</c> is treated as an email; otherwise the
/// value is matched against a root account's handle.
/// </param>
public sealed record LoginRequest(string Email, string Password);

/// <summary>Rotating refresh token exchange.</summary>
public sealed record RefreshRequest(string RefreshToken);

/// <summary>Change the signed-in account's password.</summary>
/// <param name="CurrentPassword">Proof of ownership; re-verified server-side.</param>
/// <param name="NewPassword">Policy-checked, then hashed.</param>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>Start a password reset. The response never reveals whether the email exists.</summary>
public sealed record ForgotPasswordRequest(string Email);

/// <summary>Finish a password reset with the single-use token from the email.</summary>
public sealed record ResetPasswordRequest(string Token, string NewPassword);

/// <summary>Permanently close the signed-in account after re-entering the password.</summary>
public sealed record DeleteAccountRequest(string Password);

/// <summary>Issued credentials plus just enough account context to render a header.</summary>
/// <param name="ExpiresIn">Access-token lifetime in seconds.</param>
public sealed record TokenResponse(
    string AccessToken,
    string RefreshToken,
    int ExpiresIn,
    AccountSummary Account);

/// <summary>Account view shared with clients. Never includes secrets.</summary>
/// <param name="OwnerHandle">Set for guests: the account that invited them.</param>
public sealed record AccountSummary(
    string Id,
    string Handle,
    string Email,
    string? DisplayName,
    string Tier,
    string Role,
    string? OwnerHandle = null);

/// <summary>One signed-in account session (one deterministic client family).</summary>
public sealed record ActiveSessionSummary(
    string Id,
    string? Ip,
    DateTimeOffset IssuedAt,
    bool Current,
    string? UserAgent = null,
    DateTimeOffset? LastSeenAt = null);

/// <summary>Active signed-in sessions and the account's plan allowance.</summary>
public sealed record SessionsResponse(
    int MaxSessions,
    int Used,
    IReadOnlyList<ActiveSessionSummary> Sessions);
