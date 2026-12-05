using SharpMind.Studio.Registry;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class InstanceKeyStoreTests
{
    [Fact]
    public void Each_account_gets_its_own_identity()
    {
        using var temp = new TempDirectory();
        var store = new InstanceKeyStore(temp.Path);
        byte[] firstKey = [1, 2, 3, 4];
        byte[] secondKey = [9, 8, 7];

        store.Save("account-a", "instance-a", firstKey);
        store.Save("account-b", "instance-b", secondKey);

        (string InstanceId, byte[] PrivateKey)? first = store.Load("account-a");
        (string InstanceId, byte[] PrivateKey)? second = store.Load("account-b");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("instance-a", first.Value.InstanceId);
        Assert.Equal(firstKey, first.Value.PrivateKey);
        Assert.Equal("instance-b", second.Value.InstanceId);
        Assert.Equal(secondKey, second.Value.PrivateKey);
        Assert.Null(store.Load("account-c"));
        Assert.Null(store.LoadLegacy());
    }

    [Fact]
    public void Account_ids_cannot_escape_the_store_directory()
    {
        using var temp = new TempDirectory();
        var store = new InstanceKeyStore(temp.Path);

        store.Save("../outside", "instance-a", [1, 2, 3]);

        Assert.True(File.Exists(Path.Combine(temp.Path, "instance.outside.key")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "..", "outside.key")));
    }
}
