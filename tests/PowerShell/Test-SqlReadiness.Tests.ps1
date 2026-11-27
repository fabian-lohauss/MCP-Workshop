BeforeAll {
    $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    $readinessScript = Join-Path $repoRoot 'scripts\Test-SqlReadiness.ps1'
    Import-Module (Join-Path $repoRoot 'PowerShell\Modules\WindowsCredentialManager\WindowsCredentialManager.psd1') -ErrorAction Stop
}

Describe 'Exact credential targets' {
    BeforeAll {
        Add-Type @'
using System.Runtime.InteropServices;
namespace WcmPowerShellTests;
public static class CredentialCleanup
{
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CredDeleteW(string target, int type, int flags);
}
'@
    }

    It 'reads MCP targets exactly while preserving the legacy ps prefix' {
        $target = 'WCM-MCP:Secret:Pester-' + [guid]::NewGuid().ToString('N')
        $legacyTarget = 'ps:' + $target
        $exactPassword = ConvertTo-SecureString 'disposable-exact-value' -AsPlainText -Force
        $legacyPassword = ConvertTo-SecureString 'disposable-legacy-value' -AsPlainText -Force
        $exact = $null
        $legacy = $null
        try {
            [WindowsCredentialManager]::WriteCredential($target, [pscredential]::new('test', $exactPassword)) | Should -BeTrue
            [WindowsCredentialManager]::WriteCredential($legacyTarget, [pscredential]::new('test', $legacyPassword)) | Should -BeTrue
            $exact = Get-WindowsCredential -Target $target -Required
            $legacy = Get-WindowsCredential -Name $target -Required
            $exact.GetNetworkCredential().Password | Should -Be 'disposable-exact-value'
            $legacy.GetNetworkCredential().Password | Should -Be 'disposable-legacy-value'

            [WcmPowerShellTests.CredentialCleanup]::CredDeleteW($target, 1, 0) | Should -BeTrue
            Get-WindowsCredential -Target $target | Should -BeNullOrEmpty
            { Get-WindowsCredential -Target $target -Required } |
                Should -Throw "*Credential '$target' was not found*"
        }
        finally {
            [void][WcmPowerShellTests.CredentialCleanup]::CredDeleteW($target, 1, 0)
            [void][WcmPowerShellTests.CredentialCleanup]::CredDeleteW($legacyTarget, 1, 0)
            if ($null -ne $exact) { $exact.Password.Dispose() }
            if ($null -ne $legacy) { $legacy.Password.Dispose() }
            $exactPassword.Dispose()
            $legacyPassword.Dispose()
        }
    }

    It 'requires missing legacy credentials only when requested' {
        $name = 'Pester-' + [guid]::NewGuid().ToString('N')
        Get-WindowsCredential -Name $name | Should -BeNullOrEmpty
        { Get-WindowsCredential -Name $name -Required } |
            Should -Throw "*Credential 'ps:$name' was not found*"
    }
}

Describe 'Direct SQL readiness' {
    BeforeEach {
        Mock Import-Module {}
        Mock Get-WindowsCredential {
            $password = ConvertTo-SecureString 'disposable-readiness-password' -AsPlainText -Force
            $password.MakeReadOnly()
            [pscredential]::new('test', $password)
        }
        $fakeCommand = [pscustomobject]@{ CommandText = ''; Executed = $false; Disposed = $false }
        $fakeCommand | Add-Member ScriptMethod ExecuteScalar { $this.Executed = $true; return 1 }
        $fakeCommand | Add-Member ScriptMethod Dispose { $this.Disposed = $true }
        $fakeConnection = [pscustomobject]@{
            Arguments = $null; Opened = $false; Disposed = $false
        }
        $fakeConnection | Add-Member ScriptMethod CreateCommand { $fakeCommand }
        $fakeConnection | Add-Member ScriptMethod Open { $this.Opened = $true }
        $fakeConnection | Add-Member ScriptMethod Dispose { $this.Disposed = $true }
        Mock New-Object {
            $fakeConnection.Arguments = $ArgumentList
            $fakeConnection
        } -ParameterFilter { $TypeName -eq 'System.Data.SqlClient.SqlConnection' }
    }

    It 'connects to the published localhost port using a secure SQL credential' {
        $output = & $readinessScript -SecretName 'readiness.test' -Port 15433
        $output | Should -BeExactly 'SQL Server is ready.'
        $settings = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($fakeConnection.Arguments[0])
        $settings['Data Source'] | Should -BeExactly 'tcp:127.0.0.1,15433'
        $settings['Password'] | Should -BeNullOrEmpty
        $settings['Encrypt'] | Should -BeTrue
        $settings['TrustServerCertificate'] | Should -BeTrue
        $settings['Connect Timeout'] | Should -Be 5
        $settings['Pooling'] | Should -BeFalse
        $fakeConnection.Arguments[1].UserId | Should -BeExactly 'sa'
        $fakeConnection.Opened | Should -BeTrue
        $fakeCommand.CommandText | Should -BeExactly 'SELECT 1'
        $fakeCommand.Executed | Should -BeTrue
        $fakeCommand.Disposed | Should -BeTrue
        $fakeConnection.Disposed | Should -BeTrue
        Should -Invoke Get-WindowsCredential -Times 1 -Exactly -ParameterFilter {
            $Target -eq 'WCM-MCP:Secret:readiness.test' -and $Required -and -not $AsPlainText
        }
    }

    It 'surfaces connection failures' {
        $fakeConnection | Add-Member ScriptMethod Open { throw 'Connection failed.' } -Force
        { & $readinessScript } | Should -Throw '*Connection failed.*'
    }

    It 'does not report readiness when the query fails' {
        $fakeCommand | Add-Member ScriptMethod ExecuteScalar { throw 'Query failed.' } -Force
        { & $readinessScript } | Should -Throw '*Query failed.*'
    }

    It 'does not create a connection when the named secret is missing' {
        Mock Get-WindowsCredential {
            throw "Credential '$Target' was not found in Windows Credential Manager."
        } -ParameterFilter { $Required }
        { & $readinessScript } | Should -Throw '*was not found in Windows Credential Manager*'
        Should -Invoke New-Object -Times 0 -Exactly -ParameterFilter { $TypeName -eq 'System.Data.SqlClient.SqlConnection' }
    }
}

Describe 'SQL connection failures' {
    BeforeEach {
        Mock Import-Module {}
        Mock Get-WindowsCredential {
            $password = ConvertTo-SecureString 'disposable-readiness-password' -AsPlainText -Force
            $password.MakeReadOnly()
            [pscredential]::new('test', $password)
        }
    }

    It 'reports a real refused connection without exposing the password' {
        $socket = [System.Net.Sockets.Socket]::new(
            [System.Net.Sockets.AddressFamily]::InterNetwork,
            [System.Net.Sockets.SocketType]::Stream,
            [System.Net.Sockets.ProtocolType]::Tcp)
        try {
            $socket.Bind([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, 0))
            $message = $null
            try {
                & $readinessScript -Port $socket.LocalEndPoint.Port
            }
            catch {
                $message = $_.Exception.Message
            }
            $message | Should -Not -BeNullOrEmpty
            $message | Should -Not -BeLike '*disposable-readiness-password*'
        }
        finally {
            $socket.Dispose()
        }
    }
}
