#Requires -Version 5.1
<#
.SYNOPSIS
    Shows how AI services see this PC: exit IP and country on their own edge, DNS,
    UDP (WebRTC), IPv6 and the direct path past the tunnel. Read-only, no admin.

.DESCRIPTION
    Checks:
      exit         1.1.1.1/cdn-cgi/trace: general exit IP and country.
      claude.ai    claude.ai/cdn-cgi/trace: the address and country Anthropic's edge sees.
      chatgpt.com  chatgpt.com/cdn-cgi/trace: the same for OpenAI.
      dns          which resolver resolves for you (whoami.akamai.net) and whether
                   it passes your subnet on (EDNS Client Subnet, o-o.myaddr.l.google.com).
      udp          STUN over a normal socket: UDP (WebRTC) must leave via the exit IP
                   or not leave at all (closed UDP leaks nothing).
      bypass       TCP and UDP bound to the physical adapter and DNS to the router
                   must fail: this is what the kill switch guarantees.
      ipv6         no IPv6 past the tunnel.
      timezone     OS time zone: every site reads it from JavaScript.
      languages    Accept-Language of Chrome and Edge profiles: a tag like ru-RU names the country.
      windows      languages desktop apps send: Electron apps (Claude Desktop, Codex) put
                   their own language in Accept-Language and add Windows' preferred
                   languages to navigator.languages; the Windows display language
                   and home location reach no site.
    Requests carry the User-Agent of the installed Chrome, not of PowerShell:
    PowerShell's own one names the tool and the Windows locale (ru-RU).
    Exit code: 0 all OK, 1 warnings or unknowns, 2 failures.

.EXAMPLE
    .\check-exit.ps1
    .\check-exit.ps1 -ExpectedIp 203.0.113.10   # your server: any other exit is a warning
    .\check-exit.ps1 -PassThru | Where-Object Status -ne 'OK'
    .\check-exit.ps1 -UdpBlocked                   # your VPN server drops UDP for this device on purpose
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '',
    Justification = 'Interactive console report; objects go to the pipeline with -PassThru.')]
[CmdletBinding()]
param(
    # Exit IP of your server. Without it the AI-side IPs are compared with the general exit only.
    [ipaddress]$ExpectedIp,

    # Countries where AI services refuse service (ISO 3166-1 alpha-2).
    [ValidatePattern('^[A-Z]{2}$')]
    [string[]]$BlockedCountry = @('RU', 'BY', 'CN', 'HK', 'MO', 'IR', 'KP', 'SY', 'CU'),

    # UDP of this device is closed on the VPN server on purpose: any STUN answer then
    # means the block is gone (FAIL). Without it a STUN answer from the exit IP is OK too.
    [switch]$UdpBlocked,

    # Also write the result objects to the pipeline.
    [switch]$PassThru
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'lib\PhysicalPath.psm1') -Force

$GeneralTraceUri = 'https://1.1.1.1/cdn-cgi/trace'
$Ipv6TraceUri = 'https://[2606:4700:4700::1111]/cdn-cgi/trace'
$AiTraceUris = [ordered]@{
    'claude.ai'   = 'https://claude.ai/cdn-cgi/trace'
    'chatgpt.com' = 'https://chatgpt.com/cdn-cgi/trace'
}
$DirectProbeUri = 'https://www.gstatic.com/generate_204'
$GeoCountryUri = 'https://ipinfo.io/{0}/country'
$StunServer = 'stun.cloudflare.com'
$StunPort = 3478
$HttpTimeoutSec = 10
$DirectTimeoutSec = 8
$UdpTimeoutMs = 3000
$FallbackChromeMajor = '157'
$StunMagicCookie = [byte[]](0x21, 0x12, 0xA4, 0x42)
$FakeIpPattern = '^198\.1[89]\.'   # xray / sing-box Fake DNS range 198.18.0.0/15
$WindowsGeoIds = @{ 203 = 'Russia'; 29 = 'Belarus'; 94 = 'Germany'; 176 = 'Netherlands' }
$BrowserProfileRoots = [ordered]@{
    Chrome = Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data'
    Edge   = Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\User Data'
}
$SkippedBrowserProfiles = @('System Profile', 'Guest Profile')
$RussianTimeZones = @(
    'Kaliningrad Standard Time', 'Russian Standard Time', 'Volgograd Standard Time', 'Astrakhan Standard Time',
    'Saratov Standard Time', 'Russia Time Zone 3', 'Ekaterinburg Standard Time', 'Omsk Standard Time',
    'N. Central Asia Standard Time', 'Altai Standard Time', 'Tomsk Standard Time', 'North Asia Standard Time',
    'North Asia East Standard Time', 'Transbaikal Standard Time', 'Yakutsk Standard Time',
    'Vladivostok Standard Time', 'Magadan Standard Time', 'Sakhalin Standard Time', 'Russia Time Zone 10',
    'Russia Time Zone 11', 'Belarus Standard Time'
)

