#Requires -Version 7.0
<#
.SYNOPSIS
    Buduje instalator MSI Huherko FakeSMTP (WiX Toolset 7) z opublikowanego programu. Tylko Windows.

.DESCRIPTION
    1. kompiluje akcje niestandardowe (CustomActions, .NET Framework 4.7.2, pakiet DTF *.CA.dll),
    2. przygotowuje katalog skryptów wdrożenia (te same pliki co w paczce zip) i zasoby kreatora
       (License.rtf generowany z LICENSE.md, banner.bmp, dialog.bmp, ikona),
    3. wywołuje "wix build" (x64, kultura pl-PL, rozszerzenie WixToolset.UI.wixext),
    4. sprawdza pakiet ICE ("wix msi validate") i zapisuje sumę SHA256 obok pliku MSI.

    Wymaga: .NET SDK (11.x) i WiX (wersja z third_party/wix-source.json) zbudowanego z third_party/wix (build-wix-from-source.ps1, ADR-051):
    narzędzie wix zainstalowane z tego feedu i parametr -WixPackageSource. Szczegóły: third_party/README.md.
    Bez -WixPackageSource skrypt użyje pakietów WiX z nuget.org, które wymagają akceptacji OSMF EULA.

.PARAMETER AppPath
    Katalog z "dotnet publish -r win-x64 --self-contained true" (Huherko.FakeSmtp.exe, wwwroot, LICENSE.md).

.PARAMETER WixPackageSource
    Folder with WiX packages built from third_party/wix (build-wix-from-source.ps1). The custom actions then use
    WixToolset.Dtf.* from that folder (own NuGet cache, no OSMF EULA acceptance) and "wix build" loads the UI
    extension from the WixToolset.UI.wixext package there. The "wix" tool on PATH must also be installed from it.

.PARAMETER FrameworkDependent
    Wariant instalatora dla programu opublikowanego z "--self-contained false" (ADR-090): kreator wymaga ASP.NET Core Runtime 11
    i blokuje Dalej do czasu jego instalacji (cicha instalacja: FAKESMTP-25001). Plik: HuherkoFakeSMTP-<wersja>-x64-dotnet11.msi.

.PARAMETER Version
    Wersja produktu MSI: trzy liczby (np. 1.0.0). Aktualizacja (major upgrade) wymaga wyższej wersji.

.EXAMPLE
    ./deploy/windows/msi/build-msi.ps1 -AppPath out/app -Version 1.0.0 -OutputPath out
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $AppPath,
    [Parameter(Mandatory)] [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')] [string] $Version,
    [string] $OutputPath = (Join-Path (Get-Location) 'out'),
    [string] $WixExtensionVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../../third_party/wix-source.json') -Raw | ConvertFrom-Json).version,
    [string] $WixPackageSource,
    [switch] $SkipValidation,
    [switch] $FrameworkDependent
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'MSI można zbudować tylko na Windows (WiX używa Windows Installer API).' }

$msiDir = $PSScriptRoot
$deploySource = Split-Path -Parent $msiDir
$repoRoot = Split-Path -Parent (Split-Path -Parent $deploySource)
$AppPath = (Resolve-Path -LiteralPath $AppPath).Path
New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
$work = Join-Path $OutputPath 'msi-work'
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null

foreach ($required in 'Huherko.FakeSmtp.exe', 'wwwroot\index.html', 'LICENSE.md') {
    if (-not (Test-Path -LiteralPath (Join-Path $AppPath $required))) { throw "Brak $required w $AppPath (dotnet publish -r win-x64)." }
}

function Invoke-Native([string] $File, [string[]] $Arguments) {
    Write-Host "> $File $($Arguments -join ' ')"
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File zakończył się kodem $LASTEXITCODE" }
}

