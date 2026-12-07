#Requires -Version 7.0
<#
.SYNOPSIS
    Builds WiX Toolset from the vendored source code in third_party/wix and writes the packages the MSI build needs
    to a local NuGet feed. Windows only.

.DESCRIPTION
    1. copies third_party/wix to a work folder outside the repository (a short path: WiX build output paths are long,
       and this repository's own build and NuGet settings must not reach the WiX build),
    2. turns the copy into a git repository and tags it v<version> from third_party/wix-source.json
       (WiX takes the version of every assembly and package from the git tag, through the SomeVer build package),
    3. applies third_party/wix-patches/*.patch in name order (our MS-RL modifications) and checks that the
       OSMF EULA gate (WIX7015) is gone,
    4. builds the parts of WiX that the MSI build uses, in the order of src/build_all.cmd but without the WiX
       test suites: dtf, internal, libs, api, burn, wix (the "wix" dotnet tool) and ext/UI,
    5. copies the packages wix, WixToolset.UI.wixext and WixToolset.Dtf.* to -OutputPath, with a
       wix-build-info.json file (version, upstream commit, patches, SHA256 of each package).

    Requires Visual Studio 2022 (or newer) with the C++ workload (toolset v143, x86, x64 and ARM64 tools),
    .NET SDK 9.0.300 or newer in the 9.0 band (WiX global.json), nuget.exe and git on PATH.
    The packages are built by us and are not covered by the OSMF EULA (see third_party/README.md).

.PARAMETER PrepareOnly
    Stop after step 3 (source copy, tag, patches, gate check). Works on any system; useful to check the patches.

.PARAMETER OutputPath
    Folder for the local NuGet feed (*.nupkg). Created when missing; old packages in it are replaced.

.PARAMETER WorkPath
    Work folder for the source copy and the WiX build output. Deleted and created again on every run. Keep it short.

.EXAMPLE
    ./deploy/windows/msi/build-wix-from-source.ps1 -OutputPath out/wix-feed -WorkPath C:\w
#>
[CmdletBinding()]
param(
    [string] $OutputPath = (Join-Path (Get-Location) 'out/wix-feed'),
    [string] $WorkPath = (Join-Path ([System.IO.Path]::GetTempPath()) 'wixsrc'),
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release',
    [switch] $PrepareOnly
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -and -not $PrepareOnly) { throw 'WiX can only be built on Windows (Visual Studio C++ toolset).' }

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
$vendored = Join-Path $repoRoot 'third_party/wix'
$patchDir = Join-Path $repoRoot 'third_party/wix-patches'
$source = Get-Content -LiteralPath (Join-Path $repoRoot 'third_party/wix-source.json') -Raw | ConvertFrom-Json
$version = $source.version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Unexpected WiX version '$version' in third_party/wix-source.json." }
if (-not (Test-Path -LiteralPath (Join-Path $vendored 'src/build_all.cmd'))) { throw "No WiX source code in $vendored." }

function Invoke-Native([string] $File, [string[]] $Arguments) {
    Write-Host "> $File $($Arguments -join ' ')"
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE" }
}

function Invoke-In([string] $Directory, [scriptblock] $Script) {
    Push-Location -LiteralPath $Directory
    try { & $Script } finally { Pop-Location }
}

foreach ($tool in @('git') + @(if (-not $PrepareOnly) { 'nuget', 'dotnet' })) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not on PATH." }
}

# --- 1. Source copy outside the repository ----------------------------------------------------------
if (Test-Path -LiteralPath $WorkPath) { Remove-Item -LiteralPath $WorkPath -Recurse -Force }
New-Item -ItemType Directory -Path $WorkPath | Out-Null
$WorkPath = (Resolve-Path -LiteralPath $WorkPath).Path
Write-Host "Copying $vendored to $WorkPath"
Copy-Item -Path (Join-Path $vendored '*') -Destination $WorkPath -Recurse -Force
foreach ($hidden in '.gitattributes', '.gitignore') {
    $f = Join-Path $vendored $hidden
    if (Test-Path -LiteralPath $f) { Copy-Item -LiteralPath $f -Destination $WorkPath -Force }
}

# --- 2. Git repository with the version tag, 3. patches --------------------------------------------
$git = @('-C', $WorkPath, '-c', 'user.name=Huherko FakeSMTP build', '-c', 'user.email=build@localhost', '-c', 'commit.gpgsign=false', '-c', 'tag.gpgsign=false', '-c', 'core.longpaths=true')
Invoke-Native 'git' ($git + @('init', '-q'))
# SourceLink (Microsoft.SourceLink.GitHub in WiX projects) warns without a remote, and WiX builds with -warnaserror.
Invoke-Native 'git' ($git + @('remote', 'add', 'origin', $source.repository))
Invoke-Native 'git' ($git + @('add', '-A', '-f'))
Invoke-Native 'git' ($git + @('commit', '-q', '-m', "WiX $($source.tag) ($($source.commit)), copy of third_party/wix"))

$patches = @(Get-ChildItem -LiteralPath $patchDir -Filter '*.patch' | Sort-Object Name)
foreach ($p in $patches) {
    # --ignore-whitespace: the checkout may have CRLF line endings, the patch files are kept with LF.
    Invoke-Native 'git' ($git + @('apply', '--ignore-whitespace', '--whitespace=nowarn', $p.FullName))
    Write-Host "Applied $($p.Name)"
}
$gateFiles = @{
    'src/wix/WixToolset.Core/CommandLine/CommandLine.cs'   = 'CoreErrors.AcceptEulaRequired()'
    'src/internal/targets/CheckLicenseAcceptance.targets' = 'Code="WIX7015"'
    'src/wix/WixToolset.Sdk/tools/wix.targets'            = 'Code="WIX7015"'
}
foreach ($entry in $gateFiles.GetEnumerator()) {
    $text = Get-Content -LiteralPath (Join-Path $WorkPath $entry.Key) -Raw
    if ($text.Contains($entry.Value)) { throw "The OSMF EULA gate is still in $($entry.Key); check third_party/wix-patches." }
}
Invoke-Native 'git' ($git + @('add', '-A', '-f'))
Invoke-Native 'git' ($git + @('commit', '-q', '--allow-empty', '-m', 'Huherko FakeSMTP patches (third_party/wix-patches)'))
Invoke-Native 'git' ($git + @('tag', "v$version"))
if ($PrepareOnly) {
    Write-Host "Prepared WiX v$version in $WorkPath ($($patches.Count) patches applied)."
    return
}

# --- 4. Build -----------------------------------------------------------------------------------------
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio is not installed (no vswhere.exe).' }
$vs = & $vswhere -latest -products '*' -version '[17,19)' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'No Visual Studio 2022 or newer with the C++ x86/x64 tools.' }
Write-Host "Visual Studio: $vs"
Import-Module (Join-Path $vs 'Common7\Tools\Microsoft.VisualStudio.DevShell.dll')
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-no_logo' | Out-Null

$src = Join-Path $WorkPath 'src'
$logs = Join-Path $WorkPath 'build\logs'
foreach ($d in 'build\artifacts', 'build\logs\crashdumps', 'build\logs\TestResults') {
    New-Item -ItemType Directory -Path (Join-Path $WorkPath $d) -Force | Out-Null
}
$c = "-p:Configuration=$Configuration"
function Invoke-MsBuild([string] $Log, [string[]] $Arguments) {
    Invoke-Native 'msbuild' ($Arguments + @('-nologo', '-warnaserror', "-bl:$(Join-Path $logs "$Log.binlog")"))
}

$timer = [System.Diagnostics.Stopwatch]::StartNew()
Invoke-In $src { Invoke-MsBuild 'someverinit' @('-Restore', 'internal\SetBuildNumber\SomeVerInit.verproj') }
Invoke-In (Join-Path $src 'dtf') {
    Invoke-MsBuild 'dtf_sfxca' @('-Restore', 'SfxCA\sfxca_t.proj', $c, '-m')
    Invoke-MsBuild 'dtf_build' @('-Restore', '-t:Pack', 'dtf.slnx', $c, '-m')
}
Invoke-In (Join-Path $src 'internal') {
    Invoke-Native 'nuget' @('restore')
    Invoke-MsBuild 'internal_build' @('internal_t.proj', $c)
}
Invoke-In (Join-Path $src 'libs') { Invoke-MsBuild 'libs_build' @('-Restore', 'libs_t.proj', $c, '-m') }
Invoke-In (Join-Path $src 'api') { Invoke-MsBuild 'api_build' @('api_t.proj', $c) }
Invoke-In (Join-Path $src 'burn') {
    Invoke-Native 'nuget' @('restore')
    Invoke-MsBuild 'burn_build' @('burn_t.proj', $c, '-m')
}
Invoke-In (Join-Path $src 'wix') {
    Invoke-MsBuild 'wix_restore' @('-t:Restore', 'wix.slnx', $c, '-m')
    Invoke-MsBuild 'wixnative_build' @('wixnative\wixnative_t.proj', $c, '-m')
    Invoke-MsBuild 'wix_build' @('wix.slnx', $c, '-m')
    Invoke-MsBuild 'wix_publish' @('publish_t.proj', $c)
    Invoke-MsBuild 'wix_sdk_publish' @('-t:Publish', 'WixToolset.Sdk\WixToolset.Sdk.csproj', $c)
    Invoke-MsBuild 'wix_pack' @('pack_t.proj', $c, '-m')
}
Invoke-In (Join-Path $src 'ext\UI') { Invoke-MsBuild 'ext_ui_build' @('-Restore', 'ui_t.proj', $c, '-p:SuppressWixClean=false', '-m') }
$timer.Stop()
Write-Host ("WiX build time: {0:N1} min" -f $timer.Elapsed.TotalMinutes)

# --- 5. Local feed ------------------------------------------------------------------------------------
$artifacts = Join-Path $WorkPath 'build\artifacts'
$wanted = @("wix.$version.nupkg", "WixToolset.UI.wixext.$version.nupkg", "WixToolset.Dtf.WindowsInstaller.$version.nupkg", "WixToolset.Dtf.CustomAction.$version.nupkg")
foreach ($w in $wanted) {
    if (-not (Test-Path -LiteralPath (Join-Path $artifacts $w))) { throw "The WiX build did not produce $w (version from the git tag v$version)." }
}
New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
Get-ChildItem -LiteralPath $OutputPath -Filter '*.nupkg' | Remove-Item -Force
$packages = @(Get-ChildItem -LiteralPath $artifacts -Filter '*.nupkg' | Where-Object {
        $_.Name -eq "wix.$version.nupkg" -or $_.Name -eq "WixToolset.UI.wixext.$version.nupkg" -or $_.Name -like "WixToolset.Dtf.*.$version.nupkg"
    })
$packages | Copy-Item -Destination $OutputPath

$info = [ordered]@{
    version         = $version
    upstreamTag     = $source.tag
    upstreamCommit  = $source.commit
    patches         = @($patches | ForEach-Object Name)
    configuration   = $Configuration
    buildMinutes    = [math]::Round($timer.Elapsed.TotalMinutes, 1)
    packages        = [ordered]@{}
}
foreach ($p in $packages | Sort-Object Name) {
    $info.packages[$p.Name] = (Get-FileHash -LiteralPath $p.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputPath 'wix-build-info.json') -Encoding utf8
Get-ChildItem -LiteralPath $OutputPath | Format-Table Name, Length | Out-String | Write-Host
