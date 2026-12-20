#Requires -Version 7.0
<#
.SYNOPSIS
    Builds the release archive: ks.exe, the tray and the scripts, ready for install.cmd (install.ps1).

.DESCRIPTION
    Framework-dependent single-file build for win-x64: the PC needs the .NET 10 Desktop Runtime.
    Writes KillSwitchForHapp-<version>-win-x64.zip and its .sha256 into OutDir.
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

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$name = "KillSwitchForHapp-$Version-win-x64"
$stage = Join-Path $OutDir $name
$zip = Join-Path $OutDir "$name.zip"

Remove-Item $stage, $zip, "$zip.sha256" -Recurse -Force -ErrorAction SilentlyContinue
$null = New-Item -ItemType Directory -Force $stage

foreach ($project in 'ks', 'KillSwitchTray') {
    dotnet publish (Join-Path $root "src/$project/$project.csproj") -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none -p:Version=$Version -o $stage -nologo
    if ($LASTEXITCODE -ne 0) { throw "Build of $project failed." }
}

$scripts = Join-Path $root 'scripts'
Copy-Item (Join-Path $scripts '*.ps1'), (Join-Path $scripts '*.cmd') $stage
Copy-Item (Join-Path $scripts 'lib'), (Join-Path $scripts 'chrome-runet') $stage -Recurse
Copy-Item (Join-Path $root 'LICENSE') $stage

$unexpected = @(Get-ChildItem $stage -File | Where-Object Extension -notin '.exe', '.ps1', '.cmd', '' | Select-Object -ExpandProperty Name)
if ($unexpected) { throw "Unexpected files in the archive: $($unexpected -join ', ')" }

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $name.zip" | Set-Content "$zip.sha256" -NoNewline -Encoding ascii
Write-Host "$zip"
Write-Host "SHA-256: $hash"
