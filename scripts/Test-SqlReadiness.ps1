param (
    [string]$SecretName = 'workshop.sql',
    [int]$Port = 1433
)

$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\..\PowerShell\Modules\WindowsCredentialManager\WindowsCredentialManager.psd1"

$credential = Get-WindowsCredential -Target "WCM-MCP:Secret:$SecretName" -Required

$connectionString = "Data Source=tcp:127.0.0.1,$Port;Initial Catalog=master;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5;Pooling=False"

# SqlCredential uses the WCM password as a SecureString without converting it to plaintext.
$sqlCredential = [System.Data.SqlClient.SqlCredential]::new('sa', $credential.Password)
$connection = New-Object System.Data.SqlClient.SqlConnection -ArgumentList $connectionString, $sqlCredential

$connection.Open()
$command = $connection.CreateCommand()
$command.CommandText = 'SELECT 1'
[void]$command.ExecuteScalar()
$connection.Close()
Write-Output 'SQL Server is ready.'

$command.Dispose()
$connection.Dispose()
$credential.Password.Dispose()
