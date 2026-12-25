# Pester 5+: Invoke-Pester .\tests\powershell
BeforeAll {
    . (Join-Path $PSScriptRoot '..\..\scripts\check-exit.ps1')
    $Blocked = @('RU', 'BY', 'CN')

    function New-Trace([string]$Ip, [string]$Loc, [string]$Warp = 'off') {
        @{ ip = $Ip; loc = $Loc; warp = $Warp }
    }

    # STUN Binding Success Response: header + attributes for the given transaction id.
    function New-StunResponse([byte[]]$TransactionId, [byte[]]$Attributes) {
        $length = $Attributes.Length
        [byte[]](@(0x01, 0x01, ($length -shr 8), ($length -band 0xFF), 0x21, 0x12, 0xA4, 0x42) + $TransactionId + $Attributes)
    }
}

Describe 'ConvertFrom-CloudflareTrace' {
    It 'reads ip, loc and warp from key=value lines' {
        $text = "fl=1\nh=claude.ai\nip=203.0.113.15\nts=1\nloc=DE\nwarp=on\n" -replace '\\n', "`n"

        $trace = ConvertFrom-CloudflareTrace $text

        $trace['ip'] | Should -Be '203.0.113.15'
        $trace['loc'] | Should -Be 'DE'
        $trace['warp'] | Should -Be 'on'
    }

    It 'returns nothing for an HTML challenge page' {
        ConvertFrom-CloudflareTrace '<html><title>Just a moment...</title></html>' | Should -BeNullOrEmpty
    }

    It 'returns nothing when ip= is not an address' {
        ConvertFrom-CloudflareTrace "ip=unknown`nloc=DE" | Should -BeNullOrEmpty
    }
}

Describe 'Test-IpInSubnet' {
    It 'finds an address inside its /24' {
        Test-IpInSubnet -Address '198.51.100.58' -Cidr '198.51.100.0/24' | Should -BeTrue
    }

    It 'rejects an address from another /24' {
        Test-IpInSubnet -Address '192.0.2.58' -Cidr '198.51.100.0/24' | Should -BeFalse
    }

    It 'rejects a different address family' {
        Test-IpInSubnet -Address '198.51.100.58' -Cidr '2a01:4f8::/32' | Should -BeFalse
    }
}

Describe 'STUN' {
    BeforeAll {
        $txid = [byte[]](1..12)
    }

    It 'builds a 20-byte Binding Request with the magic cookie' {
        $request = New-StunRequest -TransactionId $txid

        $request.Length | Should -Be 20
        ($request[0..3] -join ',') | Should -Be '0,1,0,0'
        ($request[4..7] -join ',') | Should -Be '33,18,164,66'
        ($request[8..19] -join ',') | Should -Be ($txid -join ',')
    }

    It 'decodes XOR-MAPPED-ADDRESS after a padded unknown attribute' {
        # SOFTWARE "abc" (length 3, one padding byte), then XOR-MAPPED-ADDRESS 198.51.100.58:54321.
        $software = [byte[]](0x80, 0x22, 0x00, 0x03, 0x61, 0x62, 0x63, 0x00)
        $xorMapped = [byte[]](0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0xF5, 0x23, 0xE7, 0x21, 0xC0, 0x78)
        $response = New-StunResponse $txid ($software + $xorMapped)

        ConvertFrom-StunResponse -Response $response -TransactionId $txid | Should -Be '198.51.100.58'
    }

    It 'falls back to MAPPED-ADDRESS' {
        $mapped = [byte[]](0x00, 0x01, 0x00, 0x08, 0x00, 0x01, 0x1F, 0x90, 10, 0, 0, 1)
        $response = New-StunResponse $txid $mapped

        ConvertFrom-StunResponse -Response $response -TransactionId $txid | Should -Be '10.0.0.1'
    }

    It 'ignores an answer to someone else''s transaction' {
        $xorMapped = [byte[]](0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0xF5, 0x23, 0xE7, 0x21, 0xC0, 0x78)
        $response = New-StunResponse ([byte[]](12..23)) $xorMapped

        ConvertFrom-StunResponse -Response $response -TransactionId $txid | Should -BeNullOrEmpty
    }
}

