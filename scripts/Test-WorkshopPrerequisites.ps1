[CmdletBinding()]
param (
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9._:/@-]*$')]
    [string]$Image = 'mcr.microsoft.com/mssql/server:2022-latest',
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_.-]*$')]
    [string]$ContainerName = 'wcm-mcp-sql',
    [ValidateRange(1, 65535)]
    [int]$Port = 1433
)

$ErrorActionPreference = 'Stop'

if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'The SQL workshop requires Windows.' }
$architecture = $env:PROCESSOR_ARCHITEW6432
if (-not $architecture) { $architecture = $env:PROCESSOR_ARCHITECTURE }
if ($architecture -ne 'AMD64') { throw 'The SQL Server image requires x64 Windows.' }
Write-Output 'PASS: x64 Windows.'

Push-Location "$PSScriptRoot\.."
try {
    $sdkVersion = dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdkVersion -notmatch '^10\.') { throw 'Install/select the .NET 10 SDK for this repository.' }
    Write-Output "PASS: .NET SDK $sdkVersion."
}
finally {
    Pop-Location
}

$wslVersion = ((wsl --version) -join "`n").Replace([string][char]0, '')
if ($LASTEXITCODE -ne 0 -or $wslVersion -notmatch '(\d+\.\d+\.\d+)') { throw 'Could not determine the WSL version.' }
if ([version]$Matches[1] -lt [version]'2.9.3') { throw 'WSL 2.9.3 or newer is required.' }
Write-Output "PASS: WSL $($Matches[1])."

$wslcVersion = wslc version
if ($LASTEXITCODE -ne 0) { throw "wslc version failed with exit code $LASTEXITCODE." }
if ($wslcVersion -notmatch '(\d+\.\d+\.\d+)') { throw 'Could not determine the wslc version.' }
if ([version]$Matches[1] -lt [version]'2.9.3') { throw 'wslc 2.9.3 or newer is required.' }
Write-Output "PASS: wslc $($Matches[1])."

$imageIds = @(wslc image list --quiet --filter "reference=$Image")
if ($LASTEXITCODE -ne 0) { throw "wslc image list failed with exit code $LASTEXITCODE." }
if ($imageIds.Count -eq 0) { throw "Image '$Image' is not available locally. Pull the reviewed image with: wslc pull $Image" }
Write-Output "PASS: image '$Image' is available locally."

$containerFilter = 'name=^/' + [regex]::Escape($ContainerName) + '$'
$containerIds = @(wslc container list --all --quiet --filter $containerFilter)
if ($LASTEXITCODE -ne 0) { throw "wslc container list failed with exit code $LASTEXITCODE." }
if ($containerIds.Count -gt 0) { throw "Container '$ContainerName' already exists. Choose another name or explicitly clean up your disposable demo." }
Write-Output "PASS: container name '$ContainerName' is available."

$listeners = @(Get-NetTCPConnection -State Listen -ErrorAction Stop | Where-Object LocalPort -eq $Port)
if ($listeners.Count -gt 0) { throw "TCP port $Port is already in use. Choose another host port; no existing listener was stopped." }
Write-Output "PASS: TCP port $Port has no listener."
Write-Output 'Workshop prerequisites passed. No images were pulled, containers started, or credentials accessed.'