# ---------- pure logic (covered by tests\check-exit.Tests.ps1) ----------

function New-CheckResult {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '',
        Justification = 'Builds an object in memory, changes no state.')]
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory)][string]$Check,
        [Parameter(Mandatory)][ValidateSet('OK', 'WARN', 'FAIL', 'UNKNOWN')][string]$Status,
        [Parameter(Mandatory)][string]$Detail
    )
    [pscustomobject]@{ Check = $Check; Status = $Status; Detail = $Detail }
}

# Cloudflare /cdn-cgi/trace is "key=value" lines; anything without a valid ip= (an HTML
# challenge page, an error) is not a trace.
function ConvertFrom-CloudflareTrace {
    [CmdletBinding()]
    [OutputType([hashtable])]
    param([AllowEmptyString()][AllowNull()][string]$Text)
    $trace = @{}
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '^([a-z_]+)=(.*)$') { $trace[$Matches[1]] = $Matches[2].Trim() }
    }
    $parsed = $null
    if ($trace.ContainsKey('ip') -and [ipaddress]::TryParse($trace['ip'], [ref]$parsed)) { $trace } else { $null }
}

function Test-IpInSubnet {
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Address, [Parameter(Mandatory)][string]$Cidr)
    $network, $prefixText = $Cidr -split '/'
    $ip = [ipaddress]$Address
    $net = [ipaddress]$network
    if ($ip.AddressFamily -ne $net.AddressFamily) { return $false }
    $prefix = if ($prefixText) { [int]$prefixText } else { $ip.GetAddressBytes().Length * 8 }
    $ipBytes = $ip.GetAddressBytes()
    $netBytes = $net.GetAddressBytes()
    for ($bit = 0; $bit -lt $prefix; $bit++) {
        $byte = [int][Math]::Floor($bit / 8)
        $mask = 0x80 -shr ($bit % 8)
        if (($ipBytes[$byte] -band $mask) -ne ($netBytes[$byte] -band $mask)) { return $false }
    }
    $true
}

function New-StunRequest {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '',
        Justification = 'Builds a packet in memory, changes no state.')]
    [CmdletBinding()]
    [OutputType([byte[]])]
    param([Parameter(Mandatory)][ValidateCount(12, 12)][byte[]]$TransactionId)
    $request = New-Object byte[] 20
    $request[1] = 0x01   # Binding Request (0x0001), message length 0
    [Array]::Copy($StunMagicCookie, 0, $request, 4, 4)
    [Array]::Copy($TransactionId, 0, $request, 8, 12)
    , $request
}

# Returns the IPv4 the STUN server saw (XOR-MAPPED-ADDRESS, else MAPPED-ADDRESS) or $null.
function ConvertFrom-StunResponse {
    [CmdletBinding()]
    [OutputType([string])]
    param([byte[]]$Response, [Parameter(Mandatory)][byte[]]$TransactionId)
    if (-not $Response -or $Response.Length -lt 20) { return $null }
    if ($Response[0] -ne 0x01 -or $Response[1] -ne 0x01) { return $null }   # Binding Success Response
    for ($i = 0; $i -lt 4; $i++) { if ($Response[4 + $i] -ne $StunMagicCookie[$i]) { return $null } }
    for ($i = 0; $i -lt 12; $i++) { if ($Response[8 + $i] -ne $TransactionId[$i]) { return $null } }

    $end = [Math]::Min(20 + (($Response[2] -shl 8) -bor $Response[3]), $Response.Length)
    $offset = 20
    $mapped = $null
    while ($offset + 4 -le $end) {
        $type = ($Response[$offset] -shl 8) -bor $Response[$offset + 1]
        $length = ($Response[$offset + 2] -shl 8) -bor $Response[$offset + 3]
        $value = $offset + 4
        if ($value + $length -gt $end) { break }
        $isIPv4 = $length -ge 8 -and $Response[$value + 1] -eq 0x01
        if ($isIPv4 -and $type -eq 0x0020) {
            return (0..3 | ForEach-Object { $Response[$value + 4 + $_] -bxor $StunMagicCookie[$_] }) -join '.'
        }
        if ($isIPv4 -and $type -eq 0x0001) { $mapped = $Response[($value + 4)..($value + 7)] -join '.' }
        $offset = $value + $length + ((4 - $length % 4) % 4)   # attributes are padded to 4 bytes
    }
    $mapped
}

