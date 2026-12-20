# Pester 5+: Invoke-Pester .\tests\powershell
BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\..\scripts\lib\Runet.psm1') -Force
}

Describe 'New-RunetConfig' {
    BeforeAll {
        $config = New-RunetConfig -Interface 'Ethernet' -Port 10818
    }

    It 'listens on loopback only' {
        $config.inbounds | Should -HaveCount 1
        $config.inbounds[0].listen | Should -Be '127.0.0.1'
        $config.inbounds[0].port | Should -Be 10818
    }

    It 'binds every outgoing socket to the physical adapter' {
        $config.outbounds | Should -HaveCount 1
        $config.outbounds[0].protocol | Should -Be 'freedom'
        $config.outbounds[0].streamSettings.sockopt.interface | Should -Be 'Ethernet'
    }

    It 'does not relay UDP' {
        $config.inbounds[0].settings.udp | Should -BeFalse
    }

    It 'resolves IPv4 only, through Russian DNS' {
        $config.dns.queryStrategy | Should -Be 'UseIPv4'
        $config.outbounds[0].streamSettings.sockopt.domainStrategy | Should -Be 'UseIPv4'
    }

    It 'asks Yandex over HTTPS: the kill switch blocks port 53 outside the tunnel' {
        $config.dns.servers | Should -HaveCount 1
        $config.dns.servers[0] | Should -BeLike 'https://*'
        $config.dns.servers[0] | Should -Not -BeLike 'https+local://*'
        $config.dns.hosts.'common.dot.dns.yandex.net' | Should -Contain '77.88.8.8'
    }

    It 'serializes to JSON that keeps the arrays' {
        $json = $config | ConvertTo-Json -Depth 8 | ConvertFrom-Json
        @($json.inbounds) | Should -HaveCount 1
        @($json.dns.servers) | Should -HaveCount 1
        @($json.dns.hosts.'common.dot.dns.yandex.net') | Should -HaveCount 2
    }
}

Describe 'Test-RunetTrace' {
    It 'accepts a Russian exit' {
        Test-RunetTrace "fl=1`nip=192.0.2.37`nloc=RU`nwarp=off" | Should -BeTrue
    }

    It 'rejects the tunnel exit' {
        Test-RunetTrace "ip=203.0.113.20`nloc=DE" | Should -BeFalse
    }

    It 'rejects an empty answer' {
        Test-RunetTrace '' | Should -BeFalse
    }

    It 'rejects a page without an IP' {
        Test-RunetTrace '<html>loc=RU</html>' | Should -BeFalse
    }
}
