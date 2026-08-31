# 04 - Scenarios

Acceptance scenarios for the behaviour in [03-behavior-spec.md](03-behavior-spec.md). These
are manual today - there is no test project in the solution.

## How to run these

1. Set `WindowMagic:Logging:LogLevel` to `Debug` in
   `Source/WindowMagic.SystrayShell/appsettings.json` - **note G-07: the shipped file does
   not currently contain that section, so this has no effect until that is fixed.**
2. Launch `WindowMagic.exe`, open `View Logs` from the tray.
3. Watch for these markers in the log:

| Marker | Meaning |
| --- | --- |
| `MONITOR RECONFIGURATION STARTED` | a display change was detected |
| `PRE-CHANGE SNAPSHOT` | the outgoing layout was force-captured |
| `Phase 0..4` | 5-phase stabilization progress |
| `Display configuration changed, new stable key` | a new display key was minted |
| `Restoring applications for <key>` | which bucket restore chose |
| `Restoration analysis` | direct / fallback / multi-instance match counts |
| `VERIFICATION SUMMARY` | how many windows landed off-target |
| `DRIFT CORRECTION PASS` | post-restore re-corrections |
| `Unknown display configuration` | restore aborted, no bucket matched |

The two numbers that decide pass/fail are the **match counts** in `Restoration analysis` and
the **mismatch count** in `VERIFICATION SUMMARY`.

---

## S-01 - The primary journey: hub switch away and back

**Covers:** REQ-CAP-02, REQ-CAP-03, REQ-CFG-01, REQ-RES-01, REQ-RES-04

1. Desktop with 3 monitors. Arrange 8-12 windows across all three, mixing normal, maximized,
   and minimized states. Note exact positions.
2. Wait 15s so post-move captures settle.
3. Switch the hub so 2 monitors go to the other machine. Dev box drops to 1 monitor.
4. Wait for `MONITOR RECONFIGURATION COMPLETED`.
5. Work on the other machine for several minutes. Do not close or open anything on the dev box.
6. Switch the hub back.

**Expected:** every window returns to its step-1 position, size, and show state.
`Restoration analysis` shows direct matches for all of them, `VERIFICATION SUMMARY` shows
0 mismatched.

**Variants worth running separately:**
- S-01a: leave it 4+ hours before switching back (stable-key cache and driver reassignment).
- S-01b: open and close a few apps while on 1 monitor, then switch back (exercises the
  fallback matching passes - expect degradation per G-02).
- S-01c: let the machine sleep while switched away, wake it after switching back
  (`PowerModeChanged` path plus display change together).

## S-02 - Restart of WindowMagic

**Covers:** REQ-PER-01

1. Complete S-01 successfully so a 3-monitor layout is held.
2. Exit WindowMagic from the tray, relaunch it.
3. Switch away and back.

**Expected per spec:** the layout is restored.
**Actual today:** the layout is gone. Log shows `Unknown display configuration`, or restore
runs against the 3-second startup snapshot only. This is G-01 and is the headline gap.

## S-03 - Reboot

**Covers:** REQ-PER-01, REQ-PER-02

Same as S-02 but with a full reboot, and with `Launch at Startup` enabled. Same expected
failure today.

## S-04 - App closed and reopened across the switch

**Covers:** REQ-RES-05, REQ-RES-06, REQ-CAP-05

1. On 3 monitors, place two VS Code windows and three terminal windows at distinct positions.
2. Switch away to 1 monitor.
3. Close one VS Code window and one terminal; open a fresh one of each.
4. Switch back.

**Expected per spec:** reopened windows adopt sensible saved placements and are not swapped
with each other.
**Watch for:** `FALLBACK MATCH` and `MULTI-INSTANCE MATCH` lines, and whether the two VS Code
windows end up on each other's monitors.

## S-05 - Resolution change only

**Covers:** REQ-CFG-01, REQ-CFG-04

1. Arrange windows on 3 monitors.
2. Change one monitor's resolution in Display Settings. Wait for stabilization.
3. Change it back.

**Expected:** the original layout returns. Note that resolution is part of *both* halves of
the display key, so this is a genuinely different configuration and depends on the
similar-config path or on a prior capture at that resolution.

## S-06 - Monitor arrangement change

**Covers:** REQ-CFG-02

Same 3 monitors, but drag monitor 2 and 3 to swap places in Display Settings, then swap back.
The coordinate half of the key changes; the stable half does not. Confirm the layout returns
rather than being treated as an unknown configuration.

## S-07 - Elevated window

**Covers:** REQ-RES-10

With an elevated PowerShell or Terminal window open, run S-01 twice: once with WindowMagic
non-elevated, once elevated. Non-elevated should log `Access denied` for that window and
possibly fall through to `TryRestoreElevatedWindow`; elevated should restore cleanly.

## S-08 - No feedback loop

**Covers:** REQ-INV-02, REQ-CAP-04

Run S-01 and immediately after the switch back, do nothing for 30 seconds. Then switch away
and back again *without touching any window*.

**Expected:** the second restore produces the same layout as the first. If the layout drifts
between round trips, the post-restore suppression window is leaking system-driven moves into
the store.

## S-09 - No focus or Z-order disturbance

**Covers:** REQ-RES-11

Before switching back, note which window has focus and the front-to-back order of two
overlapping windows. After restore, focus should be unchanged and neither window should have
jumped in front of the other.

## S-10 - Off-screen safety

**Covers:** REQ-RES-15

1. Arrange windows on 3 monitors, including one on the far-left monitor at negative X.
2. Switch to 1 monitor.
3. **Without** switching back, confirm that every window is reachable - visible on the
   surviving monitor, not stranded at negative coordinates.

This scenario currently has no implementation behind it (no clamping exists); it is here to
pin the decision in REQ-RES-15.

## S-11 - Long idle, no display change

**Covers:** REQ-APP-06

Leave the machine running for several hours with normal use. Confirm CPU time attributed to
WindowMagic stays negligible and the log is not flooded (the `LOCATION_CHANGE` filter plus
the 500ms debounce is what keeps this true).

## S-12 - RDP

**Covers:** REQ-CFG-06

RDP into the machine from elsewhere, work for a few minutes, disconnect, return to the
console. Confirm the console layout is intact and the RDP session did not overwrite it.
