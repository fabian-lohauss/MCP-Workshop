#requires -Version 5.1

[CmdletBinding()]
param (
    [ValidateNotNullOrEmpty()]
    [string]$SecretName = 'workshop.sql',
    [ValidateRange(1, 65535)]
    [int]$Port = 1433
)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'This readiness check requires Windows.'
}

Add-Type -AssemblyName System.Data
$modulePath = Join-Path $PSScriptRoot '..\PowerShell\Modules\WindowsCredentialManager\WindowsCredentialManager.psd1'
Import-Module $modulePath -ErrorAction Stop
$credential = Get-WindowsCredential -Target "WCM-MCP:Secret:$SecretName" -ErrorAction Stop
if ($null -eq $credential) {
    throw 'The named SQL secret was not found in Windows Credential Manager.'
}

$connection = $null
$command = $null
try {
    $settings = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
    $settings['Data Source'] = "tcp:127.0.0.1,$Port"
    $settings['Initial Catalog'] = 'master'
    $settings['Encrypt'] = $true
    $settings['TrustServerCertificate'] = $true
    $settings['Connect Timeout'] = 5
    $settings['Pooling'] = $false

    $sqlCredential = [System.Data.SqlClient.SqlCredential]::new('sa', $credential.Password)
    $connection = New-Object System.Data.SqlClient.SqlConnection -ArgumentList $settings.ConnectionString, $sqlCredential
    $connection.Open()
    $command = $connection.CreateCommand()
    $command.CommandText = 'SELECT 1'
    $command.CommandTimeout = 5
    if ($command.ExecuteScalar() -ne 1) {
        throw 'SQL readiness query did not return the expected result.'
    }

    Write-Output 'SQL Server is ready.'
}
catch [System.Data.SqlClient.SqlException] {
    throw "SQL readiness check failed (SQL error $($_.Exception.Number)). Check the localhost port and stored secret; retry if SQL is still starting."
}
finally {
    if ($null -ne $command) {
        $command.Dispose()
    }
    if ($null -ne $connection) {
        $connection.Dispose()
    }
    $credential.Password.Dispose()
}