Describe 'Get-GeneralExitResult' {
    It 'fails on a blocked country' {
        (Get-GeneralExitResult -Trace (New-Trace '192.0.2.1' 'RU') -BlockedCountry $Blocked).Status | Should -Be 'FAIL'
    }

    It 'warns when the exit is not the expected server' {
        $result = Get-GeneralExitResult -Trace (New-Trace '198.51.100.58' 'DE') -ExpectedIp '203.0.113.10' -BlockedCountry $Blocked
        $result.Status | Should -Be 'WARN'
    }

    It 'reports UNKNOWN, not OK, when the probe failed' {
        (Get-GeneralExitResult -Trace $null -ProbeError 'timeout' -BlockedCountry $Blocked).Status | Should -Be 'UNKNOWN'
    }
}

Describe 'Get-AiEdgeResult' {
    It 'fails when the service sees a blocked country' {
        $result = Get-AiEdgeResult -Name 'claude.ai' -Trace (New-Trace '192.0.2.1' 'RU') -GeneralIp '192.0.2.1' -BlockedCountry $Blocked
        $result.Status | Should -Be 'FAIL'
    }

    It 'warns about Cloudflare WARP and a different address' {
        $result = Get-AiEdgeResult -Name 'claude.ai' -Trace (New-Trace '203.0.113.15' 'DE' 'on') -GeneralIp '198.51.100.58' -BlockedCountry $Blocked

        $result.Status | Should -Be 'WARN'
        $result.Detail | Should -Match 'WARP'
        $result.Detail | Should -Match '198\.51\.100\.58'
    }

    It 'passes when the service sees the general exit' {
        $result = Get-AiEdgeResult -Name 'chatgpt.com' -Trace (New-Trace '198.51.100.58' 'DE') -GeneralIp '198.51.100.58' -BlockedCountry $Blocked
        $result.Status | Should -Be 'OK'
    }
}

Describe 'Get-DnsResult' {
    It 'fails when the resolver passes a subnet other than the exit' {
        $result = Get-DnsResult -Resolvers @('203.0.113.145') -ClientSubnet '192.0.2.0/24' -ExitIp '198.51.100.58' `
            -ResolverCountries @{ '203.0.113.145' = 'US' } -BlockedCountry $Blocked
        $result.Status | Should -Be 'FAIL'
    }

    It 'fails when the resolver is in a blocked country' {
        $result = Get-DnsResult -Resolvers @('192.0.2.8') -ExitIp '198.51.100.58' `
            -ResolverCountries @{ '192.0.2.8' = 'RU' } -BlockedCountry $Blocked
        $result.Status | Should -Be 'FAIL'
    }

    It 'passes a foreign resolver whose subnet is the exit' {
        $result = Get-DnsResult -Resolvers @('203.0.113.145') -ClientSubnet '198.51.100.0/24' -ExitIp '198.51.100.58' `
            -ResolverCountries @{ '203.0.113.145' = 'US' } -BlockedCountry $Blocked
        $result.Status | Should -Be 'OK'
    }

    It 'treats Fake DNS addresses as resolved inside the tunnel' {
        (Get-DnsResult -Resolvers @('198.18.0.7') -ExitIp '198.51.100.58' -BlockedCountry $Blocked).Status | Should -Be 'OK'
    }

    It 'reports UNKNOWN when the resolver country is unknown' {
        $result = Get-DnsResult -Resolvers @('203.0.113.145') -ExitIp '198.51.100.58' `
            -ResolverCountries @{ '203.0.113.145' = '' } -BlockedCountry $Blocked
        $result.Status | Should -Be 'UNKNOWN'
    }
}

Describe 'Get-UdpResult' {
    It 'passes when UDP leaves as the exit IP' {
        (Get-UdpResult -MappedIp '198.51.100.58' -ExitIp '198.51.100.58').Status | Should -Be 'OK'
    }

    It 'warns when UDP leaves elsewhere' {
        (Get-UdpResult -MappedIp '203.0.113.15' -ExitIp '198.51.100.58').Status | Should -Be 'WARN'
    }

    It 'passes on no answer: closed UDP leaks nothing' {
        (Get-UdpResult -MappedIp '' -ExitIp '203.0.113.20').Status | Should -Be 'OK'
    }

    It 'passes on no answer when UDP is blocked on purpose' {
        (Get-UdpResult -MappedIp '' -ExitIp '203.0.113.20' -Blocked).Status | Should -Be 'OK'
    }

    It 'fails when UDP answers although it should be blocked' {
        $result = Get-UdpResult -MappedIp '203.0.113.10' -ExitIp '203.0.113.20' -Blocked
        $result.Status | Should -Be 'FAIL'
        $result.Detail | Should -Match '203\.0\.113\.10'
    }
}

