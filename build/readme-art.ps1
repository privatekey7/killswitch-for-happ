#Requires -Version 7.0
<#
.SYNOPSIS
    Renders build/readme-art.html into docs/readme/: banner-light.png, banner-dark.png (README)
    and social-preview.png (GitHub Settings, Social preview) with headless Chrome.

.EXAMPLE
    ./build/readme-art.ps1
#>
[CmdletBinding()]
param(
    [string]$Chrome = (Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$page = ([Uri](Join-Path $root 'build\readme-art.html')).AbsoluteUri
$out = Join-Path $root 'docs\readme'
$null = New-Item -ItemType Directory -Force $out
$profileDir = Join-Path $root '.tmp\chrome-art'

$shots = @(
    @{ File = 'banner-light.png'; Query = 'theme=light&layout=banner'; Size = '1376,460' }
    @{ File = 'banner-dark.png'; Query = 'theme=dark&layout=banner'; Size = '1376,460' }
    @{ File = 'social-preview.png'; Query = 'theme=dark&layout=social'; Size = '1280,640' }
)
foreach ($s in $shots) {
    $target = Join-Path $out $s.File
    Remove-Item $target -ErrorAction SilentlyContinue
    # chrome.exe is a GUI program: the call operator would not wait for it.
    $arguments = '--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1',
        "--user-data-dir=`"$profileDir`"", "--window-size=$($s.Size)", "--screenshot=`"$target`"", "`"$page`?$($s.Query)`""
    Start-Process $Chrome -ArgumentList $arguments -Wait -WindowStyle Hidden -RedirectStandardError (Join-Path $root '.tmp\chrome-art.log')
    if (-not (Test-Path $target)) { throw "Chrome did not write $target" }
    Write-Verbose $target
}
Get-ChildItem $out -Filter *.png | Format-Table Name, Length -AutoSize
