using SharpMind.Studio.Core.Chat;
using SharpMind.Studio.Core.Projects;
using SharpMind.Studio.Registry;

namespace SharpMind.Studio.Services;

/// <summary>
/// Counts saved Work chats and resolves the current account's plan limit.
/// Work chats are local Studio data, so enforcement is in Studio; signed-in
/// accounts use the plan limit from the registry.
/// </summary>
public sealed class WorkChatEntitlementService(
    StudioWorkspaceService workspace,
    RegistrySession session)
{
    public WorkChatEntitlement Get()
    {
        int used = CountWorkChats(workspace);
        string? tier = session.Plan?.Tier ?? session.Account?.Tier;
        string fallbackTier = tier ?? (session.IsSignedIn ? "free" : "local");
        return WorkChatEntitlement.Resolve(
            fallbackTier,
            session.IsSignedIn,
            session.Plan?.MaxWork,
            used);
    }

    public static int CountWorkChats(StudioWorkspaceService workspace)
    {
        int count = 0;
        foreach (StudioProjectInfo project in workspace.Projects)
            count += CountInProject(project.Path, project.IsDefault);

        foreach (StudioProjectInfo project in workspace.ArchivedProjects)
            count += CountInProject(project.Path, isDefault: false);

        return count;
    }

    private static int CountInProject(string projectRoot, bool isDefault)
    {
        string chats = Path.Combine(projectRoot, "chats");
        if (!Directory.Exists(chats))
            return 0;

        return new ChatSessionStore(chats)
            .List()
            .Count(session =>
                !isDefault
                || string.Equals(session.Mode, "work", StringComparison.OrdinalIgnoreCase));
    }
}
