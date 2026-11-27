---
title: WCM-MCP
description: Introductory C# MCP servers for greetings and Windows development secrets.
---

A Windows-only C# MCP server using the included WindowsCredentialManager library.
It runs over local stdio as the Windows user who starts it. No administrator
rights, PowerShell process, HTTP listener, or separate credential database is needed.
The generic container tool launches local WSL container images with named secrets
in the child process environment, without returning their values to the agent.
Application knowledge, including SQL Server configuration, lives in the agent.

## Hello World introduction

Start with [HelloMcp](src/HelloMcp/HelloMcp.csproj), a separate stdio server with
one `hello` tool. It requires the .NET 10 SDK and the same internal package-feed
access described below, but no Windows credentials, WSL, containers, or AI model.
Unlike the credential server, this project does not require Windows.

From the repository root, publish it:

```powershell
dotnet publish .\src\HelloMcp\HelloMcp.csproj -c Release -o .\artifacts\hello
```

Walk through [Program.cs](src/HelloMcp/Program.cs) for transport and tool
registration, then [HelloTools.cs](src/HelloMcp/HelloTools.cs) for the tool name,
descriptions, parameter, return value, and validation. Blank or whitespace-only
names throw `McpException`, which the SDK reports as a tool result with
`isError: true`. The server stays running.

### Call Hello World from a terminal

Start the published server in PowerShell:

```powershell
dotnet .\artifacts\hello\HelloMcp.dll
```

The server waits for JSON-RPC on stdin; it is not a command prompt. Paste each
message below as one line and press Enter. Wait for each request's response
before proceeding. Responses go to stdout; diagnostics go to stderr and may
appear alongside them in the terminal.

Initialize the connection:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"terminal-demo","version":"1.0"}}}
```

Acknowledge initialization. This notification has no response:

```json
{"jsonrpc":"2.0","method":"notifications/initialized"}
```

Discover the tool and its input schema:

```json
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
```

Call the tool successfully:

```json
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"hello","arguments":{"name":"Ada"}}}
```

Submit a blank name and inspect the tool error:

```json
{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"hello","arguments":{"name":""}}}
```

Call again to show that a tool error does not crash the server:

```json
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"hello","arguments":{"name":"Grace"}}}
```

The successful results contain `Hello, Ada!` and `Hello, Grace!`. The invalid
call contains `A nonblank name is required.` and `isError: true` inside
`result`, rather than a top-level JSON-RPC `error`. Press Ctrl+C to stop.

### Connect Hello World from VS Code

Add this entry to your workspace's `.vscode/mcp.json`, preserving any existing
server entries:

```json
{
  "servers": {
    "hello-world": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["${workspaceFolder}\\artifacts\\hello\\HelloMcp.dll"]
    }
  }
}
```

Start the server through VS Code and enable its `hello` tool in chat. Request
"Use the hello tool to greet Ada." Use the terminal for a predictable blank-name
failure; the model may avoid submitting invalid input. The Credentials agent
does not enable this tool. Use a chat mode that allows you to select it.

The credential server uses the same registration and validation pattern, but
its tools perform Windows operations instead of returning greetings.

### Credential-server input validation

The WCM server adds `.WithToolInputValidation()` after tool registration.
[ToolInputValidationFilter.cs](src/WcmMcp/ToolInputValidationFilter.cs) uses
JsonSchema.Net to validate arguments against the matched tool's advertised
input schema before the SDK binds parameters or executes the tool. Compiled
schemas are reused per registered tool. Omitted arguments are validated as an
empty object, preserving optional parameters and their defaults.

Wrong JSON types, missing required arguments, invalid enum values, and invalid
nested inputs return `isError: true` without performing credential operations
or launching a container. Errors identify schema locations and violated keywords;
they never include supplied values, instance paths, dictionary keys, or raw
validator messages. Inspect `tools/list` for the expected types and required fields.
Unknown tools and unexpected execution failures retain the SDK's error handling.

Tool methods still enforce business rules such as nonblank names, duplicate
targets, and port ranges. Hello World stays unfiltered so you can contrast SDK
parameter-binding errors with tool validation in the introductory session.
The filter class can be explored separately in a follow-up session.

## Requirements and build

- Windows and the .NET 10 SDK.
- Access to Microsoft's internal package feed. `NuGet.Config` clears public
  sources and restores only from `https://packagefeedproxy.microsoft.io/nuget/v3/index.json`.
  Authenticate using your organization's normal feed configuration if required;
  never put feed credentials in this repository.

