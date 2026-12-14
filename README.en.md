<div align="center">

[简体中文](README.md) | [English](README.en.md)

# Ming AutoClicker — Windows Auto Clicker &amp; Macro Recorder

![License](https://img.shields.io/github/license/vigosss/AutoMouseClicker)
![Stars](https://img.shields.io/github/stars/vigosss/AutoMouseClicker)
![Language](https://img.shields.io/github/languages/top/vigosss/AutoMouseClicker)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)

**Windows Auto Clicker, Mouse &amp; Keyboard Macro Recorder, and Image Recognition Automation Tool**

Ming AutoClicker is a WPF and OpenCV desktop automation tool with continuous clicking, mouse and keyboard recording/playback, editable macros, image recognition, coordinate clicks, and per-item global hotkeys.

Current version: **v1.3.1** · [Download the latest release](https://github.com/vigosss/AutoMouseClicker/releases/latest)

</div>

---

## Features

### Auto Clicker

- Left, middle, and right mouse buttons
- Configurable interval from 10 ms to 60,000 ms
- Live click counter
- Configurable global start/stop hotkey (`F8` by default)

### Mouse &amp; Keyboard Recorder

- Records mouse movement, clicks, wheel input, and keyboard actions
- Click “Start recording” and the same button becomes “Finish recording”. You can also finish and save with the global hotkey while the pointer stays on your target
- Card menus provide hotkey assignment, optimization, renaming, and deletion; JSON import/export is supported
- Fixed two-row footer: controls above; status and elapsed time on the left below, with speed slider and loop settings on the right
- Select a recording to start and stop playback with the same button. The next run starts at the first action
- Shows completed and total actions for the current loop, loop number and elapsed time. Selecting another recording resets progress
- Per-recording global hotkeys
- Virtual-desktop coordinate mapping when the display layout changes

### Macro Editor

- Create, edit, duplicate, and delete macros
- Arrange steps with the Move Up and Move Down buttons
- Supports Find Image, Find Color, Wait, Click, four-direction Scroll, keyboard actions, and calls or jumps to other macros
- Optional notes for each step
- Fixed-count or infinite loops with a configurable interval
- JSON storage with atomic writes to reduce the risk of interrupted writes corrupting data

### Image Recognition

- Template matching powered by Emgu CV (OpenCV)
- Cached templates, grayscale images, and scaled variants, invalidated when template files change
- Automatic 0.5x–2.0x uniform-scale search with local refinement; no scaling checkbox
- Grayscale candidates verified against color and structure; ambiguous or uninformative targets do not click
- Advanced correlation threshold (0.8 by default; this is not a probability)
- The configured threshold is never automatically lowered to accept a match
- Full-screen region capture or local image upload
- Desktop, fixed-region, or visible-window scopes with optional relative client-area selection
- Click anchors selected on the preview, ignored dynamic areas, transparency, and alternate appearances
- New actions wait up to 30 seconds or search once; fresh-frame verification before clicking, with no click after cancellation or timeout
- Multi-monitor, negative-coordinate, and DPI-aware capture
- Cancellable recognition-only tests display candidates and click points on the actual matched frame

### Region Capture

- Full-screen capture overlay
- Drag to select a target region
- Eight handles for adjusting the selection
- Live selection dimensions

### Retro Pixel UI

- Dark retro pixel theme with consistent stepped borders, buttons, lists, and scrollbars
- Bundled open-source CJK pixel font across windows, dialogs, and capture overlays
- Resizable main window and editors, with layouts checked at common display scales
- Live execution status in the bottom status bar
- Simplified Chinese and English, with system-language detection and instant switching in Settings

---

## Interface Overview

### Auto Clicker

![Auto Clicker view](docs/images/en/auto-clicker.png)

Configure the mouse button and interval, then start or stop with the global hotkey.

### Mouse Macros

![Macro list view](docs/images/en/macro-list.png)

Create and manage automation macros, with an optional hotkey for each macro.

### Macro Editor

![Macro editor view](docs/images/en/macro-editor.png)

Combine Find Image, Find Color, Wait, Click, Scroll, and Keyboard actions, and configure each step in its properties panel.

### Recording and Playback

![Recording and playback view](docs/images/en/recording-playback.png)

Manage recordings and use the fixed two-row footer to view status, adjust speed, and configure loops.

### Settings

![Settings window](docs/images/en/settings.png)

Change the interface language and configure the global start/stop hotkey.

---

## Requirements and Installation

- Windows 11 (Windows 10 is best-effort and is not part of the supported test matrix)
- Self-contained .NET 10 build; installing a separate runtime is not required
- Download the latest ZIP package from [GitHub Releases](https://github.com/vigosss/AutoMouseClicker/releases)
- Extract the complete archive, then run `Ming-AutoClicker.exe`
- Global hotkeys or simulated mouse input may require running the application as administrator in some environments

The application checks GitHub Releases on startup. When a required update is available, it downloads and installs the update from inside the app.

---

## Source Layout

`Views` is organized by feature. Each XAML file stays beside its `.xaml.cs` file, and namespaces match the folders.

| Directory | Contents |
|---|---|
| `Views/AutoClick` | Auto-clicker page |
| `Views/Macros` | Macro list and editor |
| `Views/Recordings` | Recording, playback, optimization and renaming |
| `Views/ImageMatching` | Region/window selection, match results, template editing and preview |
| `Views/Shared` | Common dialogs, coordinate picker and per-item hotkeys |
| `Views/Settings` | Global hotkey and language settings |
| `Views/Updates` | Update window |

Place new views in their feature folder and reusable cross-feature windows in `Shared`. The application entry point and main window remain at the project root; common styles live in `Styles`.

---

## Usage

### Auto Clicker

1. Open the **Auto Clicker** tab.
2. Choose the left, middle, or right mouse button.
3. Set the click interval in milliseconds.
4. Move the pointer to the target position.
5. Press the configured global hotkey (`F8` by default) to start, and press it again to stop.

### Mouse Macros

1. Open the **Mouse Macros** tab.
2. Select **Create Macro**, then choose **Edit**.
3. Click **Add action** above the action list, then choose Find, Find color, Wait, Click, Scroll, Keyboard, or Run another macro.
4. Configure each action and reorder steps with Move Up and Move Down.
5. Save the macro.
6. Select the macro and click **Start** in the lower right. The same button changes to **Stop** while the macro runs. You can also use the configured global hotkey to start or stop it.

Coordinate, image, and color click steps support **Button hold time (ms)**. The default of `0` releases the button immediately. If an emulator misses clicks, try `100` on the affected step and adjust it based on the response.

If a macro stops early, open **Settings → Open macro log folder** in the main window. The app writes `macro.log` next to its executable and records each step’s round, selected policy, outcome, duration, and failure reason. Each log is limited to 1 MiB. The previous file is kept alongside it as `macro.previous.log`. Logs from version 1.3.0 are still in `%LOCALAPPDATA%\Ming-AutoClicker\logs`.

### Run Another Macro

Select a target under **Add action → Run another macro**. The target can run without a hotkey and its reference survives renames and hotkey changes.

- **Call and return** runs the target’s steps once, then continues with the next step in the caller. A macro can call multiple levels deep or call the same target twice. Startup identifies circular calls such as A calling B and B calling A.
- **Jump to target** discards the rest of the current macro and any waiting callers. The target starts at its first step with its own loop count and interval. Two macros can jump to each other. The global stop hotkey stops the entire session.

### Scroll and Keyboard Actions

- **Scroll**: choose up, down, left, or right and a positive number of notches; the default is one notch down. Each notch represents 120 Windows wheel units. The system and target application determine the distance; horizontal scrolling requires support in the target application.
- Scroll at the current pointer position, or select screen coordinates with the coordinate picker. Negative coordinates on multiple monitors are supported. The pointer remains at the specified position after scrolling.
- **Keyboard**: choose a main key and optional Ctrl, Alt, Shift, or Win modifiers. Each step presses and releases the combination once. Letters, digits, F1–F24, arrow / navigation / editing keys, and the numeric keypad are supported; holding keys and inserting text blocks are outside this feature.
- Keys go to the foreground window. Add a preceding Click action to focus the intended control and Wait actions where a delay is needed. Release physically held modifiers and the target key before the keyboard step runs; the macro remains stoppable while waiting for release.
- If a key step matches an active control hotkey, startup identifies the macro and step. To run the assigned macro, change the step to **Run another macro**. To send the keystroke to the foreground app, change the control hotkey.
- This version opens existing macros. Macros containing **Run another macro** require a version that supports the action.

### Find Color

Choose **Add action → Find color → Pick screen color**. Move the crosshair to preview the pixel in the swatch beside its hex value, then click to select it. You can also enter a `#RRGGBB` value. The default tolerance of 5 allows each RGB channel to differ by up to 5. Use 0 for an exact match.

On a Windows extended desktop, **Entire desktop** searches the primary display and all external displays. With **Select region**, you can draw a box on any display or across displays as long as the whole rectangle falls on visible screen space. **Test** marks the first matching pixel, scanning each row from left to right, starting at the top.

New Find color steps default to **Left click**. You can also choose **Right click** or **Move mouse to**. The step acts once when it finds the color. The default wait is 30 seconds. Use 0 to search once. A missing color can stop the macro, skip the step, or end the round.

Existing **Remember position** steps keep their saved names. Later Click steps in the same macro and round can still use those coordinates. You can change an existing step to a click or a move. Steps with a saved window scope keep searching that window until you select a new scope.

To keep clicking a green button until it disappears, loop a macro containing one Find color step. Choose **Left click**, set the wait to 0, select **Stop execution** when missing, and set the macro’s loop interval to the delay between clicks.

### Find Image Action

| Option | Description |
|---|---|
| Capture / Upload | Capture a screen region or import a local template image |
| Target position | Pick a point in the preview. It defaults to the center and scales with the match |
| Operation | Choose Left click, Right click, or Move mouse to. Use Move mouse to for a hover action at the target position |
| Wait time | New actions default to 30 seconds; 0 requests one bounded search |
| When image is missing | Stop execution (default), skip this step, or end the main macro’s round and wait its loop interval before the next round |
| Advanced: threshold | Grayscale correlation threshold; color and structure must also pass verification |
| Advanced: scope | Visible desktop, fixed screen region, or selected window and relative client region |
| Advanced: multiple targets | Reject ambiguity by default, or explicitly select the Nth result sorted by Y then X |
| Edit template | Select the target position, mark ignored areas, reset to center, or clear ignored areas |
| Alternate appearances | Additional templates for the same step, each with its own anchor and ignored areas |

For example, with a 12-second image wait and **Skip this step**, the macro skips the click and continues if the search is still running when the wait expires. **End this round** counts the round toward the main macro’s loop limit. The last or only round ends immediately. To check for an optional popup just once, set the wait to 0.

If an image or color target disappears or moves during the final check, the macro discards the old coordinates and follows the step’s missing-target setting. An unfinished one-shot image scan, a timeout during the final check, an invalid template, a capture failure, too many candidates, or an ambiguous match stops the macro and reports the cause.

Legacy macros retain their waiting behavior and fixed-pixel X/Y offsets until a new click anchor is selected. Both legacy `AdaptiveScale` values now use automatic matching. An unavailable explicit scope never falls back to other windows. Window matching requires visible, non-minimized, unobscured content. Uniform scaling is supported; arbitrary rotation, nonuniform stretching, and layout changes are not guaranteed to match.

### Settings and Hotkeys

Open **Settings** in the lower-right corner to choose **Follow system**, **简体中文**, or **English**, and to configure the global start/stop hotkey.

Supported hotkeys are `F1`–`F12`, or `Ctrl` / `Alt` / `Shift` combined with a letter or number. Letters and numbers cannot be used alone to prevent accidental activation while typing.

| Key | Action |
|---|---|
| Configured global hotkey (`F8` by default) | Start or stop auto-clicking, macro execution, recording, or playback. On the **Record & Playback** tab, the hotkey starts playback when a saved recording is selected, or starts recording when nothing is selected. |
| `ESC` | Close or cancel capture, coordinate picker, and match-result overlays |

---

## Data and Compatibility

- Macros are saved as JSON files and remain compatible across language changes.
- Template images are stored in the application screenshot data folder.
- Language and hotkey preferences are stored per Windows user and survive application updates.
- Macro names, step notes, filenames, and release notes are shown exactly as written and are not automatically translated.

---

## Changelog

### v1.3.1

- Fixed macro loops stopping unexpectedly when the image wait time expired mid-search. The macro now follows the step’s setting to skip the step, end the round, or stop. A timeout during the final check still stops the macro to prevent a misplaced click. [#11](https://github.com/vigosss/AutoMouseClicker/issues/11)
- The app now writes `macro.log` next to the executable and records which stage timed out. If logging fails, the macro keeps running and Settings shows the error. Existing logs stay in their original folder.
- Fixed invalid keys when editing a recording with full-width or Arabic-Indic digits. Entering `5`, `５`, or `٥` now selects the same number key. [#12](https://github.com/vigosss/AutoMouseClicker/pull/12)
- Documented the global hotkey on the Record & Playback tab. Press F8 by default to play a selected recording or start recording when nothing is selected. Press it again to stop. [#13](https://github.com/vigosss/AutoMouseClicker/pull/13)

### v1.3.0

- Fixed macro loops stopping unexpectedly when a target changed before a click. Image and color searches now discard the old coordinates and immediately follow the step’s setting to skip the step, end the round, or stop the macro. A timeout during the final check has its own message. [#10](https://github.com/vigosss/AutoMouseClicker/issues/10)
- Set a button hold time of 0–60000 ms for left and right clicks at coordinates, images, or colors. Existing macros still release immediately. Stopping the macro or exiting the app during a hold releases the button.
- Open the macro log folder from Settings to see each round and step, including duration, selected policy, outcome, and failure reason. Logs rotate when they reach their size limit.
- Start and stop a macro with the same button in the lower right. It shows “Stopping…” during cleanup. The macro list keeps its dark background while running, matching the recording and playback page.

### v1.2.0

- Added Find color. Pick a color across multiple displays, search with an RGB tolerance, and click the matching pixel or move the pointer to it.
- Macros can call another macro and return, or jump directly to it. Startup checks flag missing targets and circular calls that cannot return.
- Find image now supports moving the pointer to a match. Both image and color searches can stop the macro, skip the step, or end the current round when the target is missing.
- Start and finish a recording with the same button. The saved recording omits the button input or hotkey used to finish, so playback skips that input.

### v1.1.0

- Added four-direction Scroll, single-key, and keyboard shortcut macro actions, with checks for control-hotkey conflicts before execution.
- Made scaled image search automatic, with color and structure verification, multiple-target handling, window / region scopes, and verification before clicking.
- Added template click anchors, ignored regions, and alternate appearances, with cancellable recognition previews and configurable timeouts.
- Improved playback progress, pause timing, input cleanup on stop, and state transitions, with a fixed two-row recording footer.
- Wait for playback to release keys and mouse buttons before exiting, and preserve potentially referenced templates when a macro file fails to load.
- Unified the retro pixel interface, corrected bundled-font resolution and icon scaling, and improved Chinese and English layouts at common display scales.
- Added automated regression checks and release-attachment validation; release packages include licenses, third-party notices, and source/build information.