# --- 1. Akcje niestandardowe ---------------------------------------------------------------------------
$caProject = Join-Path $msiDir 'CustomActions\HuherkoFakeSmtp.MsiActions.csproj'
$caOut = Join-Path $work 'ca'
$caBuild = @('build', $caProject, '-c', 'Release', '-p:Platform=x64', '-o', $caOut, '--nologo')
$uiExtension = "WixToolset.UI.wixext/$WixExtensionVersion"
if ($WixPackageSource) {
    # WiX built from third_party/wix: WixToolset.* only from that feed (package source mapping), in a separate
    # NuGet cache, so the official packages with the same version cannot be used by mistake.
    $feed = (Resolve-Path -LiteralPath $WixPackageSource).Path
    $nugetConfig = Join-Path $work 'nuget.wix-source.config'
    @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
    <add key="wix-source" value="$([System.Security.SecurityElement]::Escape($feed))" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
    <packageSource key="wix-source"><package pattern="WixToolset.*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $nugetConfig -Encoding utf8
    $env:NUGET_PACKAGES = Join-Path $work 'nuget-packages'
    # Without the OSMF EULA gate (third_party/wix-patches) the build must pass with no acceptance at all.
    $caBuild += @("-p:RestoreConfigFile=$nugetConfig", '-p:AcceptEula=')

    $uiPackage = Get-ChildItem -LiteralPath $feed -Filter "WixToolset.UI.wixext.$WixExtensionVersion.nupkg" | Select-Object -First 1
    if ($null -eq $uiPackage) { throw "No WixToolset.UI.wixext.$WixExtensionVersion.nupkg in $feed." }
    $uiDir = Join-Path $work 'wixext'
    Expand-Archive -LiteralPath $uiPackage.FullName -DestinationPath $uiDir
    $uiExtension = (Get-ChildItem -LiteralPath $uiDir -Recurse -Filter 'WixToolset.UI.wixext.dll' | Select-Object -First 1).FullName
    if (-not $uiExtension) { throw "No WixToolset.UI.wixext.dll in $($uiPackage.Name)." }
}
Invoke-Native 'dotnet' $caBuild
if ($WixPackageSource) {
    $dtf = Get-ChildItem -LiteralPath (Join-Path $env:NUGET_PACKAGES 'wixtoolset.dtf.windowsinstaller') -Recurse -Filter 'WixToolset.Dtf.WindowsInstaller.dll' | Select-Object -First 1
    foreach ($dll in @($dtf, (Get-Item -LiteralPath $uiExtension))) {
        if ($null -eq $dll -or $dll.VersionInfo.CompanyName -ne 'WiX Dev Build') {
            throw "Expected WiX built from third_party/wix ('WiX Dev Build'), got '$($dll.VersionInfo.CompanyName)' in $($dll.FullName)."
        }
        Write-Host "WiX built from source: $($dll.FullName) $($dll.VersionInfo.FileVersion)"
    }
}
$caDll = Join-Path $caOut 'HuherkoFakeSmtp.MsiActions.CA.dll'
if (-not (Test-Path -LiteralPath $caDll)) {
    # Część wersji DTF zostawia pakiet *.CA.dll w obj, a nie w katalogu wyjściowym.
    $found = Get-ChildItem -Path (Join-Path $msiDir 'CustomActions') -Recurse -Filter 'HuherkoFakeSmtp.MsiActions.CA.dll' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($null -eq $found) { throw 'Nie powstał HuherkoFakeSmtp.MsiActions.CA.dll (MakeSfxCA).' }
    Copy-Item -LiteralPath $found.FullName -Destination $caDll
}

# --- 2. Skrypty wdrożenia i zasoby kreatora ------------------------------------------------------------
$deployStage = Join-Path $work 'deploy'
New-Item -ItemType Directory -Path $deployStage | Out-Null
foreach ($f in 'FakeSmtpDeployment.psm1', 'install-service.ps1', 'uninstall-service.ps1', 'update-firewall-rules.ps1', 'verify-installation.ps1', 'README.md') {
    Copy-Item -LiteralPath (Join-Path $deploySource $f) -Destination $deployStage
}

$resources = Join-Path $work 'resources'
Copy-Item -LiteralPath (Join-Path $msiDir 'resources') -Destination $resources -Recurse

function ConvertTo-RtfText([string] $Text) {
    $sb = [System.Text.StringBuilder]::new()
    foreach ($ch in $Text.ToCharArray()) {
        switch ($ch) {
            '\' { [void] $sb.Append('\\') }
            '{' { [void] $sb.Append('\{') }
            '}' { [void] $sb.Append('\}') }
            "`n" { [void] $sb.Append("\par`n") }
            "`r" { }
            default {
                if ([int] $ch -lt 128) { [void] $sb.Append($ch) }
                else { [void] $sb.Append('\u').Append([int16] [int] $ch).Append('?') }
            }
        }
    }
    return $sb.ToString()
}