Describe 'Import-CheckSetting' {
    It 'gives nothing without a file' {
        (Import-CheckSetting -Path (Join-Path $TestDrive 'none.psd1')).Count | Should -Be 0
    }

    It 'reads the expected IP and the UDP block' {
        $path = Join-Path $TestDrive 'check-exit.settings.psd1'
        "@{ ExpectedIp = '203.0.113.20'; UdpBlocked = `$true; Other = 'ignored' }" | Set-Content $path
        $settings = Import-CheckSetting -Path $path

        $settings.ExpectedIp | Should -Be ([ipaddress]'203.0.113.20')
        $settings.UdpBlocked | Should -BeTrue
        $settings.ContainsKey('Other') | Should -BeFalse
    }
}

Describe 'Get-BypassResult' {
    It 'fails and names every leak' {
        $result = Get-BypassResult -PhysicalIp '192.168.1.81' -IsTcpOpen $true -UdpMappedIp '192.0.2.5' -AnsweringDns @('192.168.1.1')

        $result.Status | Should -Be 'FAIL'
        $result.Detail | Should -Match 'TCP'
        $result.Detail | Should -Match '192\.0\.2\.5'
        $result.Detail | Should -Match '192\.168\.1\.1'
    }

    It 'passes when everything past the tunnel is blocked' {
        (Get-BypassResult -PhysicalIp '192.168.1.81' -IsTcpOpen $false -UdpMappedIp '' -AnsweringDns @()).Status | Should -Be 'OK'
    }
}

Describe 'Get-Ipv6Result' {
    It 'passes when the PC has no global IPv6' {
        (Get-Ipv6Result -Trace $null -HasGlobalIpv6 $false -BlockedCountry $Blocked).Status | Should -Be 'OK'
    }

    It 'reports UNKNOWN when a global IPv6 exists but the probe failed' {
        (Get-Ipv6Result -Trace $null -HasGlobalIpv6 $true -BlockedCountry $Blocked).Status | Should -Be 'UNKNOWN'
    }

    It 'fails when IPv6 leaves from a blocked country' {
        (Get-Ipv6Result -Trace (New-Trace '2a00:1::1' 'RU') -HasGlobalIpv6 $true -ExitCountry 'DE' -BlockedCountry $Blocked).Status |
            Should -Be 'FAIL'
    }
}

Describe 'Get-TimeZoneResult' {
    It 'warns about the Moscow time zone' {
        (Get-TimeZoneResult -TimeZoneId 'Russian Standard Time').Status | Should -Be 'WARN'
    }

    It 'passes a European time zone' {
        (Get-TimeZoneResult -TimeZoneId 'W. Europe Standard Time').Status | Should -Be 'OK'
    }
}

Describe 'Get-RegionSubtag' {
    It 'reads <Expected> from <Tag>' -ForEach @(
        @{ Tag = 'ru-RU'; Expected = 'RU' }
        @{ Tag = 'ru'; Expected = '' }
        @{ Tag = 'sr-Latn-RS'; Expected = 'RS' }
        @{ Tag = 'en_us'; Expected = 'US' }
    ) {
        Get-RegionSubtag $Tag | Should -Be $Expected
    }
}

Describe 'Get-PreferencesLanguage' {
    It 'reads <Expected> from <Text>' -ForEach @(
        @{ Text = '{"intl":{"selected_languages":"ru-RU,ru,en-US,en"}}'; Expected = 'ru-RU,ru,en-US,en' }   # a new profile
        @{ Text = '{"intl":{"accept_languages":"ru,en","selected_languages":"ru-RU,ru"}}'; Expected = 'ru-RU,ru' }
        @{ Text = '{"intl":{"accept_languages":"ru,en"}}'; Expected = 'ru,en' }
        @{ Text = '{"account_values":{"intl":{"selected_languages":"ru,en-US"}},"intl":{"selected_languages":"ru-RU,ru"}}'; Expected = 'ru,en-US' }   # the account wins
        @{ Text = '{}'; Expected = '' }
    ) {
        Get-PreferencesLanguage $Text | Should -Be $Expected
    }
}

