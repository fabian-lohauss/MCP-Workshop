using HelloMcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace WcmMcp.Tests;

public sealed class HelloProtocolTests
{
    [Fact]
    public async Task StdioServerExposesGreetingAndRecoversFromBlankNameErrors()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var transport = new StdioClientTransport(new()
        {
            Name = "Hello MCP integration test",
            Command = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            Arguments = [
                "exec", "--runtimeconfig", Path.ChangeExtension(typeof(HelloProtocolTests).Assembly.Location, ".runtimeconfig.json"),
                typeof(HelloTools).Assembly.Location
            ]
        });
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
        var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: timeout.Token));
        Assert.Equal("hello", tool.Name);
        Assert.Equal(["name"], tool.JsonSchema.GetProperty("properties").EnumerateObject()
            .Select(property => property.Name).ToArray());
        Assert.Equal("name", Assert.Single(tool.JsonSchema.GetProperty("required").EnumerateArray()).GetString());

        var greeting = await client.CallToolAsync("hello", new Dictionary<string, object?>
        {
            ["name"] = "Ada"
        }, cancellationToken: timeout.Token);
        Assert.NotEqual(true, greeting.IsError);
        Assert.Equal("Hello, Ada!", Assert.Single(greeting.Content.OfType<TextContentBlock>()).Text);

        foreach (var name in new[] { "", " \t " })
        {
            var invalid = await client.CallToolAsync("hello", new Dictionary<string, object?>
            {
                ["name"] = name
            }, cancellationToken: timeout.Token);
            Assert.True(invalid.IsError);
            Assert.Contains("A nonblank name is required.",
                Assert.Single(invalid.Content.OfType<TextContentBlock>()).Text);
        }

        var recovered = await client.CallToolAsync("hello", new Dictionary<string, object?>
        {
            ["name"] = "Grace"
        }, cancellationToken: timeout.Token);
        Assert.NotEqual(true, recovered.IsError);
        Assert.Equal("Hello, Grace!", Assert.Single(recovered.Content.OfType<TextContentBlock>()).Text);
    }
}
