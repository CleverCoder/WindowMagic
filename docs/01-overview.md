# 01 - Overview

## What it is

WindowMagic is an always-running Windows system-tray agent. It watches for monitor
configuration changes, and when the desktop reconfigures it puts application windows back
where they were the last time that configuration was active.

Lineage: forked from [kangyu-california/PersistentWindows](https://github.com/kangyu-california/PersistentWindows),
itself a fork of ninjacrab's PersistentWindows. This fork replaced the polling loop with an
event-driven capture pipeline and added a 5-phase display-stabilization state machine.

- Solution: `Source/WindowMagic.sln`, .NET 8.0-windows, x64
- Executable: `WindowMagic.exe` (from `WindowMagic.SystrayShell`, `AssemblyName=WindowMagic`)
- Version: 0.6.0.0

## Projects

| Project | Role |
| --- | --- |
| `WindowMagic.Common` | All the logic. Capture, restore, display-change state machine, Win32 P/Invoke |
| `WindowMagic.SystrayShell` | Entry point (`Program.Main`), tray icon, menu, elevation handling |
| `WindowMagic.WpfShell` | Log viewer window (`MainWindow`), also hosts the manual "Capture Layout" button |
| `WindowMagic.Installer` | WiX v6 MSI (untracked in git as of this writing) |

## Primary user journey (the one that matters)

The reason this runs 24/7 on the dev box:

1. Desktop docked, 3 monitors, windows arranged across all of them.
2. Sean switches the KVM/hub so 2 of the 3 monitors go to the work laptop.
   The dev box now sees 1 monitor. Windows collapse onto it.
3. Time passes. Work happens on the other machine.
4. Sean switches the hub back. The dev box sees 3 monitors again.
5. **Expectation: every window goes back to where it was in step 1.**

Secondary journeys:

- Undock / redock a laptop.
- Sleep and resume with a different monitor set attached.
- RDP into the machine (session sees a different virtual display) and back out.
- Change resolution or monitor arrangement in Display Settings and change it back.

## Non-goals (current)

- Not a window *manager* - it never decides where a window *should* go, only where it *was*.
- No workspace/session concept, no named layouts, no hotkeys.
- No cross-machine sync.

## Known headline limitation

Saved layouts live in memory only (`PersistentWindowProcessor.monitorApplications`). Nothing
is written to disk. Restarting WindowMagic - including reboot, crash, or the tray's own
"Restart Elevated" - discards every saved layout. See `REQ-PER-01` in
[03-behavior-spec.md](03-behavior-spec.md) and the ranked finding in
[05-gaps-and-risks.md](05-gaps-and-risks.md).
