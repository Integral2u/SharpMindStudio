using SharpMind.Studio.Core.Sharing;
using SharpMind.Studio.Core.Work;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class GuestToolPolicyTests
{
    [Fact]
    public void GuestPolicy_CapsTheOwnerInsteadOfGranting()
    {
        var owner = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Ask,
            },
        };

        var guest = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Always,
            },
        };

        ToolPermissionValue resolved = ToolPermissionResolver.Resolve(
            "RunShell", system: owner, guest: guest);

        Assert.Equal(WorkToolPermission.Ask, resolved.Permission);
        Assert.Equal("System", resolved.Source);
    }

    [Fact]
    public void GuestPolicy_CanTightenTheOwner()
    {
        var owner = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Always,
            },
        };

        var guest = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Never,
            },
        };

        ToolPermissionValue resolved = ToolPermissionResolver.Resolve(
            "RunShell", system: owner, guest: guest);

        Assert.Equal(WorkToolPermission.Never, resolved.Permission);
        Assert.Equal("Guest", resolved.Source);
    }

    [Fact]
    public void GuestPolicy_EmptyInheritsTheOwner()
    {
        var owner = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Always,
            },
        };

        ToolPermissionValue resolved = ToolPermissionResolver.Resolve(
            "RunShell", system: owner, guest: new ToolPermissionSet());

        Assert.Equal(WorkToolPermission.Always, resolved.Permission);
    }

    [Fact]
    public void GuestPolicy_GroupCapsEveryToolInIt()
    {
        var owner = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Always,
            },
        };

        var guest = new ToolPermissionSet
        {
            Groups = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["Shell"] = WorkToolPermission.Ask,
            },
        };

        ToolPermissionValue resolved = ToolPermissionResolver.Resolve(
            "RunShell", "Shell", system: owner, guest: guest);

        Assert.Equal(WorkToolPermission.Ask, resolved.Permission);
    }

    [Fact]
    public void GuestToolPolicyStore_RoundTripsAndPrunes()
    {
        using var temp = new TempDirectory();
        var store = new GuestToolPolicyStore(temp.Path);
        var policy = new ToolPermissionSet
        {
            Tools = new Dictionary<string, WorkToolPermission>(StringComparer.OrdinalIgnoreCase)
            {
                ["RunShell"] = WorkToolPermission.Never,
            },
        };

        store.Save("guest-a", policy);

        var reopened = new GuestToolPolicyStore(temp.Path);
        Assert.True(reopened.For("guest-a").TryTool("RunShell", out WorkToolPermission value));
        Assert.Equal(WorkToolPermission.Never, value);

        reopened.Prune(new HashSet<string>(["guest-b"], StringComparer.Ordinal));
        Assert.True(reopened.For("guest-a").IsEmpty);
    }
}
