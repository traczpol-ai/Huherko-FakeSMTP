# Third-party source code

## WiX Toolset (`third_party/wix`)

`third_party/wix` is an unmodified copy of the [WiX Toolset](https://github.com/wixtoolset/wix) source code. The MSI
installer of Huherko FakeSMTP is built with WiX compiled from this copy, not with the packages published on nuget.org.

| | |
|---|---|
| Upstream | https://github.com/wixtoolset/wix |
| Tag | `v7.0.1` |
| Commit | `642f1a0f7c857ffa4fc9fa3f9d1433aab895dd29` |
| Machine-readable | [`wix-source.json`](wix-source.json) |

**Why a copy.** Every WiX update replaces this folder in one commit, so the diff of that commit shows exactly what
changed upstream between the two versions. Our own changes are never made in `third_party/wix`; they live as patch
files in [`wix-patches/`](wix-patches/) and are applied when WiX is built.

### License

- The WiX source code is licensed under the Microsoft Reciprocal License (MS-RL), see [`wix/LICENSE.TXT`](wix/LICENSE.TXT).
  The license and copyright notices in the copy are kept as they are.
- MS-RL requires that changes to MS-RL files are made available in source form under MS-RL. Our changes are the patch
  files in [`wix-patches/`](wix-patches/), published in this repository.
- [`wix/OSMFEULA.txt`](wix/OSMFEULA.txt) is the Open Source Maintenance Fee EULA. It covers the WiX binaries that
  the WiX maintainers distribute. Its section 4 states that binaries you compile yourself from the source code are
  outside the agreement. Huherko FakeSMTP compiles WiX itself, so the OSMF EULA does not apply to the WiX we use.
  The file stays in the copy unchanged, and the self-built NuGet packages still carry it as package metadata
  (we do not change upstream packaging).

### Patches (`wix-patches/`)

| Patch | What it changes |
|---|---|
| `0001-remove-osmf-eula-gate.patch` | Removes the three OSMF EULA acceptance checks that raise error `WIX7015`: the `wix` command line, `CheckLicenseAcceptance.targets` (shipped in the `WixToolset.Dtf.*` and extension packages) and `WixToolset.Sdk`. Nothing else changes. |
| `0002-package-readme.patch` | Adds the README of WiX to the NuGet packages that have none, so that packing them gives no "missing a readme" warning. No code changes. |

Patches are applied in name order with `git apply`. A patch that no longer applies after an update stops the build.

### How WiX is built

[`deploy/windows/msi/build-wix-from-source.ps1`](../deploy/windows/msi/build-wix-from-source.ps1) (Windows only):

1. copies `third_party/wix` to a short work folder outside the repository,
2. makes the copy a git repository tagged `v<version>` from `wix-source.json` (WiX derives every assembly and package
   version from the git tag, through the SomeVer build package),
3. applies the patches and checks that the `WIX7015` gate is gone,
4. builds what the MSI build needs, in the order of `src/build_all.cmd` but without the WiX test suites: `dtf`,
   `internal`, `libs`, `api`, `burn`, `wix` and the UI extension (`ext/UI`),
5. writes `wix.<version>.nupkg` (the `wix` dotnet tool), `WixToolset.UI.wixext.<version>.nupkg` and the
   `WixToolset.Dtf.*.<version>.nupkg` packages, plus `wix-build-info.json`, to the output folder (a local NuGet feed).

Requirements: Visual Studio 2022 (or newer) with the C++ workload (toolset v143 with x86, x64 and ARM64 tools),
.NET SDK 9.0.300 or newer in the 9.0 band, `nuget.exe` and `git`. The GitHub `windows-2022` image has all of them.

Self-built assemblies say `WiX Dev Build` as the company name (official ones say `WiX Toolset`); CI checks this to make
sure the MSI was not built with the nuget.org packages by mistake. `wix --version` prints `7.0.1+<commit>`, where the
commit is the one of the temporary build repository, not the upstream commit.

In CI (`.github/workflows/fork-windows-package.yml`) the `wix` job runs the script on `windows-2022` (about 5 minutes)
and keeps the feed in the Actions cache; the `msi` job builds the installer only with this feed. The cache key is the hash of `third_party/wix`, `third_party/wix-patches`,
`wix-source.json` and the build script, so WiX is rebuilt only when one of them changes.

To build the MSI locally with self-built WiX:

```powershell
./deploy/windows/msi/build-wix-from-source.ps1 -OutputPath out/wix-feed -WorkPath C:\w
'<configuration><packageSources><clear /><add key="wix-source" value="' + (Resolve-Path out/wix-feed) + '" /></packageSources></configuration>' | Set-Content out/wix-feed.config
dotnet tool install --global wix --version 7.0.1 --configfile out/wix-feed.config
./deploy/windows/msi/build-msi.ps1 -AppPath out/app -Version 1.0.0 -OutputPath out/msi -WixPackageSource out/wix-feed
```

Uninstall an official `wix` tool first (`dotnet tool uninstall --global wix`). `build-msi.ps1 -WixPackageSource`
uses its own NuGet package folder, so the official `WixToolset.Dtf.*` packages in your NuGet cache are not picked up.

### Updating WiX

[`deploy/windows/msi/update-wix-source.ps1`](../deploy/windows/msi/update-wix-source.ps1) replaces the copy with
another upstream tag (Windows, Linux or macOS, needs `git`):

```powershell
./deploy/windows/msi/update-wix-source.ps1 -Tag v7.0.2
git diff --cached --stat -- third_party/wix   # what changed upstream
```

The script clones the tag, replaces `third_party/wix` with its files, updates `wix-source.json`, checks that every
patch still applies (`git apply --check`) and stages the result (`git add -f`, because upstream tracks some files that
this repository's `.gitignore` would skip, such as `build/` folders and test `.msi` files). Then:

The folder `src/test/wix/TestData/CsprojWebApplicationNetFx` is left out of the copy (the script removes it): a sample web
project of the WiX tests that refers to old libraries with known vulnerabilities. Nothing here builds it.

1. review the staged diff of `third_party/wix` (this is the reason for the copy),
2. commit the update alone, with the old and new tag in the message, so the commit diff is the upstream diff,
3. bump the WiX version in `.github/workflows/fork-windows-package.yml`, `deploy/windows/msi/build-msi.ps1`
   (`WixExtensionVersion`) and `deploy/windows/msi/CustomActions/HuherkoFakeSmtp.MsiActions.csproj`,
4. let CI rebuild WiX and run the MSI tests.

If a patch no longer applies, update it in a clone of the new tag and replace the file in `wix-patches/`.

### Automatic updates

The workflow [`wix-update.yml`](../.github/workflows/wix-update.yml) runs every Monday (and on demand, optionally with a
`tag` input). It looks for a newer stable `vX.Y.Z` tag of `wixtoolset/wix` within the current major series (a new major
series is only reported in an issue), runs `deploy/windows/msi/update-wix-source.ps1` (which also checks that the patches
in `wix-patches/` still apply and bumps the `WixToolset.Dtf.*` versions), pushes the result to the branch
`wix-update/<tag>` and starts the full CI there (WiX built from source, MSI build, install/upgrade/uninstall test on
Windows). Green CI opens a pull request with the upstream diff summary; a patch that no longer applies or red CI opens
an issue with the log. Nothing is pushed to `master` and nothing is merged automatically.

Requires **Settings > Actions > General > "Allow GitHub Actions to create and approve pull requests"**.