$license = Get-Content -LiteralPath (Join-Path $repoRoot 'LICENSE.md') -Raw
$intro = "Huherko FakeSMTP jest oparty na projekcie smtp4dev (https://github.com/rnwood/smtp4dev) i rozpowszechniany na warunkach licencji BSD 3-Clause projektu smtp4dev (tekst poniżej). Instalując program, akceptujesz te warunki.`n`n"
$rtf = "{\rtf1\ansi\ansicpg1250\deff0{\fonttbl{\f0\fnil\fcharset238 Tahoma;}}\viewkind4\uc1\pard\f0\fs16 " + (ConvertTo-RtfText ($intro + $license)) + '}'
[System.IO.File]::WriteAllText((Join-Path $resources 'License.rtf'), $rtf, [System.Text.Encoding]::ASCII)

# --- 3. wix build ---------------------------------------------------------------------------------------
$msiName = if ($FrameworkDependent) { "HuherkoFakeSMTP-$Version-x64-dotnet11.msi" } else { "HuherkoFakeSMTP-$Version-x64.msi" }
$msiPath = Join-Path $OutputPath $msiName
Invoke-Native 'wix' @(
    'build', '-arch', 'x64', '-culture', 'pl-PL',
    '-ext', $uiExtension,
    '-d', "ProductVersion=$Version",
    '-d', "FrameworkDependent=$(if ($FrameworkDependent) { '1' } else { '0' })",
    '-bindpath', "app=$AppPath",
    '-bindpath', "deploy=$deployStage",
    '-bindpath', "msi=$resources",
    '-bindpath', "ca=$caOut",
    '-intermediatefolder', (Join-Path $work 'obj'),
    (Join-Path $msiDir 'Package.wxs'), (Join-Path $msiDir 'Ui.wxs'),
    '-o', $msiPath)

# --- 4. ICE i suma kontrolna ----------------------------------------------------------------------------
if (-not $SkipValidation) {
    Invoke-Native 'wix' @('msi', 'validate', $msiPath)
}

# Kreator: przycisk nie może otwierać dialogu, na którym jest (NewDialog/SpawnDialog na siebie = błąd 2856,
# "Creating a second copy of the dialog"). ICE tego nie sprawdzają, więc czytamy tabelę ControlEvent z MSI.
# Argumenty COM rzutowane jawnie: wartości opakowane w PSObject (np. ścieżka z Join-Path) dają DISP_E_TYPEMISMATCH.
$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $null
$view = $null
try {
    $db = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, [object[]] @([string] $msiPath, [int] 0))
    $query = "SELECT ``Dialog_``, ``Control_``, ``Event``, ``Argument`` FROM ``ControlEvent`` WHERE ``Event`` = 'NewDialog' OR ``Event`` = 'SpawnDialog'"
    $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, [object[]] @([string] $query))
    [void] $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    $selfOpen = @()
    $rows = 0
    while ($null -ne ($record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null))) {
        $f = 1..4 | ForEach-Object { $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, [object[]] @([int] $_)) }
        $rows++
        if ($f[0] -eq $f[3]) { $selfOpen += "$($f[0])/$($f[1]): $($f[2]) $($f[3])" }
    }
    [void] $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
}
finally {
    # Zwolnienie uchwytów, żeby plik MSI nie był zablokowany przy liczeniu sumy kontrolnej.
    foreach ($com in @($view, $db, $installer)) {
        if ($null -ne $com) { [void] [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) }
    }
}
if ($rows -eq 0) { throw 'Tabela ControlEvent w MSI nie ma zdarzeń NewDialog/SpawnDialog: sprawdzenie kreatora nie zadziałało.' }
if ($selfOpen.Count -gt 0) { throw "Dialog kreatora otwiera sam siebie (błąd 2856 w Windows Installer): $($selfOpen -join '; ')" }
Write-Host "Kreator: $rows zdarzeń NewDialog/SpawnDialog, żaden dialog nie otwiera samego siebie."

$hash = (Get-FileHash -LiteralPath $msiPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $msiName" | Set-Content -LiteralPath "$msiPath.sha256" -Encoding ascii
Write-Host "MSI: $msiPath"
Write-Host "SHA256: $hash"
[pscustomobject]@{ Path = $msiPath; Sha256 = $hash }
