# Phase 1 review and verification

## Starting point

Reviewed `b1873e6` (the initial workspace snapshot). Folder selection, supported
Robocopy options, process ownership, cancellation, bounded output, exit-code
classification, unit tests, and three Windows integration tests were already
implemented. They were retained. `TASK.md` contained placeholder sections; these
now document the scope already present in README and the implementation.

## Changes

- Move filesystem validation and service startup off the WPF thread so unavailable
  UNC paths and synchronous process startup cannot freeze the window.
- Check the folder picker's initial directory in the background too; handle native
  picker errors and avoid opening a delayed picker after the window closes or a copy starts.
- Keep the operation busy until validation/process shutdown finishes. Check
  cancellation before process validation and again before launch.
- Replace the open-ended output drain with one bounded batch and constant-time
  queue accounting. Show how many older lines were omitted.
- Capture scroll/selection state before replacing bound output and restore it
  after layout. Disable the read-only log's undo history.
- Add a visible validation panel, cancellation-button feedback, a status panel,
  keyboard-focus accents, and layout rounding for scaled displays.
- Explicitly import System.IO in UI-independent sources also compiled by WPF.
- Add regression tests for cancellation ownership, validation recovery, output
  retention across refreshes, and Windows locked-file/pre-canceled operations.
- Add Windows and Ubuntu CI, without new application dependencies or projects.

## Validation evidence

The original Work session was Linux and had no `dotnet` executable. Local
`dotnet restore Rovo.slnx` returned exit 127 (`dotnet: command not found`). The SDK
installation endpoint was unreachable. Local build, tests, WPF startup, and
Robocopy execution have not been claimed as successful.

