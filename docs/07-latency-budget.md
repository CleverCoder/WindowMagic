# 07 - Latency Budget

Where the time goes between "monitors came back" and "windows have stopped moving", and
which delays are safe to cut.

**Read this first:** every delay in here exists because restoring too early fails. Windows
lies about display readiness for several seconds after a hot-plug - `QueryDisplayConfig`
returns fallback resolutions, secondary taskbars do not exist yet, and DWM has not settled.
Cutting a delay without verifying against [04-scenarios.md](04-scenarios.md) S-01 trades a
slow restore for a wrong one. The order below is deliberate: make the timing deterministic
first, measure second, cut third.

---

## 1. The two racing paths

On a single physical monitor change, **two independent code paths both try to restore**
(finding G-03). They have different readiness criteria and different total latency.

### Path A - `DisplayChangeMonitor`, the 5-phase machine

| Phase | Cost | Notes |
| --- | --- | --- |
| 0 - hardware quiet | **3000ms** | `DP_DELAY`, used for DisplayPort or 3+ monitors. Timer restarts on every display message, so this is 3000ms after the *last* one |
| 1 - config stable twice | **300ms** min | `QueryDisplayConfig` hash, 300ms apart, loops until two agree |
| 2 - taskbars ready | **250ms** min | Checked twice, 250ms apart; loops while not ready |
| 3 - DwmFlush | ~0 | One frame |
| 4 - window stillness | **2400ms** min | See section 2 |
| **Total** | **~5950ms** | Hard cap 20000ms |

### Path B - legacy `SystemEvents.DisplaySettingsChanged`

| Step | Cost | Notes |
| --- | --- | --- |
| `WaitForDisplaySubsystemReady` | **2000ms** | Flat `Task.Delay`, multi-monitor only. Skipped entirely when dropping to 1 monitor |
| `WaitForWindowStabilizationAsync` | **2400ms** min | Same helper as Phase 4 |
| **Total** | **~4400ms** | ~1600ms when collapsing to a single monitor |

### Consequence

**Path B wins the race roughly every time** - 4400ms against 5950ms. `BeginRestore` sets
`isRestoring`, so Path A's carefully-validated trigger is then dropped on the floor.

So in practice the restore that runs is the one that has *not* checked that
`QueryDisplayConfig` is stable and has *not* checked that secondary taskbars exist. That is
almost certainly why drift correction had to be invented: windows get placed at ~4.4s, the
shell then finishes bringing up taskbars and rearranging, and the 4 drift passes over the
following 6 seconds clean up the damage.

Drift correction is a symptom, not a feature.

---

## 2. Why "window stillness" costs 2400ms minimum

`StateDetector.WaitForWindowStabilizationAsync`:

```
lastMovementTime = now
loop:
    await Task.Delay(800)          <-- poll granularity
    if no changes and (now - lastMovementTime) >= stableTimeRequiredMs: done
```

`stableTimeRequiredMs` is 2000 (DisplayPort) or 1500 (other). With an 800ms poll, the
earliest success is the third iteration: 800, 1600, **2400**. The required-stable threshold
of 2000ms costs 2400ms of wall clock because of the poll granularity, and the non-DP case
costs 1600ms to enforce a 1500ms threshold.

Additionally, on a DisplayPort setup a failed `IsDisplaySubsystemReady` check adds a flat
**3000ms**.

---

## 3. The post-restore tail

Measured from the moment restoration completes:

| t | Event |
| --- | --- |
| 0.0s | Windows placed. Suppression window opens (10s) |
| 1.5s | Drift correction pass 1 - may move windows again |
| 2.0s | Capture re-enabled |
| 3.0s | Drift pass 2 |
| 4.5s | Drift pass 3 |
| 6.0s | Drift pass 4 |
| 10.0s | Suppression expires (or earlier on user input) |
| 10.0s | Post-stabilization force capture (deferred if suppression still active) |
| 15.0s | Post-restoration delayed capture |

So the visible settling period is about **10 seconds**, during which windows can move up to
five separate times.

### The interlock that is missing

