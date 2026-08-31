# 05 - Gaps and Risks

Findings from a read of the working tree (commit `dda78f7` plus uncommitted changes).
Ranked by impact on the primary journey: dock switch away, dock switch back, windows land
where they were.

Severity: **P1** breaks the primary journey. **P2** degrades it. **P3** correctness or
maintenance debt.

---

## G-00 (P1) - The binary that runs daily is a year-old build of different code

The installed `C:\Program Files (x86)\WindowMagic\WindowMagic.exe` was built **2025-07-12**.
The newest source in the working tree is dated **2025-08-15**. The uncommitted working set
includes a ~3400-line diff to `PersistentWindowProcessor.cs` covering drift correction,
multi-instance matching, the post-restore suppression window, monitor identity capture, and
auto-elevation.

None of that has ever been installed. Any judgement about current behaviour - including
which delays feel wrong - is a judgement about the July build, not about the code in this
repo.

Fix: `Scripts/Install-LocalBuild.ps1 -Mode Xcopy`, then re-observe before changing anything.
See [06-build-and-dev.md](06-build-and-dev.md).

Related: MSI product version (0.5.0.0), `Product.wxs` version (0.5.0.0), and assembly version
(0.6.0.0) have all drifted apart, so "which version is this" is not answerable from
Add/Remove Programs.

## G-01 (P1) - Layouts are in-memory only

`PersistentWindowProcessor.monitorApplications` is never serialized. Reboot, crash, `Exit`,
or the tray's own "Restart Elevated" wipes every saved layout. After a restart the only
layout that exists is the one captured 3 seconds after launch, for whatever configuration is
active at that moment.

Practical effect: the 3-monitor layout only survives if WindowMagic has been running
continuously since the last time that configuration was active. A reboot while docked to the
hub means the 3-monitor layout is gone.

Blocks: REQ-PER-01 through REQ-PER-05.

Note that fixing this is not just "add JSON". It forces G-02, because `pid.hwnd` keys are
meaningless after a restart.

## G-02 (P1) - Window identity is `pid.hwnd`

`ApplicationDisplayMetrics.GetKey` builds `{pidHex}.{hwndHex}`. Both values are
process-lifetime. Any app closed and reopened between capture and restore loses its direct
match and drops to the fallback passes:

- **unique process name**: only fires when exactly one saved *and* one live window share a
  process name. Fails for the common case (several Chrome windows, several VS Code windows,
  several terminals).
- **multi-instance heuristic**: scores on process name vs live window title, window area, and
  centre distance. Window titles are never persisted, so `ComputeTitleSimilarity` compares a
  *process name* against a *window title* - a deliberately weak signal, acknowledged in a
  comment in the code.

The natural durable identity - executable path plus window class plus a title pattern - is
not captured at all.

## G-03 (P2) - Two restore triggers race

`DisplayChangeMonitor.DisplayStabilizationCompleted` (the 5-phase state machine) and the
legacy `SystemEvents.DisplaySettingsChanged` handler both call
`BeginRestoreApplicationsOnCurrentDisplays()` on the same physical event, with different
readiness criteria. Whichever arrives second is dropped by the `isRestoring` flag - which
means **the restore that actually runs is whichever detector happened to win the race**, and
that varies with hardware and timing.

Both also arm their own post-stabilization force-capture timer, so the "save the new
steady-state layout" capture can fire twice at different offsets.

Fix direction: pick one detector. The 5-phase monitor is strictly the better one; the legacy
handler should be reduced to bookkeeping (`InvalidateCache`, flag setting) and stop
triggering restore.

## G-04 (P2) - Similar-config fallback can be preferred over an exact match - **FIXED 2026-08-31**

`RestoreApplicationsOnCurrentDisplays` (`PersistentWindowProcessor.cs:1093`) treats an exact
bucket with fewer than 5 windows as unusable and goes looking for a similar configuration.
On a single-monitor laptop-only setup with 3 windows open, this will restore from a
*different* configuration's layout if that one holds more windows.

The similar-match itself compares only the coordinate half of the key, in sorted order, with
50px tolerance - so two genuinely different monitor sets that happen to sit at similar
coordinates can be treated as the same configuration.

See REQ-CFG-05.

## G-05 (P2) - Monitor-mismatch detection in the verification pass is arithmetically wrong - **FIXED 2026-08-31**

`PersistentWindowProcessor.cs:1536`:

```csharp
int intersectionWidth  = Math.Max(0, Math.Min(rect.Right,  exp.Right)  - Math.Min(rect.Left, exp.Right));
int intersectionHeight = Math.Max(0, Math.Min(rect.Bottom, exp.Bottom) - Math.Min(rect.Top,  exp.Bottom));
```

The subtrahend should be the *left/top* edge of the intersection, i.e. `Math.Max(rect.Left,
exp.Left)` and `Math.Max(rect.Top, exp.Top)`. As written it uses `exp.Right`/`exp.Bottom` on
both sides, so the computed overlap ignores the monitor's left and top edges entirely and
reports overlap for windows that are nowhere near the expected monitor.