Describe 'Get-LanguageResult' {
    It 'warns when a profile names a blocked country and lists the tag' {
        $languages = [ordered]@{ 'Chrome/Default' = 'ru,en,en-US,ru-RU'; 'Chrome/Profile 9' = 'ru-RU,ru,en-US,en' }

        $result = Get-LanguageResult -Languages $languages -BlockedCountry $Blocked

        $result.Status | Should -Be 'WARN'
        $result.Detail | Should -Match '\(ru-RU\)'
        $result.Detail | Should -Match 'Profile 9'
    }

    It 'passes plain "ru": a language, not a country' {
        (Get-LanguageResult -Languages ([ordered]@{ 'Chrome/Default' = 'ru,en-US,en' }) -BlockedCountry $Blocked).Status |
            Should -Be 'OK'
    }

    It 'reports UNKNOWN when no browser profile was found' {
        (Get-LanguageResult -Languages ([ordered]@{}) -BlockedCountry $Blocked).Status | Should -Be 'UNKNOWN'
    }
}

Describe 'Get-WindowsLocaleResult' {
    It 'passes a Russian Windows whose apps send plain ru: the display language reaches no site' {
        $result = Get-WindowsLocaleResult -AppLanguages 'ru', 'en-US' -ClaudeLocale 'ru' -DisplayLanguage 'ru-RU' -GeoId 203 -BlockedCountry $Blocked

        $result.Status | Should -Be 'OK'
        $result.Detail | Should -Match 'Claude Desktop: ru'
        $result.Detail | Should -Match 'Russia reach no site'
    }

    It 'warns when the preferred languages name the country' {
        $result = Get-WindowsLocaleResult -AppLanguages 'ru-RU', 'en-US' -ClaudeLocale 'en-US' -DisplayLanguage 'ru-RU' -GeoId 94 -BlockedCountry $Blocked

        $result.Status | Should -Be 'WARN'
        $result.Detail | Should -Match 'ru-RU'
    }

    It 'warns when the app language names the country' {
        (Get-WindowsLocaleResult -AppLanguages 'en-US' -ClaudeLocale 'ru-RU' -DisplayLanguage 'en-US' -GeoId 94 -BlockedCountry $Blocked).Status |
            Should -Be 'WARN'
    }

    It 'is unknown when nothing could be read' {
        (Get-WindowsLocaleResult -DisplayLanguage 'ru-RU' -GeoId 94 -BlockedCountry $Blocked).Status | Should -Be 'UNKNOWN'
    }
}

Describe 'Get-ExitCodeForResult' {
    It 'returns 2 when anything failed' {
        Get-ExitCodeForResult @((New-CheckResult -Check 'a' -Status 'OK' -Detail 'x'), (New-CheckResult -Check 'b' -Status 'FAIL' -Detail 'y')) | Should -Be 2
    }

    It 'returns 1 for UNKNOWN: unconfirmed is not OK' {
        Get-ExitCodeForResult @((New-CheckResult -Check 'a' -Status 'OK' -Detail 'x'), (New-CheckResult -Check 'b' -Status 'UNKNOWN' -Detail 'y')) | Should -Be 1
    }

    It 'returns 0 when all passed' {
        Get-ExitCodeForResult @((New-CheckResult -Check 'a' -Status 'OK' -Detail 'x')) | Should -Be 0
    }
}

Describe 'Test-PrivateIPv4' {
    It 'recognises <Address> as private: <Expected>' -ForEach @(
        @{ Address = '192.168.1.1'; Expected = $true }
        @{ Address = '172.19.0.2'; Expected = $true }
        @{ Address = '172.32.0.1'; Expected = $false }
        @{ Address = '1.1.1.1'; Expected = $false }
    ) {
        Test-PrivateIPv4 $Address | Should -Be $Expected
    }
}
