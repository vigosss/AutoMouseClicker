# Regression tests

Run on Windows with the SDK selected by the repository's `global.json`:

```powershell
dotnet build Ming-AutoClicker.sln -c Release
dotnet run --project Tests/Ming-AutoClicker.Tests.csproj -c Release --no-build
```

This standalone test executable has no additional test-framework dependencies. It returns a nonzero exit code on failure and is run by the build workflow. Native input is replaced with a fake sender: tests do not move the real pointer, press keys, or register desktop hotkeys.

For a focused run, append one of the following switches after `--` in the second command.

| Switch | Coverage |
| --- | --- |
| `--script-only` | Report export with retries, ambiguous or stale targets, success and Else paths, saved script parity, syntax errors, file iteration, timers, cancellation during computation and playback |
| `--tree-editor-only` | Selection, moving subtrees, history, draft recovery, script copies, menu icons, console resizing, pause and resume, breakpoints, stepping, stopping with the console collapsed, variable inspection, error location and bilingual WPF layout |
| `--tree-data-only` | Legacy migration, invalid data, references, nested macro packages with recordings, screenshot reuse, OCR and target verification |
| `--input-upgrade-only` | Bilingual click settings, interval validation, simulated timing, bounded and randomized clicking, cancellation, window binding, recording conversion and input cleanup |
| `--recording-only` | Recording controls, playback, hotkey labels, progress, timing, cleanup and bilingual footer layout |
| `--schedule-only` | Trigger timing, linked recordings, deletion and competition between manual, editor and scheduled sessions |

The report tests supply synthetic desktop frames and a fake input sender. The second-attempt success case captures two search frames, then checks the live scope and the target a final time before the click. Three misses issue no input. A separate test checks scheduling with a stored recording. OCR uses Windows language support in the test environment.

Release lifecycle checks verify that exit waits for recorded input cleanup, timed-out exit preparation can be retried, and a failed macro load preserves its possible template images during save/disposal. They use fake input and isolated temporary data directories.

To regenerate all 18 documentation screenshots, run `dotnet run --project Tests/Ming-AutoClicker.Tests.csproj -c Release --no-build -- --docs-screenshots` from the source checkout. Append one of these switches to limit the output.

| Switch | Images in both languages |
| --- | --- |
| `--tree-editor-only` | Macro editor at `docs/images/macro-editor.png` and `docs/images/en/macro-editor.png` |
| `--recording-only` | Record & Playback at `docs/images/recording-playback.png` and `docs/images/en/recording-playback.png` |
| `--input-upgrade-only` | Auto Clicker page, Position & timing dialog, and recording page |
| `--schedule-only` | Scheduled task list, editor, and time picker |

The command renders the views off screen with sample data. Chinese images go to `docs/images/` and English images to `docs/images/en/`. It never captures the desktop, runs automation, or reads or writes user data. Ordinary regression runs leave the screenshots unchanged.

The `--input-layout-only` check renders the editor's loop fields in Chinese and English at 700/800 DIP widths and 96/120/144/192 DPI. It verifies that header controls fit without overlaps and values fit without horizontal scrolling before focus and after caret changes. It runs off screen and saves `editor-input-initial-<locale>-<width>-<dpi>dpi.png` artifacts.

The suite checks input ordering, wheel signs and overflow bounds, partial failures and cancellation cleanup, macro execution, legacy JSON, cloning, hotkey conflict matching, and editor validation/save/cancel behavior. It also renders both editor panels in Chinese and English at 700×500 and 800×600 without showing a window. Images are written under `Tests/bin/Release/net10.0-windows10.0.19041.0/artifacts/`.

Macro tests cover nested calls, jumps that discard waiting callers, target renames and missing targets, and stopping mutual jumps. The macro page checks cover the start/stop button and sample the rendered background below the last card before, during, and after execution. Image tests cover all three missing-image policies, including cancellation during the loop interval and ending the main macro’s round from a child.

Macro ZIP tests check linked macros, jump cycles, shared image templates, fresh IDs, hotkey removal, toolbar commands, and failed imports and exports.

After building, run just the schedule checks with `dotnet run --project Tests/Ming-AutoClicker.Tests.csproj -c Release --no-build -- --schedule-only`. They cover the task list, editor, time picker, weekly schedules with one or more days, and compatibility with older single-day tasks. A controllable clock and temporary storage allow checks for simultaneous tasks, cancellation, saved playback options, and missed runs after a restart.

On a Windows desktop, use `--schedule-popup-only` in place of `--schedule-only` to check the real time picker popup in a test window. It uses WPF routed events without injecting system mouse or keyboard input.

