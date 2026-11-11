using System.Text.Json;
using ModelContextProtocol;
using WcmMcp;
using Xunit;

namespace WcmMcp.Tests;

public sealed class SecretToolsTests
{
    private const string Prefix = "WCM-MCP:Secret:";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("prefix\0suffix")]
    public void InvalidNamesAreRejected(string? name)
    {
        var tools = new CredentialTools();
        Assert.Throws<McpException>(() => tools.CreateSecret(name!));
        Assert.Throws<McpException>(() => tools.ReadSecret(name!));
        Assert.Throws<McpException>(() => tools.DeleteSecret(name!));
    }

    [Fact]
    public void DeletionRemovesOnlyTheNamedSecretAndReportsMissing()
    {
        var name = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var otherName = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var tools = new CredentialTools();
        try
        {
            tools.WriteCredential(name, "unrelated-user", "unrelated-test-value");
            Assert.Equal(new SecretDeleteResult(name, false), tools.DeleteSecret(name));
            tools.CreateSecret(name);
            tools.CreateSecret(otherName);

            var deleted = tools.DeleteSecret(name.ToLowerInvariant());
            Assert.Equal(new SecretDeleteResult(name.ToLowerInvariant(), true), deleted);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(deleted));
            Assert.Equal(["Deleted", "Name"],
                json.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.False(tools.ReadSecret(name).Found);
            Assert.False(tools.ReadCredential(Prefix + name).Found);
            Assert.DoesNotContain(name, tools.ListSecrets());
            Assert.True(tools.ReadSecret(otherName).Found);
            Assert.Equal("unrelated-test-value", tools.ReadCredential(name).Secret);
            Assert.Equal(new SecretDeleteResult(name, false), tools.DeleteSecret(name));
        }
        finally
        {
            CredentialToolsTests.DeleteTestCredential(name);
            CredentialToolsTests.DeleteTestCredential(Prefix + name);
            CredentialToolsTests.DeleteTestCredential(Prefix + otherName);
        }
    }

    [Fact]
    public void NativeDeleteErrorsAreNotReportedAsMissing()
    {
        Assert.Contains("Win32 error", Assert.Throws<McpException>(() =>
            new CredentialTools().DeleteSecret(new string('x', 32768))).Message);
    }

    [Fact]
    public void MissingSecretDoesNotFallBackToUnprefixedCredential()
    {
        var name = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var tools = new CredentialTools();
        try
        {
            tools.WriteCredential(name, "test-user", "unrelated-test-value");
            Assert.Equal(new SecretReadResult(name, false), tools.ReadSecret(name));
            Assert.DoesNotContain(name, tools.ListSecrets());

            Assert.True(tools.CreateSecret(name).Written);
            Assert.Equal("unrelated-test-value", tools.ReadCredential(name).Secret);
            Assert.NotEqual("unrelated-test-value", tools.ReadSecret(name).Secret);
        }
        finally
        {
            CredentialToolsTests.DeleteTestCredential(name);
            CredentialToolsTests.DeleteTestCredential(Prefix + name);
        }
    }

    [Fact]
    public void SecretCreationHidesStorageDetailsAndRejectsDuplicateNames()
    {
        var name = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var tools = new CredentialTools();
        try
        {
            var created = tools.CreateSecret(name);
            Assert.Equal(new SecretWriteResult(name, true), created);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(created));
            Assert.Equal(["Name", "Written"],
                json.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());

            var read = tools.ReadSecret(name);
            Assert.True(read.Found);
            Assert.Equal(name, read.Name);
            Assert.Matches("^[A-Za-z0-9_-]{32}$", read.Secret!);
            Assert.DoesNotContain(read.Secret!, JsonSerializer.Serialize(created));
            Assert.Equal(read.Secret, tools.ReadCredential(Prefix + name).Secret);
            Assert.Contains(Prefix + name, tools.ListCredentials());
            Assert.Contains(name, tools.ListSecrets());
            Assert.DoesNotContain(Prefix + name, tools.ListSecrets());

            Assert.Contains("already exists", Assert.Throws<McpException>(() =>
                tools.CreateSecret(name)).Message);
            Assert.Contains("already exists", Assert.Throws<McpException>(() =>
                tools.CreateSecret(name.ToLowerInvariant())).Message);
            Assert.Equal(read, tools.ReadSecret(name));
        }
        finally
        {
            CredentialToolsTests.DeleteTestCredential(Prefix + name);
        }
    }

    [Fact]
    public void ListingIsSortedAndContainsOnlyNamesInTheNamespace()
    {
        var stem = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var names = new[] { stem + ":z", stem + ":B", stem + ":a" };
        var tools = new CredentialTools();
        try
        {
            foreach (var name in names)
            {
                tools.CreateSecret(name);
            }
            tools.WriteCredential(stem, "unrelated-user", "unrelated-test-value");
            var listed = tools.ListSecrets();
            Assert.Equal(listed.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), listed);
            Assert.Equal(names.Order(StringComparer.Ordinal).ToArray(),
                listed.Where(name => name.StartsWith(stem, StringComparison.Ordinal)).ToArray());
            Assert.DoesNotContain(stem, listed);
        }
        finally
        {
            foreach (var name in names)
            {
                CredentialToolsTests.DeleteTestCredential(Prefix + name);
            }
            CredentialToolsTests.DeleteTestCredential(stem);
        }
    }
}
