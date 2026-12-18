<div align="center">

[简体中文](README.md) · [English](README.en.md)

# Ming AutoClicker

![License](https://img.shields.io/github/license/vigosss/AutoMouseClicker)
![Stars](https://img.shields.io/github/stars/vigosss/AutoMouseClicker)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)

Automate clicks, record mouse and keyboard input, build visual macros, and schedule tasks on Windows.

**Source version v1.4.0** · [Website](https://vigosss.github.io/AutoMouseClicker/en/) · [Download the latest release](https://github.com/vigosss/AutoMouseClicker/releases/latest) · [User guide](docs/guide.en.md) · [Release notes](#release-notes)

</div>

## Quick start

1. Download the x64 ZIP on Windows 11, extract the entire archive, and run `Ming-AutoClicker.exe`. The package includes .NET.
2. For a first run, open **Auto Clicker → Position & timing**. Choose **Follow pointer**, set the interval to 100 ms, and set the click count to 3.
3. Move the pointer into a blank document and press `F8`. Press it again to stop early. Change the global hotkey in **Settings**. The app displays the active key.

**Back up the entire `Data` folder before upgrading.** The app backs up older macros to `Data/Backups` during migration. Older versions may be unable to read new nodes or scripts. [Data and compatibility](docs/guide.en.md#data-and-compatibility)

Windows 11 is officially supported. The minimum build target is Windows 10 version 2004 (build 19041). To use OCR, install the Windows OCR component for the language you need.

## Features

### Auto Clicker

Choose the left, middle, or right mouse button. Open **Position & timing** to follow the pointer, use fixed coordinates, or bind a window. You can vary the interval, apply a random offset, and set how long to hold the button.

![Auto Clicker with the current settings](docs/images/en/auto-clicker.png)

<details>
<summary>Show position and timing options</summary>

![Click interval, count, coordinates, and window binding](docs/images/en/auto-click-options.png)

</details>

### Automation Macros

Create a macro or import a ZIP with linked macros, recordings, and image templates. Select a macro to run it or assign it a dedicated hotkey.

![Macro list and run controls](docs/images/en/macro-list.png)

### Macro editor

Open **More** to add an example, then drag nodes to arrange branches and loops. Save image, color, and OCR results in variables for later decisions.

![Node tree, conditional branches, and image matching options](docs/images/en/macro-editor.png)

Press `F9` to set a breakpoint. In **Console**, enable **Debug with breakpoints** before running to step through actions and inspect the log and variables. **Running and stepping send real input.**

[First macro](docs/guide.en.md#edit-your-first-macro) · [Report export example](docs/guide.en.md#export-an-order-report) · [Edit scripts](docs/guide.en.md#view-and-edit-scripts)

### Record & Playback

With no recording selected, press `F8` to start recording and press it again to finish and save. Select a recording to control playback with the same key. Choose **Convert to macro** to edit individual actions.

![Recordings, target window, and playback controls](docs/images/en/recording-playback.png)

### Scheduled tasks

Run a saved macro or play a recording hourly, daily, weekly, or once at a specific time. Keep the app running and the computer unlocked. Missed runs are skipped.

![Next run times and previous results](docs/images/en/schedules.png)

<details>
<summary>Show the task editor and time picker</summary>

![Task target, frequency, and playback options](docs/images/en/schedule-editor.png)

![Local run time picker](docs/images/en/schedule-picker.png)

</details>

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| `F8` (default) | Start the current page’s action or stop the active task |
| `F9` | Toggle a breakpoint on the selected macro node |
| `Delete` | Remove selected nodes when the tree has focus |
| `Esc` | Cancel a screenshot or coordinate pick, or close the match preview |

<details>
<summary>Show language and global hotkey settings</summary>

![Interface language and global hotkey](docs/images/en/settings.png)

</details>

## Release notes

### v1.4.0

- Arrange branches, nested loops, variables, and scripts in the macro editor. The console brings together breakpoint debugging, stepping, logs, and variable inspection.
- Schedule a saved macro or recording to run automatically.
- Use Windows OCR, reuse a captured frame, or bind a window. Convert a recording into an independent, editable macro.
- Adjust click settings in Position & timing. The recording and playback button now shows the active hotkey.
- Recover macro drafts and export linked resources together. Back up the entire Data folder before upgrading. Older versions may be unable to read new macros.

## Project resources

[Previous releases](https://github.com/vigosss/AutoMouseClicker/releases) · [Source and build information](SOURCE_INFORMATION.md) · [Tests](Tests/README.md) · [GPL-3.0-only](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)
