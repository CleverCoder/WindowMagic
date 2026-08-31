# WindowMagic

A Windows system-tray utility that remembers where your windows were for a given monitor
configuration, and puts them back when that configuration returns.

The use case it is built for: a desktop with three monitors, two of which get switched away
to another machine via a KVM or hub. Windows collapses everything onto the surviving monitor.
When the monitors come back, WindowMagic restores the arrangement.

Still relevant because Windows has never fixed this - open since the Windows 7 era:
https://answers.microsoft.com/en-us/windows/forum/windows_10-hardware/windows-10-multiple-display-windows-are-moved-and/2b9d5a18-45cc-4c50-b16e-fd95dbf27ff3

## Key features

- Tracks window layout continuously; automatically restores the layout matching the current monitor setup
- Handles different monitor setups automatically (triple, dual, single)
- Restores position, size, and window state, including maximized and minimized windows
- Fully event-driven - negligible CPU when idle
- Optional launch at login
- Remote desktop sessions benefit from running this on the target machine

## Build

Requires the .NET 8.0 SDK or newer. Nothing else - the WiX v6 installer toolchain comes in
as a NuGet SDK. All commands run from `Source/`.

```bash
# Build
dotnet build WindowMagic.sln -c Release

# Run from source
dotnet run --project WindowMagic.SystrayShell

# Publish (framework-dependent - this is what the installer consumes)
dotnet publish WindowMagic.SystrayShell/WindowMagic.SystrayShell.csproj \
  -c Release -r win-x64 --self-contained false -o ./publish/win-x64-fd

# Build the MSI (run the publish above first)
dotnet build WindowMagic.Installer/WindowMagic.Installer.wixproj -c Release
# -> WindowMagic.Installer/bin/Release/WindowMagicSetup.msi
```

## Installing a local build

Because WindowMagic runs at login from an installed copy under Program Files, building in
the repo does not change what is running. `Scripts/Install-LocalBuild.ps1` bridges that gap:

```powershell
# Fast loop: publish and copy over the installed copy, then restart it (elevated shell)
.\Scripts\Install-LocalBuild.ps1 -Mode Xcopy -Force

# Full install: publish, build the MSI, run msiexec (elevated shell)
.\Scripts\Install-LocalBuild.ps1 -Mode Msi

# Run the repo's Debug build at login instead of the installed one (no elevation)
.\Scripts\Install-LocalBuild.ps1 -Mode DevRunKey -Configuration Debug
.\Scripts\Install-LocalBuild.ps1 -Mode DevRunKey -Revert
```

Check what is actually running before debugging anything:

```powershell
Get-Process WindowMagic | Select-Object Id, Path, StartTime
```

See [docs/06-build-and-dev.md](docs/06-build-and-dev.md) for the full workflow, installer
notes, and known version-drift issues.

## Documentation

| Doc | Purpose |
| --- | --- |
| [docs/01-overview.md](docs/01-overview.md) | What it is and the primary user journey |
| [docs/02-architecture.md](docs/02-architecture.md) | As-built architecture and timing constants |
| [docs/03-behavior-spec.md](docs/03-behavior-spec.md) | Numbered requirements with implementation status |
| [docs/04-scenarios.md](docs/04-scenarios.md) | Acceptance scenarios / manual test matrix |
| [docs/05-gaps-and-risks.md](docs/05-gaps-and-risks.md) | Ranked findings and suggested order of work |
| [docs/06-build-and-dev.md](docs/06-build-and-dev.md) | Build, installer, and dev-loop workflow |
| [docs/07-latency-budget.md](docs/07-latency-budget.md) | Where restore latency goes and what is safe to cut |

## Lineage

Forked from https://github.com/kangyu-california/PersistentWindows, itself forked from
http://www.ninjacrab.com/persistent-windows/. Renamed because the refactor was extensive:

- Event-driven window position detection rather than polling
- No splash screen
- MSI installer with an auto-run option that uninstalls cleanly

### Original description

```
What is PersistentWindows?
A poorly named utility that persists window positions and size when the monitor display count/resolution adjusts
and restores back to it's previous settings.

For those of you with multi-monitors running on a mixture of DisplayPort and any other connection, you can run
this tool and not have to worry about re-arranging when all is back to normal.
```
