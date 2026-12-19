#Requires -Version 7.0
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Test wariantu MSI zależnego od .NET 11 (ADR-090) na prawdziwym Windows (CI).

.DESCRIPTION
    1. Bez .NET: cicha instalacja kończy się kodem 1603 i FAKESMTP-25001 w logu, usługa nie powstaje.
    2. Z .NET 11: instalacja się udaje, usługa działa, odinstalowanie sprząta.
    Skrypt sam zmienia nazwę %ProgramFiles%\dotnet na czas kroku 1 i zawsze ją przywraca.

.PARAMETER MsiPath
    MSI zbudowane z build-msi.ps1 -FrameworkDependent.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $MsiPath,
    [string] $LogDir = (Join-Path (Get-Location) 'msi-dotnet-logs'),
    [int] $MsiTimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'
$MsiPath = (Resolve-Path -LiteralPath $MsiPath).Path
New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$service = 'HuherkoFakeSMTP'
$dotnet = Join-Path $env:ProgramFiles 'dotnet'
$disabled = Join-Path $env:ProgramFiles 'dotnet.disabled'

function Assert-True([bool] $Condition, [string] $Message) { if (-not $Condition) { throw "NIE: $Message" } }

function Invoke-Msi([string] $Name, [string[]] $Arguments) {
    $log = Join-Path $LogDir "$Name.log"
    $p = Start-Process -FilePath 'msiexec.exe' -ArgumentList (@($Arguments) + @('/qn', '/norestart', '/l*v', "`"$log`"")) -PassThru
    if (-not $p.WaitForExit($MsiTimeoutSeconds * 1000)) { $p.Kill($true); throw "msiexec $Name nie zakończył się w $MsiTimeoutSeconds s (log: $log)." }
    Write-Host "msiexec $Name -> $($p.ExitCode)"
    return [pscustomobject]@{ ExitCode = $p.ExitCode; Log = $(if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Raw } else { '' }); LogPath = $log }
}

try {
    Write-Host '==== Bez .NET: instalacja ma być zablokowana' -ForegroundColor Cyan
    Assert-True (Test-Path -LiteralPath $dotnet) "brak $dotnet (setup-dotnet?)"
    Rename-Item -LiteralPath $dotnet -NewName 'dotnet.disabled'
    foreach ($v in 'DOTNET_ROOT', 'DOTNET_ROOT(x86)') { [Environment]::SetEnvironmentVariable($v, $null) }
    $r = Invoke-Msi 'no-dotnet' @('/i', "`"$MsiPath`"", 'SMTP_PORT=2525')
    Assert-True ($r.ExitCode -eq 1603) "bez .NET oczekiwano kodu 1603, jest $($r.ExitCode)"
    Assert-True ($r.Log -match 'FAKESMTP-25001') "w logu brak FAKESMTP-25001 ($($r.LogPath))"
    Assert-True ($r.Log -match 'ASP\.NET Core Runtime 11') 'w logu brak nazwy wymaganego komponentu'
    Assert-True ($null -eq (Get-Service $service -ErrorAction SilentlyContinue)) 'usługa powstała mimo braku .NET'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'HuherkoFakeSMTP'))) 'pliki programu zostały skopiowane mimo braku .NET'
}
finally {
    if ((Test-Path -LiteralPath $disabled) -and -not (Test-Path -LiteralPath $dotnet)) { Rename-Item -LiteralPath $disabled -NewName 'dotnet' }
}

Write-Host '==== Z .NET 11: instalacja ma się udać' -ForegroundColor Cyan
$r = Invoke-Msi 'with-dotnet' @('/i', "`"$MsiPath`"", 'SMTP_PORT=2525')
Assert-True ($r.ExitCode -eq 0) "z .NET oczekiwano kodu 0, jest $($r.ExitCode) ($($r.LogPath))"
$svc = Get-CimInstance Win32_Service -Filter "Name='$service'"
Assert-True ($svc.State -eq 'Running') "usługa nie działa ($($svc.State))"
$r = Invoke-Msi 'uninstall' @('/x', "`"$MsiPath`"")
Assert-True ($r.ExitCode -eq 0) "odinstalowanie: kod $($r.ExitCode)"
Assert-True ($null -eq (Get-Service $service -ErrorAction SilentlyContinue)) 'usługa została po odinstalowaniu'
Write-Host 'OK: wariant zależny od .NET 11 działa.' -ForegroundColor Green
