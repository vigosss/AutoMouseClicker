# Ming AutoClicker User Guide

[Back to the project](../README.en.md) · [简体中文](guide.zh-CN.md)

Start with a short run in a test window. Check that the global hotkey (`F8` by default) stops it. Before upgrading, back up the `Data` folder next to the executable.

| Task | Topics |
|---|---|
| Get started | [Auto clicking](#configure-auto-clicking) · [Recording and playback](#record-and-replay) · [Your first macro](#edit-your-first-macro) |
| Run and debug | [Console](#run-and-debug-in-the-console) · [Order report example](#export-an-order-report) · [Schedules](#schedule-a-macro-or-playback) |
| Organize a macro | [Conditions, variables, and loops](#conditions-variables-and-loops) · [Calling other macros](#run-another-macro) · [Scripts and functions](#view-and-edit-scripts) |
| Send input and recognize targets | [Scrolling and keys](#scroll-and-keyboard-actions) · [Find color](#find-color) · [Find image](#find-image-action) · [OCR and locked screenshots](#ocr-and-locked-screenshots) |
| Configure and transfer | [Hotkeys](#settings-and-hotkeys) · [Language](#language-settings) · [Import and export](#import-and-export) · [Data and compatibility](#data-and-compatibility) |

## Configure Auto Clicking

1. In **Auto Clicker**, choose the left, middle, or right mouse button and click the **Position & timing** summary card. For a first test, set **Click interval** to `100` ms and **Click count** to `3`.
2. Choose **Follow pointer** or pick a point with **Fixed position**, then confirm the settings. The start/stop hotkey cannot start clicking while you edit the options.
3. Move the pointer to a harmless test target and press the hotkey shown in the footer (default `F8`) to start immediately. Press it again to stop early. Check the actual click count and mean interval after the run.

If the hotkey is disabled or fails to register, use **Start clicking** and **Stop clicking** in the footer. Starting from the button gives you 1.5 seconds to position the pointer in **Follow pointer** mode or to focus a bound window in foreground mode.

| Option | Effect |
|---|---|
| Click interval | 1–60,000 ms. The dialog shows the target rate. An interval of 100 ms targets 10 clicks per second. Hold duration and system load affect the actual rate. |
| Random interval | Enable this option and set a minimum and maximum within 1–60,000 ms. Each interval is picked at random from that range. |
| Click count and hold duration | Choose a positive count or `0` to repeat until stopped. Hold for 0–60,000 ms per click. Use `0` to release immediately. |
| Random offset | Each axis has its own offset limit of 0–65,535 pixels in either direction. |
| Mode | Use **Low CPU mode** for routine work. **High precision mode** can help with short intervals and may increase CPU use. |

**Bind window** uses a fixed point in pixel coordinates relative to the upper-left corner of the client area, excluding the title bar and borders. The point follows window movement and DPI changes. Pick it again after layout changes. For foreground clicks, focus the window, uncover the point, and use the hotkey. Input stops if the target closes, is minimized, cannot be identified uniquely, or the point falls outside the client area. A title change may require rebinding.

In **Position & timing**, **Test background click** appears only after you bind a window and enable **Background click**. **The test immediately sends one real background click using the current unsaved settings.** It targets the specified client coordinates and ignores random offsets. Choose a harmless point first. **Cancel** discards the changes but cannot undo a click already sent.

Some apps ignore background click messages. Check the target’s response even when sending succeeds. The same limitation applies to the **Background click** macro action.

## Record and Replay

On **Record & Playback**, click the button at the lower right or press the global hotkey shown on it (`F8` by default). If the hotkey is unavailable, the button shows only the action name. You can still click it.

1. **Choose what to record.** If a recording is selected, click **Clear selection**. Check for **Desktop** or a window name at the bottom. Use **Bind window** to choose a target or **Unbind** to return to desktop recording. Only input sent while the bound window is in the foreground is recorded. Focus that window before using the hotkey to start recording or playback.
2. **Record and save.** With the default hotkey, the button changes from **Press F8 to start recording** to **Press F8 to finish recording**. Press the key again or click the button to finish and save. Avoid typing passwords or other sensitive information while recording.
3. **Play a saved recording.** Select a recording and set the speed (0.5×–5×), a positive loop count or infinite looping, and a nonnegative gap between loops in milliseconds. The button changes from **Press F8 to start playback** to **Press F8 to stop playback**. A new run after stopping starts at the beginning.

The second row at the bottom shows action progress and elapsed time. Hover for the current loop and error details. Recording captures pointer movement, button presses and releases, wheel input, and keystrokes. One click may span several actions. Open **More** on a recording to set its own hotkey, optimize it, rename it, or delete it.

You can rebind a saved window recording to another window, but you cannot unbind it. Check the client area size and coordinates after rebinding. A saved desktop recording cannot be bound to a window. When the display layout changes, manual playback of a desktop recording offers **Map and replay**. Proportional mapping can shift the click points. Scheduled playback skips these runs, and a macro playback node stops on the mismatch.

To edit individual events, select a recording and use **Convert to macro**. The copy has separate waits, moves, presses, and releases. The original recording stays intact. To pick up later changes to a recording, add a **Play recording** node and select the saved recording. Playback runs once at normal speed before the next node.

## Edit Your First Macro

1. Open **Automation Macros → Create Macro** and enter a name. **More → Add example · Click, wait and press** appends three steps that click `(320, 450)`, wait 0.5 seconds, and press Enter.
2. Select the click, pick a new test point in the properties panel, and check it with **Preview point**. Confirm which control will receive Enter and what it will do.
3. Use **Add action** to open the searchable library. Insert before or after the selection or at the end of the root list. Select a group and choose **Insert child**. For a condition’s alternative path, choose **Insert in Else**.
4. Drag above or below a row to reorder steps, or onto the middle of a group or an Else row to nest them. Select multiple rows with `Ctrl` or `Shift`. Use `Ctrl+C` / `Ctrl+V` to copy and paste subtrees and `Ctrl+Z` / `Ctrl+Y` to undo and redo. The button on the right of a group expands or collapses the branch. Disabling a parent skips the whole branch.
5. **Save** the macro, select it in the list, then click **Start** or use the hotkey. The editor automatically saves drafts. When reopening a macro with unsaved edits, choose **Restore draft** or **Discard draft**. Save a restored draft to replace the saved version.

Coordinate, image, and color click steps support **Button hold time (ms)**. The default of `0` releases the button immediately. If an emulator misses clicks, try `100` on the affected step and adjust it based on the response.

## Run and Debug in the Console

Click **Console** at the bottom of the editor to expand it. Drag its top edge to adjust the height. The **Run log** shows local timestamps alongside the current values in **Variables**.

**Running, debugging, and stepping send real input.** Check the target window and click positions before starting.

1. Click **Run** to execute the macro as currently edited. **Debug with breakpoints** is off by default, so execution continues through breakpoints.
2. To pause before a node, select it and press `F9` to set a breakpoint. Check **Debug with breakpoints**, then click **Run**.
3. Click **Pause** during a run. The same button changes to **Continue** once execution pauses. **Step** is available only while paused.
4. Click **Stop** to end the run. If the button shows a hotkey, you can also press that key to stop. If you collapse the console during a run, a red stop button stays in the editor footer.

If a macro stops early, open **Settings → Open macro log folder** in the main window. The app writes `macro.log` next to its executable and records each step’s round, selected policy, outcome, duration, and failure reason. Each log is limited to 1 MiB. The previous file is kept alongside it as `macro.previous.log`. Logs from version 1.3.0 are still in `%LOCALAPPDATA%\Ming-AutoClicker\logs`.

## Export an Order Report

1. On a test order page, click **Export** manually. Record just the subsequent save steps and name the recording **Save report**. Allow time for the dialog to load and choose a test file you can safely overwrite.
2. Create an empty macro. Choose **More → Add example · Export report**. Select the **Find** node, choose the order window in advanced settings, and capture or import the Export button image. Keep the target visible. **Test match** shows candidates and the click point without clicking.
3. The example uses **Save match result** to store the result in `result`. It tries up to three times, waiting 1,000 ms after a miss before trying again. A match ends the search immediately. After the final miss the condition runs without another delay.
4. Expand `If / Else`. When `result.found` is true, the macro clicks `result.position` and plays **Save report**. Check the recording selection in **Play recording**. On a miss, Else stops the macro. Ambiguous matches, invalid templates, or a target change before the click can stop execution early.
5. Select the condition and press `F9` to set a breakpoint. Open **Console**, check **Debug with breakpoints**, then click **Run**. Execution pauses before evaluating the condition. Compare `result` in **Variables** with the **Run log**. Verify the click position before choosing **Step** or **Continue**. Once you have verified the exported file, you can [schedule the macro](#schedule-a-macro-or-playback) daily at 09:00.

**Stepping through a click or playback node sends real input to the target application.** If a release fails, manually press and release the affected key or mouse button.

## Conditions, Variables, and Loops

- Use **Set variable** to enter a name and expression. A name can contain letters, digits, and underscores. Begin with a letter or underscore and avoid keywords and built-in names. **Variables in scope** shows available variables, types, and source nodes. Try `result.found and result.count == 1`. Compare with `==` or `~=` and combine expressions with `and`, `or`, and `not`.
- **Save match result** returns `found`, `score`, `count`, and `matches`. A specific target also supplies `x`, `y`, and `position`. **Save all matches** provides no single click point when several targets match. Check `count` before reading fields such as `matches[1].x`. A **Click** node referencing `result.position` rechecks the live screen first.
- Add children to a **Loop**, then set the count and interval. A blank expression uses the fixed count. Expressions must return a nonnegative integer. Use `0` for an infinite loop. **Break** exits the innermost loop. **End this round** applies to the main macro’s round.
- Use **Define block** at the root and **Call block** by name in the same macro. Circular calls are rejected. Use **Start timer** and **Read timer** to store elapsed milliseconds in a variable.
- **For each line in file** accepts text files up to 8 MiB and 100,000 lines. It assigns each line to a variable and runs the children. With `line` as the variable name, put the remaining actions under the condition `line ~= ""` to skip empty lines.

## View and Edit Scripts

**More → View script** opens a preview without running it. Choose **Save as script** and then **Edit script** on the new item in the list. The copy retains the current actions and settings. The original macro, hotkeys, and schedules stay unchanged. Script edits do not convert back into visual nodes. Use a **Custom code** node to add a short script directly to the tree.

Scripts and expressions use Lua syntax through MoonSharp. Basic functions, `math`, `string`, `table`, `pairs`, and `ipairs` are available. Try this example in **Custom code** to calculate a sum and write it to the log.

```lua
local total = 0
for _, n in ipairs({2, 3, 5}) do
    total = total + n
end
if total > 0 then
    log("total", total)
end
```

| Function | Behavior |
|---|---|
| `log(...)` | Writes the arguments to the run log separated by spaces. |
| `wait(ms)` | Waits an integer number of milliseconds from 0 to 3,600,000. The visual **Wait** node uses seconds. |
| `move(x, y)` | Moves the pointer to integer desktop coordinates. |
| `click(x, y)`, `click(x, y, "right")` | Left-clicks or right-clicks at desktop coordinates. Direct coordinate clicks skip image verification. |
| `key(vk)` | Presses and releases a Windows virtual key supported by the key selector. For example, `key(13)` sends Enter. A conflict with a registered hotkey stops the macro. |
| `input(text)` | Types text into the focused control. |
| `action(index)` | Runs a retained action by its original tree number. Numbering starts at 1, with parents before children. Disabled nodes keep their numbers but cannot run. Keep the generated calls where possible. |

Generated code assigns image results to variables, as in `result = action(1)`, and uses `action(index, count)` to validate loop counts. The script controls branches, loop bodies, and block calls. Calling a parent’s number alone does not run its children.

The script environment omits `io`, `os`, `require`, `loadfile`, and `print`. Use `log` for output. Scripts can still invoke retained actions to read selected files, play recordings, run other macros, or send input to foreground applications. Review macros and run only those you trust.

## Import and Export

On **Automation Macros**, select an entry macro and click **Export**. The ZIP includes the entry macro, macros it calls or jumps to, scripts and retained actions, primary and alternate images, and referenced recordings. **Check screenshots, typed text, recorded keys, and scripts for sensitive information before sharing.**

On another computer, click **Import** and select the ZIP directly. The app creates independent copies, numbers duplicate names, and reconnects macros, images, and recordings. Importing does not run scripts. Copy external files used by **For each line in file** separately and check their paths. Verify window bindings, screen coordinates, and templates. Reassign hotkeys and schedules. To transfer a single recording, use JSON import or export on **Record & Playback**.

## Schedule a Macro or Playback

1. Open **Scheduled tasks → Create task**, name the task, and select **Automation Macros** or **Playback**. Choose a saved item. Playback tasks only replay existing recordings and never start recording.
2. Choose **Hourly**, **Daily**, **Weekly**, or **Custom**. For **Weekly**, select one or more days under **Run on**. Selected days have a green background. Use `Tab` to move the light green outline and `Space` to toggle a day. Existing weekly tasks keep their original day. **Custom** runs once on a specific date and time.
3. Set **Run time** in local time. **Now** updates the draft. Confirm to apply it. Pressing `Esc`, clicking outside, clicking the time field again, or switching windows closes the picker and keeps the previous value. Milliseconds range from 0 to 999. System load can affect the actual start time.
4. Macros use their saved loop settings. Playback defaults to one run at 1× speed with a 0 ms gap. Expand **Playback settings** to change speed, loop count, infinite looping, or the gap for this task. Manual playback settings stay unchanged.
5. Choose **Enabled** and click **Confirm**. Toggle individual tasks in the list or select **Disable all tasks** to pause future runs.

**Prepare the target window and keep the desktop unlocked.** Closing the main window leaves the app running in the system tray. Right-click the tray icon and select **Exit** to stop the app. Missed runs are skipped when you reopen it.

The app skips a run if another automation is active, you are editing a task, a modal dialog is open, the desktop is locked, or the run time has passed. For recordings without a bound window, scheduled playback skips a run if the virtual desktop bounds have changed. When tasks are due together, the app attempts only the first task created. One-time tasks are automatically disabled when due. Recurring tasks wait for their next occurrence.

## Run Another Macro

Select a target under **Add action → Run another macro**. The target can run without a hotkey and its reference survives renames and hotkey changes.

- **Call and return** runs the target’s steps once, then continues with the next step in the caller. A macro can call multiple levels deep or call the same target twice. Startup identifies circular calls such as A calling B and B calling A.
- **Jump to target** discards the rest of the current macro and any waiting callers. The target starts at its first step with its own loop count and interval. Two macros can jump to each other. The global stop hotkey stops the entire session.

## Scroll and Keyboard Actions

- **Scroll** supports up, down, left, or right and a positive number of notches. The default is one notch down. Each notch represents 120 Windows wheel units. The system and target application determine the distance. Horizontal scrolling requires support in the target application.
- Scroll at the current pointer position, or select screen coordinates with the coordinate picker. Negative coordinates on multiple monitors are supported. The pointer remains at the specified position after scrolling.
- **Keyboard** presses and releases a main key with optional Ctrl, Alt, Shift, or Win modifiers. Letters, digits, F1–F24, arrow, navigation and editing keys, and the numeric keypad are supported.
- For a held key, combine **Key down**, **Wait**, and **Key up**. Use **Input text** with an optional character interval for longer strings. Move, press, and release the mouse separately or configure the start, end, and duration of a drag.
- Keys go to the foreground window. Add a preceding Click action to focus the intended control and Wait actions where a delay is needed. Release physically held modifiers and the target key before the keyboard step runs. The macro remains stoppable while waiting for release.
- If a key step matches an active control hotkey, startup identifies the macro and step. To run the assigned macro, change the step to **Run another macro**. To send the keystroke to the foreground app, change the control hotkey.

## Find Color

Choose **Add action → Find color → Pick screen color**. Move the crosshair to preview the pixel in the swatch beside its hex value, then click to select it. You can also enter a `#RRGGBB` value. The default tolerance of 5 allows each RGB channel to differ by up to 5. Use 0 for an exact match.

On a Windows extended desktop, **Entire desktop** searches the primary display and all external displays. With **Select region**, you can draw a box on any display or across displays as long as the whole rectangle falls on visible screen space. **Test match** marks the first matching pixel, scanning each row from left to right, starting at the top.

New Find color steps default to **Left click**. You can also choose **Right click** or **Move mouse to**. The step acts once when it finds the color. The default wait is 30 seconds. Use 0 to search once. A missing color can stop the macro, skip the step, or end the round.

Existing **Remember position** steps keep their saved names. Later Click steps in the same macro and round can still use those coordinates. You can change an existing step to a click or a move. Steps with a saved window scope keep searching that window until you select a new scope.

To keep clicking a green button until it disappears, loop a macro containing one Find color step. Choose **Left click**, set the wait to 0, select **Stop execution** when missing, and set the macro’s loop interval to the delay between clicks.

## Find Image Action

Drag to select a region and use the eight handles to fine-tune it. The overlay shows the selection size as you drag. Capture a distinctive region that stays consistent. Retake templates with a solid color or too little detail.

Emgu CV (OpenCV) searches for uniformly scaled targets from 0.5× to 2×. It refines the scale after the initial search and caches templates, grayscale images, and scaled variants until the template file changes. Transparent templates, multiple monitors, and negative coordinates are supported. **Test match** shows candidates, click locations, and the reason for a miss on the captured frame. You can cancel the test. It sends no clicks.

| Option | Description |
|---|---|
| Capture / Import image | Capture a screen region or import a local template image |
| Target position | Pick a point in the preview. It defaults to the center and scales with the match |
| Operation | Left-click, right-click, hover at the target, or save a single result or all matches. |
| Wait time for direct actions | Up to 30 seconds by default. Use `0` for one bounded search. |
| Missing target for direct actions | Stop execution (default), skip this step, or end the main macro’s round and wait its loop interval before the next round. |
| Saved results | Set a result variable, maximum attempts, and retry interval in milliseconds. An ordinary miss returns `found = false` for subsequent conditions. |
| Advanced · threshold | The default grayscale threshold is 0.8. The app never lowers it automatically. Scores measure similarity and cannot be read as probabilities. Color and structure must also pass verification. |
| Advanced · scope | Visible desktop, fixed screen region, or selected window and relative client region |
| Advanced · multiple targets | Reject ambiguity by default, or explicitly select the Nth result sorted by Y then X |
| Edit template | Select the target position, mark ignored areas, reset to center, or clear ignored areas |
| Alternate appearances | Additional templates for the same step, each with its own anchor and ignored areas |

For example, with a 12-second image wait and **Skip this step**, the macro skips the click and continues if the search is still running when the wait expires. **End this round** counts the round toward the main macro’s loop limit. The last or only round ends immediately. To check for an optional popup just once, set the wait to 0.

If the target of a direct image or color action disappears or moves during the final check, the macro discards the old coordinates and follows the step’s missing-target setting. An unfinished one-shot image scan, a timeout during the final check, an invalid template, a capture failure, too many candidates, or an ambiguous match stops the macro and reports the cause.

Legacy macros retain their waiting behavior and fixed-pixel X/Y offsets until a new click anchor is selected. Both legacy `AdaptiveScale` values now use automatic matching. An unavailable explicit scope never falls back to other windows. Window matching requires visible, non-minimized, unobscured content. Uniform scaling is supported. Rotation, nonuniform stretching, or changes in layout can prevent a match.

## OCR and Locked Screenshots

For **OCR**, pick the top-left and bottom-right corners of the screen region and set a result variable such as `label`. A later condition might use `label == "Complete"`. Recognition runs locally. Windows picks an available OCR engine from the user’s language list. Install the corresponding Windows OCR language component if needed. Reduce the region if it exceeds the supported size. To verify the text, set a breakpoint on the next node and check **Debug with breakpoints** in the [console](#run-and-debug-in-the-console) before running. Inspect **Variables** when execution pauses.

**Lock screenshot** lets image searches, color searches, and OCR read multiple regions from the same desktop frame. Use **Unlock screenshot** before checking for changes. Otherwise, retries keep reading the old frame. Target verification before a click still uses the live screen.

## Settings and Hotkeys

Open **Settings** in the lower-right corner to configure the global start/stop hotkey. Supported hotkeys are `F1`–`F12`, or `Ctrl` / `Alt` / `Shift` combined with a letter or number. Letters and numbers cannot be used alone to prevent accidental activation while typing.

| Key | Action |
|---|---|
| Configured global hotkey (`F8` by default) | Start or stop auto-clicking, macro execution, recording, or playback. On the **Record & Playback** tab, the hotkey starts playback when a saved recording is selected, or starts recording when nothing is selected. |
| `F9` | Toggle a breakpoint on the selected node. Enable **Debug with breakpoints** in **Console** before running to pause there. |
| `Delete` | Remove selected nodes when the tree has focus. |
| `Esc` | Close or cancel capture, coordinate picker, and match-result overlays. |

## Language Settings

The first launch follows the Windows display language. The app uses Simplified Chinese on a Chinese system and English otherwise. Open **Settings** in the lower-right corner to choose **Follow system**, **简体中文**, or **English**. The change takes effect immediately.

## Data and Compatibility

- Macro JSON files live in `Data` next to the executable. Legacy action lists become version 2 root nodes in the same order. Migration backs up originals to `Data/Backups/*.v1.json`. Back up all of `Data` before upgrading. Older versions may be unable to read new nodes or scripts.
- Drafts live in `Data/drafts`, recordings in `Data/recordings.json`, and templates in `Data/screenshots`. Use a ZIP package to transfer a macro. Version 1 packages can still be imported.
- Schedules are stored in `Data/Schedules/tasks.json` and use each target’s ID. Renaming a target preserves the link. If you delete the target, edit the task to choose a replacement.
- Language and hotkey preferences are stored per Windows user and survive application updates.
- Macro names, step notes, filenames, and release notes are shown exactly as written and are not automatically translated.
