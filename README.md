<img src="assets/icon.svg" width="64" height="64" alt="">

# 11cal

Replaces the calendar behind the Windows 11 taskbar clock with one that shows your agenda, and adds a full calendar in a window.

- Click the clock: the month with a dot for each calendar that has something on that day, and below it today's events and what comes next.
- Open the calendar: day, work week, week, month and agenda, with search, all your calendars side by side and any date in the past or future.
- Finds the link of online meetings in Zoom, Teams, Google Meet, Webex and other services. Join them with one click from the clock, the calendar or the reminder. Zoom and Teams open in their app.
- Connects iCloud, any CalDAV server (Nextcloud, Fastmail, Radicale and others) and calendar links (.ics), which Google and Outlook.com offer too.
- Reminders set in the calendar arrive as Windows notifications, with snooze. A click on one shows the event in the calendar.
- Add events with a click on a free time, by dragging across it, or by typing "Lunch with Anna Fri 12:30" behind the clock. Drag events to move them or change their length, edit, copy and delete them, and undo the last change. Repeating events ask whether you mean one, the following or all.
- Changes an event only if nobody else changed it in the meantime, and keeps the details that other apps stored with it.
- Opens .ics files: it shows their events in the week they are in, and you choose which ones to add, and to which calendar.
- Can keep calendars only on this PC, without an account.
- Calendars you may not change and calendar links are read-only. Google and Outlook.com are connected through such links.
- Follows the Windows mode, accent colour, regional formats and screen scaling, and works on every taskbar.

## Install

Download the installer from [11cal.mcquenji.dev](https://11cal.mcquenji.dev). Then add your accounts, and turn on "Start with Windows" in the settings. The settings open from the gear in the calendar. The calendar opens from the Start menu or with the button at the bottom of the flyout.

11cal updates itself: it checks the GitHub releases every six hours and installs a new version while no window of it is open. If it crashes, Windows starts it again. Uninstalling it from the Windows settings also removes its accounts, passwords and cached events. Only calendars kept on this PC stay, in `%LOCALAPPDATA%\11cal`, because their events are nowhere else.

## How it works

Windows has no supported way to replace its calendar. 11cal finds the clock through UI Automation and catches left clicks on it with a mouse hook. Nothing in Windows is patched, so quitting 11cal brings the original calendar back. A Windows update that rebuilds the taskbar can break finding the clock (see `TaskbarClock.cs`).

11cal registers itself for .ics files, but only you can make it the default app for them, in the Windows settings or when you open such a file.

<kbd>Win</kbd>+<kbd>N</kbd> and the bell still open the Windows notification centre with its own calendar, including focus sessions. Windows does not let other apps start those.

Passwords and calendar links are kept in the Windows Credential Manager. Accounts and downloaded events are in `%LOCALAPPDATA%\11cal`.

## Develop

```powershell
dotnet run --project tests/ElevenCal.Core.Tests
dotnet build src/ElevenCal.App -p:Platform=x64
.\scripts\pack.ps1 -Version 0.1.0    # installer and update package in artifacts\releases
```

Set `ELEVENCAL_DATA` to another folder to run a development build without touching your real accounts. Set `ELEVENCAL_UPDATES` to a folder with packages to test an update before releasing it. Set `ELEVENCAL_BACKGROUND_TEST` to `light` or `dark` for automated tests on a PC in use: windows stay behind the others, and the clock and notifications are left alone.

A push to `main` that touches the app publishes a release, with the version taken from the commit messages (`feat:`, `fix:`). A push that touches `site/` deploys the about page.

- `src/ElevenCal.Core`: CalDAV, reading and editing iCalendar, sync and cache, without any UI
- `src/ElevenCal.App`: WinUI 3 app with the taskbar hook, flyout, calendar window and settings

Created in [T3 Code](https://t3.codes).
