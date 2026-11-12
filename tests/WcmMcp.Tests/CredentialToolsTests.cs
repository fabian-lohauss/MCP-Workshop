using System.ComponentModel;
using System.Runtime.InteropServices;
using ModelContextProtocol;
using WcmMcp;
using Xunit;

namespace WcmMcp.Tests;

public sealed class CredentialToolsTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("prefix\0suffix")]
    public void InvalidTargetsAreRejected(string target)
    {
        var tools = new CredentialTools();
        Assert.Throws<McpException>(() => tools.ReadCredential(target));
        Assert.Throws<McpException>(() => tools.WriteCredential(target, "user", "secret"));
        Assert.Throws<McpException>(() => tools.CreateRandomCredential(target, "user"));
    }

    [Fact]
    public void InvalidInputsAreRejectedBeforeWriting()
    {
        var tools = new CredentialTools();
        Assert.Throws<McpException>(() => tools.ReadCredential("target", (CredentialKind)99));
        Assert.Throws<McpException>(() => tools.WriteCredential("target", "", "secret"));
        Assert.Throws<McpException>(() => tools.WriteCredential("target", "u\0ser", "secret"));
        Assert.Throws<McpException>(() => tools.WriteCredential("target", "user", new string('x', 1281)));
        Assert.Throws<McpException>(() => tools.WriteCredential("target", "user", null!));
        Assert.Throws<McpException>(() => tools.CreateRandomCredential("target", "user", (CredentialKind)99));
        Assert.Throws<McpException>(() => tools.CreateRandomCredential("target", ""));
        Assert.Throws<McpException>(() => tools.CreateRandomCredential("target", "u\0ser"));
    }

    [Theory]
    [InlineData(CredentialKind.Generic)]
    [InlineData(CredentialKind.DomainPassword)]
    public void MissingCredentialReturnsExplicitNotFound(CredentialKind kind)
    {
        var result = new CredentialTools().ReadCredential($"wcm-mcp-tests-{Guid.NewGuid():N}", kind);
        Assert.False(result.Found);
        Assert.Null(result.UserName);
        Assert.Null(result.Secret);
    }

    [Fact]
    public void NativeFailuresAreNotReportedAsMissingOrSuccessful()
    {
        var tools = new CredentialTools();
        var invalidTarget = new string('x', 32768);
        Assert.Contains("Win32 error", Assert.Throws<McpException>(() => tools.ReadCredential(invalidTarget)).Message);
        Assert.Contains("Win32 error", Assert.Throws<McpException>(() =>
            tools.WriteCredential(invalidTarget, "test-user", "secret")).Message);
        Assert.Contains("Win32 error", Assert.Throws<McpException>(() =>
            tools.CreateRandomCredential(invalidTarget, "test-user")).Message);
    }

    [Fact]
    public void RandomCredentialsHaveExpectedSecretsAndRejectExistingTargets()
    {
        var target = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var otherTarget = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var tools = new CredentialTools();
        try
        {
            Assert.Equal(new CredentialWriteResult(target, CredentialKind.Generic, true),
                tools.CreateRandomCredential(target, "random-user"));
            var read = tools.ReadCredential(target);
            Assert.Equal("random-user", read.UserName);
            Assert.Matches("^[A-Za-z0-9_-]{32}$", read.Secret!);
            Assert.Contains(read.Secret!, char.IsAsciiLetterUpper);
            Assert.Contains(read.Secret!, char.IsAsciiLetterLower);
            Assert.Contains(read.Secret!, char.IsAsciiDigit);

            Assert.True(tools.CreateRandomCredential(otherTarget, "other-user").Written);
            Assert.NotEqual(read.Secret, tools.ReadCredential(otherTarget).Secret);
            Assert.Contains("already exists", Assert.Throws<McpException>(() =>
                tools.CreateRandomCredential(target, "replacement")).Message);
            Assert.Contains("already exists", Assert.Throws<McpException>(() =>
                tools.CreateRandomCredential(target.ToLowerInvariant(), "replacement")).Message);
            Assert.Contains("already exists", Assert.Throws<McpException>(() =>
                tools.CreateRandomCredential(target, "replacement", CredentialKind.DomainPassword)).Message);
            Assert.Equal(read, tools.ReadCredential(target));
        }
        finally
        {
            DeleteTestCredential(target);
            DeleteTestCredential(otherTarget);
        }
    }

    [Fact]
    public async Task ConcurrentRandomCreationWritesOnlyOnce()
    {
        var target = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        try
        {
            var attempts = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                try
                {
                    return new CredentialTools().CreateRandomCredential(target, "test-user").Written;
                }
                catch (McpException exception) when (exception.Message.Contains("already exists"))
                {
                    return false;
                }
            }));
            Assert.Single(await Task.WhenAll(attempts), written => written);
        }
        finally
        {
            DeleteTestCredential(target);
        }
    }

    [Fact]
    public void DomainCredentialWritesAndHandlesWindowsPasswordVisibility()
    {
        var target = $"wcm-mcp-tests-{Guid.NewGuid():N}";
        var tools = new CredentialTools();
        try
        {
            Assert.True(tools.WriteCredential(target, "WCM-MCP-Test\\test-user", "test-secret",
                CredentialKind.DomainPassword).Written);
            var metadata = WindowsCredentialManager.GetDomainPasswordCredential(target);
            Assert.NotNull(metadata);
            Assert.Equal("DomainPassword", metadata.CredentialType);
            Assert.Contains("already exists", Assert.Throws<McpException>(() =>
                tools.CreateRandomCredential(target, "replacement")).Message);
            if (metadata.PasswordReadable)
            {
                Assert.Equal("test-secret", tools.ReadCredential(target, CredentialKind.DomainPassword).Secret);
            }
            else
            {
                Assert.Contains("did not expose", Assert.Throws<McpException>(() =>
                    tools.ReadCredential(target, CredentialKind.DomainPassword)).Message);
            }
        }
        finally
        {
            WindowsCredentialManager.DeleteDomainPasswordCredential(target);
        }
    }

    [Fact]
    public void RandomDomainCredentialCanBeCreated()
    {
        var target = $"wcm-mcp-tests-{Guid.NewGuid():N}";
        var tools = new CredentialTools();
        try
        {
            Assert.Equal(new CredentialWriteResult(target, CredentialKind.DomainPassword, true),
                tools.CreateRandomCredential(target, "WCM-MCP-Test\\test-user", CredentialKind.DomainPassword));
            var metadata = WindowsCredentialManager.GetDomainPasswordCredential(target);
            Assert.NotNull(metadata);
            Assert.Equal("WCM-MCP-Test\\test-user", metadata.UserName);
            if (metadata.PasswordReadable)
            {
                Assert.Matches("^[A-Za-z0-9_-]{32}$",
                    tools.ReadCredential(target, CredentialKind.DomainPassword).Secret!);
            }
        }
        finally
        {
            WindowsCredentialManager.DeleteDomainPasswordCredential(target);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("test-\u00e9-\ud83d\udd10-\0-end")]
    [InlineData(null)]
    public void GenericCredentialRoundTripsAndOverwrites(string? initialSecret)
    {
        var target = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var secret = initialSecret ?? new string('x', 1280);
        var tools = new CredentialTools();
        try
        {
            Assert.False(tools.ReadCredential(target).Found);
            Assert.True(tools.WriteCredential(target, "test-user", secret).Written);
            var read = tools.ReadCredential(target);
            Assert.True(read.Found);
            Assert.Equal("test-user", read.UserName);
            Assert.Equal(secret, read.Secret);
            using (var password = WindowsCredentialManager.ReadCredential(target).Password)
            {
                Assert.Equal(secret.Length, password.Length);
            }
            Assert.True(tools.WriteCredential(target, "updated-user", "replacement").Written);
            Assert.Equal("replacement", tools.ReadCredential(target).Secret);
            Assert.Equal("updated-user", tools.ReadCredential(target).UserName);
        }
        finally
        {
            DeleteTestCredential(target);
        }
    }

    internal static void DeleteTestCredential(string target)
    {
        if (!CredDelete(target, 1, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 1168)
            {
                throw new Win32Exception(error, "Failed to clean up test credential.");
            }
        }
    }

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);
}
