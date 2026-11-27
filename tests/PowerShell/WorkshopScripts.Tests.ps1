BeforeAll {
    $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    $prerequisitesScript = Join-Path $repoRoot 'scripts\Test-WorkshopPrerequisites.ps1'
    $cleanupScript = Join-Path $repoRoot 'scripts\Remove-WorkshopDemo.ps1'
    Import-Module (Join-Path $repoRoot 'PowerShell\Modules\WindowsCredentialManager\WindowsCredentialManager.psd1') -ErrorAction Stop
    function dotnet { param ([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments) }
    function wsl { param ([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments) }
    function wslc { param ([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments) }
}

Describe 'Cleanup with an incompatible loaded assembly' {
    It 'reports the module conflict before any container operation' {
        $code = @'
Add-Type 'public static class WindowsCredentialManager { public static void ReadCredential() {} }'
function Import-Module {}
function wslc { throw 'Container operations must not run.' }
try {
    & '__SCRIPT__' -Confirm:$false
    throw 'Cleanup unexpectedly succeeded.'
}
catch {
    if ($_.Exception.Message -notlike '*lacks the cleanup APIs*No container or secret was changed*') { throw }
    Write-Output $_.Exception.Message
}
'@
        $code = $code.Replace('__SCRIPT__', $cleanupScript.Replace("'", "''"))
        $shell = (Get-Process -Id $PID).Path
        $output = & $shell -NoProfile -NonInteractive -Command $code
        $LASTEXITCODE | Should -Be 0
        $output | Should -BeLike '*powershell -NoProfile -File*'
    }
}

Describe 'Workshop prerequisites' {
    BeforeEach {
        $sdkVersion = '10.0.404'
        $wslVersion = '3.0.5'
        $imagePresent = $true
        $containerPresent = $false
        $cliExitCode = 0
        Mock dotnet { $global:LASTEXITCODE = 0; $sdkVersion }
        Mock wsl { $global:LASTEXITCODE = 0; "WSL version: $wslVersion.0" }
        Mock wslc {
            $global:LASTEXITCODE = $cliExitCode
            if ($Arguments[0] -eq 'version') { return 'wslc 3.0.5.0' }
            if ($Arguments[0] -eq 'image' -and $imagePresent) { return '0123456789ab' }
            if ($Arguments[0] -eq 'container' -and $containerPresent) { return '0123456789ab' }
        }
        Mock Get-NetTCPConnection {}
    }

    It 'checks custom settings without issuing mutating commands' {
        $output = & $prerequisitesScript -ContainerName 'demo.test' -Port 15433
        $output[-1] | Should -BeLike 'Workshop prerequisites passed*'
        Should -Invoke wslc -Times 1 -Exactly -ParameterFilter {
            $Arguments[0] -eq 'container' -and $Arguments[-1] -eq 'name=^/demo\.test$'
        }
        Should -Invoke wslc -Times 0 -Exactly -ParameterFilter {
            $Arguments[0] -notin @('version', 'image', 'container')
        }
    }

    It 'rejects an unsupported selected SDK' {
        $sdkVersion = '9.0.100'
        { & $prerequisitesScript } | Should -Throw '* .NET 10 SDK*'
    }

    It 'rejects old WSL versions' {
        $wslVersion = '2.9.2'
        { & $prerequisitesScript } | Should -Throw '*2.9.3 or newer*'
    }

    It 'reports a missing image without pulling it' {
        $imagePresent = $false
        { & $prerequisitesScript } | Should -Throw '*not available locally*'
        Should -Invoke wslc -Times 0 -Exactly -ParameterFilter { $Arguments[0] -eq 'pull' }
    }

    It 'surfaces container-service failures' {
        $cliExitCode = 7
        { & $prerequisitesScript } | Should -Throw '*exit code 7*'
    }

    It 'rejects an existing exact container name' {
        $containerPresent = $true
        { & $prerequisitesScript } | Should -Throw '*already exists*'
    }

    It 'rejects an occupied host port' {
        Mock Get-NetTCPConnection { [pscustomobject]@{ LocalPort = 15433 } }
        { & $prerequisitesScript -Port 15433 } | Should -Throw '*15433 is already in use*'
    }
}

Describe 'Workshop cleanup' {
    BeforeAll {
        if (-not [WindowsCredentialManager].GetMethod('DeleteCredential') -or -not [WindowsCredentialManager].GetMethod('ListCredentialNames')) {
            throw 'Build the WindowsCredentialManager project before running cleanup tests.'
        }
    }

    BeforeEach {
        $secretName = 'Pester-cleanup-' + [guid]::NewGuid().ToString('N')
        $target = 'WCM-MCP:Secret:' + $secretName
        $password = ConvertTo-SecureString 'disposable-cleanup-value' -AsPlainText -Force
        [void][WindowsCredentialManager]::WriteCredential($target, [pscredential]::new('test', $password))
        [void][WindowsCredentialManager]::WriteCredential($secretName, [pscredential]::new('test', $password))
        $containerState = @{ Present = $true }
        $stopExitCode = 0
        $autoRemove = $true
        Mock wslc {
            $global:LASTEXITCODE = 0
            if ($Arguments[1] -eq 'stop') {
                $global:LASTEXITCODE = $stopExitCode
                if ($stopExitCode -eq 0 -and $autoRemove) { $containerState.Present = $false }
            }
            elseif ($containerState.Present) { '0123456789ab' }
        }
    }

    AfterEach {
        [void][WindowsCredentialManager]::DeleteCredential($target)
        [void][WindowsCredentialManager]::DeleteCredential($secretName)
        $password.Dispose()
    }

    It 'makes WhatIf a no-op, including credential deletion' {
        & $cleanupScript -ContainerName 'demo.test' -SecretName $secretName -WhatIf
        [WindowsCredentialManager]::ListCredentialNames() | Should -Contain $target
        Should -Invoke wslc -Times 0 -Exactly
    }

    It 'previews the workshop defaults without requesting parameter values' {
        { & $cleanupScript -WhatIf } | Should -Not -Throw
        Should -Invoke wslc -Times 0 -Exactly
        [WindowsCredentialManager]::ListCredentialNames() | Should -Contain $target
    }

    It 'stops the exact discovered ID before deleting only the prefixed secret' {
        $output = & $cleanupScript -ContainerName 'demo.test' -SecretName $secretName -Confirm:$false
        $output[-1] | Should -BeLike '*was deleted*'
        [WindowsCredentialManager]::ListCredentialNames() | Should -Not -Contain $target
        [WindowsCredentialManager]::ListCredentialNames() | Should -Contain $secretName
        Should -Invoke wslc -Times 1 -Exactly -ParameterFilter {
            $Arguments[1] -eq 'stop' -and $Arguments[2] -eq '0123456789ab'
        }
        Should -Invoke wslc -Times 2 -Exactly -ParameterFilter {
            $Arguments[1] -eq 'list' -and $Arguments[-1] -eq 'name=^/demo\.test$'
        }
    }

    It 'keeps the secret when container stop fails' {
        $stopExitCode = 7
        { & $cleanupScript -ContainerName 'demo.test' -SecretName $secretName -Confirm:$false } |
            Should -Throw '*secret was not deleted*'
        [WindowsCredentialManager]::ListCredentialNames() | Should -Contain $target
    }

    It 'keeps the secret when the container is not auto-removed' {
        $autoRemove = $false
        { & $cleanupScript -ContainerName 'demo.test' -SecretName $secretName -Confirm:$false } |
            Should -Throw '*still exists*'
        [WindowsCredentialManager]::ListCredentialNames() | Should -Contain $target
    }

    It 'reports missing resources without failing' {
        $containerState.Present = $false
        [void][WindowsCredentialManager]::DeleteCredential($target)
        $output = & $cleanupScript -ContainerName 'demo.test' -SecretName $secretName -Confirm:$false
        $output[-1] | Should -BeLike '*already absent*'
        Should -Invoke wslc -Times 0 -Exactly -ParameterFilter { $Arguments[1] -eq 'stop' }
    }
}
