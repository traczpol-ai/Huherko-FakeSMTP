#Requires -Version 7.0
<#
.SYNOPSIS
    Etap 12: PSScriptAnalyzer dla deploy/windows (także msi/build-msi.ps1 i msi/tests). Skrypty z profilem zgodności PowerShell 7 na Windows,
    testy Pester bez profili. Kod wyjścia 1, gdy są uwagi.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Import-Module PSScriptAnalyzer
$root = Split-Path -Path $PSScriptRoot -Parent
$scripts = @(Get-ChildItem -Path $root, (Join-Path $root 'msi') -File | Where-Object { $_.Extension -in '.ps1', '.psm1', '.psd1' })
$tests = @(Get-ChildItem -Path $PSScriptRoot, (Join-Path $root 'msi/tests') -File | Where-Object { $_.Extension -in '.ps1', '.psd1' })

$results = @()
foreach ($f in $scripts) { $results += Invoke-ScriptAnalyzer -Path $f.FullName -Settings (Join-Path -Path $root -ChildPath 'PSScriptAnalyzerSettings.psd1') }
foreach ($f in $tests) { $results += Invoke-ScriptAnalyzer -Path $f.FullName -Settings (Join-Path -Path $PSScriptRoot -ChildPath 'PSScriptAnalyzerSettings.Tests.psd1') }

Write-Output ("PSScriptAnalyzer {0}: {1} plików skryptów, {2} plików testów, {3} uwag" -f (Get-Module PSScriptAnalyzer).Version, @($scripts).Count, @($tests).Count, @($results).Count)
$results | Format-Table RuleName, Severity, ScriptName, Line, Message -AutoSize -Wrap | Out-String -Width 250 | Write-Output
if (@($results).Count -gt 0) { exit 1 }
