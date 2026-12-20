#Requires -Version 7.0
<#
.SYNOPSIS
    Builds Setup: KillSwitchForHapp-Setup-<version>.exe and its .sha256.

.DESCRIPTION
    ks.exe and the tray are published self-contained into one folder: .NET goes inside, the PC needs
    nothing installed, and both programs share one copy of the runtime. Next to them go the scripts
    Setup runs (configure.ps1) and the tray opens (check-exit.ps1). Inno Setup 6 packs the folder;
    found on PATH, in its default folders or in $env:ISCC.
    The release workflow runs this script; it also works locally.

.EXAMPLE
    ./build/package.ps1 -Version 1.0.0
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string]$Version = '0.0.0-dev',

    [string]$OutDir = (Join-Path $PSScriptRoot '..\.tmp\release')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Find-Iscc {
    $candidates = @(
        $env:ISCC
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $found = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $found) { throw 'Inno Setup 6 not found: install it (winget install JRSoftware.InnoSetup) or set $env:ISCC.' }
    $found
}

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$null = New-Item -ItemType Directory -Force $OutDir
$OutDir = Resolve-Path $OutDir
$stage = Join-Path $OutDir 'app'
$setup = Join-Path $OutDir "KillSwitchForHapp-Setup-$Version.exe"

Remove-Item $stage, $setup, "$setup.sha256" -Recurse -Force -ErrorAction SilentlyContinue
$null = New-Item -ItemType Directory $stage

foreach ($project in 'ks', 'KillSwitchTray') {
    dotnet publish (Join-Path $root "src/$project/$project.csproj") -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=none -p:Version=$Version -o $stage -nologo
    if ($LASTEXITCODE -ne 0) { throw "Build of $project failed." }
}

$scripts = Join-Path $root 'scripts'
Copy-Item (Join-Path $scripts 'configure.ps1'), (Join-Path $scripts 'check-exit.ps1') $stage
$null = New-Item -ItemType Directory (Join-Path $stage 'lib')
Copy-Item (Join-Path $scripts 'lib\KillSwitchTask.psm1'), (Join-Path $scripts 'lib\PhysicalPath.psm1') (Join-Path $stage 'lib')
Copy-Item (Join-Path $root 'LICENSE') $stage

$required = 'ks.exe', 'KillSwitchTray.exe', 'configure.ps1', 'check-exit.ps1', 'lib\KillSwitchTask.psm1', 'lib\PhysicalPath.psm1'
$missing = @($required | Where-Object { -not (Test-Path (Join-Path $stage $_)) })
if ($missing) { throw "Missing in the build: $($missing -join ', ')" }

$iscc = Find-Iscc
& $iscc /Q "/DAppVersion=$Version" "/DAppFiles=$stage" "/DOutputDir=$OutDir" (Join-Path $root 'build\setup.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit $LASTEXITCODE)." }

$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path $setup -Leaf)" | Set-Content "$setup.sha256" -NoNewline -Encoding ascii
Write-Host $setup
Write-Host ("{0:N1} MB, SHA-256: {1}" -f ((Get-Item $setup).Length / 1MB), $hash)
