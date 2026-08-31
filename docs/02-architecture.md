# 02 - Architecture (as-built)

Describes what the code does today. Line references are against the working tree at the
time of writing.

## 1. Data model

### 1.1 The layout store

```
Dictionary<string, SortedDictionary<string, ApplicationDisplayMetrics>>
         ^ display key            ^ window key
```

`PersistentWindowProcessor.monitorApplications` (`PersistentWindowProcessor.cs:62`).
In-memory only. No serialization anywhere in the codebase.

### 1.2 Display key

Built by `DesktopDisplayMetrics.Capture()` (`Models/DesktopDisplayMetrics.cs`). Composite of
two parts joined by ` || `:

```
<stable key> || <coordinate key>
```

**Stable key** (`BuildStableDisplayKey`) - from `QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)`.
One segment per active path, sorted:

```
{adapterId.High:X}:{adapterId.Low:X}:{sourceId}:{targetId}:{width}x{height}
```

Resolution is resolved by three fallbacks: source mode by index, source mode by search,
target mode `activeSize`. If *every* path had to fall back to the 1920x1080 default, the
stable key is treated as unreliable and `null` is returned (common right after a hot-plug).

**Coordinate key** (`BuildCoordinateLayoutKey`) - monitor rectangles ordered by Left then Top:

```
[Pos:-3840x0 Res:1920x1080],[Pos:0x0 Res:2560x1440],[Pos:2560x0 Res:1920x1080]
```

If the stable key is unavailable, `AcquireMetrics()` is used and the key is coordinate-only.

**Caching**: the stable key is cached for 30s (`_keyRecalculationInterval`) and explicitly
invalidated on every display-change signal via `DesktopDisplayMetrics.InvalidateCache()`.

**Safety latch**: an `ArgumentOutOfRangeException` or a "corrupt"/"Invalid"/"range" exception
in `Capture()` sets `_useCoordinateKeysOnly = true` permanently for the process lifetime,
downgrading to coordinate-only keys.

### 1.3 Window key

`ApplicationDisplayMetrics.GetKey(hwnd, pid)` produces `{pidHex}.{hwndHex8}`
(`Models/ApplicationDisplayMetrics.cs`). Falls back to bare HWND hex if PID is 0.

Both components are process-lifetime values. **A window key does not survive the app being
closed and reopened.** Nothing durable (exe path, window title, window class) is stored.

Per-window captured state:

| Field | Source |
| --- | --- |
| `ScreenPosition` | `GetWindowRect` - the live on-screen rect, including snapped state |
| `WindowPlacement` | `GetWindowPlacement` - `NormalPosition` plus `ShowCmd` (normal/min/max) |
| `ApplicationName` | `Process.ProcessName` (logging and fallback matching only) |
| `MonitorDeviceName`, `MonitorBounds` | `MonitorFromWindow` plus `GetMonitorInfo` at capture time |

## 2. Which windows are tracked

Two filters exist with slightly different rules:

- `WindowHelper.IsWindowOfInterest` - used by the full-sweep capture and restore passes.
- `PersistentWindowProcessor.IsWindowOfInterest` (`:637`) - used by the event hook path.

Combined rules: visible, enabled, not a child window, not a tool window, not `WS_EX_NOACTIVATE`,
has a taskbar button, not DWM-cloaked, and class is not `Shell_TrayWnd` / `Progman` / `WorkerW`.
Minimized windows *are* tracked (restored from `WindowPlacement.NormalPosition`).

## 3. Capture pipeline

### 3.1 Triggers

| Trigger | Path | Scope |
| --- | --- | --- |
| `EVENT_SYSTEM_MOVESIZEEND` | `WinEventProc` to `CaptureIndividualWindow` | one window |
| `EVENT_SYSTEM_FOREGROUND` | same | one window |
| `EVENT_SYSTEM_MINIMIZESTART/END` | same | one window |
| `EVENT_OBJECT_LOCATIONCHANGE` | filtered by `ShouldProcessLocationChange`, then 500ms debounce per HWND | one window |
| App start | `Start()` to `CaptureApplicationsOnCurrentDisplays(initialCapture: true)` | all windows |
| Display change *starting* | `OnDisplayChangeStarted` to `ForceCaptureLayout()` ("pre-change snapshot") | all windows, forced |
| ~10s after stabilization | `postStabilizationForceCaptureTimer` to `ForceCaptureLayout()` | all windows, forced |
| WPF log window button | `MainWindow.CaptureButton_Click` to `ForceCaptureLayout()` | all windows, forced |

`EVENT_OBJECT_LOCATIONCHANGE` is noise-filtered: it only proceeds if the window changed
monitor, or moved/resized by more than 50px on any edge (`WindowLocationTracker`).