`RunDriftCorrectionPass` does not consult `HasRecentUserInput`, `IsCaptureAllowed`, or any
drag state. For six seconds after a restore, **a window the user moves by hand gets yanked
back to its saved position.** If a window is grabbed mid-drag when a pass fires, it fights
the mouse.

This violates REQ-INV-05 and is the most likely source of "delays I am not liking" as an
experienced annoyance rather than a measured number.

---

## 4. Best case, worst case

| Scenario | First restore | Fully settled |
| --- | --- | --- |
| Collapse to 1 monitor (Path B, no subsystem delay) | ~1.6s | ~11.6s |
| Return to 3 monitors, DisplayPort (Path B wins) | ~4.4s | ~14.4s |
| Return to 3 monitors, if Path A won | ~6.0s | ~16.0s |
| Path A hits its hard cap | 20.0s | 30.0s |

---

## 5. Recommended sequence

### Step 0 - measure, do not guess

The current source already logs phase transitions. Before changing any constant:

1. Get current source actually running (`Scripts/Install-LocalBuild.ps1 -Mode Xcopy`) -
   the installed binary is from 2025-07-12 and does not contain most of this machinery.
2. Set log level to Debug, enable file logging.
3. Do one hub switch away and back.
4. Pull the real per-phase durations out of the log.

What to add first: an explicit stopwatch line per phase, and one summary line
`RESTORE TIMELINE: detect->restore Xms (phase0 A, phase1 B, phase2 C, phase4 D)`.
Right now the phases log entry and exit but not duration, so the numbers above are derived
from the constants rather than observed on this hardware.

### Step 1 - collapse to one path (no timing change, big determinism win)

Reduce the legacy `DisplaySettingsChanged` handler to bookkeeping only - set flags, call
`DesktopDisplayMetrics.InvalidateCache()` - and delete its `BeginRestore` call, its
`WaitForDisplaySubsystemReady` call, and its post-stabilization force-capture timer. Let
`DisplayChangeMonitor` be the sole trigger.

This makes latency *worse* on paper (4.4s becomes 6.0s) and correctness better, because the
restore now happens only after taskbars and display config are actually verified. Expect the
drift-correction pass count to drop; that is the signal it worked.

### Step 2 - cut the two big fixed costs

Both are safe only once Step 1 is in place, because Phase 1 and Phase 2 now genuinely gate
the restore:

| Change | Saves |
| --- | --- |
| `DP_DELAY` 3000ms to ~1200ms. Phase 1 already proves config stability by requiring two identical `QueryDisplayConfig` hashes, so Phase 0 only needs to be long enough to coalesce a burst of messages | ~1.8s |
| Stillness poll 800ms to 250ms, and `stableTimeRequiredMs` 2000ms to 1000ms. Phases 1-3 have already established that the display subsystem is up, so Phase 4 does not need to re-prove it - it only needs to catch windows mid-flight | ~1.2s |

Target after both: **first restore at ~2.5-3.0s**.

### Step 3 - fix the tail

| Change | Effect |
| --- | --- |
| Skip a drift pass entirely if `HasRecentUserInput(1500)` - the user is driving, stop interfering | Fixes the yank-back annoyance |
| Stop the drift cycle early after one pass with zero corrections instead of always running 4 | Typically ends at ~1.5s instead of 6.0s |
| Skip any window currently being dragged (`GetCapture`, or the `MOVESIZESTART`/`END` pair) | Honours REQ-INV-05 |

Target after this: **fully settled at ~4s instead of ~10s**, and no fighting the user.

### Step 4 - only if still slow

Phase 2's taskbar check polls at 250ms and requires two consecutive successes. If
measurement shows it is a real cost, tighten to 100ms polling. Low priority - it is a small
share of the budget.

---

## 6. What not to cut

- **The 20s hard cap.** It is the thing that guarantees restoration eventually happens even
  when a phase never satisfies. Leave it.
- **`MinDisplayChangeWaitMs` and the suppression window.** These prevent the
  restore-then-capture feedback loop (REQ-INV-02). Shortening them risks saving a
  transitional layout over a good one, which is a data-loss bug, not a latency bug.
- **Phase 1.** Two identical `QueryDisplayConfig` reads is the cheapest reliable signal that
  Windows has finished enumerating, and it is what lets Phase 0 shrink.
