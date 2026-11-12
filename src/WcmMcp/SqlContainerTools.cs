using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace WcmMcp;

public sealed record SqlContainerStartResult(string ContainerName, string Host, int Port);

[McpServerToolType]
public sealed class SqlContainerTools
{
    private readonly Func<string, SecretReadResult> readSecret;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<int>> runWslc;

    public SqlContainerTools() : this(new CredentialTools().ReadSecret, RunWslcAsync)
    {
    }

    internal SqlContainerTools(
        Func<string, SecretReadResult> readSecret,
        Func<ProcessStartInfo, CancellationToken, Task<int>> runWslc)
    {
        this.readSecret = readSecret;
        this.runWslc = runWslc;
    }

    [McpServerTool(Name = "start_sql_container", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Launch the fixed disposable wcm-mcp-sql SQL Server 2022 Developer container using the local wslc.exe CLI, bound to 127.0.0.1:1433. Reads a named secret internally and passes it only through the wslc child environment, never tool results or command arguments. Requires WSL containers (WSL 2.9.3 or newer) on x64 Windows. Accepts the SQL Server EULA. Never replaces existing containers. Returns the fixed container name and endpoint after wslc accepts the launch, not after SQL is ready. Users with container access can inspect the password. No persistent data volume is created.")]
    public async Task<SqlContainerStartResult> StartSqlContainer(
        [Description("Logical name of the existing disposable SQL administrator secret. Do not supply the secret value or internal prefix.")] string name,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = readSecret(name);
        if (!stored.Found)
        {
            throw new McpException("The named secret was not found. Create it before launching SQL Server.");
        }

        var password = stored.Secret;
        if (password is null || password.Length is < 8 or > 128 || password.Contains('\0')
            || (new[]
            {
                password.Any(char.IsAsciiLetterUpper),
                password.Any(char.IsAsciiLetterLower),
                password.Any(char.IsAsciiDigit),
                password.Any(character => !char.IsLetterOrDigit(character))
            }).Count(present => present) < 3)
        {
            throw new McpException("The SQL password must contain 8-128 characters, no NUL, and at least three of: uppercase ASCII letters, lowercase ASCII letters, digits, symbols. Use a newly generated named secret.");
        }

        var startInfo = new ProcessStartInfo("wslc.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            "run", "--detach", "--rm", "--name", "wcm-mcp-sql",
            "--publish", "127.0.0.1:1433:1433",
            "--env", "ACCEPT_EULA=Y", "--env", "MSSQL_PID=Developer",
            "--env", "MSSQL_SA_PASSWORD", "mcr.microsoft.com/mssql/server:2022-latest"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }
        startInfo.Environment["MSSQL_SA_PASSWORD"] = password;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var exitCode = await runWslc(startInfo, timeout.Token);
            if (exitCode != 0)
            {
                throw new McpException($"WSL container launch failed (exit code {exitCode}). Raw wslc output is withheld because it may contain secrets. Check WSL containers, port 1433, and whether wcm-mcp-sql already exists.");
            }
            return new("wcm-mcp-sql", "127.0.0.1", 1433);
        }
        catch (Win32Exception)
        {
            throw new McpException("wslc could not be started or controlled. Install WSL 2.9.3 or newer and make wslc.exe available on PATH. Check whether wcm-mcp-sql exists before retrying.");
        }
        catch (IOException)
        {
            throw new McpException("wslc process communication failed. Check whether wcm-mcp-sql exists before retrying.");
        }
        catch (InvalidOperationException)
        {
            throw new McpException("wslc process execution failed. Check whether wcm-mcp-sql exists before retrying.");
        }
        catch (OperationCanceledException)
        {
            throw new McpException(cancellationToken.IsCancellationRequested
                ? "WSL container launch was cancelled. The container may still exist; inspect wcm-mcp-sql before retrying."
                : "WSL container launch exceeded five minutes. The container may still exist; inspect wcm-mcp-sql before retrying.");
        }
        finally
        {
            startInfo.Environment.Remove("MSSQL_SA_PASSWORD");
        }
    }

    internal static async Task<int> RunWslcAsync(
        ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        // Progress messages and errors can contain secrets; discard both streams.
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(output, error);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The CLI can exit between cancellation and termination.
            }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