```powershell
dotnet build .\src\WcmMcp\WcmMcp.csproj -c Release
dotnet test .\tests\WcmMcp.Tests\WcmMcp.Tests.csproj -c Release
dotnet publish .\src\WcmMcp\WcmMcp.csproj -c Release -o .\artifacts\server
```

Server builds do not replace the checked-in PowerShell module binaries.
Tests create uniquely named generic credentials and delete them in `finally` blocks.
They also create a uniquely named domain credential, verify Windows password
visibility behavior, and delete it afterward. The suite includes a real stdio
MCP initialize/list/call integration test.

## Connect from VS Code

After publishing, add this server to your workspace's `.vscode/mcp.json` (adjust
the absolute path if needed):

```json
{
  "servers": {
    "windows-credential-manager": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["${workspaceFolder}\\artifacts\\server\\WcmMcp.dll"]
    }
  }
}
```

Use the published DLL, not `dotnet run`, so build output cannot corrupt the
stdio protocol. Diagnostics go to stderr; MCP protocol tracing is suppressed
to avoid logging tool arguments and results.
The checked-in `.mcp.json` uses the `mcpServers` format for clients that support
it, with the same server identifier. Adjust its absolute DLL path for your
checkout; it is not the same configuration format as `.vscode/mcp.json` above.
Run the server on the Windows host, not inside WSL or a Linux dev container.

## Tools

### Credentials agent

Select **Credentials** in VS Code's chat agent picker after starting the MCP
server. The workspace agent is defined in
[credentials.agent.md](.github/agents/credentials.agent.md) and is restricted to
the named-secret tools and the generic container launch tool. Use the server
identifier `windows-credential-manager` so its tool identifiers match. General
credential tools remain exposed by the server, but are not enabled for this
workshop agent. Agent tool selection is not server-side access control.

Example requests:

- "Create a new secret named TEST." (No username is required.)
- "List the secret names without reading their values."
- "Read the disposable secret TEST." (Puts plaintext in agent context.)
- "Delete the secret named TEST."
- "Start the disposable SQL Server demo using secret workshop.sql. I accept
  the SQL Server EULA. Do not read the password into chat."

The agent avoids displaying plaintext unless requested. It can delete named
secrets, but general unprefixed credential deletion is not exposed.

| Tool | Arguments | Behavior |
|---|---|---|
| `list_credentials` | None | Returns a JSON array of distinct, ordinally sorted exact credential target names visible to the current user, or `[]` if none exist. No usernames or secrets are returned. Windows failures are MCP tool errors. |
| `read_credential` | `target`, optional `kind` | Returns `target`, `kind`, `found`, `userName`, and plaintext `secret`. A missing target returns `found: false` with null username and secret. Other failures are MCP tool errors. |
| `write_credential` | `target`, `userName`, `secret`, optional `kind` | Creates or overwrites a credential. Returns `target`, `kind`, and `written: true` only after a successful Windows write; never echoes the secret. |
| `create_random_credential` | `target`, `userName`, optional `kind` | Creates a credential with a locally generated cryptographically random 32-character secret (approximately 192 bits of entropy, alphabet `A-Z`, `a-z`, `0-9`, `-`, `_`). Generation retries until uppercase, lowercase, and digits are all present, satisfying the SQL demo's character-category requirement. Rejects any existing target name, regardless of type, without reading its secret. Returns only `target`, `kind`, and `written: true`. |
| `create_secret` | `name` | Creates a named secret with the same random generation and duplicate rejection as `create_random_credential`, without requiring a username. Returns only `name` and `written: true`. |
| `list_secrets` | None | Returns distinct, ordinally sorted logical names in the `WCM-MCP:Secret:` namespace, with the prefix removed. Never reads or returns values. |
| `read_secret` | `name` | Returns `name`, `found`, and plaintext `secret`, without username or storage target. Missing names return `found: false` and a null secret. Other failures are MCP tool errors. |
| `delete_secret` | `name` | Permanently deletes only the Generic credential at the prefixed target, without reading its value. Returns `name` and `deleted: true` when removed, or `deleted: false` when missing. Other Windows failures are MCP tool errors. Marked destructive and idempotent. |
| `start_container` | `image`, `name`, optional `ports`, `environment`, `secretEnvironment` | Starts a local, already available image with `wslc.exe`. Maps logical secret names to container environment variables internally. Returns only `containerName`, `host`, and `ports`. No secret values or raw CLI output are returned. Success confirms detached launch, not application readiness. |

