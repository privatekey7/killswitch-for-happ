#Requires -Version 5.1
<#
.SYNOPSIS
    Runet proxy: SOCKS5 on 127.0.0.1:10818 that goes out with the home (Russian) IP,
    past the Happ tunnel. Install the chrome-runet extension into a separate Chrome profile.

.DESCRIPTION
    Install (as Administrator, with Happ connected):
      - copies Happ's core\xray.exe to Program Files\HappKillSwitch\runet\xray-runet.exe;
      - writes its config: every outgoing socket bound to the current physical adapter;
      - registers a scheduled task that keeps it running from Windows startup;
      - re-applies the kill switch, which lets this exe out past the tunnel;
      - checks that the proxy exits in Russia.
    Re-run Install after switching the PC to another adapter (Ethernet <-> Wi-Fi).

.EXAMPLE
    .\runet.ps1 Install
    .\runet.ps1 Uninstall
#>
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '',
    Justification = 'Interactive admin script.')]
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('Install', 'Uninstall')]
    [string]$Action
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'lib\PhysicalPath.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'lib\Runet.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'lib\KillSwitchTask.psm1') -Force   # $KsExePath

$TaskName = 'Kill Switch for Happ Runet proxy'
$TraceUri = 'https://www.cloudflare.com/cdn-cgi/trace'

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-HappXray {
    $svc = Get-CimInstance Win32_Service -Filter "Name='HappService'" -ErrorAction SilentlyContinue
    $dir = if ($svc -and $svc.PathName) { Split-Path ($svc.PathName.Trim('"')) } else { 'C:\Program Files\FlyFrogLLC\Happ' }
    $exe = Join-Path $dir 'core\xray.exe'
    if (-not (Test-Path $exe)) { throw "Happ xray not found: $exe" }
    $exe
}

function Stop-RunetProxy {
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    Get-Process xray-runet -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $RunetExePath } |
        Stop-Process -Force
}

function Invoke-KillSwitchIfOn {
    # Re-applies the filters so the Runet exe gets (or loses) its exception.
    if (-not (Test-Path $KsExePath)) {
        Write-Host 'Kill switch is not installed: nothing to re-apply.' -ForegroundColor Yellow
        return
    }
    & $KsExePath status | Out-Null
    if ($LASTEXITCODE -eq 2) {
        Write-Host 'Kill switch is OFF: the exception will apply on the next Enable.' -ForegroundColor Yellow
        return
    }
    & $KsExePath enable
    if ($LASTEXITCODE -eq 2) { throw 'Kill switch re-enable failed; see the output above.' }
}

function Assert-RunetExit {
    $text = ''
    for ($i = 0; $i -lt 10 -and -not (Test-RunetTrace $text); $i++) {
        Start-Sleep -Seconds 1
        $text = (& curl.exe -s -m 10 --socks5-hostname "127.0.0.1:$RunetProxyPort" $TraceUri) -join "`n"
    }
    if (-not (Test-RunetTrace $text)) {
        $seen = ($text -split "`n" | Where-Object { $_ -match '^(ip|loc)=' }) -join ', '
        throw "Proxy does not exit in Russia ($(if ($seen) { $seen } else { 'no answer' }))."
    }
    Write-Host "Runet proxy 127.0.0.1:$RunetProxyPort exits as $(($text -split "`n" | Where-Object { $_ -match '^ip=' }) -replace '^ip=') RU" -ForegroundColor Green
}

function Invoke-Install {
    $route = Get-PhysicalRoute
    if (-not $route) { throw 'No physical network adapter with a default route.' }
    $interface = (Get-NetAdapter -InterfaceIndex $route.ifIndex).Name
    if (-not $PSCmdlet.ShouldProcess($RunetDir, "Install Runet proxy via '$interface'")) { return }

    Stop-RunetProxy
    $null = New-Item -ItemType Directory -Force $RunetDir
    Copy-Item (Get-HappXray) $RunetExePath -Force
    $json = New-RunetConfig -Interface $interface | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText($RunetConfigPath, $json, (New-Object Text.UTF8Encoding $false))   # xray rejects a BOM

    # SYSTEM, from startup, no window; restarted if it ever exits.
    $action = New-ScheduledTaskAction -Execute $RunetExePath -Argument "run -c `"$RunetConfigPath`""
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 `
        -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    $null = Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal `
        -Settings $settings -Force
    Start-ScheduledTask -TaskName $TaskName
    Write-Host "Installed: $RunetExePath via '$interface', task '$TaskName'"

    Invoke-KillSwitchIfOn
    Assert-RunetExit
}

function Invoke-Uninstall {
    if (-not $PSCmdlet.ShouldProcess($RunetDir, 'Remove Runet proxy')) { return }
    Stop-RunetProxy
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item $RunetDir -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-KillSwitchIfOn
    Write-Host 'Runet proxy removed.'
}

if (-not (Test-Admin)) { throw 'Run as Administrator.' }
switch ($Action) {
    'Install' { Invoke-Install }
    'Uninstall' { Invoke-Uninstall }
}
