# Read only the function declarations. The installer body never runs in this test.
$ErrorActionPreference='Stop'
$path=Join-Path $PSScriptRoot '..\tools\ChatGPT-Dns.ps1'
$source=[IO.File]::ReadAllText($path)
$parts=$source -split '(?m)^\$stage=10\r?$'
if($parts.Count -ne 2 -or $parts[0] -match '(?m)^\s*Add-DnsClientNrptRule\b'){throw 'Unexpected installer structure'}
. ([scriptblock]::Create($parts[0]))

$record=[pscustomobject]@{
    DisplayName=$label; Comment=$mark
    NameServers=[Net.IPAddress]::Parse('198.19.235.2')
    Namespace=@($names|Sort-Object)
}
if(!(Test-ProxyDockRule $record)){throw 'Reordered names must match'}
$record.NameServers='198.19.235.2'
if(!(Test-ProxyDockRule $record)){throw 'String server must match'}
$record.NameServers=@('198.19.235.2','127.0.0.1')
if(Test-ProxyDockRule $record){throw 'Extra resolver accepted'}
$record.NameServers='198.19.235.2'
$record.Comment='other'
if(Test-ProxyDockRule $record){throw 'Modified marker accepted'}
$record.Comment=$mark
$record.Namespace=@('chatgpt.com','.chatgpt.com')
if(Test-ProxyDockRule $record){throw 'Incomplete domain scope accepted'}
$route=[pscustomobject]@{DestinationPrefix='198.19.235.0/24';NextHop='0.0.0.0';Protocol='NetMgmt';RouteMetric=8427}
if(!(Test-ProxyDockStandby $route)){throw 'Expected backup unrecognized'}
$route.DestinationPrefix='0.0.0.0/0'
if(Test-ProxyDockStandby $route){throw 'Default route must never qualify'}
$route.DestinationPrefix='198.19.235.0/24'
$route.RouteMetric=256
if(Test-ProxyDockStandby $route){throw 'Unrelated metric accepted'}
foreach($value in @('.openai.com','chatgpt.com','cdn.openaimerge.com','auth.openai.com','files.oaiusercontent.com','.com','.')){
    if(!(Test-ProxyDockOverlap $value)){throw 'Missed a conflicting namespace'}
}
foreach($value in @('.ts.net','exampleopenai.com','example.net','steamcommunity.com','example.invalid','openai.com.example.org','lol.qq.com')){
    if(Test-ProxyDockOverlap $value){throw 'False conflict with unrelated namespace'}
}
$mockRules=@(foreach($key in $names){[pscustomobject]@{Namespace=$key;NameServers=[Net.IPAddress]::Parse('198.19.235.2')}})
function Get-DnsClientNrptPolicy([switch]$Effective){
    if(!$Effective){throw 'Effective policy required'}
    $mockRules
}
if(!(Test-ProxyDockEffective)){throw 'Scalar policy match failed'}
$mockRules[0].NameServers='127.0.0.2'
if(Test-ProxyDockEffective){throw 'Wrong resolver accepted'}
$mockRules[0].NameServers='198.19.235.2'
$mockRules+=$mockRules[0]
if(Test-ProxyDockEffective){throw 'Duplicate policy accepted'}
Write-Output 'OK  NRPT ownership, domain boundaries, server identity and effective policy'
