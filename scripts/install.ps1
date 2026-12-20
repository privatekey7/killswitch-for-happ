#Requires -Version 5.1
<#
.SYNOPSIS
    Installs Kill Switch for Happ from the unpacked release archive: ks.exe (the kill switch),
    the SYSTEM task that turns it on at startup and logon, and the tray icon KillSwitchTray.exe.

.DESCRIPTION
    Runs on the built-in Windows PowerShell 5.1, as Administrator. Needs the .NET 10 Desktop
    Runtime (x64); offers to install it with winget when it is missing.

    Install:
      - copies ks.exe and KillSwitchTray.exe from this folder to
        Program Files\HappKillSwitch\killswitch\, where no user can replace the program SYSTEM runs
        or the one the tray elevates; check-exit.ps1 goes along for the tray's leak report;
      - creates ProgramData\HappKillSwitch for its log, writable by SYSTEM and Administrators only;
      - registers the task "Kill Switch for Happ": SYSTEM, at startup and at logon,
        runs 'ks.exe enable --boot'. Signed-in users may run it (the tray's Enable button)
        but not change it; it takes no input;
      - runs the task once and shows the log: from this moment traffic outside the Happ tunnel is blocked;
      - starts the tray at every logon (HKLM Run) and now, as the signed-in user, not elevated;
      - writes the leak report's defaults for this PC (-ExpectedIp, -UdpBlocked) next to it.

    Uninstall removes the filters (internet works without Happ again), then the task, the tray
    and the files. -KeepFilters leaves the filters in place: no traffic outside the tunnel
    until 'ks.exe remove' is run by some other copy.

.EXAMPLE
    .\install.ps1
    .\install.ps1 -ExpectedIp 203.0.113.20 -UdpBlocked   # exit IP of your VPN server; it drops UDP on purpose
    .\install.ps1 Uninstall
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '',
    Justification = 'Interactive admin script.')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Position = 0)]
    [ValidateSet('Install', 'Uninstall')]
    [string]$Action = 'Install',

    # Exit IP the leak report expects (your VPN server); any other is a warning.
    [ipaddress]$ExpectedIp,

    # Your VPN server drops UDP for this PC on purpose: no UDP is the expected result of the report.
    [switch]$UdpBlocked,

    # Install even when the Happ tunnel is not up (no internet until it is).
    [switch]$Force,

    # Uninstall: leave the filters as they are.
    [switch]$KeepFilters
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'lib\KillSwitchTask.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'lib\PhysicalPath.psm1') -Force   # $TunIfType

$LogPath = Join-Path $KsLogDir 'killswitch.log'
$RunetTaskName = 'Kill Switch for Happ Runet proxy'

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-Platform {
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Kill Switch for Happ needs 64-bit Windows.' }
    # 32-bit PowerShell sees Program Files (x86) and another registry view.
    if (-not [Environment]::Is64BitProcess) {
        throw 'Run the 64-bit PowerShell: C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe.'
    }
    if (-not (Test-Admin)) { throw 'Run PowerShell as Administrator.' }
}

function Get-ReleaseFile {
    $files = 'ks.exe', 'KillSwitchTray.exe', 'check-exit.ps1', 'lib\PhysicalPath.psm1' |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    $missing = @($files | Where-Object { -not (Test-Path -LiteralPath $_) })
    if ($missing) {
        throw "Not found: $($missing -join ', '). Run install.ps1 from the unpacked release archive."
    }
    $files
}

function Assert-Runtime {
    $missing = @(Get-KsMissingRuntime)
    if (-not $missing) { return }
    Write-Host ".NET 10 Desktop Runtime (x64) is not installed: ks.exe and the tray need it." -ForegroundColor Yellow
    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
    if ($winget -and $PSCmdlet.ShouldContinue("Install it now with winget ($KsRuntimeWingetId)?", '.NET 10 Desktop Runtime')) {
        & $winget.Source install --id $KsRuntimeWingetId --exact --source winget
        if ($LASTEXITCODE -ne 0) { throw "winget could not install $KsRuntimeWingetId; see the output above." }
        $missing = @(Get-KsMissingRuntime)
    }
    if ($missing) {
        throw "Still missing: $($missing -join ', '). Install .NET 10 Desktop Runtime x64 from $KsRuntimeUrl and run install.ps1 again."
    }
}

function Assert-Happ {
    # ks.exe finds Happ by its service, else in the default folder.
    $service = Get-Service HappService -ErrorAction SilentlyContinue
    if (-not $service -and -not (Test-Path 'C:\Program Files\FlyFrogLLC\Happ')) { throw 'Happ is not installed. Install Happ first.' }
    $tunnel = @(Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceType -eq $TunIfType })
    if ($tunnel -or $Force) { return }
    $question = 'The Happ tunnel is not up (Happ off or not in TUN mode). The kill switch goes on now, ' +
        'so this PC has no internet until Happ connects in TUN mode. Continue?'
    if (-not $PSCmdlet.ShouldContinue($question, 'Happ is not connected')) { throw 'Cancelled: connect Happ in TUN mode and run install.ps1 again.' }
}

function Stop-KsTask {
    $task = Get-ScheduledTask -TaskName $KsTaskName -ErrorAction SilentlyContinue
    if ($task -and $task.State -eq 'Running') { Stop-ScheduledTask -TaskName $KsTaskName }
}

function Stop-KsTray {
    Get-Process KillSwitchTray -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $KsTrayExePath } |
        Stop-Process -Force
}