function Get-GeneralExitResult {
    [CmdletBinding()]
    param($Trace, [string]$ProbeError, [string]$ExpectedIp, [string[]]$BlockedCountry)
    if (-not $Trace) { return New-CheckResult -Check 'exit' -Status 'UNKNOWN' -Detail "no answer from 1.1.1.1: $ProbeError" }
    $detail = '{0} {1}' -f $Trace['ip'], $Trace['loc']
    if ($BlockedCountry -contains $Trace['loc']) { return New-CheckResult -Check 'exit' -Status 'FAIL' -Detail "$detail - country is blocked for AI services" }
    if ($ExpectedIp -and $Trace['ip'] -ne $ExpectedIp) { return New-CheckResult -Check 'exit' -Status 'WARN' -Detail "$detail - not your server $ExpectedIp" }
    New-CheckResult -Check 'exit' -Status 'OK' -Detail $detail
}

function Get-AiEdgeResult {
    [CmdletBinding()]
    param([string]$Name, $Trace, [string]$ProbeError, [string]$GeneralIp, [string]$ExpectedIp, [string[]]$BlockedCountry)
    if (-not $Trace) { return New-CheckResult -Check $Name -Status 'UNKNOWN' -Detail "no trace (blocked, timeout or challenge page): $ProbeError" }
    $detail = '{0} {1}' -f $Trace['ip'], $Trace['loc']
    if ($BlockedCountry -contains $Trace['loc']) { return New-CheckResult -Check $Name -Status 'FAIL' -Detail "$detail - the service sees a blocked country" }
    $warnings = @()
    if ($Trace['warp'] -eq 'on') { $warnings += 'arrives via Cloudflare WARP, a shared address' }
    if ($GeneralIp -and $Trace['ip'] -ne $GeneralIp) { $warnings += "differs from the general exit $GeneralIp" }
    elseif ($ExpectedIp -and $Trace['ip'] -ne $ExpectedIp) { $warnings += "not your server $ExpectedIp" }
    if ($warnings) { return New-CheckResult -Check $Name -Status 'WARN' -Detail ("$detail - " + ($warnings -join '; ')) }
    New-CheckResult -Check $Name -Status 'OK' -Detail $detail
}

# $ResolverCountries: resolver IP -> country code, '' when the lookup failed.
function Get-DnsResult {
    [CmdletBinding()]
    param(
        [string[]]$Resolvers, [string]$ClientSubnet, [string]$ProbeError, [string]$ExitIp,
        [hashtable]$ResolverCountries = @{}, [string[]]$BlockedCountry
    )
    if (-not $Resolvers -and -not $ClientSubnet) { return New-CheckResult -Check 'dns' -Status 'UNKNOWN' -Detail "resolver not identified: $ProbeError" }
    if ($ClientSubnet -and $ExitIp -and -not (Test-IpInSubnet -Address $ExitIp -Cidr $ClientSubnet)) {
        return New-CheckResult -Check 'dns' -Status 'FAIL' -Detail "resolver passes subnet $ClientSubnet to sites, not your exit $ExitIp"
    }
    $real = @($Resolvers | Where-Object { $_ -notmatch $FakeIpPattern })
    if ($Resolvers -and -not $real) { return New-CheckResult -Check 'dns' -Status 'OK' -Detail 'Fake DNS of Happ: names resolve inside the tunnel' }
    $described = @($real | ForEach-Object {
            $country = $ResolverCountries[$_]
            if ($country) { "$_ ($country)" } else { "$_ (country unknown)" }
        })
    $detail = 'resolver ' + ($described -join ', ')
    if (-not $ClientSubnet) { $detail += '; subnet (ECS) not checked' }
    if ($real | Where-Object { $BlockedCountry -contains $ResolverCountries[$_] }) {
        return New-CheckResult -Check 'dns' -Status 'FAIL' -Detail "$detail - DNS goes through a blocked country, the ISP sees your sites"
    }
    if ($real | Where-Object { -not $ResolverCountries[$_] }) { return New-CheckResult -Check 'dns' -Status 'UNKNOWN' -Detail $detail }
    New-CheckResult -Check 'dns' -Status 'OK' -Detail $detail
}

