# WindowsCredentialManager.psm1

$script:AssemblyName = 'WindowsCredentialManager'
$script:DesktopDll = Join-Path $PSScriptRoot 'lib\Desktop\WindowsCredentialManager.dll'
$script:CoreClrDll = Join-Path $PSScriptRoot 'lib\CoreCLR\WindowsCredentialManager.dll'

function Resolve-WCMAssemblyPath {
    Write-Verbose "[$($MyInvocation.MyCommand.Name)] PSEdition = $PSEdition, PSVersion = $($PSVersionTable.PSVersion)"

    if ($PSEdition -eq 'Desktop') {
        Write-Verbose "Checking Desktop DLL path: $script:DesktopDll"
        if (Test-Path $script:DesktopDll) {
            Write-Verbose "Found Desktop DLL."
            return $script:DesktopDll
        }
        else {
            Write-Verbose "Desktop DLL not found at expected path."
        }
    }
    else {
        Write-Verbose "Checking CoreCLR DLL path: $script:CoreClrDll"
        if (Test-Path $script:CoreClrDll) {
            Write-Verbose "Found CoreCLR DLL."
            return $script:CoreClrDll
        }
        else {
            Write-Verbose "CoreCLR DLL not found at expected path."
        }
    }

    # Fallbacks
    $candidates = @(
        $script:DesktopDll,
        $script:CoreClrDll,
        (Join-Path $PSScriptRoot 'WindowsCredentialManager.dll')
    ) | Where-Object { Test-Path $_ }

    if ($candidates.Count -gt 0) {
        Write-Verbose "Fallback candidate(s) found: $($candidates -join ', ')"
        return $candidates[0]
    }

    $expected = if ($PSEdition -eq 'Desktop') { $script:DesktopDll } else { $script:CoreClrDll }
    Write-Verbose "No DLL found. Expected at: $expected"
    throw "WindowsCredentialManager assembly not found. Expected at: '$expected'."
}

# Only load the assembly if not already present
$alreadyLoaded = [AppDomain]::CurrentDomain.GetAssemblies() |
Where-Object { $_.GetName().Name -eq $script:AssemblyName } |
Select-Object -First 1

if ($alreadyLoaded) {
    Write-Verbose "Assembly '$script:AssemblyName' already loaded from $($alreadyLoaded.Location)"
}
else {
    $assemblyPath = Resolve-WCMAssemblyPath
    Write-Verbose "Loading assembly from: $assemblyPath"
    try {
        Add-Type -Path $assemblyPath -ErrorAction Stop
        Write-Verbose "Successfully loaded assembly '$script:AssemblyName'."
    }
    catch [System.Reflection.ReflectionTypeLoadException] {
        Write-Error "Failed to load '$script:AssemblyName' from '$assemblyPath'."
        Write-Error "Message: $($_.Exception.Message)"
        if ($_.Exception.LoaderExceptions) {
            Write-Error "LoaderExceptions:"
            foreach ($le in $_.Exception.LoaderExceptions) {
                Write-Error " - $($le.Message)"
            }
        }
        throw
    }
    catch {
        Write-Error "Failed to load '$script:AssemblyName' from '$assemblyPath'. Error: $($_.Exception.Message)"
        throw
    }
}

function Get-WindowsCredential {
    [CmdletBinding(DefaultParameterSetName = 'Name')]
    param (
        [Parameter(Position = 0, Mandatory = $true, ParameterSetName = 'Name')]
        [string]$Name,
        [Parameter(Mandatory = $true, ParameterSetName = 'Target')]
        [ValidateNotNullOrEmpty()]
        [string]$Target,
        [switch]$AsPlainText,
        [switch]$Required
    )
    $credentialTarget = if ($PSCmdlet.ParameterSetName -eq 'Target') {
        $Target
    }
    elseif ($Name.StartsWith('ps:')) {
        $Name
    }
    else {
        'ps:' + $Name
    }

    Write-Verbose "Invoking ReadCredential for '$credentialTarget'"
    $secureCredential = [WindowsCredentialManager]::ReadCredential($credentialTarget)

    if ($null -eq $secureCredential) {
        if ($Required) {
            throw "Credential '$credentialTarget' was not found in Windows Credential Manager."
        }
        Write-Verbose "No secret found for '$credentialTarget'"
        return $null
    }

    Write-Verbose "Retrieved secret for '$credentialTarget'"

    if ($AsPlainText) {
        Write-Verbose "Returning plain text password for '$credentialTarget'"
        return $secureCredential.GetNetworkCredential().Password
    }

    return $secureCredential
}

function Get-WindowsDomainCredential {
    [CmdletBinding()]
    param (
        [Parameter(Position = 0, Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [string]$Target
    )

    Write-Verbose "Invoking GetDomainPasswordCredential for '$Target'"
    $credentialInfo = [WindowsCredentialManager]::GetDomainPasswordCredential($Target)

    if ($null -eq $credentialInfo) {
        Write-Verbose "No domain-password credential found for '$Target'"
        return $null
    }

    Write-Verbose "Retrieved domain-password credential for '$Target'"
    return $credentialInfo
}

function Test-WindowsDomainCredential {
    [CmdletBinding()]
    param (
        [Parameter(Position = 0, Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [string]$Target
    )

    return $null -ne (Get-WindowsDomainCredential -Target $Target)
}

function Set-WindowsCredential {
    param (
        [Parameter(Position = 0, Mandatory = $true)]
        [string]$Name,
        [Parameter(Position = 1, Mandatory = $true)]
        [pscredential]$Credential
    )

    if (-not $Name.StartsWith('ps:')) { $Name = 'ps:' + $Name }

    Write-Verbose "Invoking WriteCredential for '$Name'"
    [WindowsCredentialManager]::WriteCredential($Name, $Credential)
}

function Set-WindowsDomainCredential {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param (
        [Parameter(Position = 0, Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [string]$Target,
        [Parameter(Position = 1, Mandatory = $true)]
        [ValidateNotNull()]
        [pscredential]$Credential
    )

    if ($PSCmdlet.ShouldProcess($Target, 'Write domain-password credential')) {
        Write-Verbose "Invoking WriteDomainPasswordCredential for '$Target'"
        [WindowsCredentialManager]::WriteDomainPasswordCredential($Target, $Credential)
    }
}

function Remove-WindowsDomainCredential {
    [CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Low')]
    param (
        [Parameter(Position = 0, Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [string]$Target
    )

    if ($PSCmdlet.ShouldProcess($Target, 'Delete domain-password credential')) {
        Write-Verbose "Invoking DeleteDomainPasswordCredential for '$Target'"
        [void][WindowsCredentialManager]::DeleteDomainPasswordCredential($Target)
    }
}

Export-ModuleMember -Function Get-WindowsCredential, Get-WindowsDomainCredential, Test-WindowsDomainCredential, Set-WindowsCredential, Set-WindowsDomainCredential, Remove-WindowsDomainCredential
