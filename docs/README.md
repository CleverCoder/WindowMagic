# WindowMagic Documentation

Specs and design notes for WindowMagic - a Windows tray utility that captures window
layouts per monitor configuration and restores them when the configuration changes back.

## Doc map

| Doc | Purpose |
| --- | --- |
| [01-overview.md](01-overview.md) | What the product is, who it is for, the primary user journey |
| [02-architecture.md](02-architecture.md) | As-built architecture: data model, control flow, timing constants |
| [03-behavior-spec.md](03-behavior-spec.md) | **Normative spec.** Numbered requirements with implementation status |
| [04-scenarios.md](04-scenarios.md) | Acceptance scenarios / manual test matrix |
| [05-gaps-and-risks.md](05-gaps-and-risks.md) | Review findings, ranked by impact on the primary journey |
| [06-build-and-dev.md](06-build-and-dev.md) | Build, installer, and the dev loop for a tool that runs from Program Files |
| [07-latency-budget.md](07-latency-budget.md) | Where restore latency goes and what is safe to cut |

## Conventions

- **02** describes what the code does *today*. If code and 02 disagree, 02 is wrong - fix the doc.
- **03** describes what the code *should* do. If code and 03 disagree, the code is wrong - file it in 05.
- Requirement IDs are stable (`REQ-CAP-03`). Never renumber; mark superseded ones `Withdrawn`.
- Requirement status values: `Implemented`, `Partial`, `Not implemented`, `Open` (behaviour not yet decided).
- Items marked **DECISION NEEDED** are product calls that have not been made yet.

## Status

Docs bootstrapped 2026-08-30 from a read of the working tree at commit `dda78f7` plus
uncommitted changes. Codebase builds clean (`dotnet build Source/WindowMagic.sln`, 0 warnings);
the MSI builds clean too (verified 2026-08-31).

**Before acting on anything here:** the binary running at login was built 2025-07-12 and does
not contain most of the code these docs describe. See G-00 in
[05-gaps-and-risks.md](05-gaps-and-risks.md).

### Decisions recorded so far

| Date | Decision |
| --- | --- |
| 2026-08-31 | Persistence across reboot is a nice-to-have, not core. Opt-in setting, default off, scheduled after correctness and latency work. Also the seed of a standalone "saved layouts" feature |
| 2026-08-31 | The 5-window `minSavedWindowsThreshold` was not a deliberate design choice. Treat it as a bug - an exact configuration match wins whenever it is non-empty |
