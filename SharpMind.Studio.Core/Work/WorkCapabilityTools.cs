using SharpMind.Core;

namespace SharpMind.Studio.Core.Work;

/// <summary>
/// Read-only self-inspection tool: reports the tools registered for this agent,
/// their live effective permissions, command access, and working directory.
/// </summary>
public sealed class WorkCapabilityTools(Func<string> describe)
{
    [ToolDesc(
        "Lists the tools currently registered for this agent with their effective "
        + "permissions, command access mode and allowed commands, and working directory. "
        + "Call this when the user asks what you can do, after permissions or tool settings "
        + "may have changed, or before retrying a tool that was refused.")]
    public Task<string> ListTools() => Task.FromResult(describe());
}
