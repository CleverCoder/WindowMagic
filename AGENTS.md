# AGENTS.md

Guidance for AI agents working in this repository.

## What this project is

WindowMagic is an always-running Windows system-tray agent that captures window layouts per
monitor configuration and restores them when that configuration returns. The driving use case
is a 3-monitor desktop where two monitors get switched away to another machine via a KVM/hub
and later come back.

It is a real daily-driver tool, not a toy. Changes ship to a machine that runs this
continuously. Prefer conservative, verifiable changes over clever ones.

## Read these before changing behaviour

`docs/` is the source of truth for intent. Do not rediscover this by reading the code.

| Doc | Read it when |
| --- | --- |
| `docs/02-architecture.md` | You need to know how capture/restore actually work today, or what a timing constant is for |
| `docs/03-behavior-spec.md` | You are changing behaviour. Requirements are numbered (`REQ-RES-04`); cite them in commit messages |
| `docs/04-scenarios.md` | You need to verify a change. These are the acceptance scenarios |
| `docs/05-gaps-and-risks.md` | Before "fixing" something - it may already be a known, ranked finding with a planned sequence |
| `docs/06-build-and-dev.md` | Building, the installer, or getting a local build to actually run |
| `docs/07-latency-budget.md` | You are tempted to change a delay or timeout |

**Keep them current.** If you change behaviour, update `docs/03-behavior-spec.md`. If you
change architecture, update `docs/02-architecture.md`. If you fix a listed finding, mark it in
`docs/05-gaps-and-risks.md`.

## Build

Everything runs from `Source/`. Requires .NET SDK 8.0+ (verified on 10.0.301).

```bash
dotnet build WindowMagic.sln -c Debug            # 0 warnings expected - keep it that way
dotnet run --project WindowMagic.SystrayShell

# Installer pipeline: publish must run before the MSI build
dotnet publish WindowMagic.SystrayShell/WindowMagic.SystrayShell.csproj \
  -c Release -r win-x64 --self-contained false -o ./publish/win-x64-fd
dotnet build WindowMagic.Installer/WindowMagic.Installer.wixproj -c Release
```

There is no test project. Verification is manual, via `docs/04-scenarios.md`.

## Critical context

**The installed binary is not this code.** WindowMagic runs at login from
`C:\Program Files (x86)\WindowMagic\`. Building in the repo changes nothing about what is
running. Always check before reasoning about observed behaviour:

```powershell
Get-Process WindowMagic | Select-Object Id, Path, StartTime
```

Use `Scripts/Install-LocalBuild.ps1` to get a local build running. See
`docs/06-build-and-dev.md`.

**Restarting WindowMagic destroys all saved layouts.** Layouts are held in memory only
(`PersistentWindowProcessor.monitorApplications`); nothing is persisted to disk. Killing the
process is data loss for the user, not just an inconvenience. Never stop it without saying so.

**WiX is pinned to 6.0.2 deliberately.** WiX v7 hard-fails the build until the Open Source
Maintenance Fee EULA is accepted. Do not bump the `WixToolset.Sdk` version casually.

## Conventions

- Emoji log prefixes are an established convention here (`🔄` display change, `📸` capture,
  `🧭` drift correction, `🚨` critical). Match the surrounding style.
- `Log.Info` for user-meaningful events, `Log.Debug` for diagnostics, `Log.Write` for the
  restore/capture detail trail.
- Every Win32 call site tolerates failure. Never let a P/Invoke failure escape and kill the
  process - this app must not crash during a display transition.
- Timers that must fire are stored in fields, not locals. A `System.Threading.Timer` assigned
  only to a local is eligible for GC before it fires.
- Config binds `WindowMagic:Logging` and `WindowMagic:Application` from `appsettings.json`.
  Keep the shipped file's schema matching what the binder reads.

## Things that are easy to get wrong

- **Capture/restore feedback loop.** Restoring windows generates move events. If those get
  captured, a transitional layout overwrites a good one. That is data loss. The suppression
  window and `IsCaptureAllowed()` exist for this - understand them before touching timing.
- **`ForceCaptureLayout()` bypasses `IsCaptureAllowed()`.** It is the one ungated capture
  path. Never call it while the display configuration is unstable.
- **`WM_DISPLAYCHANGE` arrives *after* the mode change.** Only
  `SystemEvents.DisplaySettingsChanging` fires beforehand. Getting this backwards means
  capturing collapsed window positions over a good layout.
- **Window keys are `pid.hwnd`** - process-lifetime, not durable. Anything that needs to
  survive a restart needs a different identity scheme (see `REQ-PER-03`).

## Scope discipline

`docs/05-gaps-and-risks.md` ends with a suggested order of work, phased deliberately:
determinism first, then user-facing annoyances, then placement correctness, then latency
tuning, then features. Latency constants in particular should not be tuned before the
restore-trigger race is resolved and real timings are measured - the doc explains why.
