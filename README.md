# WCM-MCP

A Windows-only C# MCP server using the included WindowsCredentialManager library.
It runs over local stdio as the Windows user who starts it. No administrator
rights, PowerShell process, HTTP listener, or separate credential database is needed.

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
    "windows-credentials": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["C:\\Repos\\Microsoft\\WCM-MCP\\artifacts\\server\\WcmMcp.dll"]
    }
  }
}
```

Use the published DLL, not `dotnet run`, so build output cannot corrupt the
stdio protocol. Diagnostics go to stderr; MCP protocol tracing is suppressed
to avoid logging tool arguments and results.

## Tools

### Credentials agent

Select **Credentials** in VS Code's chat agent picker after starting the MCP
server. The workspace agent is defined in
[credentials.agent.md](.github/agents/credentials.agent.md) and is restricted to
the server's credential and named-secret tools. Its tool identifiers expect the MCP server to be
named `windows-credential-manager`; if your configuration uses
`windows-credentials` as in the example above, either rename that configuration
entry or change the agent's tool prefixes to match.

Example requests:

- "List the credential names without reading any secrets."
- "Create a new secret named TEST." (No username is required.)
- "List the secret names without reading their values."
- "Delete the secret named TEST."
- "Create a new Generic credential my-service with username service-user and a
  random secret. Do not display the secret."
- "Create Generic credential WCM-MCP.InteractiveTest with username test-user and
  secret dummy-password-123. Overwriting that target is authorized."
- "Verify that WCM-MCP.InteractiveTest contains dummy-password-123 without
  displaying the stored secret."
- "Read WCM-MCP.InteractiveTest and show its username and secret."

The agent avoids displaying plaintext unless requested. It can delete named
secrets, but general unprefixed credential deletion is not exposed.

| Tool | Arguments | Behavior |
|---|---|---|
| `list_credentials` | None | Returns a JSON array of distinct, ordinally sorted exact credential target names visible to the current user, or `[]` if none exist. No usernames or secrets are returned. Windows failures are MCP tool errors. |
| `read_credential` | `target`, optional `kind` | Returns `target`, `kind`, `found`, `userName`, and plaintext `secret`. A missing target returns `found: false` with null username and secret. Other failures are MCP tool errors. |
| `write_credential` | `target`, `userName`, `secret`, optional `kind` | Creates or overwrites a credential. Returns `target`, `kind`, and `written: true` only after a successful Windows write; never echoes the secret. |
| `create_random_credential` | `target`, `userName`, optional `kind` | Creates a credential with a locally generated cryptographically random 32-character secret (192 bits of entropy, alphabet `A-Z`, `a-z`, `0-9`, `-`, `_`). Rejects any existing target name, regardless of type, without reading its secret. Returns only `target`, `kind`, and `written: true`. |
| `create_secret` | `name` | Creates a named secret with the same random generation and duplicate rejection as `create_random_credential`, without requiring a username. Returns only `name` and `written: true`. |
| `list_secrets` | None | Returns distinct, ordinally sorted logical names in the `WCM-MCP:Secret:` namespace, with the prefix removed. Never reads or returns values. |
| `read_secret` | `name` | Returns `name`, `found`, and plaintext `secret`, without username or storage target. Missing names return `found: false` and a null secret. Other failures are MCP tool errors. |
| `delete_secret` | `name` | Permanently deletes only the Generic credential at the prefixed target, without reading its value. Returns `name` and `deleted: true` when removed, or `deleted: false` when missing. Other Windows failures are MCP tool errors. Marked destructive and idempotent. |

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