function Get-UdpResult {
    [CmdletBinding()]
    param([string]$MappedIp, [string]$ExitIp, [string]$ProbeError, [switch]$Blocked)
    if ($ProbeError) { return New-CheckResult -Check 'udp' -Status 'UNKNOWN' -Detail $ProbeError }
    if ($Blocked) {
        if (-not $MappedIp) { return New-CheckResult -Check 'udp' -Status 'OK' -Detail 'blocked on purpose: WebRTC shows no IP, browser calls go over TCP' }
        return New-CheckResult -Check 'udp' -Status 'FAIL' -Detail "should be blocked, but UDP leaves as ${MappedIp}: WebRTC shows it; check the UDP block on your VPN server"
    }
    # Closed UDP leaks nothing: WebRTC has no address to show. Whether calls work is not this report's question.
    if (-not $MappedIp) { return New-CheckResult -Check 'udp' -Status 'OK' -Detail 'UDP is closed: WebRTC shows no IP, browser calls go over TCP' }
    if ($ExitIp -and $MappedIp -ne $ExitIp) { return New-CheckResult -Check 'udp' -Status 'WARN' -Detail "UDP leaves as $MappedIp, TCP as $ExitIp" }
    New-CheckResult -Check 'udp' -Status 'OK' -Detail "UDP (WebRTC) leaves as $MappedIp"
}

function Get-BypassResult {
    [CmdletBinding()]
    param([string]$PhysicalIp, [bool]$IsTcpOpen, [string]$UdpMappedIp, [string[]]$AnsweringDns, [string]$ProbeError)
    if ($ProbeError) { return New-CheckResult -Check 'bypass' -Status 'UNKNOWN' -Detail $ProbeError }
    if (-not $PhysicalIp) { return New-CheckResult -Check 'bypass' -Status 'UNKNOWN' -Detail 'no physical adapter with a default route' }
    $leaks = @()
    if ($IsTcpOpen) { $leaks += 'TCP' }
    if ($UdpMappedIp) { $leaks += "UDP shows your real IP $UdpMappedIp (WebRTC leak)" }
    if ($AnsweringDns) { $leaks += 'DNS to ' + ($AnsweringDns -join ', ') }
    if ($leaks) {
        return New-CheckResult -Check 'bypass' -Status 'FAIL' -Detail ("past the tunnel via ${PhysicalIp}: " + ($leaks -join '; ') + ' - turn the kill switch on: ks.exe enable as Administrator')
    }
    New-CheckResult -Check 'bypass' -Status 'OK' -Detail "TCP and UDP via $PhysicalIp are blocked, LAN DNS does not answer"
}

function Get-Ipv6Result {
    [CmdletBinding()]
    param($Trace, [bool]$HasGlobalIpv6, [string]$ExitCountry, [string[]]$BlockedCountry)
    if (-not $Trace) {
        if ($HasGlobalIpv6) { return New-CheckResult -Check 'ipv6' -Status 'UNKNOWN' -Detail 'this PC has a global IPv6 address, but the probe failed: not confirmed' }
        return New-CheckResult -Check 'ipv6' -Status 'OK' -Detail 'no global IPv6 on this PC'
    }
    $detail = 'IPv6 leaves as {0} {1}' -f $Trace['ip'], $Trace['loc']
    if ($BlockedCountry -contains $Trace['loc']) { return New-CheckResult -Check 'ipv6' -Status 'FAIL' -Detail "$detail - IPv6 bypasses the tunnel" }
    if ($ExitCountry -and $Trace['loc'] -ne $ExitCountry) { return New-CheckResult -Check 'ipv6' -Status 'WARN' -Detail "$detail, IPv4 as $ExitCountry" }
    New-CheckResult -Check 'ipv6' -Status 'OK' -Detail $detail
}

function Get-TimeZoneResult {
    [CmdletBinding()]
    param([string]$TimeZoneId)
    if ($RussianTimeZones -contains $TimeZoneId) {
        return New-CheckResult -Check 'timezone' -Status 'WARN' -Detail "$TimeZoneId - sites read a Russian time zone from JavaScript"
    }
    New-CheckResult -Check 'timezone' -Status 'OK' -Detail $TimeZoneId
}

# Region subtag of a BCP 47 language tag: ru-RU -> RU, sr-Latn-RS -> RS, ru -> ''.
function Get-RegionSubtag {
    [CmdletBinding()]
    [OutputType([string])]
    param([string]$Tag)
    foreach ($subtag in @($Tag -split '[-_]' | Select-Object -Skip 1)) {
        if ($subtag -match '^[A-Za-z]{2}$') { return $subtag.ToUpperInvariant() }
    }
    ''
}

