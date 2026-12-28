namespace SharpMind.Studio.Core.Compute;

/// <summary>
/// Resolves prompt-lookup drafting overrides for the Studio Compute host using
/// the same rules as the SharpMind hosted server: 0 is off, 1..16 is the draft
/// length, request fields override the host default and an explicit
/// <c>prompt_lookup=false</c> disables drafting for that request.
/// </summary>
public static class PromptLookupPolicy
{
    public const int MaxDraft = 16;
    public const int DefaultDraftWhenEnabled = 6;

    public static int Resolve(int serverDefault, bool? requestEnabled, int? requestDraft)
    {
        if (requestEnabled == false) return 0;
        if (requestDraft is { } draft)
            return draft <= 0 ? 0 : Math.Clamp(draft, 1, MaxDraft);

        int normalizedDefault = Math.Clamp(serverDefault, 0, MaxDraft);
        if (requestEnabled == true)
            return normalizedDefault > 0 ? normalizedDefault : DefaultDraftWhenEnabled;
        return normalizedDefault;
    }
}
