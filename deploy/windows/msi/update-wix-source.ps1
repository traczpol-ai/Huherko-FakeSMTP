#Requires -Version 7.0
<#
.SYNOPSIS
    Replaces the WiX Toolset source copy in third_party/wix with another upstream tag and stages the change.

.DESCRIPTION
    1. clones the tag from the upstream repository (shallow, into a temporary folder),
    2. replaces third_party/wix with the files tracked at that tag (without .git),
    3. updates third_party/wix-source.json (tag, commit, version),
    4. checks that every patch in third_party/wix-patches still applies (git apply --check),
    5. stages third_party/wix and wix-source.json with "git add -f" (upstream tracks files that this repository's
       .gitignore would skip, such as build/ folders and test .msi files).
    Review the staged diff of third_party/wix and commit the update alone (see third_party/README.md).
    Works on Windows, Linux and macOS; needs git.

.PARAMETER Tag
    Upstream tag, for example v7.0.2.

.PARAMETER Repository
    Upstream repository URL. Defaults to the one in third_party/wix-source.json.

.EXAMPLE
    ./deploy/windows/msi/update-wix-source.ps1 -Tag v7.0.2
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^v\d+\.\d+\.\d+$')] [string] $Tag,
    [string] $Repository
)

$ErrorActionPreference = 'Stop'

function Invoke-Native([string] $File, [string[]] $Arguments) {
    Write-Host "> $File $($Arguments -join ' ')"
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE" }
}

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
$thirdParty = Join-Path $repoRoot 'third_party'
$target = Join-Path $thirdParty 'wix'
$sourceFile = Join-Path $thirdParty 'wix-source.json'
$source = Get-Content -LiteralPath $sourceFile -Raw | ConvertFrom-Json
if (-not $Repository) { $Repository = $source.repository }

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("wix-update-" + [guid]::NewGuid().ToString('N'))
try {
    $clone = Join-Path $temp 'wix'
    Invoke-Native 'git' @('-c', 'advice.detachedHead=false', '-c', 'core.autocrlf=false', '-c', 'core.longpaths=true', 'clone', '--quiet', '--depth', '1', '--branch', $Tag, $Repository, $clone)
    $commit = (& git -C $clone rev-parse HEAD).Trim()

    foreach ($p in @(Get-ChildItem -LiteralPath (Join-Path $thirdParty 'wix-patches') -Filter '*.patch' | Sort-Object Name)) {
        & git -C $clone apply --check --ignore-whitespace $p.FullName
        if ($LASTEXITCODE -ne 0) { throw "$($p.Name) does not apply to $Tag. Update the patch before updating the copy." }
        Write-Host "$($p.Name) applies to $Tag"
    }

    # Only the files git tracks at the tag: remove .git, replace the copy.
    Remove-Item -LiteralPath (Join-Path $clone '.git') -Recurse -Force
    # A sample web project of the WiX tests that refers to an old jQuery with known vulnerabilities; nothing here builds it.
    $sample = Join-Path $clone 'src/test/wix/TestData/CsprojWebApplicationNetFx'
    if (Test-Path -LiteralPath $sample) { Remove-Item -LiteralPath $sample -Recurse -Force }
    if (Test-Path -LiteralPath $target) {
        & git -C $repoRoot rm -r -q --cached -- third_party/wix | Out-Null
        Remove-Item -LiteralPath $target -Recurse -Force
    }
    Move-Item -LiteralPath $clone -Destination $target

    $source.tag = $Tag
    $source.commit = $commit
    $source.version = $Tag.Substring(1)
    $source.repository = $Repository
    ($source | ConvertTo-Json) + "`n" | Set-Content -LiteralPath $sourceFile -Encoding utf8NoBOM -NoNewline

    # The WixToolset.Dtf.* packages the custom actions reference come from the self-built feed and must match the copy.
    $csproj = Join-Path $repoRoot 'deploy/windows/msi/CustomActions/HuherkoFakeSmtp.MsiActions.csproj'
    $xml = Get-Content -LiteralPath $csproj -Raw
    $xml = [regex]::Replace($xml, '(Include="WixToolset\.Dtf\.\w+" Version=")[\d.]+(")', "`${1}$($source.version)`$2")
    Set-Content -LiteralPath $csproj -Value $xml -Encoding utf8NoBOM -NoNewline
    Invoke-Native 'git' @('-C', $repoRoot, 'add', '--', 'deploy/windows/msi/CustomActions/HuherkoFakeSmtp.MsiActions.csproj')

    Invoke-Native 'git' @('-C', $repoRoot, 'add', '-f', '-A', '--', 'third_party/wix')
    Invoke-Native 'git' @('-C', $repoRoot, 'add', '--', 'third_party/wix-source.json')
    Write-Host "third_party/wix is now WiX $Tag ($commit). Review: git diff --cached --stat -- third_party/wix"
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
