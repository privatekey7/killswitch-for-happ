# The Runet proxy: paths, config and exit check, used by runet.ps1.

Set-StrictMode -Version Latest

# Admin-only folder: a user-writable copy would let any process replace the exe
# and inherit its kill switch exception.
$RunetDir = Join-Path $env:ProgramFiles 'HappKillSwitch\runet'
$RunetExePath = Join-Path $RunetDir 'xray-runet.exe'
$RunetConfigPath = Join-Path $RunetDir 'config.json'
$RunetProxyPort = 10818
# Yandex DNS, what a normal Russian visitor uses, over HTTPS: the kill switch blocks
# ports 53 and 853 outside the tunnel for every program, this proxy included, so plain
# DNS times out (8 s per new host) and xray falls back to the system resolver in the tunnel.
# The DoH host is pinned to its IPs, so no plain DNS is needed to reach it.
$RunetDohHost = 'common.dot.dns.yandex.net'
$RunetDohAddresses = @('77.88.8.8', '77.88.8.1')

function New-RunetConfig {
    <#
    .SYNOPSIS
        Xray config: SOCKS5 on loopback, everything out through the given physical adapter.
    .DESCRIPTION
        sockopt.interface binds every outgoing socket to that adapter, so traffic never
        enters the Happ TUN adapter. If the adapter goes down, connections fail instead
        of taking another path.
    #>
    [CmdletBinding()]
    [OutputType([System.Collections.Specialized.OrderedDictionary])]
    param(
        [Parameter(Mandatory)][string]$Interface,
        [int]$Port = $RunetProxyPort
    )
    [ordered]@{
        log       = [ordered]@{ loglevel = 'warning'; access = 'none' }
        # https:// (not https+local://) goes through the outbound below, so bound to the adapter too.
        dns       = [ordered]@{
            hosts         = [ordered]@{ $RunetDohHost = $RunetDohAddresses }
            servers       = @("https://$RunetDohHost/dns-query")
            queryStrategy = 'UseIPv4'
        }
        inbounds  = @([ordered]@{
                tag      = 'runet'
                listen   = '127.0.0.1'
                port     = $Port
                protocol = 'socks'
                settings = [ordered]@{ auth = 'noauth'; udp = $false }
            })
        outbounds = @([ordered]@{
                tag            = 'direct'
                protocol       = 'freedom'
                streamSettings = [ordered]@{ sockopt = [ordered]@{ interface = $Interface; domainStrategy = 'UseIPv4' } }
            })
    }
}

function Test-RunetTrace {
    <#
    .SYNOPSIS
        True when a Cloudflare /cdn-cgi/trace answer shows an exit in Russia.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([AllowEmptyString()][string]$Text)
    $loc = [regex]::Match([string]$Text, '(?m)^loc=([A-Z]{2})\s*$')
    $ip = [regex]::Match([string]$Text, '(?m)^ip=(\S+)\s*$')
    $parsed = $null
    $loc.Success -and $ip.Success -and [ipaddress]::TryParse($ip.Groups[1].Value, [ref]$parsed) -and
        $loc.Groups[1].Value -eq 'RU'
}

Export-ModuleMember -Variable RunetDir, RunetExePath, RunetConfigPath, RunetProxyPort -Function New-RunetConfig,
    Test-RunetTrace
