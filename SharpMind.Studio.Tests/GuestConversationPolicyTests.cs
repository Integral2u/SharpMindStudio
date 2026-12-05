using SharpMind.Studio.Core.Sharing;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class GuestConversationPolicyTests
{
    private static readonly ShareEntry ProjectShare = new(
        ShareKinds.WorkProject,
        "project-a",
        "guest-a",
        "guest",
        "editor",
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void Owner_can_start_any_conversation()
    {
        Assert.True(GuestConversationPolicy.CanStart(
            isGuest: false, "chat", allowWorkCreate: false, "guest-a", "project-a", [], out _));
    }

    [Fact]
    public void Guest_cannot_start_a_chat_conversation()
    {
        Assert.False(GuestConversationPolicy.CanStart(
            isGuest: true, "chat", allowWorkCreate: true, "guest-a", "project-a", [ProjectShare], out string error));
        Assert.Contains("Chat", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Guest_cannot_start_work_in_an_unshared_project()
    {
        Assert.False(GuestConversationPolicy.CanStart(
            isGuest: true, "work", allowWorkCreate: true, "guest-a", "project-b", [ProjectShare], out string error));
        Assert.Contains("not shared", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Guest_cannot_start_work_when_owner_disabled_work_create()
    {
        Assert.False(GuestConversationPolicy.CanStart(
            isGuest: true, "work", allowWorkCreate: false, "guest-a", "project-a", [ProjectShare], out string error));
        Assert.Contains("has not allowed", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Guest_can_start_work_in_a_shared_project_when_allowed()
    {
        Assert.True(GuestConversationPolicy.CanStart(
            isGuest: true, "work", allowWorkCreate: true, "guest-a", "project-a", [ProjectShare], out _));
    }
}