function Copy-Program([string[]]$Files) {
    $null = New-Item -ItemType Directory -Force $KsInstallDir   # inherits Program Files rights: users read only
    $null = New-Item -ItemType Directory -Force (Join-Path $KsInstallDir 'lib')
    # check-exit.ps1 imports lib\PhysicalPath.psm1 next to itself.
    foreach ($file in $Files) {
        $target = if ($file -like '*.psm1') { Join-Path $KsInstallDir 'lib' } else { $KsInstallDir }
        Copy-Item -LiteralPath $file -Destination $target -Force
    }
    # Copies keep the download mark of the archive: without it SmartScreen does not stop the tray at logon.
    Get-ChildItem -LiteralPath $KsInstallDir -Recurse -File | Unblock-File
    Set-Content -LiteralPath $KsCheckSettingsPath -Value (New-KsCheckSettingText -ExpectedIp $ExpectedIp -UdpBlocked:$UdpBlocked) `
        -NoNewline -Encoding UTF8
}

function Register-KsTray {
    $null = New-Item -Path $KsTrayRunKey -Force -ErrorAction SilentlyContinue
    Set-ItemProperty -Path $KsTrayRunKey -Name $KsTrayRunName -Value (Get-KsTrayRunCommand)
}

function Start-KsTrayAsUser {
    # This shell is elevated: Explorer starts the tray with the signed-in user's normal rights.
    Start-Process (Join-Path $env:SystemRoot 'explorer.exe') -ArgumentList "`"$KsTrayExePath`""
}

function New-LogDir {
    # Always fresh: a folder made earlier by someone else could hold a planted link.
    if (Test-Path $KsLogDir) { Remove-Item $KsLogDir -Recurse -Force }
    $null = New-Item -ItemType Directory $KsLogDir
    $acl = Get-Acl $KsLogDir
    $acl.SetSecurityDescriptorSddlForm($KsLogDirSddl)
    Set-Acl $KsLogDir $acl
}

function Wait-KsTask([datetime]$Since) {
    # Until this run has started and finished: right after Start-ScheduledTask the state may still be Ready.
    for ($i = 0; $i -lt 400; $i++) {
        Start-Sleep -Seconds 1
        $info = Get-ScheduledTaskInfo -TaskName $KsTaskName
        if ($info.LastRunTime -ge $Since -and (Get-ScheduledTask -TaskName $KsTaskName).State -ne 'Running') { break }
    }
    (Get-ScheduledTaskInfo -TaskName $KsTaskName).LastTaskResult
}

function Invoke-Install {
    $files = Get-ReleaseFile
    Assert-Runtime
    Assert-Happ
    if (-not $PSCmdlet.ShouldProcess($KsInstallDir, 'Install ks.exe, the tray and the startup task')) { return }
    Stop-KsTask
    Stop-KsTray
    Copy-Program $files
    New-LogDir
    Register-KsTask
    Register-KsTray
    Write-Host "Installed: $KsExePath, task '$KsTaskName' (startup, logon, users may run it)."
    Write-Host "Installed: $KsTrayExePath, started at every logon."

    Write-Host 'Turning the kill switch on...'
    $since = (Get-Date).AddSeconds(-1)
    Start-ScheduledTask -TaskName $KsTaskName
    $result = Wait-KsTask $since
    if (Test-Path $LogPath) { Get-Content $LogPath -Tail 20 | ForEach-Object { Write-Host "  $_" } }
    $color = if ($result -eq 0) { 'Green' } else { 'Yellow' }
    $meaning = switch ($result) { 0 { 'OK' } 1 { 'not proven, see the log above' } default { 'failure, see the log above' } }
    Write-Host "Task result: $result ($meaning)" -ForegroundColor $color

    Start-KsTrayAsUser
    Write-Host 'Tray started: a shield icon near the clock.'
    Write-Host "To get the internet back without Happ: '$KsExePath' remove (as Administrator), or double-click uninstall.cmd."
}

function Invoke-Uninstall {
    if (-not $PSCmdlet.ShouldProcess($KsInstallDir, 'Remove the kill switch, the tray and the startup task')) { return }
    if (Get-ScheduledTask -TaskName $RunetTaskName -ErrorAction SilentlyContinue) {
        Write-Host "The Runet window is installed: remove it too with .\runet.ps1 Uninstall." -ForegroundColor Yellow
    }
    Stop-KsTask
    Stop-KsTray
    if ($KeepFilters) {
        Write-Host 'Filters left in place: no traffic outside the Happ tunnel until they are removed.' -ForegroundColor Yellow
    } elseif (Test-Path -LiteralPath $KsExePath) {
        & $KsExePath remove
        if ($LASTEXITCODE -ne 0) { throw "ks.exe remove failed (exit $LASTEXITCODE): files are left so you can retry." }
    }
    Remove-ItemProperty -Path $KsTrayRunKey -Name $KsTrayRunName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $KsTaskName -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item $KsInstallDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $KsLogDir -Recurse -Force -ErrorAction SilentlyContinue
    $parent = Split-Path $KsInstallDir
    if ((Test-Path $parent) -and -not (Get-ChildItem -LiteralPath $parent -Force)) { Remove-Item -LiteralPath $parent }
    Write-Host 'Kill Switch for Happ removed.'
}

Assert-Platform
switch ($Action) {
    'Install' { Invoke-Install }
    'Uninstall' { Invoke-Uninstall }
}
