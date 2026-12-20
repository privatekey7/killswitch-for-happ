# Pester 5+: Invoke-Pester .\tests\powershell
BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\..\scripts\lib\KillSwitchTask.psm1') -Force
}

Describe 'Install locations' {
    It 'puts ks.exe into Program Files, where users cannot write' {
        $KsExePath | Should -BeLike "$env:ProgramFiles\*\ks.exe"
    }

    It 'puts the tray next to ks.exe, so the program it elevates cannot be swapped' {
        $KsTrayExePath | Should -Be (Join-Path (Split-Path $KsExePath) 'KillSwitchTray.exe')
    }

    It 'starts the tray for every user from a key only admins can change' {
        $KsTrayRunKey | Should -BeLike 'HKLM:\*\CurrentVersion\Run'
    }

    It 'quotes the tray path in the Run value and passes no arguments' {
        Get-KsTrayRunCommand -ExePath 'C:\Program Files\HappKillSwitch\killswitch\KillSwitchTray.exe' |
            Should -BeExactly '"C:\Program Files\HappKillSwitch\killswitch\KillSwitchTray.exe"'
    }

    It 'keeps the leak report settings in the admin-only folder' {
        $KsCheckSettingsPath | Should -Be (Join-Path (Split-Path $KsExePath) 'check-exit.settings.psd1')
    }

    It 'writes report settings that read back as data' {
        $path = Join-Path $TestDrive 'check-exit.settings.psd1'
        New-KsCheckSettingText -ExpectedIp 203.0.113.20 -UdpBlocked | Set-Content $path -NoNewline
        $data = Import-PowerShellDataFile $path
        $data.ExpectedIp | Should -Be '203.0.113.20'
        $data.UdpBlocked | Should -BeTrue

        New-KsCheckSettingText | Set-Content $path -NoNewline
        $data = Import-PowerShellDataFile $path
        $data.ExpectedIp | Should -Be ''
        $data.UdpBlocked | Should -BeFalse
    }

    It 'keeps the log in ProgramData' {
        $KsLogDir | Should -BeLike "$env:ProgramData\*"
    }
}

Describe 'Task rights' {
    It 'lets signed-in users run the task but not change it' {
        Test-KsUserCanOnlyRun $KsTaskSddl | Should -BeTrue
    }

    It 'lets users only read the log folder' {
        Test-KsUserCanOnlyRun $KsLogDirSddl | Should -BeTrue
    }

    It 'does not inherit rights from the parent' {
        $KsTaskSddl | Should -Match '^D:P'
        $KsLogDirSddl | Should -Match 'D:P'
    }

    It 'catches a descriptor that lets users write' {
        Test-KsUserCanOnlyRun 'D:P(A;;FA;;;SY)(A;;GA;;;AU)' | Should -BeFalse
        Test-KsUserCanOnlyRun 'D:P(A;;FA;;;SY)(A;;GRGWGX;;;BU)' | Should -BeFalse
    }
}

Describe 'Task definition' {
    BeforeAll {
        $service = New-Object -ComObject 'Schedule.Service'
        $service.Connect()
        $def = New-KsTaskDefinition -Service $service -ExePath 'C:\Program Files\HappKillSwitch\killswitch\ks.exe'
    }

    It 'runs as SYSTEM with highest rights' {
        # Task Scheduler turns the SID into the localized account name (SYSTEM, СИСТЕМА ...).
        $user = $def.Principal.UserId
        $sid = if ($user -like 'S-1-*') { $user } else {
            ([Security.Principal.NTAccount]$user).Translate([Security.Principal.SecurityIdentifier]).Value
        }
        $sid | Should -Be 'S-1-5-18'
        $def.Principal.RunLevel | Should -Be 1
    }

    It 'starts at boot and at logon' {
        @($def.Triggers | ForEach-Object { $_.Type }) | Should -Be @(8, 9)
    }

    It 'runs the fixed command and nothing else' {
        $actions = @($def.Actions)
        $actions | Should -HaveCount 1
        $actions[0].Path | Should -Be 'C:\Program Files\HappKillSwitch\killswitch\ks.exe'
        $actions[0].Arguments | Should -Be 'enable --boot'
    }

    It 'never runs twice at once and outlives the 5-minute wait for the tunnel' {
        $def.Settings.MultipleInstances | Should -Be 2
        $def.Settings.ExecutionTimeLimit | Should -Be 'PT10M'
    }

    It 'is not held back by battery settings' {
        $def.Settings.DisallowStartIfOnBatteries | Should -BeFalse
        $def.Settings.StopIfGoingOnBatteries | Should -BeFalse
    }
}

Describe '.NET runtime check' {
    BeforeEach {
        $root = Join-Path $TestDrive ([guid]::NewGuid())
        function New-Framework([string]$Name, [string]$Version) {
            $null = New-Item -ItemType Directory -Force (Join-Path $root "shared\$Name\$Version")
        }
    }

    It 'finds nothing missing when both frameworks of .NET 10 are there' {
        New-Framework 'Microsoft.NETCore.App' '10.0.1'
        New-Framework 'Microsoft.WindowsDesktop.App' '10.0.1'
        @(Get-KsMissingRuntime -DotNetRoot $root) | Should -HaveCount 0
    }

    It 'names the desktop framework when only the base runtime is there' {
        New-Framework 'Microsoft.NETCore.App' '10.0.1'
        Get-KsMissingRuntime -DotNetRoot $root | Should -Be 'Microsoft.WindowsDesktop.App'
    }

    It 'does not take another major version for .NET 10' {
        New-Framework 'Microsoft.NETCore.App' '9.0.4'
        New-Framework 'Microsoft.NETCore.App' '100.0.0'
        New-Framework 'Microsoft.WindowsDesktop.App' '8.0.11'
        Get-KsMissingRuntime -DotNetRoot $root | Should -Be @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')
    }

    It 'reports both when there is no .NET at all' {
        Get-KsMissingRuntime -DotNetRoot (Join-Path $TestDrive 'nowhere') | Should -HaveCount 2
    }
}
