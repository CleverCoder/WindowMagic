# 06 - Build and Development

## Prerequisites

| Need | Notes |
| --- | --- |
| .NET SDK 8.0+ | `Source/global.json` pins 8.0.0 with `rollForward: latestMajor`, so a newer SDK is fine. Verified building on SDK 10.0.301 |
| .NET 8.0 Desktop Runtime | Only for *running* a framework-dependent build on a machine without the SDK |
| WiX Toolset 6.0.2 | Pulled automatically as a NuGet SDK (`WixToolset.Sdk/6.0.2`). No separate install, but the first installer build needs network access. **Pinned deliberately - see below** |
| Windows 10+ x64 | |

Nothing else. There is no test project.

## Quick reference

All commands are run from `Source/`.

```bash
# Build everything
dotnet build WindowMagic.sln -c Debug          # or -c Release

# Run from source
dotnet run --project WindowMagic.SystrayShell

# Publish (framework-dependent - what the installer consumes)
dotnet publish WindowMagic.SystrayShell/WindowMagic.SystrayShell.csproj \
  -c Release -r win-x64 --self-contained false -o ./publish/win-x64-fd

# Build the MSI (requires the publish above to have run first)
dotnet build WindowMagic.Installer/WindowMagic.Installer.wixproj -c Release
# -> WindowMagic.Installer/bin/Release/WindowMagicSetup.msi
```

Both of those were verified working as of 2026-08-31: solution builds with 0 warnings,
the MSI builds in ~3s.

VS Code tasks exist in `Source/.vscode/tasks.json` for the same operations
(`build`, `build-release`, `publish-win-x64-framework-dependent`, `build-installer`,
`build-and-package`, `kill-running-windowmagic`).

## The dev loop problem

WindowMagic is meant to run continuously, and the copy that runs at login is the
**installed** one under `Program Files (x86)`. Building in the repo does not change what is
running. It is easy to spend an afternoon "fixing" behaviour that the installed binary
never had.

**Check what is actually running before debugging anything:**

```bash
powershell -NoProfile -Command "Get-Process WindowMagic | Select-Object Id,Path,StartTime"
powershell -NoProfile -Command "(Get-Item 'C:\Program Files (x86)\WindowMagic\WindowMagic.exe').VersionInfo.FileVersion"
reg query "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" //v WindowMagic
```

## Installing a local build

`Scripts/Install-LocalBuild.ps1` handles the three useful cases. It reads the install
location from the HKCU Run key (falling back to the Uninstall registry entry) rather than
hardcoding a path, and it always prompts before stopping the running process unless you
pass `-Force`.

### Mode: Xcopy - fastest loop

Publishes, stops WindowMagic, copies the published files over the existing install folder,
restarts it. The MSI and the Run key are untouched. Requires an elevated shell because the
install folder is under Program Files.

```powershell
.\Scripts\Install-LocalBuild.ps1 -Mode Xcopy -Force
```

Add/Remove Programs will keep showing the old MSI version; only the files change.

### Mode: DevRunKey - run the repo build at login

Points the HKCU Run key at `Source/WindowMagic.SystrayShell/bin/<Config>/net8.0-windows/WindowMagic.exe`.
No elevation needed, nothing is copied. Good for living on a Debug build for a few days.

```powershell
.\Scripts\Install-LocalBuild.ps1 -Mode DevRunKey -Configuration Debug
.\Scripts\Install-LocalBuild.ps1 -Mode DevRunKey -Revert      # undo
```

The previous Run key value is saved to `HKCU\Software\WindowMagic\RunKeyBackup` first.

Two caveats with a Debug build: the single-instance mutex is compiled out under `#if !DEBUG`,
so you can accidentally run two copies; and the build folder must not be deleted by a
`dotnet clean` while it is the thing that starts at login.

### Mode: Msi - full install

Publishes, builds the MSI, installs it with `msiexec /qb` and a verbose log in `%TEMP%`.
Requires an elevated shell.

```powershell
.\Scripts\Install-LocalBuild.ps1 -Mode Msi
```

**Bump `Version` in `WindowMagic.Installer/Product.wxs` first.** Windows Installer will not
reinstall over an equal version, and will refuse a downgrade. See the version drift note below.

## Installer notes

- Definition: `WindowMagic.Installer/Product.wxs`. WiX v5+ syntax (`Package`,
  `StandardDirectory`, `Feature`).
- `UpgradeCode` is `1dc59cb4-d98c-4196-97b2-86fee30c06a2`, inherited from the original
  Visual Studio setup project. Do not change it - it is what makes upgrades upgrade.