## Generic container delivery

Install
[WSL containers](https://learn.microsoft.com/en-us/windows/wsl/wsl-container)
(WSL 2.9.3 or newer). Confirm `wsl --version` and `wslc version`
before the workshop. Docker Desktop is not required. The tool uses the local
`wslc.exe` CLI from PATH. Only run a trusted WSL installation.

The agent supplies a reviewed image reference, a new container name, optional
TCP ports, ordinary environment values, and secret-name mappings. Environment
names must be portable identifiers and cannot overlap between mappings (including
case variants, because the Windows child environment is case-insensitive).
NUL-containing secrets cannot be delivered as environment variables. Other
application-specific requirements are the caller's responsibility.

**Approving an image approves a recipient for every mapped secret.** Images
can transmit their environment over the network. The server has no image allowlist;
agent guidance and client approvals are not server-side authorization.

Ports bind only to `127.0.0.1`. The tool does not support arbitrary commands,
entrypoints, extra flags, host mounts, privileged mode, persistent volumes, or
replacement of existing containers. It always uses `--detach --rm --pull never`.
An image must already exist locally: pre-pull it or build a reviewed Dockerfile
with `wslc build -t local-api:demo .` separately. Dockerfiles are built, not started;
never pass runtime secrets through build arguments or bake them into image layers.
Image pulls are separate so their progress is visible and a download does not
silently block a secret-delivery call.

## Local SQL Server demo

SQL configuration below is an example, not logic inside the MCP server. The
Credentials agent knows which environment variables SQL requires.
SQL Server's image requires x64 Windows for this local workflow.

1. Build, test, publish, and connect using the commands above.
2. Pre-pull the demo image in PowerShell, with download progress visible:

   ```powershell
   wslc pull mcr.microsoft.com/mssql/server:2022-latest
   ```

3. Select the **Credentials** agent and request:
   "Create a secret named workshop.sql. Do not read it back."
4. Approve the image, name, ports, and mappings below, then request the launch:
   "Start the SQL demo as wcm-mcp-sql using workshop.sql, with the README image
   and localhost port 1433. I accept the SQL Server EULA. Do not read its value."
   The agent calls `start_container` with:

   ```json
   {
     "image": "mcr.microsoft.com/mssql/server:2022-latest",
     "name": "wcm-mcp-sql",
     "ports": [{"hostPort": 1433, "containerPort": 1433}],
     "environment": {"ACCEPT_EULA": "Y", "MSSQL_PID": "Developer"},
     "secretEnvironment": {"MSSQL_SA_PASSWORD": "workshop.sql"}
   }
   ```

5. The tool runs the equivalent of the following command. The password is set
   only in the wslc child environment, not this terminal, the MCP server's
   process environment, a file, or the command arguments:

   ```powershell
   wslc run --detach --rm --pull never `
       --name wcm-mcp-sql `
       --publish 127.0.0.1:1433:1433 `
       --env ACCEPT_EULA=Y --env MSSQL_PID=Developer `
       --env MSSQL_SA_PASSWORD `
       mcr.microsoft.com/mssql/server:2022-latest
   ```

The official image already contains SQL Server; no custom Dockerfile is needed.
The `2022-latest` tag can change; a missing image causes a launch error.
Pre-pull and rehearse with the same image before the workshop. Do not treat this
tag as a reproducible production dependency.

### Readiness and cleanup

The tool returns after wslc accepts the detached launch. SQL initialization
continues afterward. From the repository root, run the readiness script with
Windows PowerShell 5.1 or PowerShell 7 (retry after a few seconds if SQL is starting):

```powershell
powershell -NoProfile -File .\scripts\Test-SqlReadiness.ps1 `
    -SecretName workshop.sql -Port 1433
```

[Test-SqlReadiness.ps1](scripts/Test-SqlReadiness.ps1) imports the included
WindowsCredentialManager module and uses `Get-WindowsCredential -Target -Required` to read
the exact `WCM-MCP:Secret:workshop.sql` credential. `-Target` does not add a prefix;
the existing `-Name` parameter still adds `ps:` for legacy module credentials.
Use the same Windows user that created the secret.
`-Required` throws if the credential is missing. Without it, the function keeps
returning `$null` for missing credentials.

The script uses the built-in .NET SQL client to connect directly to
`tcp:127.0.0.1,1433` as `sa`. Supply your published host port with `-Port` if it is
different. `SqlCredential` accepts the retrieved `SecureString`; the script
does not convert it to plaintext or put it in a connection string, command
arguments, files, or environment variables. No `wslc exec` or local `sqlcmd`
installation is needed.

This workshop example opens a connection and runs `SELECT 1` before reporting readiness.
Missing secrets produce an explicit error; connection and query failures surface
the SQL client's error. The login timeout is five seconds. On success, the command,
connection, and retrieved SecureString are disposed; connection pooling is disabled. This short
example omits failure-path cleanup; the terminal command exits on failure.
The connection is encrypted with `TrustServerCertificate=True` for the demo's
self-signed certificate. This is a local-development choice, not production
certificate guidance.

Stop and remove only the demo container:

```powershell
wslc container stop wcm-mcp-sql
```

The tool uses `--rm` and no persistent volume, so stopping the container discards
its database data. It never replaces an existing container. Port or name
conflicts are errors; inspect your environment instead of retrying blindly.
Launch has a five-minute timeout. Cancelling or timing out stops the wslc CLI,
but the container service may still create a container. Check the exact demo container:

```powershell
wslc container list --all --filter name=^/wcm-mcp-sql$
```

After stopping it, ask the agent to delete `workshop.sql`. Deleting the stored
secret alone does not stop SQL or change its administrator password.

### Delivery boundaries

The generated password stays out of MCP arguments/results and agent context
unless a separate read is requested. WSL receives it as a container environment
variable. Users with container access can retrieve it through inspection; processes
inside the container can access it, and diagnostics can accidentally expose it.
Do not inspect environment configuration or print container logs into chat.
Raw wslc stdout/stderr is discarded on both success and failure; the tool returns
the supplied container name and localhost port mappings only after a zero exit code. Failures still
report an explicit tool error.

Use disposable development secrets only. The API-container extension is not
implemented here: create a separate restricted database login for an API rather
than sharing `sa`. Changing Credential Manager does not rotate a running SQL
login. File-mounted secrets or a production vault can be considered separately
when their additional lifecycle management is justified.

## One-hour hands-on session

Before the session, verify Windows/.NET/feed access, MCP client permissions,
WSL containers on x64 Windows, free localhost port 1433, and enough memory
for SQL Server. Pre-pull the image and publish the server. Use only disposable
secrets and prepare a working reference environment.

| Time | Activity |
|---|---|
| 0-10 min | Use Hello World to explain host, MCP client/server, stdio, discovery, schemas, successful calls, and tool errors. Walk through its `Program.cs` and `HelloTools.cs`. |
| 10-20 min | Connect the server and inspect the actual tool list and one successful call. |
| 20-35 min | Create/list a dedicated secret, observe duplicate rejection, and explicitly read a disposable secret after explaining context exposure. |
| 35-55 min | Create a fresh SQL secret without reading it, launch SQL with the tool, and run the readiness script above. Contrast passing a name with passing plaintext. |
| 55-60 min | Stop the demo container, delete the workshop secrets, and recap identity, container access, and plaintext-read boundaries. |

The coding extension and API container are optional follow-ups, not prerequisites
for completing the hour.

### Named secrets

Named secrets are a convenience abstraction over Generic credentials, not Web
Credentials or a separate vault. `create_secret("TEST")` stores a Generic credential
at `WCM-MCP:Secret:TEST` with an internal username of `WCM-MCP`. Callers supply only
the logical name; all secret operations add or remove the prefix internally.
Names must be nonempty and contain no NUL characters. Creation rejects existing
targets, including case-insensitive matches. Reading never falls back to an
unprefixed target. An existing credential named `TEST` is left untouched and is
not listed by `list_secrets`.

The namespace is not proof that this server created an entry and is not a
security boundary. Other processes under the same Windows identity can access
or modify these entries. General credential tools remain unrestricted and can
also access the prefixed targets by exact name. No migration of existing entries
is performed. `delete_secret("TEST")` removes only `WCM-MCP:Secret:TEST`, never
the unprefixed `TEST` credential or a domain-password credential with the same
target. Deletion does not revoke or change a password at an external service.
Updating named secrets is not exposed as a dedicated secret tool.
`read_secret` exposes plaintext just like `read_credential`; creation and deletion
do not return the value.

Random creation, writes, and secret deletion are serialized within one server process. Windows
Credential Manager has no atomic create-only operation: a different process
writing the same target between the existence check and write can still race.
Avoid concurrent writers to the same target across server instances or other apps.
Random creation does not change an external service's password; it only stores
a new local credential.

`kind` is `Generic` (default) or `DomainPassword`. Targets are exact names:
the server does not add the PowerShell module's `ps:` prefix. For example:

```json
{"target":"ps:my-service","userName":"service-user","secret":"example-only"}
```

Generic credentials persist for the current user on this computer. Domain
passwords use enterprise persistence (roaming depends on Windows/profile policy)
and must satisfy Windows' domain credential rules. Windows often does not expose
domain-password blobs; reads then return an explicit error, not a misleading
empty password. Listing can include names of other credential types, but reading
or writing binary, certificate, and other credential types is not supported.
Enumeration uses Windows `CredEnumerateW`; only target-name pointers are copied
into managed memory, never usernames or secret blobs. Names are returned as
stored, without the display wrappers added by `cmdkey /list`.
Text secrets may be empty and are limited to 2560 UTF-16 bytes (1280 code units).
Usernames must be nonempty; targets and usernames cannot contain NUL characters.

## Secret-handling implications

**Only connect trusted agents and approve credential operations deliberately.**
The server can read or overwrite credentials accessible to its Windows identity;
there is no target allowlist or additional authorization layer. Listing exposes
credential names, which can themselves be sensitive. Deletion is limited to
Generic credentials in the managed-secret namespace. `delete_secret` and
`write_credential` are marked destructive because
existing credentials can be overwritten; `create_random_credential` is marked
non-destructive and non-idempotent. MCP annotations are advisory, not
an access-control mechanism.

Reading returns plaintext to the agent. Writing a supplied secret also passes
plaintext through the MCP client. Random creation generates the secret locally
and does not send it to the client or agent. Secrets supplied or read may enter
model context, client traces, or conversation
history, and may be sent to the client's configured model service. Ensure your
organization permits that use. The server does not log secrets, but plaintext
managed strings and protocol buffers cannot be reliably erased from .NET memory.
Native write buffers are zeroed before being freed. Do not run elevated or expose
the stdio process through a network bridge.
