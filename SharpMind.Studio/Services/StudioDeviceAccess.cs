using System.Security.Claims;

namespace SharpMind.Studio.Services;

/// <summary>Per-circuit device mode propagated from the gateway claims.</summary>
public sealed class StudioDeviceAccess
{
    public bool IsDevice { get; private set; }
    public bool IsMobile => IsDevice && string.Equals(Mode, "mobile", StringComparison.OrdinalIgnoreCase);
    public string Mode { get; private set; } = "full";
    public string? DeviceId { get; private set; }

    /// <summary>True when the registry asserted a guest for this request.</summary>
    public bool IsGuest { get; private set; }

    /// <summary>viewer or editor.</summary>
    public string GuestRole { get; private set; } = "viewer";

    /// <summary>Whether the owner allows this guest to start new Work chats.</summary>
    public bool AllowWorkCreate { get; private set; }

    /// <summary>The guest's own handle, when this is a guest circuit.</summary>
    public string GuestHandle { get; private set; } = "";

    /// <summary>The guest credential id, the key for the instance's share table.</summary>
    public string GuestAccountId { get; private set; } = "";

    /// <summary>The owner's handle, when this is a guest circuit.</summary>
    public string GuestOwner { get; private set; } = "";

    public void SetFrom(ClaimsPrincipal user)
    {
        IsGuest = user.FindFirst("studio:guest") is not null;
        GuestRole = user.FindFirst("studio:role")?.Value ?? "viewer";
        AllowWorkCreate = string.Equals(
            user.FindFirst("studio:work-create")?.Value,
            "true",
            StringComparison.OrdinalIgnoreCase);
        GuestHandle = user.FindFirst("studio:guest-handle")?.Value
            ?? user.FindFirst(ClaimTypes.Name)?.Value
            ?? "";
        GuestAccountId = user.FindFirst("studio:guest-id")?.Value
            ?? (IsGuest ? user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "" : "");
        GuestOwner = user.FindFirst("studio:owner")?.Value ?? "";

        IsDevice = user.FindFirst("studio:device") is not null;
        Mode = user.FindFirst("studio:mode")?.Value ?? "full";
        DeviceId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    }
}