- File inclusion is **manual**, one `<File>` element per assembly. If you add or remove a
  NuGet package reference, `Product.wxs` must be updated by hand or the MSI will build
  successfully and ship a broken install. The current publish output is 52 files and matches
  the wxs list.
- `MainExecutable` uses a placeholder component GUID
  (`12345678-1234-1234-1234-123456789012`). It works, but it is not a real GUID.
- The package installs to `StandardDirectory Id="ProgramFilesFolder"`, which for a 32-bit
  MSI package resolves to **`C:\Program Files (x86)\WindowMagic`** even though the payload is
  x64. Cosmetic, but it is why the install path looks wrong.

### Why WiX 6 and not 7

WiX 7.0.0 went stable on 2026-04-06. This project stays on the 6.x line on purpose:

- **v7 hard-fails the build** with `error WIX7015: You must accept the Open Source
  Maintenance Fee (OSMF) EULA to use WiX Toolset v7` until acceptance is recorded.
  `-p:AcceptEula=true`, `-p:WixAcceptEula=true`, and `WIX_ACCEPT_EULA=1` were all tried and
  none satisfied it; the acceptance mechanism is something else.
- **v7 also drops `TargetFramework`** from wixproj (`error WIX9002`), and
  `WixToolset.Heat` has no v7 release (6.0.2 is the newest).
- The **fee itself would not apply** - OSMF EULA v1.1 only requires sponsorship above
  US$10,000/year of revenue from projects using WiX. For a free tool this is a paperwork
  gate, not a cost.

6.0.2 (2025-08-28) is the newest v6, builds clean, and has no gate. Revisit only if v7 gains
something this installer needs.

The `WixToolset.Heat` package reference was removed: file inclusion here is manual, and the
`PublishedFiles` ComponentGroup that Heat would have populated is not referenced by any
`Feature`. `PublishedFiles.wxs` and `HeatTransform.xslt` remain in the folder but are inert.

### Versioning

Aligned as of 2026-08-31 - `Product.wxs` was bumped 0.5.0.0 to 0.6.0.0 to match the assembly:

| Where | Value |
| --- | --- |
| `SharedAssemblyInfo.cs` `AssemblyVersion`/`AssemblyFileVersion` | 0.6.0.0 |
| `WindowMagic.SystrayShell.csproj` `AssemblyVersion`/`FileVersion` | 0.6.0.0 |
| `Product.wxs` `Version` | 0.6.0.0 |

Still maintained in three places by hand. Worth collapsing into one property, e.g. a
`Directory.Build.props` at `Source/` that the csproj reads and the wixproj passes through as a
WiX preprocessor variable. Until then, bump all three together, and remember Windows Installer
will not reinstall over an equal version.

## State of the working tree (2026-08-31)

Two things worth knowing before you start iterating:

1. **The running binary predates the current source by about a month.** The installed
   `WindowMagic.exe` was built **2025-07-12**; the newest source in the tree is dated
   **2025-08-15**. Everything in the uncommitted working set - drift correction,
   multi-instance matching, the post-restore suppression window, monitor identity capture,
   auto-elevation - has **never been installed**. Any behaviour being judged from daily use
   is the behaviour of the July build.

2. **There is a large uncommitted working set**, including a ~3400-line diff to
   `PersistentWindowProcessor.cs`, the deletion of the old `.vdproj` setup project, and an
   entirely untracked `WindowMagic.Installer/` directory. Commit or stash before any
   significant refactor, or the first `git checkout` will be expensive.

Suggested first move: `-Mode Xcopy` to get current source running, then re-judge the
behaviour before changing anything.

## Repository hygiene

Done 2026-08-31:

- `.gitignore` extended to cover `Source/DebugOut.txt`, `*.7z`, `*.csproj.new`, and `logs/`.
- Deleted three tracked 0-byte files: `User32_clean.cs`,
  `WindowMagic.SystrayShell.csproj.new`, `WindowMagic.WpfShell.csproj.new`.
- Untracked the legacy `Source/WindowMagic.Setup/PersistentWindowsSetup.vdproj` (the folder
  was already gone from disk).
- `Source/AI_Instructions.md` retired. It was a status report rather than instructions and had
  drifted from the code. Replaced by `AGENTS.md` at the repo root, with a `CLAUDE.md` that
  `@`-includes it, so every agent tool reads one brief.
- `Source/WindowMagic.Installer/` and `Source/WindowMagic.Common/Configuration/ApplicationConfig.cs`
  were untracked and are now committed. The latter matters: without it the solution does not
  build from a fresh clone.
