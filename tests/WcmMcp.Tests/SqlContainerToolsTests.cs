using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using WcmMcp;
using Xunit;

namespace WcmMcp.Tests;

public sealed class SqlContainerToolsTests
{
    private const string Password = "Disposable-Sql-Password-123";

    [Fact]
    public async Task LaunchPassesTheStoredSecretOnlyThroughTheChildEnvironment()
    {
        var originalPassword = Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD");
        ProcessStartInfo? captured = null;
        var tools = new SqlContainerTools(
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
                    "run", "--detach", "--rm", "--name", "wcm-mcp-sql",
                    "--publish", "127.0.0.1:1433:1433",
                    "--env", "ACCEPT_EULA=Y", "--env", "MSSQL_PID=Developer",
                    "--env", "MSSQL_SA_PASSWORD", "mcr.microsoft.com/mssql/server:2022-latest"
                ], startInfo.ArgumentList.ToArray());
                Assert.DoesNotContain(Password, string.Join(" ", startInfo.ArgumentList));
                return Task.FromResult(0);
            });

        var result = await tools.StartSqlContainer("workshop.sql");

        Assert.Equal(new SqlContainerStartResult("wcm-mcp-sql", "127.0.0.1", 1433), result);
        Assert.DoesNotContain(Password, JsonSerializer.Serialize(result));
        Assert.Equal(originalPassword, Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD"));
        Assert.NotNull(captured);
        Assert.False(captured.Environment.ContainsKey("MSSQL_SA_PASSWORD"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "short")]
    [InlineData(true, "abcdefghijklmnopqrstuvwxyz")]
    [InlineData(true, "Strong-Password-123\0")]
    public async Task MissingOrInvalidSecretsNeverStartWslc(bool found, string? password)
    {
        var tools = new SqlContainerTools(
            name => new(name, found, password),
            (_, _) => throw new Xunit.Sdk.XunitException("wslc must not be started."));

        await Assert.ThrowsAsync<McpException>(() => tools.StartSqlContainer("workshop.sql"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task RawWslcOutputCannotEscapeEvenOnSuccessfulExit(int exitCode)
    {
        var tools = new SqlContainerTools(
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
                return SqlContainerTools.RunWslcAsync(startInfo, token);
            });

        if (exitCode == 0)
        {
            var result = await tools.StartSqlContainer("workshop.sql");
            Assert.Equal(new SqlContainerStartResult("wcm-mcp-sql", "127.0.0.1", 1433), result);
            Assert.DoesNotContain(Password, JsonSerializer.Serialize(result));
        }
        else
        {
            var error = await Assert.ThrowsAsync<McpException>(() => tools.StartSqlContainer("workshop.sql"));
            Assert.DoesNotContain(Password, error.ToString());
            Assert.Contains("withheld", error.Message);
        }
    }

    [Fact]
    public async Task ProcessStartErrorsDoNotExposeTheirRawMessages()
    {
        var tools = new SqlContainerTools(
            name => new(name, true, Password),
            (_, _) => throw new Win32Exception(2, Password));

        var error = await Assert.ThrowsAsync<McpException>(() => tools.StartSqlContainer("workshop.sql"));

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
        var run = SqlContainerTools.RunWslcAsync(startInfo, timeout.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(15)));
    }
}