### 3.2 Capture gate - `IsCaptureAllowed()` (`:410`)

Capture is refused when any of these hold:

1. Session locked, or `ignoreCaptureRequests`, or `isRestoring`.
2. Within 3000ms of process start (startup stabilization).
3. `isDisplayChanging` and less than `MinDisplayChangeWaitMs` (2500ms) since the last change.
4. Inside the post-restore suppression window (see 5.5) *and* no recent user input.

## 4. Display-change detection

Two independent detectors are wired up and both are live:

**A. `DisplayChangeMonitor`** - the 5-phase state machine. A hidden `NativeWindow` listens for
`WM_DISPLAYCHANGE`, `WM_SETTINGCHANGE`, `WM_DPICHANGED`.

| Phase | Check |
| --- | --- |
| 0 | Hardware quiet - no further messages for `BASE_DELAY` 1000ms (HDMI/single) or `DP_DELAY` 3000ms (DisplayPort or 3+ monitors) |
| 1 | `QueryDisplayConfig` returns an identical hash twice, 300ms apart |
| 2 | `Shell_TrayWnd` exists; `Shell_SecondaryTrayWnd` present for multi-monitor, checked twice 250ms apart |
| 3 | `DwmFlush()` succeeds |
| 4 | Window stillness via `StateDetector.WaitForWindowStabilizationAsync`, capped at 5000ms |

Hard deadline `MAX_STABILIZATION_TIMEOUT_MS` = 20000ms. On timeout it proceeds anyway and
raises `DisplayStabilizationCompleted(timedOut: true)`.

**B. Legacy `SystemEvents.DisplaySettingsChanging` / `DisplaySettingsChanged`** (`:132`).
The `Changed` handler independently awaits `WaitForDisplaySubsystemReady` plus
`StateDetector.WaitForWindowStabilizationAsync` and then also calls
`BeginRestoreApplicationsOnCurrentDisplays()`.

Both paths therefore race to trigger restoration; whichever loses is dropped by the
`isRestoring` guard. Both also schedule their own post-stabilization force-capture timer.

**C. `SystemEvents.PowerModeChanged`** - on `Resume`, sets the display-changing flags and
triggers restoration immediately, with an 8000ms reset timer.

## 5. Restore pipeline

`RestoreApplicationsOnCurrentDisplays()` (`:1077`). Runs under `displayChangeLock`.

### 5.1 Picking the bucket

1. Compute the current display key.
2. If that key is missing, empty, or holds fewer than `minSavedWindowsThreshold` (5) windows,
   call `DiagnosticHelper.FindSimilarDisplayConfiguration`.
3. That helper compares only the **coordinate** half of the key (`NormalizeForSimilarity`
   strips everything before ` || `), requires the same monitor count, and allows 50px
   tolerance per position and resolution component, compared **in sorted order**.
4. The similar bucket is used only if it has more saved windows than the exact bucket.
5. If nothing matches, restoration aborts with "Unknown display configuration".

### 5.2 Matching windows - three passes

| Pass | Rule |
| --- | --- |
| 1. Direct | Current window `pid.hwnd` key exists in the bucket. Skipped if the saved PID disagrees (HWND reuse guard) |
| 2. Unique process name | Among *unmatched* saved and current windows, a process name with exactly one window on each side is paired |
| 3. Multi-instance heuristic | Same process with 2+ windows on both sides: score = `1.2*(1-titleSim) + 0.8*areaDiffRatio + 0.6*min(1.5, centerDist/1000)`, greedy best-match, accepted if score < 2.2 |

Title similarity is weak by construction - no window title is persisted, so it compares the
saved *process name* against the live *window title*.

Special case: any process whose name contains `CodeSetup` is skipped outright (`:1136`) to
avoid a `SetWindowPlacement` hang.

### 5.3 Applying a placement

For each matched window:

1. If saved `ShowCmd != Normal`: temporarily set `ShowCmd = Normal` and `SetWindowPlacement`
   so Windows resolves the correct monitor from `NormalPosition`.
2. If the saved state was maximized: `SetWindowPos` to the saved screen rect first, so the
   subsequent maximize lands on the right monitor.
3. `SetWindowPlacement` with the saved placement (final state).
4. If not minimized and not maximized: `SetWindowPos` to the saved `ScreenPosition` with
   `SWP_NOZORDER | SWP_ASYNCWINDOWPOS | SWP_NOACTIVATE`.

On `ERROR_ACCESS_DENIED` (elevated/protected windows), `TryRestoreElevatedWindow` retries with
`WM_SYSCOMMAND(SC_RESTORE)`, then `SetWindowPos`, then `WM_MOVE`/`WM_SIZE` messages.

