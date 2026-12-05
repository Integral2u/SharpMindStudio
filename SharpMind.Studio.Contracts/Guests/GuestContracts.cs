using SharpMind.Studio.Contracts.Auth;

namespace SharpMind.Studio.Contracts.Guests;

/// <summary>Sign in with a guest credential: owner/guestname.</summary>
public sealed record GuestLoginRequest(string Identifier, string Password);

/// <summary>The guest identity shown in the account page and the viewer.</summary>
public sealed record GuestIdentity(
    string Id,
    string Label,
    string Email,
    string OwnerHandle,
    string Role,
    bool AllowWorkCreate,
    bool AllowChatCreate,
    string? AccountId = null);

/// <summary>Issued guest bearer plus its identity.</summary>
public sealed record GuestLoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    GuestIdentity Guest);

/// <summary>The one studio a guest credential can open.</summary>
public sealed record GuestContext(
    string Id,
    string Kind,
    string Label,
    string OwnerHandle,
    string Role,
    bool Online,
    bool Usable);

/// <summary>Guest contexts, in the same shape the account page already renders.</summary>
public sealed record GuestContextsResponse(IReadOnlyList<GuestContext> Contexts);

/// <summary>Owner changes a guest's ceiling. Role is viewer or editor.</summary>
public sealed record UpdateGuestRequest(string Role);

/// <summary>Whether this account or guest credential accepts new invitations.</summary>
public sealed record InvitationPreference(bool OptOut);

/// <summary>Promote a guest credential to a full account. Handle defaults to the guest label.</summary>
public sealed record PromoteGuestRequest(string? Handle = null);

/// <summary>The promoted account, plus whether an existing account was linked.</summary>
public sealed record PromoteGuestResponse(
    string AccountId,
    string Handle,
    string Email,
    bool LinkedExisting,
    TokenResponse? Session = null);