# $Languages: "Chrome/Default" -> "ru,en,en-US,ru-RU" (what the profile sends to sites).
function Get-LanguageResult {
    [CmdletBinding()]
    param([System.Collections.IDictionary]$Languages, [string[]]$BlockedCountry)
    if (-not $Languages -or $Languages.Count -eq 0) {
        return New-CheckResult -Check 'languages' -Status 'UNKNOWN' -Detail 'no Chrome or Edge profile found'
    }
    $profiles = @()
    $countryTags = @()
    foreach ($name in $Languages.Keys) {
        $profiles += "${name}: $($Languages[$name])"
        $countryTags += @($Languages[$name] -split ',' | Where-Object { $BlockedCountry -contains (Get-RegionSubtag $_) })
    }
    $detail = $profiles -join '; '
    if ($countryTags) {
        $unique = @($countryTags | Sort-Object -Unique)
        # Chrome shows no Remove button for a regional tag, and sync merges an edited Preferences file back:
        # only the call behind that button removes it, also from the account.
        $calls = ($unique | ForEach-Object { "chrome.languageSettingsPrivate.disableLanguage('$_')" }) -join '; '
        return New-CheckResult -Check 'languages' -Status 'WARN' -Detail ("$detail - Accept-Language names the country ($($unique -join ', ')): " +
            "in each profile open chrome://settings/languages, F12, Console, run $calls; plain `"ru`" stays")
    }
    New-CheckResult -Check 'languages' -Status 'OK' -Detail $detail
}

function Get-WindowsLocaleResult {
    <#
    .SYNOPSIS
        What desktop apps tell servers about language. Electron (shell/browser, language_util_win.cc):
        the Accept-Language header is the app's own language, navigator.languages adds the Windows
        preferred languages (GlobalizationPreferences.Languages). The display language (ru-RU) and
        home location are not sent: Chromium's Russian locale is plain "ru".
    #>
    [CmdletBinding()]
    param([string[]]$AppLanguages, [string]$ClaudeLocale, [string]$DisplayLanguage, [int]$GeoId, [string[]]$BlockedCountry)
    $homeLocation = if ($WindowsGeoIds.ContainsKey($GeoId)) { $WindowsGeoIds[$GeoId] } else { "GeoId $GeoId" }
    $sent = @()
    if ($ClaudeLocale) { $sent += "Claude Desktop: $ClaudeLocale" }
    if ($AppLanguages) { $sent += "preferred: $($AppLanguages -join ',')" }
    if (-not $sent) { return New-CheckResult -Check 'windows' -Status 'UNKNOWN' -Detail 'cannot read the Windows preferred languages' }
    $tags = @(@($AppLanguages) + @($ClaudeLocale) | Where-Object { $_ -and $BlockedCountry -contains (Get-RegionSubtag $_) } | Sort-Object -Unique)
    $hidden = "display language $DisplayLanguage and home location $homeLocation reach no site"
    if ($tags) {
        return New-CheckResult -Check 'windows' -Status 'WARN' -Detail ("desktop apps send $($sent -join '; ') - names the country ($($tags -join ', ')): " +
            'in Settings > Time & language > Language keep the language without a region, in the app pick a language without one')
    }
    New-CheckResult -Check 'windows' -Status 'OK' -Detail "desktop apps send $($sent -join '; '); $hidden"
}

function Get-AppLanguageList {
    # The list Electron reads on Windows; Windows PowerShell can call WinRT, PowerShell 7 falls back to the same list.
    [CmdletBinding()]
    [OutputType([string[]])]
    param()
    try {
        $null = [Windows.System.UserProfile.GlobalizationPreferences, Windows.System.UserProfile, ContentType = WindowsRuntime]
        return @([Windows.System.UserProfile.GlobalizationPreferences]::Languages)
    } catch {
        Write-Verbose "WinRT unavailable: $($_.Exception.Message)"
    }
    if (Get-Command Get-WinUserLanguageList -ErrorAction SilentlyContinue) { return @((Get-WinUserLanguageList).LanguageTag) }
    @()
}

function Get-ClaudeDesktopLocale {
    # Claude Desktop's own language ("locale" in config.json): it becomes the app's Accept-Language.
    [CmdletBinding()]
    [OutputType([string])]
    param()
    $configs = @(Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Claude-Data\*\config.json') -ErrorAction SilentlyContinue) +
        @(Get-Item (Join-Path $env:APPDATA 'Claude\config.json') -ErrorAction SilentlyContinue)
    foreach ($config in $configs | Where-Object { $_ }) {
        $match = [regex]::Match((Get-Content $config.FullName -Raw), '"locale"\s*:\s*"([^"]+)"')
        if ($match.Success) { return $match.Groups[1].Value }
    }
    ''
}

function Get-ExitCodeForResult {
    [CmdletBinding()]
    [OutputType([int])]
    param([object[]]$Result)
    $statuses = @($Result | Select-Object -ExpandProperty Status)
    if ($statuses -contains 'FAIL') { return 2 }
    if ($statuses -contains 'WARN' -or $statuses -contains 'UNKNOWN') { return 1 }
    0
}

# ---------- probes (network and system) ----------

# The list a profile sends. selected_languages leads: the browser rewrites accept_languages from it,
# and a profile whose languages nobody changed has only selected_languages. A signed-in profile has
# two lists and the Google account's one wins whole. Chrome sorts the keys, so it comes first
# (account_values before intl); a profile that is not signed in has only its own.
function Get-PreferencesLanguage {
    [CmdletBinding()]
    [OutputType([string])]
    param([string]$Text)
    foreach ($key in 'selected_languages', 'accept_languages') {
        $found = [regex]::Match($Text, "`"$key`":`"([^`"]+)`"")
        if ($found.Success) { return $found.Groups[1].Value }
    }
    ''
}

# Languages of every Chrome and Edge profile. Read with a
# regex: Preferences can be large, and ConvertFrom-Json in PowerShell 5.1 caps input size.
function Get-BrowserLanguageList {
    [CmdletBinding()]
    [OutputType([System.Collections.Specialized.OrderedDictionary])]
    param()
    $languages = [ordered]@{}
    foreach ($browser in $BrowserProfileRoots.Keys) {
        $root = $BrowserProfileRoots[$browser]
        if (-not (Test-Path $root)) { continue }
        foreach ($profileDir in Get-ChildItem $root -Directory | Where-Object { $SkippedBrowserProfiles -notcontains $_.Name }) {
            $preferences = Join-Path $profileDir.FullName 'Preferences'
            if (-not (Test-Path $preferences)) { continue }
            $list = Get-PreferencesLanguage (Get-Content $preferences -Raw)
            if ($list) { $languages["$browser/$($profileDir.Name)"] = $list }
        }
    }
    $languages
}

function Get-ChromeUserAgent {
    [CmdletBinding()]
    [OutputType([string])]
    param()
    $major = $FallbackChromeMajor
    $beacon = Get-ItemProperty -Path 'HKCU:\Software\Google\Chrome\BLBeacon' -Name version -ErrorAction SilentlyContinue
    if ($beacon -and $beacon.version -match '^(\d+)\.') { $major = $Matches[1] }
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/$major.0.0.0 Safari/537.36"
}

function Get-CloudflareTrace {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Uri)
    try {
        $response = Invoke-WebRequest -Uri $Uri -UseBasicParsing -UserAgent $UserAgent -TimeoutSec $HttpTimeoutSec
        [pscustomobject]@{ Trace = ConvertFrom-CloudflareTrace ([string]$response.Content); Error = 'not a trace' }
    } catch {
        # A probe that fails is a result, not a crash: the reason goes into the report.
        [pscustomobject]@{ Trace = $null; Error = $_.Exception.Message }
    }
}

