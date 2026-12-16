# Scheduler

A Windows desktop app that builds school timetables. You describe the school – bells, rooms, teachers, curriculum – and it finds a timetable without clashes and with as few gaps as possible. Everything can then be adjusted by hand.

The interface is available in **English** and **Ukrainian**.

![Class timetable](docs/timetable.png)

## Download

Get `Scheduler-Setup-<version>.exe` from the [latest release](https://github.com/Bruh-SomeBody/Scheduler/releases/latest) and run it.

- Windows 10 or 11, 64-bit. No administrator rights needed, and nothing else to install.
- The app is not code-signed yet, so Windows SmartScreen may show a warning: choose **More info → Run anyway**.
- On start, the installed app checks for a newer release and offers to update. Nothing is downloaded without your consent.
- New versions install over the old one; your files and settings stay.

## Features

- **Automatic timetable** – avoids clashes, gaps, very short days and the same subject twice a day, and respects teachers' days off and wishes.
- **Manual editing** – click a lesson to see where it can go: green is fine, yellow is possible but worse, red is a clash. Undo and redo work for every action.
- **Adjust** – after a change in the plan, fixes the timetable by moving as few lessons as possible.
- **Groups** – split classes, lessons shared by several classes, groups that swap subjects (including groups mixed from several classes), and different lessons held at the same time.
- **Rooms** – one fixed room, or several to choose from; a warning if a room is overbooked.
- **Duties** – a board for morning duty and homework supervision, filled in by hand or automatically.
- **Changes for a date** – cancellations and substitutions for one day, without touching the main timetable.
- **Export** – PDF, Excel and HTML, for classes, teachers and the whole school.

![Curriculum](docs/curriculum.png)

## Getting started

The steps on the left follow the order of work:

1. **School & bells** – school days, bell times and timetable rules.
2. **Rooms** – optional; a gym can hold several classes at once.
3. **Subjects** – difficulty, double lessons, and groups of similar subjects with a daily limit.
4. **Teachers** – their subjects, unavailable hours and daily limits.
5. **Classes** – grades and class teachers.
6. **Curriculum** – hours, teacher and room for each subject of each class.
7. **Timetable** – build it, then improve or edit it.
8. **Export & print**

Projects are saved as `.scheduler` files. Automatic backups are on the home page under **Autosaves**.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```
dotnet publish src/ScheduleCreator.App -c Release -o publish
```

| Path | Contents |
|---|---|
| `src/ScheduleCreator.Core` | Data model, solver, checks and export |
| `src/ScheduleCreator.App` | WPF interface, installer and updates |
| `tests/ScheduleCreator.Check` | Console checks of the core |
| `tools` | Translation, self-test and installer scripts |

Checks:

```
dotnet run -c Release --project tests/ScheduleCreator.Check -- <output folder> en
publish\Scheduler.exe --selftest <output folder> --lang=en
```

Translations are in `src/ScheduleCreator.Core/Localization`.

The timetable is found with the CP-SAT solver from [Google OR-Tools](https://developers.google.com/optimization) (Apache 2.0) and refined by simulated annealing.

### Making a release

1. Raise `<Version>` in `src/ScheduleCreator.App/ScheduleCreator.App.csproj`.
2. Run `bash tools/make_installer.sh` in Git Bash.
3. Create a release tagged `v<version>` and attach **both** files from `installer`: the setup file and `version.json`. The update check needs both.