Z-order is never restored. Focus is never restored.

### 5.4 Verification and drift correction

- **Immediate verification pass**: re-reads `GetWindowRect` for every window it placed.
  Tolerance 50px position / 50px size. Also flags monitor mismatch (vs saved
  `MonitorDeviceName`) and monitor spanning. Applies one corrective `SetWindowPos`, but only
  for windows whose saved `ShowCmd == Normal`.
- **Drift correction**: 4 passes at 1500ms intervals starting 1500ms after restore
  (`StartDriftCorrectionCycle`, `:1934`). Tolerance 80px. Non-normal windows are skipped
  *unless* the process name contains `terminal`, `windowmagic`, `powershell`, or `code` -
  a hardcoded high-priority list.

### 5.5 Feedback-loop suppression

The core risk is restoring windows, seeing the resulting move events, and saving the
transitional layout over the good one. Guards:

| Guard | Value |
| --- | --- |
| `ignoreCaptureRequests` during restore | re-enabled 2000ms after restore completes |
| `suppressingSystemRepositions` window | `PostRestoreRecaptureDeferralMs` 10000ms, started *before* captures are re-enabled |
| Early exit from suppression | user input within `SuppressCaptureUserInputResumeMs` 1500ms |
| Post-restoration scheduled capture | `DelayedCaptureTimeMs + 12000` = 15000ms |
| `isDisplayChanging` reset | `DisplayChangeStabilizationMs` 8000ms |
| Post-stabilization force capture | 8000 + `PostRestoreForceCaptureDelayMs` 2000 = 10000ms (skipped if suppression still active) |

## 6. Timing constants (single reference)

| Constant | Value | Where |
| --- | --- | --- |
| `DelayedCaptureTimeMs` | 3000 | `PersistentWindowProcessor.cs:51` |
| `DisplayChangeStabilizationMs` | 8000 | `:52` |
| `ResumeSequenceDelayMs` | 8000 | `:53` |
| `MinDisplayChangeWaitMs` | 2500 | `:54` |
| `PostRestoreForceCaptureDelayMs` | 2000 | `:56` |
| `PostRestoreRecaptureDeferralMs` | 10000 | `:57` |
| `SuppressCaptureUserInputResumeMs` | 1500 | `:58` |
| `LocationChangeDebounceMs` | 500 | `:96` |
| Startup stabilization | 3000 | `:236` |
| `BASE_DELAY` / `DP_DELAY` | 1000 / 3000 | `DisplayChangeMonitor.cs:29` |
| `MAX_STABILIZATION_TIMEOUT_MS` | 20000 | `DisplayChangeMonitor.cs:31` |
| Verify tolerance | 50px pos / 50px size | `PersistentWindowProcessor.cs` verification pass |
| Drift tolerance | 80px | `RunDriftCorrectionPass` |
| Drift passes / interval | 4 / 1500ms | `StartDriftCorrectionCycle` |
| Similar-config tolerance | 50px | `DiagnosticHelper.cs:132` |
| `minSavedWindowsThreshold` | 5 | `RestoreApplicationsOnCurrentDisplays` |
| Multi-instance score threshold | 2.2 | multi-instance pass |

## 7. Process and UI

- `Program.Main` builds `IConfiguration` from `appsettings.json`, then **auto-elevates**:
  if not admin and `--elevation-attempt` is not in argv, it relaunches itself with
  `Verb = "runas"` and exits. UAC cancel (error 1223) falls through to non-elevated.
- Single-instance mutex is `#if (!DEBUG)` only.
- Tray menu: `View Logs`, `Launch at Startup`, `Cancel Restoration` (visible during restore),
  `Restart Elevated` (visible when non-elevated), `Exit`.
  **There is no manual "Restore Now" and no tray-level "Capture Now"** - the only manual
  capture is the button inside the WPF log window.
- `Launch at Startup` writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`
  (`Configuration/ApplicationConfig.cs`).
- No DPI awareness is declared (no app.manifest, no `HighDpiMode`, no
  `ApplicationConfiguration.Initialize()`), so the process runs DPI-unaware and all
  coordinates are read and written in virtualized pixels.

## 8. Configuration

`LoggingConfig` binds `WindowMagic:Logging`; `ApplicationConfig` binds
`WindowMagic:Application`. The shipped `Source/WindowMagic.SystrayShell/appsettings.json`
currently contains only a stock ASP.NET-style `Logging:` section, so **neither binding finds
anything and both fall back to code defaults** (log level `Info`, file logging off,
1000 in-memory entries). See finding G-07 in [05-gaps-and-risks.md](05-gaps-and-risks.md).