function Get-IpCountry {
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string]$Address)
    try {
        $text = Invoke-RestMethod -Uri ($GeoCountryUri -f $Address) -UserAgent $UserAgent -TimeoutSec $HttpTimeoutSec
        $country = ([string]$text).Trim()
        if ($country -match '^[A-Z]{2}$') { $country } else { '' }
    } catch {
        ''   # unknown country: the DNS check reports UNKNOWN
    }
}

function Get-DnsResolverInfo {
    [CmdletBinding()]
    param()
    $resolvers = @()
    $clientSubnet = $null
    $errors = @()
    try {
        $answers = Resolve-DnsName -Name 'whoami.akamai.net' -Type A -DnsOnly
        $resolvers += @($answers | Where-Object { $_.Type -eq 'A' } | ForEach-Object { $_.IPAddress })
    } catch { $errors += "whoami.akamai.net: $($_.Exception.Message)" }
    try {
        $answers = Resolve-DnsName -Name 'o-o.myaddr.l.google.com' -Type TXT -DnsOnly
        foreach ($text in @($answers | Where-Object { $_.Type -eq 'TXT' } | ForEach-Object { $_.Strings })) {
            if ($text -match '^edns0-client-subnet\s+(\S+)$') { $clientSubnet = $Matches[1] }
            elseif ($text -match '^\d{1,3}(\.\d{1,3}){3}$|:') { $resolvers += $text }
        }
    } catch { $errors += "TXT refused or failed: $($_.Exception.Message)" }
    [pscustomobject]@{
        Resolvers    = @($resolvers | Sort-Object -Unique)
        ClientSubnet = $clientSubnet
        Error        = $errors -join '; '
    }
}

