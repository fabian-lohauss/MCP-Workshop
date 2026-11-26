using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace WcmMcp.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public async Task SchemaValidationRejectsInvalidArgumentsWithoutSideEffectsOrSecretDisclosure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var standardError = new ConcurrentQueue<string>();
        var transport = new StdioClientTransport(new()
        {
            Name = "WCM-MCP schema validation test",
            Command = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            StandardErrorLines = standardError.Enqueue,
            Arguments = [
                "exec", "--runtimeconfig", Path.ChangeExtension(typeof(ProtocolTests).Assembly.Location, ".runtimeconfig.json"),
                typeof(WcmMcp.CredentialTools).Assembly.Location
            ]
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var target = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        const string sensitiveValue = "disposable-value-must-not-appear";
        var cases = new (string Tool, Dictionary<string, object?> Arguments, string Keyword)[]
        {
            ("create_secret", new() { ["name"] = 2 }, "type"),
            ("create_secret", new(), "required"),
            ("create_secret", new() { ["name"] = null }, "type"),
            ("write_credential", new()
            {
                ["target"] = target, ["userName"] = "test-user",
                ["secret"] = new[] { sensitiveValue }
            }, "type"),
            ("write_credential", new()
            {
                ["target"] = target, ["userName"] = "test-user",
                ["secret"] = sensitiveValue, ["kind"] = sensitiveValue
            }, "enum"),
            ("start_container", new()
            {
                ["image"] = "local-api:demo", ["name"] = "schema-validation-demo",
                ["ports"] = new[] { new { hostPort = sensitiveValue, containerPort = 1433 } }
            }, "type"),
            ("start_container", new()
            {
                ["image"] = "local-api:demo", ["name"] = "schema-validation-demo",
                ["environment"] = new Dictionary<string, object?> { [sensitiveValue] = 2 }
            }, "type")
        };
        try
        {
            foreach (var testCase in cases)
            {
                var invalid = await client.CallToolAsync(testCase.Tool, testCase.Arguments,
                    cancellationToken: timeout.Token);
                Assert.True(invalid.IsError);
                var text = Assert.Single(invalid.Content.OfType<TextContentBlock>()).Text;
                Assert.Contains("Tool arguments do not match the input schema.", text);
                Assert.Contains($"failed '{testCase.Keyword}'", text);
                Assert.DoesNotContain(sensitiveValue, JsonSerializer.Serialize(invalid));
                Assert.DoesNotContain(target, JsonSerializer.Serialize(invalid));
            }
            Assert.False(new WcmMcp.CredentialTools().ReadCredential(target).Found);

            var missing = await client.CallToolAsync("read_credential", new Dictionary<string, object?>
            {
                ["target"] = target
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, missing.IsError);
            using var missingJson = JsonDocument.Parse(Assert.Single(missing.Content.OfType<TextContentBlock>()).Text);
            Assert.False(missingJson.RootElement.GetProperty("found").GetBoolean());

            var optionalNulls = await client.CallToolAsync("start_container", new Dictionary<string, object?>
            {
                ["image"] = "local-api:demo", ["name"] = "schema-validation-demo",
                ["ports"] = null, ["environment"] = null,
                ["secretEnvironment"] = new Dictionary<string, string> { ["APP_TOKEN"] = target }
            }, cancellationToken: timeout.Token);
            Assert.True(optionalNulls.IsError);
            var optionalText = Assert.Single(optionalNulls.Content.OfType<TextContentBlock>()).Text;
            Assert.DoesNotContain("Tool arguments do not match the input schema.", optionalText);
            Assert.Contains("secret", optionalText, StringComparison.OrdinalIgnoreCase);

            var list = await client.CallToolAsync("list_secrets", cancellationToken: timeout.Token);
            Assert.NotEqual(true, list.IsError);

            var diagnostics = string.Join(Environment.NewLine, standardError);
            Assert.DoesNotContain(sensitiveValue, diagnostics);
            Assert.DoesNotContain(target, diagnostics);
            Assert.DoesNotContain("JsonException", diagnostics);
        }
        finally
        {
            CredentialToolsTests.DeleteTestCredential(target);
        }
    }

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
        Assert.Equal(["create_random_credential", "create_secret", "delete_secret", "list_credentials", "list_secrets",
                "read_credential", "read_secret", "start_container", "write_credential"],
            tools.Select(tool => tool.Name).Order().ToArray());
        var containerTool = Assert.Single(tools, tool => tool.Name == "start_container");
        Assert.Equal(["environment", "image", "name", "ports", "secretEnvironment"],
            containerTool.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name).Order().ToArray());
        Assert.False(containerTool.ProtocolTool.Annotations?.IdempotentHint);
        Assert.True(containerTool.ProtocolTool.Annotations?.OpenWorldHint);
        var missingSecret = await client.CallToolAsync("start_container", new Dictionary<string, object?>
        {
            ["image"] = "local-api:demo",
            ["name"] = $"wcm-mcp-tests-{Guid.NewGuid():N}",
            ["secretEnvironment"] = new Dictionary<string, string>
            {
                ["APP_TOKEN"] = $"WCM-MCP.Tests:{Guid.NewGuid():N}"
            }
        }, cancellationToken: timeout.Token);
        Assert.True(missingSecret.IsError);
        var createSecretTool = Assert.Single(tools, tool => tool.Name == "create_secret");
        Assert.Equal(["name"],
            createSecretTool.JsonSchema.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name).ToArray());
        var deleteSecretTool = Assert.Single(tools, tool => tool.Name == "delete_secret");
        Assert.True(deleteSecretTool.ProtocolTool.Annotations?.DestructiveHint);
        Assert.True(deleteSecretTool.ProtocolTool.Annotations?.IdempotentHint);

        var target = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var randomTarget = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
        var secretName = $"WCM-MCP.Tests:{Guid.NewGuid():N}";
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

            var createSecret = await client.CallToolAsync("create_secret", new Dictionary<string, object?>
            {
                ["name"] = secretName
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, createSecret.IsError);
            using var secretJson = JsonDocument.Parse(Assert.Single(createSecret.Content.OfType<TextContentBlock>()).Text);
            Assert.Equal(["name", "written"],
                secretJson.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal(secretName, secretJson.RootElement.GetProperty("name").GetString());
            Assert.True(secretJson.RootElement.GetProperty("written").GetBoolean());

            var listSecrets = await client.CallToolAsync("list_secrets", new Dictionary<string, object?>(),
                cancellationToken: timeout.Token);
            Assert.NotEqual(true, listSecrets.IsError);
            using var secretNamesJson = JsonDocument.Parse(Assert.Single(listSecrets.Content.OfType<TextContentBlock>()).Text);
            var secretNames = secretNamesJson.RootElement.EnumerateArray().Select(item => item.GetString()!).ToArray();
            Assert.Contains(secretName, secretNames);
            Assert.DoesNotContain("WCM-MCP:Secret:" + secretName, secretNames);
            Assert.DoesNotContain(target, secretNames);

            var readSecret = await client.CallToolAsync("read_secret", new Dictionary<string, object?>
            {
                ["name"] = secretName
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, readSecret.IsError);
            using var readSecretJson = JsonDocument.Parse(Assert.Single(readSecret.Content.OfType<TextContentBlock>()).Text);
            Assert.Equal(["found", "name", "secret"],
                readSecretJson.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal(secretName, readSecretJson.RootElement.GetProperty("name").GetString());
            Assert.True(readSecretJson.RootElement.GetProperty("found").GetBoolean());
            var generatedSecret = readSecretJson.RootElement.GetProperty("secret").GetString()!;
            Assert.Matches("^[A-Za-z0-9_-]{32}$", generatedSecret);
            Assert.DoesNotContain(generatedSecret, JsonSerializer.Serialize(createSecret));
            Assert.DoesNotContain(generatedSecret, JsonSerializer.Serialize(listSecrets));
            var deleteSecret = await client.CallToolAsync("delete_secret", new Dictionary<string, object?>
            {
                ["name"] = secretName
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, deleteSecret.IsError);
            using var deletedJson = JsonDocument.Parse(Assert.Single(deleteSecret.Content.OfType<TextContentBlock>()).Text);
            Assert.Equal(["deleted", "name"],
                deletedJson.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal(secretName, deletedJson.RootElement.GetProperty("name").GetString());
            Assert.True(deletedJson.RootElement.GetProperty("deleted").GetBoolean());
            Assert.False(new WcmMcp.CredentialTools().ReadSecret(secretName).Found);
            Assert.DoesNotContain(secretName, new WcmMcp.CredentialTools().ListSecrets());
            Assert.DoesNotContain(generatedSecret, JsonSerializer.Serialize(deleteSecret));

            var deleteMissing = await client.CallToolAsync("delete_secret", new Dictionary<string, object?>
            {
                ["name"] = secretName
            }, cancellationToken: timeout.Token);
            Assert.NotEqual(true, deleteMissing.IsError);
            using var missingJson = JsonDocument.Parse(Assert.Single(deleteMissing.Content.OfType<TextContentBlock>()).Text);
            Assert.False(missingJson.RootElement.GetProperty("deleted").GetBoolean());

            var invalidDelete = await client.CallToolAsync("delete_secret", new Dictionary<string, object?>
            {
                ["name"] = ""
            }, cancellationToken: timeout.Token);
            Assert.True(invalidDelete.IsError);
            Assert.DoesNotContain(generatedSecret, string.Join(Environment.NewLine, standardError));
            Assert.DoesNotContain(stored.Secret!, string.Join(Environment.NewLine, standardError));
            Assert.DoesNotContain(secret, string.Join(Environment.NewLine, standardError));
        }
        finally
        {
            CredentialToolsTests.DeleteTestCredential(target);
            CredentialToolsTests.DeleteTestCredential(randomTarget);
            CredentialToolsTests.DeleteTestCredential("WCM-MCP:Secret:" + secretName);
        }
    }
}