Recording tests use temporary JSON storage, fake capture/input, and a controllable monotonic clock. They cover progress resets between recordings, stale callbacks, enabled-action counts and loops, stopping and cleanup failures, empty recordings, and parameter validation. Tests exercise pause and resume programmatically to verify timing. The recording page has no pause or resume button.

The recording page renders in Chinese and English at 644/784 DIP content widths (the minimum/default main window widths) and 96/120/144/192 DPI. Check that the window controls, target summary and main button share the first footer row. Progress, elapsed time and playback options stay in the second row. The footer and main button should stay in place across state changes. DPI changes invalidate all generated layout before establishing each scenario's baseline.

The `--pixel-theme-only` check renders the actual main window at 680×520 and 820×620, settings, update and confirmation windows in both languages at 96/120/144/192 DPI. It verifies that the embedded Fusion Pixel font resolves without a system-font fallback, icon pixels retain their original 24-unit coordinates, labels fit and controls do not overlap. The windows stay off screen: no native handles, tray icons or desktop hooks are created. Screenshots use the `pixel-` prefix under the test artifacts directory. Run this check with `dotnet Tests/bin/Release/net10.0-windows10.0.19041.0/Ming-AutoClicker.Tests.dll --pixel-theme-only` after building.

After building, run just the recording checks with `dotnet run --project Tests/Ming-AutoClicker.Tests.csproj -c Release --no-build -- --recording-only`.

The separate `--recording-popup-only` check briefly shows a test window and opens its actual recording menus in both languages. It verifies the native popup, light command icons, dark background and red delete icon/label, then closes the test windows. It never injects keyboard or mouse input and is excluded from default off-screen tests.

Image-matching coverage includes automatic intermediate scales, independently rendered WPF DPI samples, color distractors, missing targets, duplicate targets (including transparent padding), ignored areas, alternate appearances, cache invalidation, physical coordinates, scaled click anchors, fresh-frame verification, cancellation, and deadlines. The executor uses injected image frames and mouse input; these tests never click the desktop. Invalid configuration containers are rejected before editor cloning, and legacy wait/offset semantics are retained.

Benchmark lines compare fixed generated 1080p frames against the original three-scale and sixteen-scale strategies, and report automatic matching on small icons and 4K frames. They are local measurements, not universal latency guarantees. Original-size matching can be faster in the old early-exit strategy; the new strategy checks competing targets and verifies appearances. DPI fixtures render real WPF controls off screen, but do not replace tests in actual target applications.

Before release, verify these scenarios interactively on Windows:

