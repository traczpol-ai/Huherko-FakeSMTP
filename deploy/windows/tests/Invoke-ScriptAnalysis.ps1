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
$diag = Join-Path (Split-Path -Path $root -Parent | Split-Path -Parent) 'tools/diagnostics'
$scripts += @(Get-ChildItem -Path $diag -File | Where-Object { $_.Extension -in '.ps1', '.psm1' })
$tests = @(Get-ChildItem -Path $PSScriptRoot, (Join-Path $root 'msi/tests'), (Join-Path $diag 'tests') -File | Where-Object { $_.Extension -in '.ps1', '.psd1' })

# PSScriptAnalyzer czasem konczy sie losowym "Object reference not set to an instance of an object" (wyscig przy
# inicjalizacji dynamicznego modulu regul). Wyjatek to awaria narzedzia, a nie uwaga o kodzie (uwagi wracaja jako wynik),
# wiec powtarzamy plik po krotkiej pauzie; po wyczerpaniu prob blad jest zglaszany.
function Invoke-AnalyzerWithRetry {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Settings)
    $maxAttempts = 5
    for ($attempt = 1; $true; $attempt++) {
        try {
            return @(Invoke-ScriptAnalyzer -Path $Path -Settings $Settings -ErrorAction Stop)
        }
        catch {
            if ($attempt -ge $maxAttempts) { throw }
            Write-Information ("Invoke-ScriptAnalyzer: attempt {0}/{1} for {2} failed inside the tool ({3}), trying again." -f $attempt, $maxAttempts, $Path, $_.Exception.Message) -InformationAction Continue
            Start-Sleep -Seconds (2 * $attempt)
        }
    }
}

$scriptSettings = Join-Path -Path $root -ChildPath 'PSScriptAnalyzerSettings.psd1'
$testSettings = Join-Path -Path $PSScriptRoot -ChildPath 'PSScriptAnalyzerSettings.Tests.psd1'

$results = @()
foreach ($f in $scripts) { $results += Invoke-AnalyzerWithRetry -Path $f.FullName -Settings $scriptSettings }
foreach ($f in $tests) { $results += Invoke-AnalyzerWithRetry -Path $f.FullName -Settings $testSettings }

Write-Output ("PSScriptAnalyzer {0}: {1} plików skryptów, {2} plików testów, {3} uwag" -f (Get-Module PSScriptAnalyzer).Version, @($scripts).Count, @($tests).Count, @($results).Count)
$results | Format-Table RuleName, Severity, ScriptName, Line, Message -AutoSize -Wrap | Out-String -Width 250 | Write-Output
if (@($results).Count -gt 0) { exit 1 }