Effect: the `monitorMismatch` signal - the check that catches "this window landed on the
wrong screen" - fires on the wrong condition. The corrective reposition it gates is therefore
applied and skipped in the wrong cases. Given this is exactly the failure mode the primary
journey is about, it is worth fixing early.

## G-06 (P2) - Closed windows are never evicted

Capture only ever adds or overwrites entries. There is no sweep for dead HWNDs. Over a long
uptime a bucket accumulates entries for every window that ever existed in that configuration.
Those stale entries then compete in the fallback and multi-instance matching passes, where a
long-dead saved window can win a live window's slot and drag it to a position it never had.

See REQ-CAP-05.

## G-07 (P2) - Configuration file is inert - **FIXED 2026-08-31**

`LoggingConfig.Initialize` binds `WindowMagic:Logging`, `ApplicationConfig` binds
`WindowMagic:Application`. The shipped `Source/WindowMagic.SystrayShell/appsettings.json`
contains only a stock ASP.NET-style `Logging:` section with `Console` and `File` subsections
that nothing reads. Neither binding matches, so both silently fall back to code defaults.

`AI_Instructions.md` documents the (correct) `WindowMagic:Logging` shape - the shipped file
drifted away from it.

See REQ-APP-05.

## G-08 (P3) - Cancelling a restore poisons the process - **FIXED 2026-08-31**

`cancellationTokenSource` is a `readonly` field created once at construction
(`PersistentWindowProcessor.cs:86`). `CancelRestoration()` cancels it and nothing ever
replaces it. After one cancellation:

- every future `Task.Run(..., cancellationTokenSource.Token)` is cancelled before it starts,
- `WaitForDisplaySubsystemReady`'s `Task.Delay(2000, token)` throws immediately,
- `StateDetector.WaitForWindowStabilizationAsync` is passed an already-cancelled token.

So "Cancel Restoration" is effectively "disable restoration until the app is restarted".
Separately, the token is never observed *inside* the restore loop, so cancelling mid-restore
does not actually stop the current one.

See REQ-RES-13.

## G-09 (P3) - Fire-and-forget `System.Threading.Timer` locals can be collected - **FIXED 2026-08-31**

`var resetTimer = new Timer(...)` at `:161`, `:204`, and `:304` assigns to a local that goes
out of scope immediately. A `System.Threading.Timer` with no live reference is eligible for
collection before it fires, so the `isDisplayChanging = false` reset is not guaranteed to
run. If it is missed, `isDisplayChanging` stays true until the next display event and the
`MinDisplayChangeWaitMs` gate keeps rejecting captures.

The two timers that *are* stored in fields (`postStabilizationForceCaptureTimer`,
`driftCorrectionTimer`) do not have this problem.

## G-10 (P3) - Hardcoded application names in the logic

- `procName.Contains("CodeSetup")` skip at `:1144`, carrying its own "what is this about?"
  comment.
- Drift-correction high-priority list at `:2016`: `terminal`, `windowmagic`, `powershell`,
  `code`. Substring matching against a process name means, for example, that *any* process
  with `code` in its name gets non-normal-state drift correction.

Both should become configuration, per REQ-WIN-04.

## G-11 (P3) - No DPI awareness declared

No app.manifest, no `HighDpiMode`, no `ApplicationConfiguration.Initialize()`, and no
`configProperties` entry in the generated `runtimeconfig.json`. The process runs DPI-unaware,
so `GetWindowRect`/`SetWindowPos` operate on virtualized coordinates on any monitor that is
not at 100%. On a mixed-scaling 3-monitor desktop this quietly changes what "the same
position" means.

See REQ-DPI-01.

## G-12 (P3) - The corruption latch is permanent

`DesktopDisplayMetrics._useCoordinateKeysOnly` is set true at `:330` and `:340` on certain
exceptions and is never reset. One transient bad read during a hot-plug downgrades the app to
coordinate-only display keys for the rest of the process lifetime - which, combined with G-01,
means until the next reboot. It should be time-boxed or retried.

## G-13 (P3) - Duplicated window-inclusion rules

`WindowHelper.IsWindowOfInterest` and `PersistentWindowProcessor.IsWindowOfInterest` implement
overlapping but not identical rules, and the second one carries a block of Terminal-specific
debug logging in the hot path. A window can therefore be eligible for event-driven capture
but not for full-sweep capture, or the reverse.

See REQ-WIN-03.

## G-15 (P1) - Drift correction fights the user - **FIXED 2026-08-31**

`RunDriftCorrectionPass` runs 4 times over the 6 seconds following a restore and consults
nothing about user intent - not `HasRecentUserInput`, not `IsCaptureAllowed`, not any drag
state. It reads `GetWindowRect`, compares against the expected placement with an 80px
tolerance, and moves the window back.

