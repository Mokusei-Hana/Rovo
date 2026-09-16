# Rovo

## Goal
Modern lightweight GUI frontend for Windows Robocopy.

## Tech Stack
- C#
- .NET 10
- WPF
- MVVM
- CommunityToolkit.Mvvm

## Architecture
- Keep the existing WPF application project and CommunityToolkit.Mvvm ViewModel.
- Views own dialogs, close confirmation, and UI-thread output updates.
- The ViewModel owns validation feedback, operation state, cancellation, and bounded output.
- Services own path validation, argument construction, and the Robocopy process.
- Models contain copy options and results. Do not add a framework or production project solely for tests.

## Phase 1 Requirements
The scope below records the existing README and implementation; it does not add a later phase.

- Select absolute source and destination folders (local or UNC). A later request
  also allows the source to name a single file; see "Single-file source" below.
- Copy new/changed files; retain destination-only files.
- Choose no subfolders, nonempty subfolders, or all subfolders.
- Configure nonnegative retry count and delay; defaults are 2 and 2 seconds.
- Show live output, completion outcome, and exit code.
- Cancel an operation and wait for Robocopy to exit before allowing another run or closing.

## Phase 2 Requirements
Phase 2 makes a run knowable: what it will do before it starts, how far it has
progressed while it runs, and what it did once it finished. It adds no destructive
mode and no persistent state, so the Out of Scope list is unchanged. It builds on
the light/dark themed UI.

### 1. Preview a run before it starts
- Add a preview action that runs Robocopy with `/L`, so nothing is created,
  changed, or deleted.
- Report at least: files that would be copied, files that already match, bytes
  that would be transferred, and the directory pairs involved.
- A preview is cancellable and is never followed automatically by a real copy.
- A preview enumerates the tree a second time, so it must be optional, run off the
  UI thread, and be skippable without delaying a copy.
- A completed preview supplies the denominator for item 2.

### 2. Determinate progress while copying
- When a file and byte total is known, show determinate progress in place of the
  indeterminate activity state.
- Also show transferred bytes against the total, files against the total, transfer
  rate, and an estimated time remaining.
- When no total is known (preview skipped, failed, or still running), fall back to
  the Phase 1 indeterminate indication.
- Progress must never jump backwards to zero, and a total exceeded because the
  source changed mid-run must clamp at 100% rather than overflow.

### 3. Structured result summary
- Parse the Robocopy summary table and present copied, skipped, and failed counts
  and bytes, plus elapsed time, separately from the raw log.
- List failed items on their own so a failure can be found without scrolling
  through the log.
- The raw log stays available and authoritative; every summary figure is derived
  from it and never replaces it.

### 4. Log fidelity and volume
- Decode output so non-ASCII paths display faithfully. `/UNICODE` was measured and
  rejected: with its output redirected it writes a UTF-16 byte order mark in front
  of narrow text, so it corrupts the stream instead of fixing it. The Windows OEM
  code page is kept, which already renders the system's own language correctly.
- Add a compact log view that hides the per-file rows, so the summary and any
  failures are not pushed out by the 10,000-line retention limit. The rows are
  filtered from the log only, because suppressing them at the Robocopy level with
  `/NFL`/`/NDL` would also remove the rows live progress is counted from.

### Phase 2 UI / UX
- The progress and summary surfaces follow the light/dark theme and stay usable at
  the minimum window size and at 100%, 150%, and 200% scaling.
- Parsing and summary computation run off the UI thread; the UI thread receives
  bounded snapshots only, as in Phase 1.
- The existing log viewport and selection behaviour is preserved.

### Phase 2 acceptance criteria
- Preview a folder tree containing new, changed, and already-matching files, and
  confirm the destination is untouched afterwards.
- Progress reaches 100% on a run whose source does not change, and degrades to the
  indeterminate state when the preview is skipped.
- Unit-test the summary and failure parsers against recorded real Robocopy output,
  including a non-ASCII path case.
- Real Robocopy integration tests cover preview, the summary, and cancellation of
  a run with a known total.

## Single-file source

Requested directly, after Phase 2 was scoped. Robocopy copies folder to folder, so a
file source is expressed as the folder holding it plus a filter for its name; the
file keeps its name and the destination stays a folder.

- The source may name an existing file. It is resolved into its folder plus the file
  name, which is passed as Robocopy's filter argument.
- `/S` and `/E` are omitted for a file source: passing either would also collect any
  file of the same name from every subdirectory.
- The subfolder choice has no effect on a file source.
- Copying a file into the folder it already sits in is rejected; copying it into a
  subfolder of that folder is allowed, because no recursion switch is passed.
- Renaming on copy is not offered, because Robocopy cannot rename.

## Move mode

Requested directly, after Phase 2. This is the first destructive mode and the request
is its scope decision; mirror and purge modes remain out of scope.

- `/MOVE` for a folder source: files and directories are moved, and the source tree
  including its root is removed.
