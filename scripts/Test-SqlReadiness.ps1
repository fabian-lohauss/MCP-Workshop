param (
    [string]$SecretName = 'workshop.sql',
    [int]$Port = 1433
)

$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\..\PowerShell\Modules\WindowsCredentialManager\WindowsCredentialManager.psd1"

# Retrieve the SQL Server credentials from the Windows Credential Manager
$credential = Get-WindowsCredential -Target "WCM-MCP:Secret:$SecretName" -Required

# Build the SQL connection string and create the SQL connection object
$connectionString = "Data Source=tcp:127.0.0.1,$Port;Initial Catalog=master;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5;Pooling=False"
$sqlCredential = [System.Data.SqlClient.SqlCredential]::new('sa', $credential.Password)
$connection = New-Object System.Data.SqlClient.SqlConnection -ArgumentList $connectionString, $sqlCredential

# Test SQL Server readiness by executing a simple query
$connection.Open()
$command = $connection.CreateCommand()
$command.CommandText = 'SELECT 1'
[void]$command.ExecuteScalar()
$connection.Close()
Write-Output 'SQL Server is ready.'

# Clean up resources
$command.Dispose()
$connection.Dispose()
$credential.Password.Dispose()
