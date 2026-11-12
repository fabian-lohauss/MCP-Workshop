using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using WcmMcp;
using Xunit;

namespace WcmMcp.Tests;

public sealed class ContainerToolsTests
{
    private const string Password = "Disposable-Sql-Password-123";

    [Fact]
    public async Task LaunchPassesTheStoredSecretOnlyThroughTheChildEnvironment()
    {
        var originalPassword = Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD");
        ProcessStartInfo? captured = null;
        var tools = new ContainerTools(
            name =>
            {
                Assert.Equal("workshop.sql", name);
                return new(name, true, Password);
            },
            (startInfo, _) =>
            {
                captured = startInfo;
                Assert.Equal("wslc.exe", startInfo.FileName);
                Assert.False(startInfo.UseShellExecute);
                Assert.True(startInfo.RedirectStandardOutput);
                Assert.True(startInfo.RedirectStandardError);
                Assert.Equal(Password, startInfo.Environment["MSSQL_SA_PASSWORD"]);
                Assert.Equal([
                    "run", "--detach", "--rm", "--pull", "never", "--name", "workshop-sql",
                    "--publish", "127.0.0.1:1433:1433",
                    "--env", "ACCEPT_EULA=Y", "--env", "MSSQL_PID=Developer",
                    "--env", "MSSQL_SA_PASSWORD", "mcr.microsoft.com/mssql/server:2022-latest"
                ], startInfo.ArgumentList.ToArray());
                Assert.DoesNotContain(Password, string.Join(" ", startInfo.ArgumentList));
                return Task.FromResult(0);
            });

        var result = await StartExample(tools);

        Assert.Equal("workshop-sql", result.ContainerName);
        Assert.Equal("127.0.0.1", result.Host);
        Assert.Equal([new PortMapping(1433, 1433)], result.Ports);
        Assert.DoesNotContain(Password, JsonSerializer.Serialize(result));
        Assert.Equal(originalPassword, Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD"));
        Assert.NotNull(captured);
        Assert.False(captured.Environment.ContainsKey("MSSQL_SA_PASSWORD"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "Strong-Password-123\0")]
    public async Task MissingOrInvalidSecretsNeverStartWslc(bool found, string? password)
    {
        var tools = new ContainerTools(
            name => new(name, found, password),
            (_, _) => throw new Xunit.Sdk.XunitException("wslc must not be started."));

        await Assert.ThrowsAsync<McpException>(() => StartExample(tools));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task RawWslcOutputCannotEscapeEvenOnSuccessfulExit(int exitCode)
    {
        var tools = new ContainerTools(
            name => new(name, true, Password),
            (startInfo, token) =>
            {
                // A real subprocess deliberately leaks the dummy secret to both streams.
                startInfo.FileName = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                startInfo.ArgumentList.Clear();
                foreach (var argument in new[]
                {
                    "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                    $"[Console]::Out.Write($env:MSSQL_SA_PASSWORD); [Console]::Error.Write($env:MSSQL_SA_PASSWORD); exit {exitCode}"
                })
                {
                    startInfo.ArgumentList.Add(argument);
                }
                return ContainerTools.RunWslcAsync(startInfo, token);
            });

        if (exitCode == 0)
        {
            var result = await StartExample(tools);
            Assert.Equal("workshop-sql", result.ContainerName);
            Assert.DoesNotContain(Password, JsonSerializer.Serialize(result));
        }
        else
        {
            var error = await Assert.ThrowsAsync<McpException>(() => StartExample(tools));
            Assert.DoesNotContain(Password, error.ToString());
            Assert.Contains("withheld", error.Message);
        }
    }

    [Fact]
    public async Task ProcessStartErrorsDoNotExposeTheirRawMessages()
    {
        var tools = new ContainerTools(
            name => new(name, true, Password),
            (_, _) => throw new Win32Exception(2, Password));

        var error = await Assert.ThrowsAsync<McpException>(() => StartExample(tools));

        Assert.Contains("wslc could not be started", error.Message);
        Assert.DoesNotContain(Password, error.ToString());
    }

    [Fact]
    public async Task CancellationTerminatesTheCliWithoutReturningItsOutput()
    {
        var startInfo = new ProcessStartInfo(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 60" })
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var run = ContainerTools.RunWslcAsync(startInfo, timeout.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    public async Task SecretDeliveryHasNoApplicationSpecificPasswordPolicy(string password)
    {
        var tools = new ContainerTools(name => new(name, true, password),
            (info, _) =>
            {
                Assert.Equal(password, info.Environment["APP_TOKEN"]);
                return Task.FromResult(0);
            });
        await tools.StartContainer("local-api:demo", "api",
            secretEnvironment: new() { ["APP_TOKEN"] = "workshop.api" });
    }

    [Theory]
    [InlineData("-privileged", "api")]
    [InlineData("image\nname", "api")]
    [InlineData("image", "--name")]
    [InlineData("image", "bad name")]
    public async Task InvalidLaunchInputsAreRejectedBeforeReadingSecrets(string image, string name)
    {
        var tools = NeverLaunch();
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer(image, name));
    }

    [Fact]
    public async Task InvalidPortsAndEnvironmentMappingsAreRejectedBeforeReadingSecrets()
    {
        var tools = NeverLaunch();
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            ports: [new(0, 80)]));
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            ports: [new(8080, 80), new(8080, 81)]));
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            environment: new() { ["TOKEN"] = "plain" },
            secretEnvironment: new() { ["token"] = "named" }));
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            secretEnvironment: new() { ["BAD=KEY"] = "named" }));
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            secretEnvironment: new() { ["TOKEN"] = " " }));
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            environment: new() { ["VALUE"] = "nul\0value" }));
    }

    [Fact]
    public async Task MissingSecondSecretPreventsLaunch()
    {
        var tools = new ContainerTools(
            name => name == "first" ? new(name, true, Password) : new(name, false),
            (_, _) => throw new Xunit.Sdk.XunitException("wslc must not be started."));
        await Assert.ThrowsAsync<McpException>(() => tools.StartContainer("image", "api",
            secretEnvironment: new() { ["FIRST"] = "first", ["SECOND"] = "missing" }));
    }

    private static ContainerTools NeverLaunch() => new(
        _ => throw new Xunit.Sdk.XunitException("Secrets must not be read."),
        (_, _) => throw new Xunit.Sdk.XunitException("wslc must not be started."));

    private static Task<ContainerStartResult> StartExample(ContainerTools tools) =>
        tools.StartContainer("mcr.microsoft.com/mssql/server:2022-latest", "workshop-sql",
            [new(1433, 1433)],
            new() { ["ACCEPT_EULA"] = "Y", ["MSSQL_PID"] = "Developer" },
            new() { ["MSSQL_SA_PASSWORD"] = "workshop.sql" });
}
