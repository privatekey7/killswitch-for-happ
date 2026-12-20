# Helpers for the physical (non-tunnel) network path, used by check-exit.ps1 and runet.ps1.

Set-StrictMode -Version Latest

# IF_TYPE_PROP_VIRTUAL: the Wintun adapter "happ-xray" that Happ creates in TUN mode.
$TunIfType = 53

$PrivateIPv4Pattern = '^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|169\.254\.)'

function Test-PrivateIPv4 {
    <#
    .SYNOPSIS
        True for RFC 1918 and link-local IPv4 addresses.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Address)
    $Address -match $PrivateIPv4Pattern
}

function Get-PhysicalAdapter {
    <#
    .SYNOPSIS
        Connected network adapters other than the Happ TUN adapter.
    #>
    [CmdletBinding()]
    [OutputType([object[]])]
    param()
    @(Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceType -ne $TunIfType })
}

function Get-PhysicalRoute {
    <#
    .SYNOPSIS
        The default IPv4 route of a connected physical adapter, lowest metric first.
    #>
    [CmdletBinding()]
    param()
    $ifIndexes = @(Get-PhysicalAdapter | Select-Object -ExpandProperty ifIndex)
    Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
        Where-Object { $ifIndexes -contains $_.ifIndex } |
        Sort-Object RouteMetric | Select-Object -First 1
}

function Get-PhysicalIp {
    <#
    .SYNOPSIS
        IPv4 of the physical adapter with the default route: traffic bound to it bypasses the tunnel.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param()
    $route = Get-PhysicalRoute
    if ($route) {
        (Get-NetIPAddress -InterfaceIndex $route.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Select-Object -First 1).IPAddress
    }
}

function Get-LanDnsServer {
    <#
    .SYNOPSIS
        Local-network DNS servers Windows may ask past the tunnel: the router (default
        gateway) and private DNS servers of connected physical adapters.
    #>
    [CmdletBinding()]
    [OutputType([object[]])]
    param()
    $servers = @(Get-PhysicalAdapter | ForEach-Object {
            (Get-DnsClientServerAddress -InterfaceIndex $_.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue).ServerAddresses
        })
    $route = Get-PhysicalRoute
    if ($route -and $route.NextHop -ne '0.0.0.0') { $servers += $route.NextHop }
    @($servers | Where-Object { $_ -and (Test-PrivateIPv4 $_) } | Sort-Object -Unique)
}

function Test-DnsAnswer {
    <#
    .SYNOPSIS
        True when the DNS server answers a query for www.gstatic.com.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Server)
    try {
        $null = Resolve-DnsName -Name 'www.gstatic.com' -Type A -Server $Server -DnsOnly -NoHostsFile -QuickTimeout -ErrorAction Stop
        $true
    } catch {
        # Any failure (timeout, refused, blocked by WFP) means the server did not answer.
        $false
    }
}

Export-ModuleMember -Variable TunIfType -Function Test-PrivateIPv4, Get-PhysicalAdapter, Get-PhysicalRoute,
    Get-PhysicalIp, Get-LanDnsServer, Test-DnsAnswer
