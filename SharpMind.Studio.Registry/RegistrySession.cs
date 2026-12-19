using SharpMind.Studio.Contracts.Auth;
using SharpMind.Studio.Contracts.Billing;
using SharpMind.Studio.Contracts.Contexts;
using SharpMind.Studio.Contracts.Guests;
using SharpMind.Studio.Contracts.Inference;
using SharpMind.Studio.Contracts.Instances;
using SharpMind.Studio.Contracts.Invitations;

namespace SharpMind.Studio.Registry;

/// <summary>
/// The signed-in state the UI binds to: who you are, your plan, and which context you are
/// acting in. Raise <see cref="Changed"/> after every mutation so the shell can redraw.
/// </summary>
public sealed class RegistrySession
{
    private readonly RegistryClient _client;

    /// <summary>Create the session.</summary>
    public RegistrySession(RegistryClient client) => _client = client;

    /// <summary>Raised whenever signed-in state, plan, contexts or active context change.</summary>
    public event EventHandler? Changed;

    /// <summary>The signed-in account, or null.</summary>
    public AccountSummary? Account { get; private set; }

    /// <summary>Plan and usage, once loaded.</summary>
    public PlanSummary? Plan { get; private set; }

    /// <summary>Personal plus guest contexts.</summary>
    public IReadOnlyList<ContextSummary> Contexts { get; private set; } = [];

    /// <summary>Which context the UI is acting in. Defaults to personal.</summary>
    public ContextSummary? ActiveContext { get; private set; }

    /// <summary>True when an account is loaded.</summary>
    public bool IsSignedIn => Account is not null;

    /// <summary>True when more than one context is available, i.e. the switcher is worth showing.</summary>
    public bool HasMultipleContexts => Contexts.Count > 1;

    /// <summary>Reconnect from stored tokens on startup. Returns false when there is no session.</summary>
    public async Task<bool> TryRestoreAsync(CancellationToken cancellationToken = default)
    {
        AccountSummary? me = await _client.GetMeAsync(cancellationToken).ConfigureAwait(false);

        if (me is null)
            return false;

        Account = me;
        await LoadDetailsAsync(cancellationToken).ConfigureAwait(false);
        Raise();
        return true;
    }

    /// <summary>Sign in and load plan and contexts.</summary>
    public async Task SignInAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        TokenResponse tokens = await _client.LoginAsync(email, password, cancellationToken).ConfigureAwait(false);

