# ASCII for Windows PowerShell 5.1. Only this file needs elevation for Install or Remove.
[CmdletBinding()]
param([ValidateSet('Check','Install','Remove')][string]$Action='Check')
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$suffixes=@('chatgpt.com','openai.com','oaistatic.com','oaiusercontent.com','oaistatsig.com')
$names=@(foreach($s in $suffixes){ $s; '.'+$s })+@('cdn.openaimerge.com')
$resolver='198.19.235.2'
$label='ProxyDock ChatGPT scoped DNS v1'
$mark='ProxyDock: OpenAI-only local resolver, PD-ChatGPT v1'
$segment='198.19.235.0/24'
$standbyMetric=8427

function Test-ProxyDockAdmin {
    $me=[Security.Principal.WindowsIdentity]::GetCurrent()
    try { return ([Security.Principal.WindowsPrincipal]::new($me)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    finally { $me.Dispose() }
}
function Test-ProxyDockGame {
    return @(Get-Process -Name 'r5apex','r5apex_dx12','League of Legends' -ErrorAction SilentlyContinue).Count -gt 0
}
function Test-ProxyDockRule($Rule) {
    return $null -ne $Rule -and $Rule.DisplayName -ceq $label -and $Rule.Comment -ceq $mark -and
        @($Rule.NameServers).Count -eq 1 -and [string]@($Rule.NameServers)[0] -eq $resolver -and
        @($Rule.Namespace).Count -eq $names.Count -and
        @(Compare-Object -ReferenceObject $names -DifferenceObject @($Rule.Namespace)).Count -eq 0
}
function Test-ProxyDockOverlap([string]$Namespace) {
    $key=$Namespace.Trim('.').ToLowerInvariant()
    if(!$key){ return $true }
    foreach($domain in $suffixes + @('cdn.openaimerge.com')){
        if($key -eq $domain -or $key.EndsWith('.'+$domain) -or $domain.EndsWith('.'+$key)){ return $true }
    }
    return $false
}
function Get-ProxyDockLoopback {
    $local=@(Get-NetIPAddress -AddressFamily IPv4 -IPAddress '127.0.0.1')
    if($local.Count -ne 1){throw 'Cannot verify the loopback interface.'}
    return $local[0].InterfaceIndex
}
function Get-ProxyDockStandby([string]$Store) {
    $index=Get-ProxyDockLoopback
    try {
        return @(Get-NetRoute -PolicyStore $Store -ErrorAction Stop |
            Where-Object { $_.DestinationPrefix -eq $segment -and $_.InterfaceIndex -eq $index })
    } catch {
        if($_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound*'){throw}
        return @()
    }
}
function Test-ProxyDockStandby($Route) {
    return $Route.DestinationPrefix -eq $segment -and $Route.NextHop -eq '0.0.0.0' -and
        $Route.RouteMetric -eq $standbyMetric -and $Route.Protocol -eq 'NetMgmt'
}
function Remove-ProxyDockStandby {
    $index=Get-ProxyDockLoopback
    foreach($store in @('PersistentStore','ActiveStore')){
        $rows=@(Get-ProxyDockStandby $store)
        if(!$rows.Count){continue}
        if($rows.Count -ne 1 -or !(Test-ProxyDockStandby $rows[0])){throw 'Loopback route was modified.'}
        Remove-NetRoute -DestinationPrefix $segment -InterfaceIndex $index -NextHop '0.0.0.0' -RouteMetric $standbyMetric -Protocol NetMgmt -PolicyStore $store -Confirm:$false
        if(@(Get-ProxyDockStandby $store).Count){throw 'Loopback route removal not confirmed.'}
    }
}
function Test-ProxyDockResolver {
    $core=@(Get-Process -Name 'verge-mihomo' -ErrorAction SilentlyContinue)
    if($core.Count -ne 1){return $false}
    $server=$core[0].Id
    $tcp=@(Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort 1053 -State Listen -ErrorAction SilentlyContinue)
    $udp=@(Get-NetUDPEndpoint -LocalAddress '127.0.0.1' -LocalPort 1053 -ErrorAction SilentlyContinue)
    if($tcp.Count -ne 1 -or $udp.Count -ne 1 -or $tcp[0].OwningProcess -ne $server -or $udp[0].OwningProcess -ne $server){return $false}
    $nic=@(Get-NetIPAddress -IPAddress '198.19.235.1' -InterfaceAlias 'PD-ChatGPT' -AddressFamily IPv4 -ErrorAction SilentlyContinue)
    if($nic.Count -ne 1){return $false}
    $paths=@(Get-NetRoute -InterfaceIndex $nic[0].InterfaceIndex -AddressFamily IPv4)
    if('198.19.235.0/24' -notin $paths.DestinationPrefix){return $false}
    $best=@(Find-NetRoute -RemoteIPAddress $resolver | Where-Object { $_.PSObject.Properties['DestinationPrefix'] })
    if($best.Count -ne 1 -or $best[0].InterfaceIndex -ne $nic[0].InterfaceIndex -or $best[0].DestinationPrefix -ne '198.19.235.0/24'){return $false}
    foreach($route in $paths){
        if($route.DestinationPrefix -notmatch '^(198\.19\.235\.(0/24|[0-9]+/32)|224\.0\.0\.0/4|255\.255\.255\.255/32)$'){return $false}
    }
    $queries=@('chatgpt.com','ws.chatgpt.com','auth.openai.com','cdn.oaistatic.com','files.oaiusercontent.com','feature.oaistatsig.com','cdn.openaimerge.com')
    foreach($hostName in $queries){
        $answer=@(Resolve-DnsName -Name $hostName -Server $resolver -Type A -DnsOnly -NoHostsFile -QuickTimeout |
            Where-Object { $_.Type -eq 'A' } | ForEach-Object { $_.IPAddress })
        if($answer.Count -ne 1 -or $answer[0] -notmatch '^198\.19\.235\.[0-9]+$'){return $false}
    }
    return $true
}
function Test-ProxyDockEffective {
    $rules=@(Get-DnsClientNrptPolicy -Effective)
    foreach($key in $names){
        $matchesForName=@($rules | Where-Object { $key -in $_.Namespace })
        if($matchesForName.Count -ne 1 -or @($matchesForName[0].NameServers).Count -ne 1 -or
            [string]@($matchesForName[0].NameServers)[0] -ne $resolver){return $false}
    }
    return $true
}
function Remove-ProxyDockRule([string]$Id) {
    $again=@(Get-DnsClientNrptRule | Where-Object { $_.Name -eq $Id })
    if($again.Count -ne 1 -or !(Test-ProxyDockRule $again[0])){throw 'Rule has changed; leaving it intact.'}
    Remove-DnsClientNrptRule -Name $Id -Force -Confirm:$false
    if(@(Get-DnsClientNrptRule | Where-Object { $_.Name -eq $Id }).Count){throw 'Removal not confirmed.'}
}

$stage=10
$added=$null
$createdStandby=$false
try {
    if($Action -ne 'Check' -and !(Test-ProxyDockAdmin)){ throw 'Windows administrator confirmation required.' }
    $stage=11
    if($Action -ne 'Check' -and (Test-ProxyDockGame)){ throw 'Game in progress.' }
    $stage=12
    $localRules=@(Get-DnsClientNrptRule)
    $own=@($localRules | Where-Object { $_.DisplayName -ceq $label })
    if($own.Count -gt 1 -or ($own.Count -eq 1 -and !(Test-ProxyDockRule $own[0]))){ throw 'Name collision or rule modified.' }
    if($Action -eq 'Remove'){
        if($own.Count -eq 1){
            Remove-ProxyDockRule $own[0].Name
            Remove-ProxyDockStandby
        }
        Write-Output 'OK: scoped Windows policy absent.'
        exit 0
    }
    if($own.Count -eq 0){
        $stage=13
        foreach($entry in $localRules + @(Get-DnsClientNrptPolicy -Effective)){
            foreach($n in $entry.Namespace){
                if(Test-ProxyDockOverlap $n){throw 'An existing policy overlaps a selected domain.'}
            }
        }
    }
    $stage=14
    if($Action -eq 'Check' -and !$own.Count){
        Write-Output 'OK: no conflicting policy. Scoped Windows policy not installed.'
        exit 0
    }
    if(!(Test-ProxyDockResolver)){ throw 'Clash scoped resolver unavailable.' }
    if(!$own.Count) {
        # The only standby route is for the synthetic /24. When the named adapter disappears,
        # keep DNS and stale synthetic destinations on loopback, never the normal gateway.
        $stage=20
        if(@(Get-ProxyDockStandby 'ActiveStore').Count -or @(Get-ProxyDockStandby 'PersistentStore').Count){throw 'Existing loopback route.'}
        $idx=Get-ProxyDockLoopback
        if(Test-ProxyDockGame){throw 'Game in progress.'}
        $null=New-NetRoute -DestinationPrefix $segment -InterfaceIndex $idx -NextHop '0.0.0.0' -RouteMetric $standbyMetric -Protocol NetMgmt -Confirm:$false
        $createdStandby=$true
        $stage=21
        foreach($store in @('ActiveStore','PersistentStore')){
            $guards=@(Get-ProxyDockStandby $store)
            if($guards.Count -ne 1 -or !(Test-ProxyDockStandby $guards[0])){throw 'Standby route not verified.'}
        }
        if(!(Test-ProxyDockResolver)){throw 'Unexpected route precedence.'}
        $stage=11
        if(Test-ProxyDockGame){throw 'Game in progress.'}
        $stage=15
        $new=Add-DnsClientNrptRule -Namespace $names -NameServers $resolver -DisplayName $label -Comment $mark -PassThru -Confirm:$false
        $added=$new.Name
        $stage=16
        if(!(Test-ProxyDockRule $new)){throw 'Unexpected rule.'}
    }
    $stage=17
    $effective=$false
    for($i=0;$i -lt 16;$i++){
        if(Test-ProxyDockEffective){$effective=$true;break}
        Start-Sleep -Milliseconds 500
    }
    if(!$effective){throw 'Windows did not apply the expected policy.'}
    $stage=18
    # A unique, synthetic subdomain avoids flushing even one unrelated cached game or browser address.
    $testName='pd-'+[Guid]::NewGuid().ToString('N')+'.chatgpt.com'
    $ips=@([Net.Dns]::GetHostAddresses($testName))
    if(!$ips.Count -or @($ips | Where-Object { $_.ToString() -notmatch '^198\.19\.235\.[0-9]+$' }).Count){
        throw 'System DNS test did not use the scoped listener.'
    }
    Write-Output 'OK: scoped Windows policy active and DNS verified.'
    exit 0
} catch {
    if($null -ne $added){
        try { Remove-ProxyDockRule $added }
        catch { Write-Output 'Rollback requires verification.';exit 19 }
    }
    if($createdStandby){
        try { Remove-ProxyDockStandby }
        catch { Write-Output 'Loopback route needs verification.';exit 22 }
    }
    Write-Output ("Stopped at check "+$stage+".")
    exit $stage
}
