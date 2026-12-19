using SharpMind.Core;
using SharpMind.Studio.Core.Vault;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class ToolSecretTests
{
    private sealed class SecretTool
    {
        [ToolDesc("Sends mail through the configured account.")]
        public string Send(
            [ToolDesc("Recipient.")] string to,
            [ToolDesc("Body.")] string body,
            [ToolDesc("Password.")]
            [ToolSecret("smtp.password")] string? password = null)
            => $"{to}:{body}:{password}";

        [ToolDesc("Invalid type.")]
        public string BadType([ToolSecret("bad")] int count = 0) => "";

        [ToolDesc("Invalid key.")]
        public string BadKey([ToolSecret("  ")] string? key = null) => "";

        [ToolDesc("Non-nullable secret.")]
        public string NonNullable([ToolSecret("key")] string value) => value;
    }

    [Fact]
    public void Discovery_FindsStringSecretsAndReportsInvalidDeclarations()
    {
        ToolSecretDiscoveryResult result = ToolSecretDiscovery.Discover(
            typeof(SecretTool), "test-plugin");

        ToolSecretRequest request = Assert.Single(
            result.Requests, item => item.Tool == "Send");
        Assert.Equal("password", request.Parameter);
        Assert.Equal("smtp.password", request.KeyName);
        Assert.Equal("test-plugin", request.Source);
        Assert.Contains(result.Requests, item =>
            item.Tool == "NonNullable" && item.KeyName == "key");
        Assert.Contains(result.Warnings, warning =>
            warning.Contains("only string and string?") && warning.Contains("BadType"));
        Assert.Contains(result.Warnings, warning => warning.Contains("does not name a key"));
        Assert.Contains(result.Warnings, warning => warning.Contains("non-nullable"));
    }

    [Fact]
    public void GrantStore_RoundTripsMappingsAndNeverWritesSecretValues()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("tool-secrets.json");
        var store = new ToolSecretGrantStore(path);
        store.Grant("smtp.password", "SMTP_PASSWORD");

        var reopened = new ToolSecretGrantStore(path);
        Assert.Equal("SMTP_PASSWORD", reopened.VaultEntryFor("SMTP.PASSWORD"));
        ToolSecretGrant grant = Assert.Single(reopened.Grants);
        Assert.Equal("smtp.password", grant.KeyName);
        Assert.Equal("SMTP_PASSWORD", grant.VaultEntry);
        string json = File.ReadAllText(path);
        Assert.Contains("smtp.password", json);
        Assert.Contains("SMTP_PASSWORD", json);
        Assert.Throws<ArgumentException>(() => reopened.Grant("bad", "Bad Name"));

        Assert.True(reopened.Revoke("smtp.password"));
        Assert.Null(reopened.VaultEntryFor("smtp.password"));
        Assert.False(reopened.Revoke("smtp.password"));
    }

    [Fact]
    public void Resolver_UsesVaultOnlyForGrantedEntries()
    {
        using var temp = new TempDirectory();
        var store = new ToolSecretGrantStore(temp.Combine("tool-secrets.json"));
        var vault = new TestSecretResolver(("SMTP_PASSWORD", "hunter2-value"));
        Func<string, string?> resolver = store.CreateResolver(vault);

        Assert.Null(resolver("smtp.password"));

        store.Grant("smtp.password", "SMTP_PASSWORD");
        Assert.Equal("hunter2-value", resolver("smtp.password"));

        store.Grant("smtp.password", "MISSING_ENTRY");
        Assert.Null(resolver("smtp.password"));
    }
}