The first [GitHub Actions run](https://github.com/Mokusei-Hana/Rovo/actions/runs/34679280783)
verified commit `05bbbf2` with .NET SDK 10.0.401:

| Environment | Restore | Release build | Tests |
| --- | --- | --- | --- |
| Windows | Passed | Passed, 0 warnings / 0 errors | 40 passed, 0 failed, 0 skipped |
| Ubuntu | Passed | Passed, 0 warnings / 0 errors | 35 passed, 0 failed, 5 Windows-only tests skipped |

Commit `0f1a486` added a real WPF process startup/idle-close smoke check and
background folder-picker validation. These changes are included in the local
Windows verification below.

## Local Windows follow-up (2026-09-14)

Reviewed both local branches with a clean starting worktree:

| Branch | Commit | Progress |
| --- | --- | --- |
| `main` | `b1873e6` | Phase 1 copy workflow and initial tests; TASK sections still placeholders |
| `fix/phase1-responsiveness` | `0f1a486` | Two commits ahead of main; clarified scope, responsiveness fixes, bounded output, CI and startup smoke check |

Continued from the fix branch on `codex/phase1-completion`. Phase 1 functionality
is implemented; interactive acceptance remains incomplete. No Phase 2 scope was added.

Additional changes:

- Preserve the selected retained text and viewed log lines when the 10,000-line
  limit removes the beginning of the log. Previously, unchanged character indices
  and scroll offsets could point to different text after truncation. Clip selections
  whose text has been removed, and discard stale queued viewport callbacks.
- Extend regression assertions for removed character/line counts and their reset
  between runs. Verify Chinese/Japanese destination filenames with real Robocopy.
- Extract the existing CI startup check to `scripts/Verify-Wpf.ps1`, so local and CI
  verification execute the same check.

This host is Windows 10.0.26200 and originally had only SDK 9.0.316. Downloaded
Microsoft's SDK 10.0.401 ZIP into ignored `.tools/sdk` and verified its SHA-512
against Microsoft's release metadata. The system SDK installation was not replaced.

| Local check | Result |
| --- | --- |
| Restore `Rovo.slnx` | Passed |
| Release build `Rovo.slnx --no-restore` | Passed; 0 warnings, 0 errors |
| Tests `Rovo.Tests/Rovo.Tests.csproj -c Release --no-build` | 40 passed, 0 failed, 0 skipped; includes all 5 real Robocopy tests |
| `scripts/Verify-Wpf.ps1` | Passed; responsive main window, normal idle close, exit code 0 |
| One-off WPF viewport probe | Passed: retained Unicode selection, scrolled-back viewport, tail following, and clipping a removed selection after 16,000 output lines |
| `git diff --check` | Passed |

The viewport probe uses the actual `MainWindow`, bindings, dispatcher and TextBox
with a fake output service; it does not drive native dialogs. Its temporary source
is in ignored `.tools/WpfProbe`, and the automated test report is in ignored
`TestResults/results.trx`. The current changes have not been pushed or run through
remote CI. To repeat the normal checks on this host in PowerShell 7:

```powershell
$env:DOTNET_ROOT = "$PWD/.tools/sdk"
$env:DOTNET_CLI_HOME = "$PWD/.tools/cli"
& .tools/sdk/dotnet.exe restore Rovo.slnx
& .tools/sdk/dotnet.exe build Rovo.slnx -c Release --no-restore
& .tools/sdk/dotnet.exe test Rovo.Tests/Rovo.Tests.csproj -c Release --no-build
& ./scripts/Verify-Wpf.ps1
```

## Still requires interactive Windows verification

1. Start the WPF application and inspect initial layout, error/status panels,
   keyboard focus, folder dialogs, minimum window size, and scrolling at 100%,
   150%, and 200% scaling, including moving between monitors with different DPI.
2. Use an unavailable UNC source/destination: the window must remain responsive,
   Cancel must stay pending until validation returns, and no copy may start after
   cancellation. Test actual denied-access folders with the intended user account.
3. During heavy output, scroll back, select/copy text, scroll horizontally, and
   return to the bottom. Check responsiveness and memory on a large file tree.
   Old lines intentionally disappear once the retention limit is reached.
4. Close during copying and during folder validation. No keeps the operation
   running; Yes requests cancellation and waits before closing. Cancel and restart
   repeatedly; check that no Robocopy process is left running after close.
5. Check Chinese/Japanese paths and output under the intended Windows OEM code
   page. Verify actual destination filenames separately from console rendering.

The WPF smoke check only covers startup, responsiveness, and idle close. Automated
checks do not cover visual DPI behavior, real UNC availability, log interaction,
or close confirmation while copying. No rollback,
filesystem-alias resolution, or new Phase 2 features are included.

## UI modernization

Presentation-only change. No model, service, or view-model code was touched, and
the test project does not compile any file that changed.

### What changed

- Colour tokens moved out of `App.xaml` into `Assets/Theme/Tokens.Light.xaml` and
  `Assets/Theme/Tokens.Dark.xaml`, and every control template into
  `Assets/Theme/Controls.xaml`. All brush references are `DynamicResource`, so one
  dictionary swap restyles the whole window.
- `Views/ThemeManager.cs` reads `AppsUseLightTheme` from the current user's
  `Themes\Personalize` key, applies the matching dictionary, and re-applies it when
  the shell broadcasts `WM_SETTINGCHANGE` for `ImmersiveColorSet`.
- `Views/WindowBackdrop.cs` now also sets `DWMWA_USE_IMMERSIVE_DARK_MODE` (falling
  back to attribute 19) so the title bar matches a dark app theme, and installs the
  message hook that drives the live theme switch. The Mica setup is unchanged.
- New templates for `Button`, `TextBox`, `Label`, `ListBox` (segmented selection),
  `Expander`, `ScrollBar`, `ProgressBar`, and `ToolTip`; new card, focus-ring, and
  text styles; redesigned `MainWindow.xaml` layout.
- The indeterminate progress bar uses a `ScaleTransform` wipe rather than a
  pixel-width animation, so it reads the same at minimum size and maximised.

### Deliberate deviations from the previous look

- The light accent is the requested `#005FB8`. The dark theme uses `#4CC2FF` from
  the same hue family. This is what Windows does with the system accent: `#005FB8`
  on a `#202020` surface is too dark for button fills, focus rings, and indicators.
- The subfolder selector now fills the selected segment with the accent colour
  instead of leaving it white with a small underline.

### Evidence (local Windows, this host)

| Check | Result |
| --- | --- |
| Release build `Rovo.slnx -c Release --no-restore` | Passed; 0 warnings, 0 errors (`NU1900` only: the NuGet vulnerability feed is unreachable offline) |
| Tests `Rovo.Tests -c Release --no-build` | 40 passed, 0 failed, 0 skipped — identical to the pre-change count |
| `scripts/Verify-Wpf.ps1` | Passed on 3 consecutive runs |
| XAML packaging | `App`, `Icon`, `Controls`, `Tokens.Light`, `Tokens.Dark`, and `MainWindow` all compiled to `.baml`, so both theme dictionaries are valid and packaged |
| Startup time | current 646–691 ms to first responsive frame vs baseline 655–692 ms (8 alternating samples, quiet machine) |
| Idle close latency | current 103–109 ms vs baseline 108–109 ms |

`Tokens.Dark.baml` being produced by the compiler is the only automated check that
the dark dictionary is well formed; its on-screen appearance is not covered.

Automated screen capture was attempted and is not usable on this host: the Rovo
window cannot take the foreground (`SetForegroundWindow` fails, so a screen grab
returns the occluding window), and `PrintWindow` with `PW_RENDERFULLCONTENT`
returns a different result on every run — one coherent frame, one partial frame,
and one entirely black frame for the same window. One coherent frame did confirm
the palette reaches the screen: window background `#F3F3F3`, card surface
`#FCFCFC`, `Text.Primary` `#1A1A1A`, `Text.Tertiary` `#8A8A8A`, `Accent.Subtle`
`#E8EFF6`, and `Accent` `#005FB8` in the folder badges. That frame also showed the
Mica material is **not** active here, so this host exercised the opaque-background
fallback path. No claim is made about the parts of the layout that frame did not
show; a human must confirm the rendering.

### Environment notes for this host

- `dotnet build`/`test` must run with `-m:1`. Parallel MSBuild nodes are killed
  with `MSB5021` under the DSH file sandbox.
- `dotnet restore Rovo.slnx` exits 1 with no output here. Restoring
  `Rovo/Rovo.csproj` and `Rovo.Tests/Rovo.Tests.csproj` individually succeeds.
- `dotnet test` needs a sandbox mode that permits process-handle access. Without it
  the test host aborts in `ProcessHelper.SetExitCallback` with `Win32Exception (5)`
  before any test runs. `EnableRaisingEvents` is denied even for the current
  process, so this is an environment restriction rather than a code fault.
- `scripts/Verify-Wpf.ps1` fails intermittently when the machine is busy under
  another build or test run: it samples `Process.Responding` once, immediately
  after the window handle appears. On a quiet machine it passed 3 of 3.

### Still requires interactive Windows verification

1. Compare the light and dark rendering side by side, and switch the Windows app
   theme while Rovo is open: the window, title bar, and every card must restyle
   without a restart and without a layout jump.
2. Confirm the scrollbar, segmented selector, expander chevron, hovers, focus
   rings, and the indeterminate progress wipe animate correctly.
3. Re-check the acceptance items from the previous section at 100%, 150%, and 200%
   scaling, especially the minimum window size, the two path fields, and the log.
4. Verify the log empty state and the validation panel still appear and that
   text stays legible over Mica, including with transparency effects disabled in
   Windows settings.

## Phase 2 (preview, progress, summary)

### What changed

- `CopyRequest` gained `ListOnly` and `CompactLog`. `RobocopyArguments` now also
  passes `/BYTES` for exact sizes, plus `/L` for a preview.
- `RobocopyOutputParser` (new) reads the summary table, error lines, and per-file
  rows from the live stream.
- `IRobocopyService.RunAsync` takes a progress sink and returns the parsed summary
  on `CopyResult`.
- `MainViewModel` gained the preview command, the progress denominator, the result
  summary, and the failure list; `ByteSize` formats byte counts.
- The view gained a preview button, determinate progress with rate and remaining
  time, a result card with a failure list, and a compact log switch.
  `Controls.xaml` gained a checkbox style.

### Measurements that changed the design

| Question | Measured answer | Consequence |
| --- | --- | --- |
| Is Robocopy's output localizable? | Yes. With its message resources reachable this host prints 目录 / 文件 / 字节 / 错误; with them blocked it prints English. | The parser matches shape and row position, never words. Phase 2 was planned on the assumption that Robocopy's labels are always English; that assumption was wrong, and the scope text has been corrected. |
| Does `/UNICODE` fix non-ASCII output? | No. Redirected output starts with a UTF-16 BOM (`FF FE`) followed by narrow bytes, so UTF-16 decoding yields garbage. | `/UNICODE` is not used; the OEM code page is kept. |
| Are skipped files listed? | No. A second run over an unchanged tree prints no file rows at all. | Every file row is real work, so rows can be counted directly. |
| Does `/NFL`/`/NDL` help the compact view? | No. It removes the rows progress is counted from. | The compact view filters the log inside Rovo instead. |
| Does `/L` create the destination? | No. | The preview test asserts the destination still does not exist. |
| Do `/BYTES` sizes carry separators? | No (`1500`, `2500`, `4000`). | Sizes parse as plain integers. |

Two defects were found by testing rather than by inspection: the failure detector
searched backwards from the parenthesis and landed on the space in front of it, and
because the summary rows are positional, a fixture missing its `Dirs:` row shifted
every later row.

### Evidence (local Windows, this host)

| Check | Result |
| --- | --- |
| Release build `Rovo.slnx -c Release --no-restore` | Passed; 0 warnings, 0 errors |
| Tests `Rovo.Tests -c Release --no-build` | 74 passed, 0 failed, 0 skipped (40 before; 34 added) |
| Parser tests | English and Chinese fixtures, both taken from real captured output |
| Real Robocopy integration | preview totals, failure extraction, compact filtering, and counter/summary agreement |
| `scripts/Verify-Wpf.ps1` | Passed on 3 consecutive runs |

One assertion ties both halves together end to end: on a real copy the live counters
must equal the parsed summary (`BytesDone == BytesCopied` and
`FilesDone == FilesCopied`), so the progress denominator and the reported result
cannot silently disagree.

As with the UI work, screen capture is not usable on this host, so no claim is made
about how these surfaces look. The data path is verified; the rendering is not.

### Still requires interactive Windows verification

1. Run a preview, read the summary line, then start the copy and confirm progress is
   determinate and reaches 100%.
2. Skip the preview and confirm progress stays indeterminate and never shows a
   percentage.
3. After a copy that fails on a locked file, confirm the result card and the failure
   list both appear and name the file.
4. Toggle the compact log view and confirm the file rows disappear while the summary
   stays, and that progress still advances.
5. Preview, then edit the source, and confirm the preview summary is cleared.

## Single-file source (requested after Phase 2)

Robocopy copies folder to folder, so a file source is resolved into the folder holding
it plus a filter for its name (`CopySource.Resolve`). The file keeps its name and the
destination stays a folder, so preview, progress, summary and failures all apply
unchanged. No new Robocopy switch was needed.

| Check | Result |
| --- | --- |
| Release build | 0 warnings, 0 errors |
| Tests | 81 passed, 0 failed, 0 skipped (74 before; 7 added) |
| `scripts/Verify-Wpf.ps1` | Passed on 2 consecutive runs |

The integration test that matters most copies a file whose name also exists in a
subfolder, then asserts the nested copy is absent. Omitting `/S` and `/E` for a file
source is the only thing preventing Robocopy from collecting same-named files from
every subdirectory, so that behaviour is pinned by a test rather than by a comment.

### Still requires interactive Windows verification

1. Use both source buttons: "文件夹…" must open the folder picker and "单个文件…" the
   file picker, and the chosen path must reach the source field.
2. Paste a file path into the source field and confirm it is accepted without using a
   button.
3. Confirm the two source buttons, the path field, and the destination field still fit
   at the minimum window size and at 200% scaling.

## Move mode and path swap (requested after Phase 2)

### What Robocopy actually does (measured, not assumed)

| Command | Source afterwards | Destination |
| --- | --- | --- |
| `/E /MOVE` | the whole tree is gone, **including the source root** | complete |
| `/E /MOV` | files gone, empty folders left behind | complete |
| `/E /MOVE /L` | untouched | not created |
| folder source + `a.txt` filter + `/MOV` | only `a.txt` gone; other files and folders kept | `a.txt` |
| folder source + `a.txt` filter + `/MOVE` | only `a.txt` gone (the folder was not empty) | `a.txt` |

Those measurements drive two decisions: a folder source uses `/MOVE`, and a single-file
source uses `/MOV`, so the folder holding the file cannot be removed once it empties.
`/L` changing nothing is what makes previewing a move safe, and a test pins it.

Because move deletes files permanently, it is the first Rovo feature that is confirmed
before it runs. The confirmation is composed in the view model and shown by the view,
which is the only place that owns dialogs.

### What changed

- `CopyRequest` gained `Move`; `RobocopyArguments` adds `/MOVE` or `/MOV`.
- `MainViewModel` gained `MoveFiles`, the `ConfirmDestructiveAction` hook the view fills
  in, and move-aware status and summary wording.
- The route card gained the move checkbox and its warning; the connector chip became a
  button that swaps the two paths, backed by a new `IconButton` style.

### Evidence (local Windows, this host)

| Check | Result |
| --- | --- |
| Release build | 0 warnings, 0 errors |
| Tests | 88 passed, 0 failed, 0 skipped (81 before; 7 added) |
| Real Robocopy integration | `/MOVE` removes the source tree, single-file `/MOV` keeps the folder, preview deletes nothing |
| `scripts/Verify-Wpf.ps1` | Passed on 2 consecutive runs |

### Still requires interactive Windows verification

1. Tick the move checkbox: the warning text must appear, and starting must raise the
   confirmation. Declining must leave the status saying nothing was changed.
2. Run a move on a throwaway folder and check the source folder is gone and the
   destination is complete.
3. Use the swap button: both paths must exchange, it must be disabled during a run, and
   it must clear a preview summary.
4. Check that the extra row in the route card still fits at the minimum window size.