function Invoke-StunBinding {
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][ipaddress]$Server, [ipaddress]$LocalAddress)
    $transactionId = New-Object byte[] 12
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($transactionId) } finally { $random.Dispose() }
    $request = New-StunRequest -TransactionId $transactionId

    $client = if ($LocalAddress) {
        New-Object Net.Sockets.UdpClient (New-Object Net.IPEndPoint $LocalAddress, 0)
    } else {
        New-Object Net.Sockets.UdpClient ([Net.Sockets.AddressFamily]::InterNetwork)
    }
    try {
        $client.Client.ReceiveTimeout = $UdpTimeoutMs
        $null = $client.Send($request, $request.Length, (New-Object Net.IPEndPoint $Server, $StunPort))
        $from = New-Object Net.IPEndPoint ([ipaddress]::Any), 0
        ConvertFrom-StunResponse -Response $client.Receive([ref]$from) -TransactionId $transactionId
    } catch [Net.Sockets.SocketException] {
        $null   # timeout or blocked by the kill switch: no answer
    } finally {
        $client.Close()
    }
}

function Test-DirectTcp {
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$LocalAddress)
    & curl.exe -s -m $DirectTimeoutSec --interface $LocalAddress -o NUL $DirectProbeUri
    $LASTEXITCODE -eq 0
}

function Test-GlobalIpv6 {
    [CmdletBinding()]
    [OutputType([bool])]
    param()
    $global = Get-NetIPAddress -AddressFamily IPv6 -AddressState Preferred -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -notmatch '^(fe80:|fc|fd|::1$)' }
    [bool]$global
}

function Import-CheckSetting {
    <#
    .SYNOPSIS
        Settings Setup writes next to the installed script (check-exit.settings.psd1): ExpectedIp, UdpBlocked.
        No file, no settings. Only known keys are taken; a data file runs no code.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param([Parameter(Mandatory)][string]$Path)
    $settings = @{}
    if (-not (Test-Path -LiteralPath $Path)) { return $settings }
    $data = Import-PowerShellDataFile -LiteralPath $Path
    if ($data.ContainsKey('ExpectedIp') -and $data.ExpectedIp) { $settings.ExpectedIp = [ipaddress]$data.ExpectedIp }
    if ($data.ContainsKey('UdpBlocked')) { $settings.UdpBlocked = [bool]$data.UdpBlocked }
    $settings
}

function Write-CheckReport {
    [CmdletBinding()]
    param([object[]]$Result)
    $colors = @{ OK = 'Green'; WARN = 'Yellow'; FAIL = 'Red'; UNKNOWN = 'DarkYellow' }
    foreach ($item in $Result) {
        Write-Host ('{0,-9}' -f "[$($item.Status)]") -ForegroundColor $colors[$item.Status] -NoNewline
        Write-Host ('{0,-12} {1}' -f $item.Check, $item.Detail)
    }
}

# Dot-sourced (tests): define functions only.
if ($MyInvocation.InvocationName -eq '.') { return }

# ---------- main ----------

# Defaults of this PC (written by Setup); a parameter given on the command line wins.
$installed = Import-CheckSetting -Path (Join-Path $PSScriptRoot 'check-exit.settings.psd1')
if ($installed.ContainsKey('ExpectedIp') -and -not $PSBoundParameters.ContainsKey('ExpectedIp')) { $ExpectedIp = $installed.ExpectedIp }
if ($installed.ContainsKey('UdpBlocked') -and -not $PSBoundParameters.ContainsKey('UdpBlocked')) { $UdpBlocked = [switch]$installed.UdpBlocked }

$UserAgent = Get-ChromeUserAgent
$expected = if ($ExpectedIp) { $ExpectedIp.ToString() } else { '' }
$results = New-Object System.Collections.Generic.List[object]
$stepCount = 6 + $AiTraceUris.Count   # exit, AI edges, dns, udp, bypass, ipv6, local settings
$stepIndex = 0