So for six seconds after every monitor change, a window the user drags gets pulled back to
where WindowMagic thinks it belongs, up to four times. If a pass lands mid-drag it fights the
mouse directly.

This is almost certainly experienced as "it feels laggy and it does weird things after a
switch" rather than recognised as a distinct bug.

Fix: skip a pass entirely when `HasRecentUserInput(1500)` is true, and end the cycle early
after a pass with zero corrections instead of always running four. The capture path already
has exactly this interlock (`IsCaptureAllowed`); the restore path never got it.

Violates REQ-INV-05. See [07-latency-budget.md](07-latency-budget.md) section 3.

## G-16 (P2) - "Pre-change snapshot" fires after the change, into the wrong bucket - **FIXED 2026-08-31**

`OnDisplayChangeStarted` logs `PRE-CHANGE SNAPSHOT - Forcing full layout capture before
reconfiguration` and calls `ForceCaptureLayout()`. But it is triggered by `WM_DISPLAYCHANGE`,
which Windows sends *after* the mode change has happened. By then the monitors are already
gone and Windows has already collapsed the windows onto the survivors.

It also calls `DesktopDisplayMetrics.InvalidateCache()` immediately beforehand, so the key it
captures under is recomputed from the *new* display state. The net effect is that the
"pre-change snapshot" writes collapsed window positions into the incoming configuration's
bucket, not a snapshot of the outgoing one.

The outgoing layout does survive, but only because continuous event-driven capture kept it
current - not because of this code.

Two follow-on risks:

- `ForceCaptureLayout` does **not** call `IsCaptureAllowed()`. It is the one capture path with
  no gate at all, and it is being invoked at the single least stable moment in the whole
  cycle.
- At that moment `BuildStableDisplayKey` frequently returns `null` (all paths using fallback
  resolutions is explicitly expected right after a hot-plug), so the key degrades to
  coordinate-only. That mints a *separate bucket* describing the same physical monitors, now
  populated with collapsed positions. Because `FindSimilarDisplayConfiguration` normalises
  both keys down to their coordinate half, such a junk bucket can later be selected as a
  "similar" match for the real configuration - and it contains exactly the collapsed layout
  the user does not want restored.

Fix direction: either move the real pre-change capture to the legacy
`DisplaySettingsChanging` event (which genuinely does fire first), or drop the force-capture
here entirely and rely on continuous capture. Either way, do not force-capture into a display
key computed from an unstable display state.

## G-14 (P3) - Repository hygiene - **FIXED 2026-08-31**

Resolved: `.gitignore` extended (`DebugOut.txt`, `*.7z`, `*.csproj.new`, `logs/`); three
tracked 0-byte files deleted; the legacy `.vdproj` untracked; `AI_Instructions.md` retired in
favour of a root `AGENTS.md` with a `CLAUDE.md` include; and the previously-untracked
`WindowMagic.Installer/` project plus `Configuration/ApplicationConfig.cs` committed - the
latter meaning the solution now actually builds from a fresh clone.

Still outstanding: **there is no test project of any kind in the solution.** Verification is
entirely manual via [04-scenarios.md](04-scenarios.md). The pure functions are the obvious
starting point for unit tests - display key building, `ComputeMultiInstanceMatchScore`,
`IsConfigurationSimilar`, and the rectangle intersection logic from G-05.

---

## Suggested order of work

Revised 2026-08-31 after the persistence and threshold decisions.

**Phase 0 - get honest about what is running.** G-00. Install current source over the
July build, add per-phase timing instrumentation (REQ-LAT-04), run scenario S-01 once, and
capture a real log. Everything below is guesswork until this is done.

**Phase 1 - make it deterministic.** G-03, collapse to one restore trigger. On paper this
makes latency slightly worse; it makes every subsequent measurement mean something. Expect
the drift-correction pass count to fall, which is the evidence it worked.

**Phase 2 - stop annoying the user.** G-15, the drift-vs-user interlock. Small, isolated,
and the most likely source of daily irritation.

**Phase 3 - correctness of placement.** G-05 (the intersection arithmetic), G-16 (the
misnamed pre-change capture and the junk buckets it creates), G-04 (the 5-window threshold,
now confirmed as unintended), G-06 (evict dead windows).

**Phase 4 - tune latency.** Only now, with one path, real numbers, and correct placement:
cut `DP_DELAY` and the stillness poll granularity per
[07-latency-budget.md](07-latency-budget.md) section 5, step 2.

**Phase 5 - cleanups.** G-07 (inert config), G-08 (poisoned cancellation token), G-09 (GC-able
timers), G-12 (permanent corruption latch), G-13 (duplicated inclusion rules), G-14 (repo
hygiene), G-10 (hardcoded process names).

**Phase 6 - features.** G-01 plus G-02 together: persistence behind a setting, which forces
durable window identity. Gated on question L.3 in
[03-behavior-spec.md](03-behavior-spec.md) and on a settings surface being designed.
G-11 (DPI) belongs here too, once scenarios exist to verify against.