- In both languages, open **Record & Playback** with no selection. Start and finish a desktop recording with the main button, then repeat with the global hotkey. Each sequence should be saved once without the input used to finish it. Select a recording, replay it once and in a loop, then stop using the button, the global hotkey and the recording's own hotkey on separate runs. Confirm playback restarts from the beginning and switching recordings resets progress.
- Check the button labels for starting and finishing a recording and starting and stopping playback. Try the default `F8`, a long combination, and a fallback to `F8` after registration fails. Only the active global hotkey should appear on the button. With no hotkey available, the button should show the action alone and remain clickable. Verify that invalid playback settings disable the button and hide the shortcut. During cleanup the button should show **Stopping…**.
- Clear the selection and try **Bind window** and **Unbind**. At minimum width, hover over a truncated target name to check the full title. Verify that a saved window recording allows rebinding only, a saved desktop recording disables both controls, and binding cannot change during capture or playback. Check the card menu, speed slider and loop controls in both languages.
- Scroll a target application vertically and horizontally, both at the current pointer position and at picked coordinates on a second monitor with negative coordinates.
- Use Click → Ctrl+A → Ctrl+C and Tab / Enter / arrow-key actions in an ordinary application; check numeric keypad behavior with the intended Num Lock setting.
- Start with a Ctrl-based control hotkey and confirm the first Scroll action waits for Ctrl to be released instead of zooming.
- Confirm global, macro, and recording hotkey conflicts report the correct step before minimizing; changing the control hotkey allows execution.
- Stop while waiting for a physical key to be released and during a repeating mixed-action macro. Confirm no keys remain held and no subsequent steps execute.
- With an isolated copy of a previous installation, verify the migration backup against the original JSON. Reopen the converted tree and old packages. Repeat in a fresh data folder, including an interrupted draft and an unreadable profile.
- In both languages, open the tree editor at its minimum size and normal size. The console should start collapsed with **Console**, **More**, **Cancel**, and **Save** in the footer. Check the icons for the examples and script commands in **More**. Expand **Console** and drag its top edge to resize it. Check that the controls fit and that **Run log** and **Variables** stay side by side.
- Create a loop with 20 iterations and a one-second wait. Press `F9` on the wait node to set a breakpoint. Leave **Debug with breakpoints** unchecked, its default, and click **Run**. Confirm execution passes the breakpoint and log timestamps match local time. Click **Pause** during the loop and check that the same button changes to **Continue** when paused. Verify that **Step** is available only while paused.
- Change the global hotkey and check that **Stop** shows the active key. Collapse the console during a run and use the red stop button in the footer. Repeat with the hotkey, then disable the hotkey and confirm the button still stops the run without showing the old key.
- Build an If / Else report macro. Set a breakpoint on the condition, check **Debug with breakpoints** in **Console**, and click **Run**. With a single match, check `result` in **Variables** before the condition executes. Step only in a disposable application because stepping executes the action. Repeat with two similar targets and check that an ambiguous match cannot trigger a click. Verify that a saved script has its own ID and no inherited hotkey or schedule.
- In both languages, check that **Auto Clicker** shows the mouse button choices and a clickable **Position & timing** summary card. With a registered hotkey, the footer should show only the hotkey hint. Open the card and press the hotkey while editing. No clicking should start.
- Check the interval and target rate in the dialog. Accept 1 and 60,000 ms, reject 0 and 60,001 ms, and verify that 100 ms corresponds to 10 clicks/s. Enable **Random interval** and check both bounds and a reversed range. Confirm the changes, reopen the dialog, and cancel a different edit. The summary should retain the confirmed values.
- Use a disposable target with a small click count. Verify that the hotkey starts immediately and stops the run. Check the footer fallback button both with a disabled hotkey and after a registration failure. In **Follow pointer** mode the button should allow 1.5 seconds to move the pointer, then let you stop clicking. Re-register the hotkey and check that the button disappears.
- In **Position & timing**, verify that **Test background click** appears only with a bound window and **Background click** enabled. Use a disposable target that records client coordinates. Change the point in the draft, enable a nonzero random offset, and set a count above one. Test before confirming. Expect exactly one click at the new client point without any offset. Cancel the dialog and verify the old settings remain and the target still reports that one click. Check that a closed or ambiguous target cannot redirect input.
- Measure both timing modes at 1 ms and at the normal interval on the target machine. Record mean click interval, process CPU usage and stop latency. Check fixed and following positions on different displays.
- Open saved older macros, save/copy a mixed macro, and reopen it to confirm all steps remain present.
- Export a macro with a linked macro and alternate image, then import the ZIP twice. Check that each copy points to its own targets and preserves the originals. Verify single-recording JSON transfers separately.
- Schedule a short macro and a playback task. Verify the next run time, tray behavior, stop hotkey, task-specific playback settings, and last result. Keep the task editor open across a deadline, then repeat with the desktop locked and verify both runs were skipped.
- Check that the editor shows the skip notice only when another task is enabled and **Disable all tasks** is unchecked. A validation error should take precedence.
- Check that **Skipped** and **Failed** fit on one line with the enabled state. Hover over each result for about 400 ms to see the full reason.
- Select and clear several weekly run days by mouse. Check for a subtle hover border and no persistent focus outline. Use `Tab` to move the light green focus outline and `Space` to toggle a day.
- For **Custom**, check all seven columns with the wheel, clicks, typing, and arrow keys. Verify that **Now** only changes the draft until confirmed. Reopen the picker after pressing `Esc`, clicking outside, clicking the time field again, and switching windows. Each dismissal should preserve the last confirmed value.
- Capture the same target at different display DPI and browser zoom levels, move its window between monitors, and verify the highlighted click point before running the macro.
- Bind a window and a relative client region; move/resize it, then minimize, cover, close, or duplicate it. Explicit scope failures must never search other windows.
- Test duplicate buttons, transparent padding, ignored changing numbers, and alternate appearances. Verify the candidate order before explicitly selecting the Nth target.
- Stop during a long image search and confirm that no later step runs. Move or remove the target before the final verification and check each missing-target setting. The macro must discard the old coordinates and follow the selected policy.

These interactive target-application and physical-hotkey checks are not replaced by the fake-input suite.

To run the focused window-visibility regression after building, use:

```powershell
dotnet Tests/bin/Release/net10.0-windows10.0.19041.0/Ming-AutoClicker.Tests.dll --window-visibility-only
```

This optional check briefly displays a synthetic target in a separate process, an owner window, a modal editor, and the matching preview. It verifies that capturing hides both application windows without ending the modal editor, that actual screen pixels expose the target, and that the preview's stop button can receive clicks. It checks normal and maximized editors and closes its test windows automatically. It does not inject mouse or keyboard input and is excluded from the default off-screen regression run.
