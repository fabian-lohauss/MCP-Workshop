using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace WcmMcp.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public async Task StdioServerExposesToolsAndRoundTripsSecrets()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var serverAssembly = typeof(WcmMcp.CredentialTools).Assembly.Location;
        var standardError = new ConcurrentQueue<string>();
        var transport = new StdioClientTransport(new()
        {
            Name = "WCM-MCP integration test",
            Command = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            StandardErrorLines = standardError.Enqueue,
            Arguments = [
                "exec", "--runtimeconfig", Path.ChangeExtension(typeof(ProtocolTests).Assembly.Location, ".runtimeconfig.json"),
                serverAssembly
            ]
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert.Equal(["create_random_credential", "list_credentials", "read_credential", "write_credential"],
            tools.Select(tool => tool.Name).Order().ToArray());

        var target = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var randomTarget = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        const string secret = "protocol-test-secret-\u00e9";
        try
        {
            var write = await client.CallToolAsync("write_credential", new Dictionary<string, object?>
            {
                ["target"] = target, ["userName"] = "protocol-user", ["secret"] = secret, ["kind"] = "Generic"
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, write.IsError);
            Assert.DoesNotContain(secret, JsonSerializer.Serialize(write));

            var list = await client.CallToolAsync("list_credentials", new Dictionary<string, object?>(),
                cancellationToken: timeout.Token);
            Assert.NotEqual(true, list.IsError);
            using var namesJson = JsonDocument.Parse(Assert.Single(list.Content.OfType<TextContentBlock>()).Text);
            Assert.Equal(JsonValueKind.Array, namesJson.RootElement.ValueKind);
            var names = namesJson.RootElement.EnumerateArray().Select(item => item.GetString()!).ToArray();
            Assert.Contains(target, names);
            Assert.Equal(names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), names);
            Assert.DoesNotContain(secret, JsonSerializer.Serialize(list));
            Assert.DoesNotContain("protocol-user", JsonSerializer.Serialize(list));

            var read = await client.CallToolAsync("read_credential", new Dictionary<string, object?>
            {
                ["target"] = target
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, read.IsError);
            using var json = JsonDocument.Parse(Assert.Single(read.Content.OfType<TextContentBlock>()).Text);
            Assert.True(json.RootElement.GetProperty("found").GetBoolean());
            Assert.Equal(secret, json.RootElement.GetProperty("secret").GetString());
            Assert.Equal("protocol-user", json.RootElement.GetProperty("userName").GetString());

            var invalid = await client.CallToolAsync("read_credential", new Dictionary<string, object?>
            {
                ["target"] = ""
            }, cancellationToken: timeout.Token);
            Assert.True(invalid.IsError);

            var create = await client.CallToolAsync("create_random_credential", new Dictionary<string, object?>
            {
                ["target"] = randomTarget, ["userName"] = "random-user"
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, create.IsError);
            using var createdJson = JsonDocument.Parse(Assert.Single(create.Content.OfType<TextContentBlock>()).Text);
            Assert.Equal(["kind", "target", "written"],
                createdJson.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal(randomTarget, createdJson.RootElement.GetProperty("target").GetString());
            Assert.True(createdJson.RootElement.GetProperty("written").GetBoolean());
            var stored = new WcmMcp.CredentialTools().ReadCredential(randomTarget);
            Assert.Matches("^[A-Za-z0-9_-]{32}$", stored.Secret!);
            Assert.DoesNotContain(stored.Secret!, JsonSerializer.Serialize(create));

            var duplicate = await client.CallToolAsync("create_random_credential", new Dictionary<string, object?>
            {
                ["target"] = randomTarget, ["userName"] = "replacement"
            }, cancellationToken: timeout.Token);
            Assert.True(duplicate.IsError);
            Assert.Equal(stored, new WcmMcp.CredentialTools().ReadCredential(randomTarget));
            Assert.DoesNotContain(stored.Secret!, string.Join(Environment.NewLine, standardError));
            Assert.DoesNotContain(secret, string.Join(Environment.NewLine, standardError));
        }
        finally
        {
            CredentialToolsTests.DeleteTestCredential(target);
            CredentialToolsTests.DeleteTestCredential(randomTarget);
        }
    }
}