        Account = tokens.Account;
        await LoadDetailsAsync(cancellationToken).ConfigureAwait(false);
        Raise();
    }

    /// <summary>Sign out locally and on the server.</summary>
    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _client.SignOutAsync(cancellationToken).ConfigureAwait(false);

        Account = null;
        Plan = null;
        Contexts = [];
        ActiveContext = null;
        Raise();
    }

    /// <summary>Close the signed-in account and clear local session state.</summary>
    public async Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        await _client.DeleteAccountAsync(password, cancellationToken).ConfigureAwait(false);

        Account = null;
        Plan = null;
        Contexts = [];
        ActiveContext = null;
        Raise();
    }

    /// <summary>Reload plan and contexts, e.g. after a checkout completes.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSignedIn)
            return;

        await LoadDetailsAsync(cancellationToken).ConfigureAwait(false);
        Raise();
    }

    /// <summary>Switch context by id, e.g. <c>self</c> or a membership id.</summary>
    public void SelectContext(string id)
    {
        ContextSummary? match = Contexts.FirstOrDefault(c => c.Id == id);

        if (match is null)
            return;

        ActiveContext = match;
        Raise();
    }

    /// <summary>Start a checkout and return the URL to open.</summary>
    public Task<string?> CreateCheckoutUrlAsync(CancellationToken cancellationToken = default) =>
        _client.CreateCheckoutAsync(cancellationToken);

    /// <summary>Start a checkout for a specific plan and return the URL to open.</summary>
    public Task<string?> CreateCheckoutUrlAsync(string plan, CancellationToken cancellationToken = default) =>
        _client.CreateCheckoutAsync(plan, cancellationToken);

    /// <summary>Change the subscription plan without going through the portal.</summary>
    public Task<BillingChangeResponse?> ChangePlanAsync(
        string plan,
        CancellationToken cancellationToken = default) =>
        _client.ChangePlanAsync(plan, cancellationToken);

    /// <summary>Schedule or resume cancellation at period end.</summary>
    public Task<BillingChangeResponse?> CancelPlanAsync(
        bool cancel = true,
        CancellationToken cancellationToken = default) =>
        _client.CancelPlanAsync(cancel, cancellationToken);

    /// <summary>Hosted inference credit, or null when it is unavailable.</summary>
    public Task<decimal?> GetInferenceBalanceAsync(CancellationToken cancellationToken = default) =>
        _client.GetInferenceBalanceAsync(cancellationToken);

    /// <summary>Hosted inference credit and tier, or null when it is unavailable.</summary>
    public Task<HostedBalance?> GetInferenceBalanceInfoAsync(
        CancellationToken cancellationToken = default) =>
        _client.GetInferenceBalanceInfoAsync(cancellationToken);

    /// <summary>Recent hosted inference usage, or null when it is unavailable.</summary>
    public Task<HostedUsageResponse?> GetInferenceUsageAsync(
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        _client.GetInferenceUsageAsync(limit, cancellationToken);

    /// <summary>Monthly hosted inference usage, or null when it is unavailable.</summary>
    public Task<HostedMonthlyUsageResponse?> GetInferenceMonthlyUsageAsync(
        int months = 6,
        CancellationToken cancellationToken = default) =>
        _client.GetInferenceMonthlyUsageAsync(months, cancellationToken);

    /// <summary>Start a Stripe top-up for inference credit and return the URL to open.</summary>
    public Task<string?> CreateInferenceTopUpAsync(
        decimal amount,
        CancellationToken cancellationToken = default) =>
        _client.CreateInferenceTopUpAsync(amount, cancellationToken);

    /// <summary>Start a top-up and report whether it was a simulated test credit.</summary>
    public Task<HostedTopUpResult?> CreateInferenceTopUpResultAsync(
        decimal amount,
        CancellationToken cancellationToken = default) =>
        _client.CreateInferenceTopUpResultAsync(amount, cancellationToken);

    /// <summary>Open the billing portal and return the URL to open.</summary>
    public Task<string?> CreatePortalUrlAsync(CancellationToken cancellationToken = default) =>
        _client.CreatePortalAsync(cancellationToken);

    /// <summary>Instances on the account, with the plan ceiling.</summary>
    public Task<InstancesResponse?> GetInstancesAsync(CancellationToken cancellationToken = default) =>
        _client.GetInstancesAsync(cancellationToken);

    /// <summary>Revoke an instance, freeing its plan slot.</summary>
    public Task<bool> RevokeInstanceAsync(string id, CancellationToken cancellationToken = default) =>
        _client.RevokeInstanceAsync(id, cancellationToken);

    /// <summary>Guests on this account, including revoked ones.</summary>
    public Task<List<GuestSummary>?> GetGuestsAsync(CancellationToken cancellationToken = default) =>
        _client.GetGuestsAsync(cancellationToken);

    /// <summary>Invite a guest; the link is also emailed.</summary>
    public Task<InvitationCreated?> InviteGuestAsync(
        string guestHandle,
        string email,
        string role,
        int expiresInHours = 72,
        CancellationToken cancellationToken = default) =>
        _client.InviteGuestAsync(guestHandle, email, role, expiresInHours, cancellationToken);

    /// <summary>Revoke a guest credential.</summary>
    public Task<bool> RevokeGuestAsync(string guestId, CancellationToken cancellationToken = default) =>
        _client.RevokeGuestAsync(guestId, cancellationToken);

    /// <summary>Change an active guest's role; editor may create Work chats.</summary>
    public Task<bool> UpdateGuestRoleAsync(
        string guestId,
        string role,
        CancellationToken cancellationToken = default) =>
        _client.UpdateGuestRoleAsync(guestId, role, cancellationToken);

    /// <summary>Read a guest's invitation opt-out preference.</summary>
    public Task<InvitationPreference?> GetGuestInvitationPreferenceAsync(
        string guestId,
        CancellationToken cancellationToken = default) =>
        _client.GetGuestInvitationPreferenceAsync(guestId, cancellationToken);

    /// <summary>Set a guest's invitation opt-out preference.</summary>
    public Task<bool> SetGuestInvitationPreferenceAsync(
        string guestId,
        bool optOut,
        CancellationToken cancellationToken = default) =>
        _client.SetGuestInvitationPreferenceAsync(guestId, optOut, cancellationToken);

    private async Task LoadDetailsAsync(CancellationToken cancellationToken)
    {
        Plan = await _client.GetPlanAsync(cancellationToken).ConfigureAwait(false);

        ContextsResponse? contexts = await _client.GetContextsAsync(cancellationToken).ConfigureAwait(false);
        Contexts = contexts?.Contexts ?? [];

        ActiveContext = Contexts.FirstOrDefault(c => c.Kind == "personal") ?? Contexts.FirstOrDefault();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
