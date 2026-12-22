# Paths, rights and the SYSTEM task of ks.exe; used by configure.ps1, which Setup runs.

Set-StrictMode -Version Latest

# Admin-only folder: SYSTEM runs this exe, so no user may replace it.
$KsInstallDir = Join-Path $env:ProgramFiles 'HappKillSwitch\killswitch'
$KsExePath = Join-Path $KsInstallDir 'ks.exe'
# The tray runs as the user; it elevates ks.exe from this folder for "turn off".
$KsTrayExePath = Join-Path $KsInstallDir 'KillSwitchTray.exe'
# Started at every user's logon when Setup's "start with Windows" box is on (Setup writes it).
# HKLM: a user cannot point it at another program.
$KsTrayRunKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$KsTrayRunName = 'Kill Switch for Happ tray'
# Defaults of the leak report the tray opens; in the admin-only folder, so no user can change them.
$KsCheckSettingsPath = Join-Path $KsInstallDir 'check-exit.settings.psd1'
$KsLogDir = Join-Path $env:ProgramData 'HappKillSwitch'
$KsTaskName = 'Kill Switch for Happ'
# Fixed: the task takes no input from whoever runs it.
$KsTaskArguments = 'enable --boot'
# The optional Runet window: its proxy, Happ's xray under our name, and the task that keeps it running.
$KsRunetDir = Join-Path $env:ProgramFiles 'HappKillSwitch\runet'
$KsRunetTaskName = 'Kill Switch for Happ Runet proxy'
$KsRunetTaskArguments = 'runet-proxy'

# Task: SYSTEM and Administrators full, signed-in users may only read and run it (GR GX), not change it.
# P: rights are not inherited from the Tasks folder.
$KsTaskSddl = 'D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;AU)'

# Log folder: SYSTEM writes, users only read. With the default ProgramData rights a user could swap
# the log for a link and make SYSTEM write into a system file.
$KsLogDirSddl = 'O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)'

function New-KsTaskDefinition {
    <#
    .SYNOPSIS
        Task definition (Task Scheduler COM): SYSTEM, at startup and at every logon, one instance.
    .DESCRIPTION
        At startup the kill switch goes on before anything else gets a chance; the logon trigger
        covers Fast Startup, where Windows resumes instead of booting. A second start while the first
        one still waits for the tunnel is ignored.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]$Service,
        [string]$ExePath = $KsExePath,
        # The Runet window proxy instead: runs all the time and is restarted if it fails.
        [switch]$Runet
    )
    $def = $Service.NewTask(0)
    $def.RegistrationInfo.Description = if ($Runet) {
        'Runs the proxy of the Runet window (home IP, past the VPN) of Kill Switch for Happ.'
    } else {
        'Turns the Kill Switch for Happ on at startup and logon; the tray runs it on demand.'
    }
    $def.RegistrationInfo.Author = 'Kill Switch for Happ'

    $def.Principal.UserId = 'S-1-5-18'   # SYSTEM
    $def.Principal.LogonType = 5         # TASK_LOGON_SERVICE_ACCOUNT
    $def.Principal.RunLevel = 1          # TASK_RUNLEVEL_HIGHEST

    $null = $def.Triggers.Create(8)      # TASK_TRIGGER_BOOT
    $null = $def.Triggers.Create(9)      # TASK_TRIGGER_LOGON, any user

    $s = $def.Settings
    $s.MultipleInstances = 2             # TASK_INSTANCES_IGNORE_NEW
    if ($Runet) {
        $s.ExecutionTimeLimit = 'PT0S'   # no limit
        $s.RestartInterval = 'PT1M'
        $s.RestartCount = 999
    } else {
        $s.ExecutionTimeLimit = 'PT10M'  # waits up to 5 min for the tunnel
    }
    $s.DisallowStartIfOnBatteries = $false
    $s.StopIfGoingOnBatteries = $false
    $s.StartWhenAvailable = $true
    $s.Enabled = $true

    $action = $def.Actions.Create(0)     # TASK_ACTION_EXEC
    $action.Path = $ExePath
    $action.Arguments = if ($Runet) { $KsRunetTaskArguments } else { $KsTaskArguments }
    $def
}

function Get-KsTrayRunCommand {
    <#
    .SYNOPSIS
        The Run value: the tray exe in quotes, since Program Files has a space; no arguments.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([string]$ExePath = $KsTrayExePath)
    '"{0}"' -f $ExePath
}

function New-KsCheckSettingText {
    <#
    .SYNOPSIS
        check-exit.settings.psd1: the exit IP this PC must have and whether its UDP is closed on purpose.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([ipaddress]$ExpectedIp, [switch]$UdpBlocked)
    $ip = if ($ExpectedIp) { $ExpectedIp.ToString() } else { '' }
    "# Written by Setup (configure.ps1).`r`n@{`r`n    ExpectedIp = '$ip'`r`n    UdpBlocked = `$$([bool]$UdpBlocked)`r`n}`r`n"
}

function Register-KsTask {
    <#
    .SYNOPSIS
        Creates or replaces the task with the security descriptor that lets users run it.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([switch]$Runet)
    $name = if ($Runet) { $KsRunetTaskName } else { $KsTaskName }
    $service = New-Object -ComObject 'Schedule.Service'
    $service.Connect()
    $def = New-KsTaskDefinition -Service $service -Runet:$Runet
    if ($PSCmdlet.ShouldProcess($name, 'Register task')) {
        # 6 = TASK_CREATE_OR_UPDATE, 5 = TASK_LOGON_SERVICE_ACCOUNT
        $null = $service.GetFolder('\').RegisterTaskDefinition($name, $def, 6, 'SYSTEM', $null, 5, $KsTaskSddl)
    }
}

function Test-KsUserCanOnlyRun {
    <#
    .SYNOPSIS
        True when an SDDL gives non-admins nothing beyond read and execute.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][string]$Sddl)
    $sd = New-Object Security.AccessControl.RawSecurityDescriptor $Sddl
    $privileged = @('S-1-5-18', 'S-1-5-32-544')   # SYSTEM, Administrators
    # GENERIC_READ | GENERIC_EXECUTE, or FILE_GENERIC_READ | FILE_GENERIC_EXECUTE (0x1200a9).
    $readRun = @(0xA0000000L, 0x1200a9L)
    foreach ($ace in $sd.DiscretionaryAcl) {
        if ($privileged -contains $ace.SecurityIdentifier.Value) { continue }
        if ($ace.AceQualifier -ne 'AccessAllowed') { continue }
        $mask = [long]$ace.AccessMask -band 0xFFFFFFFFL   # AccessMask is a signed int
        if ($readRun -notcontains $mask) { return $false }
    }
    $true
}

Export-ModuleMember -Variable KsInstallDir, KsExePath, KsTrayExePath, KsTrayRunKey, KsTrayRunName, KsCheckSettingsPath,
    KsLogDir, KsTaskName, KsTaskArguments, KsRunetDir, KsRunetTaskName, KsTaskSddl, KsLogDirSddl -Function New-KsTaskDefinition,
    Register-KsTask, Get-KsTrayRunCommand, New-KsCheckSettingText, Test-KsUserCanOnlyRun
