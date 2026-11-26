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
            $exact = Get-WindowsCredential -Target $target
            $legacy = Get-WindowsCredential -Name $target
            $exact.GetNetworkCredential().Password | Should -Be 'disposable-exact-value'
            $legacy.GetNetworkCredential().Password | Should -Be 'disposable-legacy-value'

            [WcmPowerShellTests.CredentialCleanup]::CredDeleteW($target, 1, 0) | Should -BeTrue
            Get-WindowsCredential -Target $target | Should -BeNullOrEmpty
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
}

Describe 'Direct SQL readiness' {
    BeforeEach {
        Mock Import-Module {}
        Mock Get-WindowsCredential {
            $password = ConvertTo-SecureString 'disposable-readiness-password' -AsPlainText -Force
            $password.MakeReadOnly()
            [pscredential]::new('test', $password)
        }
        $fakeCommand = [pscustomobject]@{ CommandText = ''; CommandTimeout = 0; Result = 1; Disposed = $false }
        $fakeCommand | Add-Member ScriptMethod ExecuteScalar { $this.Result }
        $fakeCommand | Add-Member ScriptMethod Dispose { $this.Disposed = $true }
        $fakeConnection = [pscustomobject]@{
            Arguments = $null; Command = $fakeCommand; Opened = $false; Disposed = $false
        }
        $fakeConnection | Add-Member ScriptMethod Open { $this.Opened = $true }
        $fakeConnection | Add-Member ScriptMethod CreateCommand { $this.Command }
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
        $fakeCommand.CommandTimeout | Should -Be 5
        $fakeCommand.Disposed | Should -BeTrue
        $fakeConnection.Disposed | Should -BeTrue
        Should -Invoke Get-WindowsCredential -Times 1 -Exactly -ParameterFilter {
            $Target -eq 'WCM-MCP:Secret:readiness.test' -and -not $AsPlainText
        }
    }

    It 'does not report readiness for an unexpected query result' {
        $fakeCommand.Result = 0
        { & $readinessScript } | Should -Throw '*query did not return the expected result*'
        $fakeCommand.Disposed | Should -BeTrue
        $fakeConnection.Disposed | Should -BeTrue
    }

    It 'does not create a connection when the named secret is missing' {
        Mock Get-WindowsCredential { $null }
        { & $readinessScript } | Should -Throw '*named SQL secret was not found*'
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

    It 'reports a real refused connection without exposing raw SQL errors or passwords' {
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
            $message | Should -Match '^SQL readiness check failed \(SQL error -?\d+\)'
            $message | Should -Not -BeLike '*disposable-readiness-password*'
        }
        finally {
            $socket.Dispose()
        }
    }
}
