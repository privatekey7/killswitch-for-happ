#Requires -Version 5.1
<#
.SYNOPSIS
    Setup runs this hidden, as Administrator, right after it has copied the programs: the log folder,
    the startup task and the leak report settings; then it turns the kill switch on.

.DESCRIPTION
    Runs from Program Files\HappKillSwitch\killswitch\, next to ks.exe. Setup copies the files,
    writes the tray's Run value (the "start with Windows" box), the Start menu entry and the uninstaller.

    - creates ProgramData\HappKillSwitch for the log, writable by SYSTEM and Administrators only;
    - registers the task "Kill Switch for Happ": SYSTEM, at startup and at logon, runs 'ks.exe enable --boot'.
      Signed-in users may run it (the tray's Enable button) but not change it;
    - with -Runet: copies the Runet window proxy from Happ and registers its task; without it, removes both;
    - writes the leak report's defaults for this PC (-ExpectedIp, -UdpBlocked); without them an update
      keeps the ones already there;
    - runs the task and waits up to WaitSeconds for its result.

    Exit code, for Setup's last page: the task's result (0 on and proven, 1 on and not proven, 2 failure),
    3 when the task still waits for the Happ tunnel, 10 when this script failed (see ErrorFile).

.EXAMPLE
    .\configure.ps1 -ExpectedIp 203.0.113.20 -UdpBlocked   # exit IP of your VPN server; it drops UDP on purpose
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    # Exit IP the leak report expects (your VPN server); any other is a warning. Empty: no check.
    [string]$ExpectedIp = '',

    # Your VPN server drops UDP for this PC on purpose: no UDP is the expected result of the report.
    [switch]$UdpBlocked,

    # The Runet window: Russian sites with the home IP (Setup's box).
    [switch]$Runet,

    [ValidateRange(5, 600)]
    [int]$WaitSeconds = 60,

    [string]$ErrorFile = (Join-Path $env:TEMP 'HappKillSwitch-setup.log')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$StillWaiting = 3
$Failed = 10

function New-LogDir {
    # Always fresh: a folder made earlier by someone else could hold a planted link.
    if (Test-Path $KsLogDir) { Remove-Item $KsLogDir -Recurse -Force }
    $null = New-Item -ItemType Directory $KsLogDir
    $acl = Get-Acl $KsLogDir
    $acl.SetSecurityDescriptorSddlForm($KsLogDirSddl)
    Set-Acl $KsLogDir $acl
}

function Write-CheckSetting {
    if (-not $ExpectedIp -and -not $UdpBlocked -and (Test-Path -LiteralPath $KsCheckSettingsPath)) { return }
    $ip = $null
    if ($ExpectedIp) { $ip = [ipaddress]$ExpectedIp }
    Set-Content -LiteralPath $KsCheckSettingsPath -Value (New-KsCheckSettingText -ExpectedIp $ip -UdpBlocked:$UdpBlocked) `
        -NoNewline -Encoding UTF8
}

function Write-SetupError($ErrorRecord) {
    "$(Get-Date -Format s) $($ErrorRecord.Exception.Message)`r`n$($ErrorRecord.ScriptStackTrace)" |
        Set-Content -LiteralPath $ErrorFile -Encoding UTF8
}

function Remove-Runet {
    Stop-ScheduledTask -TaskName $KsRunetTaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $KsRunetTaskName -Confirm:$false -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $KsRunetDir) { Remove-Item -LiteralPath $KsRunetDir -Recurse -Force }
}

function Set-Runet {
    # Before the kill switch goes on: it lets the proxy out only if the file is already there.
    # An optional extra: its failure must not leave the PC without the kill switch.
    try {
        if (-not $Runet) { Remove-Runet; return }
        & $KsExePath runet-install
        if ($LASTEXITCODE -ne 0) { throw "ks.exe runet-install: exit $LASTEXITCODE" }
        Register-KsTask -Runet
        Start-ScheduledTask -TaskName $KsRunetTaskName
    } catch {
        Write-SetupError $_
    }
}

function Start-KsTaskAndWait {
    # Right after the start the state may still be Ready: wait until this run has started and finished.
    $since = (Get-Date).AddSeconds(-1)
    Start-ScheduledTask -TaskName $KsTaskName
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 1
        $info = Get-ScheduledTaskInfo -TaskName $KsTaskName
        if ($info.LastRunTime -ge $since -and (Get-ScheduledTask -TaskName $KsTaskName).State -ne 'Running') {
            return [int]$info.LastTaskResult
        }
    }
    # The filters went on in the first second; the task keeps waiting for Happ in the background.
    $StillWaiting
}

try {
    Import-Module (Join-Path $PSScriptRoot 'lib\KillSwitchTask.psm1') -Force
    if (-not (Test-Path -LiteralPath $KsExePath)) { throw "Not installed: $KsExePath" }
    if (-not $PSCmdlet.ShouldProcess($KsTaskName, 'Register the startup task and turn the kill switch on')) { exit 0 }
    New-LogDir
    Write-CheckSetting
    Set-Runet
    Register-KsTask
    exit (Start-KsTaskAndWait)
} catch {
    Write-SetupError $_
    exit $Failed
}