- `/MOV` for a file source: only that file is deleted. `/MOVE` is deliberately not
  used there, because it is free to remove the folder holding the file once that
  folder empties.
- The mode is a visible checkbox in the route card rather than a control inside the
  collapsed options, so it cannot be switched on unnoticed.
- A move is confirmed before it starts. The view model composes the warning and the
  view shows it, because only the view owns dialogs.
- A preview is never confirmed and never deletes anything: `/L` was measured to
  change nothing even with `/MOVE` present.
- Cancelling leaves already-moved files where they are; they do not return to the
  source. The status line says so explicitly.
- There is no rollback and no recycle-bin step. Deletion is permanent.

## UI / UX
- Native WPF, keyboard-accessible controls, readable errors, and activity
  indication: indeterminate until a total is known, determinate once it is (see Phase 2).
- Keep folder I/O and process startup off the UI thread, including unavailable UNC paths.
- Retain at most 10,000 output lines in each pending/visible buffer; flush a bounded batch on the UI thread.
- Preserve the output viewport when inspecting previous lines; disclose omitted older output.
- Keep the window usable at minimum size and 100%, 150%, and 200% Windows scaling.
- The connector between the source and destination is a button that swaps the two
  paths. It is disabled with the rest of the card while an operation is running.

## Robocopy Integration
- Launch the system Robocopy directly with ArgumentList, without shell execution or elevation.
- Use only the supported subfolder/retry switches plus `/XJ`, `/NP`, and `/BYTES`.
  Phase 2 adds `/L` for the preview and `/BYTES` so summary sizes are exact integers
  instead of locale-formatted abbreviations such as "5.8 k". `/UNICODE` and
  `/NFL`/`/NDL` are deliberately not used.
- Drain stdout and stderr asynchronously using the Windows OEM code page. Phase 2
  confirmed `/UNICODE` cannot improve on this, so the decoding is unchanged.
- Parse the summary by shape and position, never by its words. Robocopy's output is
  localized (on a zh-CN system the rows read 目录 / 文件 / 字节 and an error reads
  错误), so matching its text would only work in one language.
- Treat exit codes 0–1 as completed, 2–7 as requiring review, and 8+ as failed.
- Reject equal/nested normalized paths; filesystem aliases and mapped drives are not resolved.
- Cancellation does not roll back copied files and may leave the current file incomplete.

## Out of Scope
Mirror and purge modes, custom flags, exclusions, saved jobs, persistence, schedules,
queues, log export, installers, WebView, large UI frameworks, databases, and plugins.

Beyond move mode, Phase 2 adds none of these.

## Acceptance Criteria
- Restore and Release build the solution with the .NET 10 SDK.
- Pass UI-independent tests and Windows-only real Robocopy integration tests.
- Complete the manual Windows checks in README.md; cross-building does not verify WPF runtime behavior.
- Record actual validation evidence and any unavailable checks in VERIFICATION.md.

## Agent Workflow
1. Inspect
2. Plan
3. Implement
4. Build
5. Test
6. Review

### Development and validation policy
- Prioritize implementing the requested functionality. Run only the necessary
  build and existing tests appropriate to the change; do not repeat equivalent checks.
- Do not create extra UI test projects, probes, or temporary verification tools
  unless needed to investigate a concrete bug.
- List UI/UX behaviors requiring manual confirmation for the user to check.
- Commit completed work directly; permission to commit does not imply permission to push.
- Phase 2 is specified above, and move mode was requested on top of it. The
  exclusions, saved jobs, persistence, schedules, queues, log export, installers, and
  the mirror and purge modes in Out of Scope still need their own scope decision
  before any of them is added.

## Current Progress (2026-09-14)
- [x] Review `main` and `fix/phase1-responsiveness`; continue from the latter.
- [x] Implement Phase 1 copy options, validation, cancellation, and bounded live output.
- [x] Correct retained log selection/viewport when older output is removed.
- [x] Local .NET 10 restore and Release build (0 warnings/errors).
- [x] Pass all 40 tests on Windows, including 5 real Robocopy integration tests.
- [x] Pass WPF startup/idle-close smoke check and focused log viewport probe.
- [x] Modernize the UI: split colour tokens into light/dark dictionaries, follow the
  Windows app theme at runtime, restyle every control template, and rebuild the
  window layout. See VERIFICATION.md for the evidence and the manual checks left.
- [ ] Complete remaining interactive Windows checks: DPI/keyboard/dialogs, actual
  unavailable UNC and denied access, close confirmation during copying/validation,
  and extended large-tree responsiveness. See VERIFICATION.md for exact evidence.

### Phase 2 progress
- [x] Preview a run before it starts (`/L`).
- [x] Determinate progress, transfer rate, and time remaining.
- [x] Structured result summary and failure list.
- [x] Compact log view, and `/UNICODE` measured and rejected.
- [ ] Confirm the preview, progress, summary and failure surfaces on screen; this
  host could not capture the window, so only the data path is verified. See
  VERIFICATION.md.
