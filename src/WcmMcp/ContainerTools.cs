using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace WcmMcp;

public sealed record PortMapping(int HostPort, int ContainerPort);

public sealed record ContainerStartResult(string ContainerName, string Host, PortMapping[] Ports);

[McpServerToolType]
public sealed class ContainerTools
{
    private readonly Func<string, SecretReadResult> readSecret;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<int>> runWslc;

    public ContainerTools() : this(new CredentialTools().ReadSecret, RunWslcAsync)
    {
    }

    internal ContainerTools(
        Func<string, SecretReadResult> readSecret,
        Func<ProcessStartInfo, CancellationToken, Task<int>> runWslc)
    {
        this.readSecret = readSecret;
        this.runWslc = runWslc;
    }

    [McpServerTool(Name = "start_container", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Start a local disposable Linux container from an already pulled or built image using wslc.exe. Requires user approval of the image and secret mappings: the image can read and transmit every supplied secret. Pass logical secret names, never values, in secretEnvironment. Plaintext stays in the child environment, not arguments or results. Ports bind only to 127.0.0.1. No mounts, custom commands, privileged mode, persistent volumes, or replacement of existing containers. Uses --rm and --pull never. Returns the name and port mappings after launch, not application readiness. Raw CLI output is discarded. Requires WSL containers (WSL 2.9.3 or newer).")]
    public async Task<ContainerStartResult> StartContainer(
        [Description("Approved local image reference, already pulled or built. A Dockerfile must be built separately without runtime secrets.")] string image,
        [Description("New container name. Existing containers are never replaced.")] string name,
        [Description("Optional TCP mappings with hostPort and containerPort, each 1-65535; bound to localhost only.")] PortMapping[]? ports = null,
        [Description("Optional nonsecret environment values. Never put passwords here.")] Dictionary<string, string>? environment = null,
        [Description("Optional mapping from container environment-variable name to logical Windows Credential Manager secret name. Never supply secret values.")] Dictionary<string, string>? secretEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(image) || image.StartsWith('-')
            || image.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new McpException("An image reference without whitespace, control characters, or a leading dash is required.");
        }
        if (string.IsNullOrEmpty(name) || !Regex.IsMatch(name, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\z"))
        {
            throw new McpException("A container name starting with a letter or digit and containing only letters, digits, underscores, dots, or dashes is required.");
        }
        ports ??= [];
        environment ??= [];
        secretEnvironment ??= [];
        if (ports.Any(port => port is null || port.HostPort is < 1 or > 65535
                || port.ContainerPort is < 1 or > 65535)
            || ports.Select(port => port.HostPort).Distinct().Count() != ports.Length)
        {
            throw new McpException("TCP ports must be between 1 and 65535 with no duplicate host ports.");
        }
        var variableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in environment.Concat(secretEnvironment))
        {
            if (!Regex.IsMatch(pair.Key, @"\A[A-Za-z_][A-Za-z0-9_]*\z") || !variableNames.Add(pair.Key))
            {
                throw new McpException("Environment-variable names must be portable identifiers and unique across both mappings, ignoring case.");
            }
            if (pair.Value is null || pair.Value.Contains('\0'))
            {
                throw new McpException("Environment values and logical secret names must be nonnull and contain no NUL characters.");
            }
        }
        if (secretEnvironment.Values.Any(string.IsNullOrWhiteSpace))
        {
            throw new McpException("Logical secret names must be nonempty.");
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
            "run", "--detach", "--rm", "--pull", "never", "--name", name
        })
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            foreach (var port in ports)
            {
                startInfo.ArgumentList.Add("--publish");
                startInfo.ArgumentList.Add($"127.0.0.1:{port.HostPort}:{port.ContainerPort}");
            }
            foreach (var pair in environment)
            {
                startInfo.ArgumentList.Add("--env");
                startInfo.ArgumentList.Add($"{pair.Key}={pair.Value}");
            }
            foreach (var pair in secretEnvironment)
            {
                var stored = readSecret(pair.Value);
                if (!stored.Found)
                {
                    throw new McpException("A referenced named secret was not found. Create all referenced secrets before launching.");
                }
                if (stored.Secret is null || stored.Secret.Contains('\0'))
                {
                    throw new McpException("A referenced secret cannot be supplied as an environment variable because it is null or contains NUL characters.");
                }
                startInfo.Environment[pair.Key] = stored.Secret;
                startInfo.ArgumentList.Add("--env");
                startInfo.ArgumentList.Add(pair.Key);
            }
            startInfo.ArgumentList.Add(image);
            var exitCode = await runWslc(startInfo, timeout.Token);
            if (exitCode != 0)
            {
                throw new McpException($"WSL container launch failed (exit code {exitCode}). Raw wslc output is withheld because it may contain secrets. Check WSL containers, the local image, ports, and whether the container name already exists.");
            }
            return new(name, "127.0.0.1", ports);
        }
        catch (Win32Exception)
        {
            throw new McpException("wslc could not be started or controlled. Install WSL 2.9.3 or newer and make wslc.exe available on PATH. Check whether the requested container exists before retrying.");
        }
        catch (IOException)
        {
            throw new McpException("wslc process communication failed. Check whether the requested container exists before retrying.");
        }
        catch (InvalidOperationException)
        {
            throw new McpException("wslc process execution failed. Check whether the requested container exists before retrying.");
        }
        catch (OperationCanceledException)
        {
            throw new McpException(cancellationToken.IsCancellationRequested
                ? "WSL container launch was cancelled. The container may still exist; check the requested container before retrying."
                : "WSL container launch exceeded five minutes. The container may still exist; check the requested container before retrying.");
        }
        finally
        {
            foreach (var variable in secretEnvironment.Keys)
            {
                startInfo.Environment.Remove(variable);
            }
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
