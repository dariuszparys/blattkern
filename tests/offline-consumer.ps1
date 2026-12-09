param([string]$Executable)

$ErrorActionPreference = 'Stop'
$ruleName = "Blattkern-offline-$([Guid]::NewGuid())"
$rule = $null
$restoreProfiles = @()
try {
    $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore)
    $disabled = @($profiles | Where-Object { [string]$_.Enabled -ne 'True' })
    if ($disabled.Count) {
        if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
            throw 'The offline consumer requires enabled Windows Firewall profiles.'
        }
        # Only the disposable hosted VM may temporarily enable a disabled profile.
        $restoreProfiles = @(Get-NetFirewallProfile -PolicyStore PersistentStore -Name $disabled.Name)
        Set-NetFirewallProfile -Profile $disabled.Name -Enabled True
        $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore)
    }
    foreach ($firewallProfile in $profiles) {
        $excludedInterfaces = @($firewallProfile.DisabledInterfaceAliases | Where-Object { $_ -and $_ -ne 'NotConfigured' })
        if ([string]$firewallProfile.Enabled -ne 'True' -or [string]$firewallProfile.AllowLocalFirewallRules -eq 'False' -or $excludedInterfaces.Count) {
            throw "Firewall profile $($firewallProfile.Name) cannot enforce the offline consumer rule."
        }
    }
    $rule = New-NetFirewallRule -Name $ruleName -DisplayName $ruleName -Program $Executable -Profile Any -Direction Outbound -Action Block
    $activeRule = Get-NetFirewallRule -PolicyStore ActiveStore -Name $ruleName
    if ([string]$activeRule.Enabled -ne 'True' -or [string]$activeRule.Action -ne 'Block') {
        throw 'The offline consumer firewall rule is inactive.'
    }
    & $Executable @args
    $exitCode = $LASTEXITCODE
}
finally {
    try {
        if ($rule) { $rule | Remove-NetFirewallRule }
    }
    finally {
        foreach ($firewallProfile in $restoreProfiles) {
            Set-NetFirewallProfile -Profile $firewallProfile.Name -Enabled $firewallProfile.Enabled
        }
    }
}
exit $exitCode