function Write-Step {
    # A progress bar: the network checks take up to half a minute and the window must not look frozen.
    param([string]$Name)
    $script:stepIndex++
    Write-Progress -Activity 'Checking how sites see this PC' -Status "$Name ($script:stepIndex of $stepCount)" `
        -PercentComplete ([int](100 * ($script:stepIndex - 1) / $stepCount))
}

function Add-CheckResult {
    # Each line shows as soon as its check is done.
    param([object]$Result)
    $results.Add($Result)
    Write-CheckReport -Result $Result
}

Write-Host 'Checking exit, DNS, WebRTC, IPv6 and the direct path past the tunnel (up to 30 s)...' -ForegroundColor DarkGray

Write-Step 'exit IP'
$general = Get-CloudflareTrace -Uri $GeneralTraceUri
$exitIp = if ($general.Trace) { $general.Trace['ip'] } else { '' }
$exitCountry = if ($general.Trace) { $general.Trace['loc'] } else { '' }
Add-CheckResult (Get-GeneralExitResult -Trace $general.Trace -ProbeError $general.Error -ExpectedIp $expected -BlockedCountry $BlockedCountry)

foreach ($name in $AiTraceUris.Keys) {
    Write-Step $name
    $probe = Get-CloudflareTrace -Uri $AiTraceUris[$name]
    Add-CheckResult (Get-AiEdgeResult -Name $name -Trace $probe.Trace -ProbeError $probe.Error -GeneralIp $exitIp `
            -ExpectedIp $expected -BlockedCountry $BlockedCountry)
}

Write-Step 'DNS'
$dns = Get-DnsResolverInfo
$resolverCountries = @{}
foreach ($resolver in @($dns.Resolvers | Where-Object { $_ -notmatch $FakeIpPattern })) {
    $resolverCountries[$resolver] = Get-IpCountry -Address $resolver
}
Add-CheckResult (Get-DnsResult -Resolvers $dns.Resolvers -ClientSubnet $dns.ClientSubnet -ProbeError $dns.Error `
        -ExitIp $exitIp -ResolverCountries $resolverCountries -BlockedCountry $BlockedCountry)

Write-Step 'UDP (WebRTC)'
$stunIp = $null
try {
    $stunIp = [Net.Dns]::GetHostAddresses($StunServer) |
        Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork } | Select-Object -First 1
} catch [Net.Sockets.SocketException] {
    $stunIp = $null   # reported below as UNKNOWN
}
$stunError = if ($stunIp) { '' } else { "cannot resolve $StunServer" }
$udpMapped = if ($stunIp) { Invoke-StunBinding -Server $stunIp } else { '' }
Add-CheckResult (Get-UdpResult -MappedIp $udpMapped -ExitIp $exitIp -ProbeError $stunError -Blocked:$UdpBlocked)

Write-Step 'direct path past the tunnel'
$physicalIp = Get-PhysicalIp
if ($physicalIp -and $stunIp) {
    $isTcpOpen = Test-DirectTcp -LocalAddress $physicalIp
    $directMapped = Invoke-StunBinding -Server $stunIp -LocalAddress $physicalIp
    $answeringDns = @(Get-LanDnsServer | Where-Object { Test-DnsAnswer -Server $_ })
    Add-CheckResult (Get-BypassResult -PhysicalIp $physicalIp -IsTcpOpen $isTcpOpen -UdpMappedIp $directMapped -AnsweringDns $answeringDns)
} else {
    Add-CheckResult (Get-BypassResult -PhysicalIp $physicalIp -ProbeError $stunError)
}

Write-Step 'IPv6'
$ipv6 = Get-CloudflareTrace -Uri $Ipv6TraceUri
Add-CheckResult (Get-Ipv6Result -Trace $ipv6.Trace -HasGlobalIpv6 (Test-GlobalIpv6) -ExitCountry $exitCountry -BlockedCountry $BlockedCountry)

Write-Step 'time zone and languages'
Add-CheckResult (Get-TimeZoneResult -TimeZoneId (Get-TimeZone).Id)
Add-CheckResult (Get-LanguageResult -Languages (Get-BrowserLanguageList) -BlockedCountry $BlockedCountry)
$geoId = if (Get-Command Get-WinHomeLocation -ErrorAction SilentlyContinue) { (Get-WinHomeLocation).GeoId } else { 0 }
Add-CheckResult (Get-WindowsLocaleResult -AppLanguages (Get-AppLanguageList) -ClaudeLocale (Get-ClaudeDesktopLocale) `
        -DisplayLanguage (Get-UICulture).Name -GeoId $geoId -BlockedCountry $BlockedCountry)
Write-Progress -Activity 'Checking how sites see this PC' -Completed
if ($PassThru) { $results }
exit (Get-ExitCodeForResult -Result $results)
