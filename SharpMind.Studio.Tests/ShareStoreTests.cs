using SharpMind.Studio.Core.Sharing;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class ShareStoreTests
{
    [Fact]
    public void Set_PersistsAndRoundTrips()
    {
        using var temp = new TempDirectory();
        var store = new ShareStore(temp.Path);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "viewer", now);

        var reopened = new ShareStore(temp.Path);
        ShareEntry entry = Assert.Single(reopened.ForResource(ShareKinds.Chat, "chat-1"));
        Assert.Equal("guest-a", entry.GuestAccountId);
        Assert.Equal("alex", entry.GuestHandle);
        Assert.Equal("viewer", entry.Role);
        Assert.Equal(now, entry.CreatedUtc);
    }

    [Fact]
    public void Set_ReplacesTheSameGuestsGrant()
    {
        using var temp = new TempDirectory();
        var store = new ShareStore(temp.Path);
        DateTimeOffset first = DateTimeOffset.UtcNow;
        DateTimeOffset second = first.AddMinutes(1);

        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "viewer", first);
        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "editor", second);

        ShareEntry entry = Assert.Single(store.ForResource(ShareKinds.Chat, "chat-1"));
        Assert.Equal("editor", entry.Role);
        Assert.Equal(second, entry.CreatedUtc);
    }

    [Fact]
    public void ForGuest_SeesChatsAndProjects()
    {
        using var temp = new TempDirectory();
        var store = new ShareStore(temp.Path);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "viewer", now);
        store.Set(ShareKinds.WorkProject, "project-1", "guest-a", "alex", "viewer", now);
        store.Set(ShareKinds.Chat, "chat-2", "guest-b", "sam", "viewer", now);

        Assert.Equal(2, store.ForGuest("guest-a").Count);
        Assert.True(store.IsShared(ShareKinds.WorkProject, "project-1"));
        Assert.DoesNotContain(store.ForGuest("guest-a"), entry => entry.ResourceId == "chat-2");
    }

    [Fact]
    public void Remove_DropsOnlyThatGuestsGrant()
    {
        using var temp = new TempDirectory();
        var store = new ShareStore(temp.Path);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "viewer", now);
        store.Set(ShareKinds.Chat, "chat-1", "guest-b", "sam", "viewer", now);

        store.Remove(ShareKinds.Chat, "chat-1", "guest-a");

        ShareEntry entry = Assert.Single(store.ForResource(ShareKinds.Chat, "chat-1"));
        Assert.Equal("guest-b", entry.GuestAccountId);
    }

    [Fact]
    public void Prune_DropsRevokedGuests()
    {
        using var temp = new TempDirectory();
        var store = new ShareStore(temp.Path);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "viewer", now);
        store.Set(ShareKinds.Chat, "chat-2", "guest-b", "sam", "viewer", now);

        store.Prune(new HashSet<string>(["guest-a"], StringComparer.Ordinal));

        Assert.True(store.IsShared(ShareKinds.Chat, "chat-1"));
        Assert.False(store.IsShared(ShareKinds.Chat, "chat-2"));
    }

    [Fact]
    public void Changed_DoesNotFireForANoOpRemove()
    {
        using var temp = new TempDirectory();
        var store = new ShareStore(temp.Path);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int changes = 0;
        store.Changed += () => changes++;

        store.Set(ShareKinds.Chat, "chat-1", "guest-a", "alex", "viewer", now);
        store.Remove(ShareKinds.Chat, "chat-1", "guest-a");
        store.Remove(ShareKinds.Chat, "chat-1", "guest-a");

        Assert.Equal(2, changes);
    }
}
