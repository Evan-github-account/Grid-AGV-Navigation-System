# Grid AGV Navigation System — C# version

An AGV fleet control system (VCS) for grid maps: dispatch, path planning and traffic control for many AGVs.

A re-architected version of an original C# project (G4B_VCS, .NET Framework WinForms, now removed). Its architecture, algorithms and map JSON format match the Python version (separate repo [AGV-VCS-Python](https://github.com/Evan-github-account/AGV-VCS-Python)), and each version can open the other's maps. The Python version also has a TCP module for communicating with real AGVs; the C# version is simulation only.

It simulates a fleet of AGVs on a grid map: task scheduling, auction-based dispatch, A* path planning, right-of-way arbitration, rack transport and rotation, processing stations and automatic charging. It has a graphical interface with a built-in map editor.

![Main window running the demo map with auto-generated tasks: AGVs, planned routes and reservations, coordinate rulers, the legend and the map editing tab](docs/images/screenshot.png)

## One-click run

```
Double-click run.bat
```

`run.bat` first builds the Release configuration with `dotnet build` (incremental, so later runs are quick), then starts the program and loads `maps\demo.json` (or the built-in demo map if it is missing).

**Requirements:** Windows, [.NET 7 SDK](https://dotnet.microsoft.com/download) or later (check with `dotnet --list-sdks`).

### Other ways to run

| Command | Description |
|---|---|
| `run.bat` | open the GUI |
| `run.bat --auto` | open the GUI, start the simulation and generate tasks automatically (for demos) |
| `run.bat maps\my_map.json` | open a given map (maps saved by the Python version work too) |
| `test.bat` | build and run the self-test: scenario tests + a 10-AGV stress test |
| `AgvVcs.exe --headless 600` | simulate 600 s without a window (the exe is in `AgvVcs\bin\Release\net7.0-windows\`) |
| Visual Studio | open `AgvVcs.sln` and press F5 |

## Using the program

### Top toolbar
- **▶ Start / ⏸ Pause**, **Step**: control the simulation. **Speed (steps/s)** is simulation steps per second (1 step = 0.5 simulated seconds).
- **New map**: create an empty map with the width × height on the right.
- **Demo map / Open… / Save…**: maps are saved as JSON (including racks, AGVs and parameters).
- **Reset simulation**: return to the state of the last load or save.
- **Auto-generate tasks**: random "rack → station → back to storage" tasks, for demos.
- **Auto-park idle AGVs**: idle AGVs standing on ordinary aisles move to parking spots.
- **Show routes**: show or hide the planned routes, granted sections and task destinations.
- On the right: simulation time and the number of tasks, AGVs and racks.

### Map editing (first tab on the right)
Choose a tool, then click or drag on the map (**Select / inspect** only selects):

| Tool | Meaning |
|---|---|
| Aisle | AGVs can drive here |
| Obstacle | not passable |
| Storage | rack storage area; cannot be crossed while carrying a rack |
| Parking | part of the aisle (passable); idle AGVs park here. On the demo map these are the outermost top and bottom rows |
| Charger | AGVs go here automatically when their battery is low |
| Station | transport destination; can only be an end point, never crossed. Set its name, rack-face direction, type (Rotatable / Fixed) and process time under **Station properties**, then **Apply to the selected station** |
| Rack (add / delete) | click an empty cell to add one, click a rack to delete it; **New rack / AGV** sets the F1 face of new racks |
| AGV (add / delete) | click an empty cell to add one, click an AGV to delete it; **New rack / AGV** sets the heading of new AGVs |
| Move AGV to… | choose an AGV on the Tasks tab first, then click the target cell |

Right-click a cell to see its information: type, reservations, right of way; on an AGV it also lists the value of each of its state fields. Cell coordinates are marked around the map.

**Deleting objects:** racks and AGVs are deleted by clicking them with their add/delete tool; obstacles, storage, chargers and stations are painted back with the Aisle tool. Racks in use by a task and reserved cells cannot be deleted; cancel the task first.

### Tasks (second tab)
- **New transport task**: choose a rack, a station, the rack face (F1–F4, or Any) that should face the station, the priority and the action **On arrival**:
  - *Return after processing (HookOn)*: the AGV waits at the station holding the rack and takes it back to storage when the processing time is up. **Process time s** can override the time for this task: empty = use the station's setting, 0 = select the task and press **Processing done → return** by hand.
  - *Drop and leave (ToIdle)*: the rack stays at the station and the AGV goes back to a parking spot.
  - *Drop and finish (Stay)*: the rack is dropped at the station and the task ends there; the AGV is then idle and leaves the station (see below).
- **Return rack**: take a rack back to its own storage cell; if that cell is taken, to the nearest free one.
- **Go charge / Go park**: commands for the AGV chosen under **AGV commands**.
- **Cancel task**: cancels the task selected in the list.

The task list shows each task's number, type (Carry, Process, Return, Charge, Move), rack, destination, AGV and status; a task being processed shows e.g. `processing @ S1(1,2), 3.0 s left`.

### Where idle AGVs park
An idle AGV **may not stay under a rack or on a station**; it always returns to an aisle:

1. preferably the nearest free parking spot on the map;
2. if the map has no parking spots (or all are full), an aisle cell not next to storage, stations or chargers, so entrances stay clear;
3. if a parked AGV blocks another AGV's route, it moves to another parking spot or steps aside (the log shows "idle yield").

Idle AGVs on storage or stations always leave, whatever the **Auto-park idle AGVs** switch says. The switch only controls whether AGVs on ordinary aisles move to parking spots.

### AGVs / Racks (third tab)
Live status lists of the AGVs and racks (refreshed every 0.2 s). Select an AGV and press **Fault / Recover** (the task pauses and other AGVs drive around it), **No tasks / Resume** (it takes no new tasks) or **Battery 30%** (triggers automatic charging).

#### AGV state
An AGV's state is split into independent fields (`Agv` in `Core/Entities.cs`); each field answers one question:

| Field | Values | Description |
|---|---|---|
| `Link` | simulated | whether the VCS can command it (the C# version has simulated AGVs only; the field is kept for connecting real AGVs later) |
| `Mode` | auto / manual | in manual mode it gets no new tasks and other AGVs plan around it |
| `Health` | ok / fault | fault = set with **Fault / Recover** on the AGVs / Racks tab |
| `Motion` | stopped / moving / turning | moving: reported once per straight run; the target is the **next turning point** (from the task's full planned route, not the right-of-way window), with the cells left and how many of them are granted; turning: with the **clockwise / counter-clockwise angle** (+90 CW, -90 CCW, 180) |
| `Action` | none / lift rack / drop rack / rotate rack | with the rack name, cell and **estimated time left**; rotate rack also carries the CW / CCW angle |
| `Charging` | yes / no | charging now |
| `Dock` + `CurrentRack` | | whether it carries a rack, and which one |
| `Blocked` (derived) | | it has a task that needs to move but is standing still, i.e. waiting for right of way |

The list's status column combines these fields into one line, for example `moving to S2(1,5), 9 cells left (4 granted) | carrying R06`, `turning 90° CCW in place`, `lift rack R06 @ (12,2), about 1.5s left` or `waiting for right of way 4s`. An AGV performing an action is tagged under it on the map: **Lift**, **Drop**, **Rot** (rotate rack), **Chg+** / **Chg-** (start / stop charging) and **Chg** while charging. Right-click an AGV for all its fields.

**Lift / drop time** (**Lift/drop estimate s** on the Parameters tab, `lift_seconds`, default 1 s): simulated AGVs take this long to lift or drop. The estimate for rotating a rack = the turn time per 90° × the angle.

`Agv.Status` (`AgvStatus`) is a summary derived from the fields above and cannot be set directly. Priority: offline > fault > manual > action > charging > charge finished > turning > processing > moving > waiting for right of way (Blocked) > idle.

### Parameters (fourth tab)
Battery thresholds, consumption and charging rates, lift time, number of right-of-way nodes, A* weights and so on. **Apply parameters** makes them take effect; **Save…** on the toolbar also writes them into the map file.

### Legend
A **legend** column on the right of the map shows each kind of cell, object and path drawn the same way as on the map.

## Project layout (← the corresponding file in the original)

```
csharp_vcs/
├─ run.bat / test.bat
├─ AgvVcs.sln
├─ maps/demo.json            demo map (JSON format shared with the Python version)
├─ docs/images/              README images
└─ AgvVcs/
   ├─ AgvVcs.csproj          net7.0-windows WinForms, no external packages
   ├─ Program.cs             entry point, --headless, --selftest
   ├─ Core/
   │  ├─ Enums.cs       ← General.cs, CNode.cs enums; AGV state fields (Motion / ActionState)
   │  ├─ Params.cs      ← SystemParameter.cs (JSON serialisable)
   │  ├─ MapModel.cs    ← Map.cs, CNode.cs (6 node subclasses merged into Node + CellType)
   │  ├─ PathFinder.cs  ← RoutePlan/PathFinder.cs + PriorityQueueB.cs
   │  ├─ Entities.cs    ← AGV.cs, Rack.cs, ChargeStation.cs + IAgvDriver / SimDriver
   │  ├─ Tasks.cs       ← abTask.cs, Task.cs
   │  ├─ Scheduler.cs   ← TaskHandle.cs, PathHandle.cs, AGVHandle auction
   │  ├─ Manager.cs     ← ManageSystem.cs autoChargeWDT + stations / parking / task generation
   │  ├─ World.cs       ← VCS.cs static class → World, which can have several instances (JSON load / save)
   │  └─ DemoMap.cs
   └─ UI/MainForm.cs    ← VCSApp + MapMaker merged (code only, no Designer file)
```

## Main architectural changes

- **No global static state**: the original's global statics such as `VCS.MapHandle`, `VCS.AGVHandle` and `VCS.RACKLIST` became a `World` instance. Several worlds can exist at once, which makes testing easy.
- **Single-threaded, deterministic simulation**: the original's TaskThread, per-task StatusHandler threads, AGV simulation thread, `SpinWait` and `MainLock` are all gone. `World.Step()` runs in order: task states → scheduling → AGV execution → management. The same random seed always gives the same result.
- **Driver interface `IAgvDriver`**: the simulator (`SimDriver`) is separate from the core logic, so a TCP driver for real AGVs can be added later.
- **Separate state fields**: an AGV's state is no longer one enum rewritten from everywhere; Link / Mode / Health / Motion / Action / Charging are independent and `Status` is derived from them.
- **Core separate from UI**: `Core/` does not depend on WinForms (it only uses `System.Drawing.Color`), so it can be moved into a console or ASP.NET project.

## Core algorithms

1. **Auction dispatch**: an AGV already under the rack or at the station wins; otherwise the nearest AGV with enough battery, no task and not in manual mode wins.
2. **A\* paths**: turns, congestion, side moves, standing AGVs and faulty or manual AGVs add cost; sections with an opposing reservation are rejected outright.
3. **Right-of-way arbitration**: each AGV writes its estimated arrival times for up to 15 nodes ahead into the node reservation tables. Sorted by "time / (speed + 1)", each node grants only the first in line, and each AGV holds at most 6 nodes at a time.
4. **Re-plan on timeout**: an AGV standing for more than 2–5 s (random) re-plans, so several AGVs don't all detour at once.
5. **Rack orientation**: on arrival, the turn the AGV must make is computed so the chosen face points at the station.

## Fixes and improvements over the original

| Item | Original | New |
|---|---|---|
| Task completion | `unLinkAGV()` was never called, so AGV and task stayed linked | `Finish()` unlinks properly and releases the right of way |
| Finding a charger | `findIdleChargeStationNoAGV` was entirely commented out and always returned null | finds the nearest idle charger without an AGV on it |
| Threads | one thread per task, plus scheduling, simulation and charging threads sharing one lock | a single `Step()` advances in a fixed order: no races, reproducible results |
| Pause / resume | `normalCheck` set the status back to LastStatus (initially None) every time | only restores after a pause |
| First route | waited for the 2–5 s standstill timeout before planning | plans immediately when the path end does not match the target |
| A* performance | linear search in the open/close lists, O(n²), copied the whole grid per search | PriorityQueue + Dictionary, reads node types directly |
| A* self-interference | penalised by its own old reservations when re-planning | ignores its own reservations |
| Carrying a rack through racks | A* didn't know where racks were and was only stopped when sending the section, often deadlocking | A* avoids them directly |
| Nearest storage / charger | one A* run per candidate | one BFS distance table |
| `resetAGVLocation` | cleared every AGV's reservations on the node | clears only its own |
| Head-on deadlock | two AGVs blocking each other with no route stayed stuck forever | **yielding**: the AGV in the way steps aside and continues a bit later |
| Rack orientation | computed at assignment, wrong if the rack was turned on the way | computed on arrival |
| Heading | the simulator never turned while driving, so AGVs slid sideways on screen | the AGV always faces its direction of travel and turns 90° in place before changing direction (parameter `turn_ticks`); a carried rack keeps its orientation and only turns with the rotation at the station |
| Maps | binary .map files, edited with a separate MapMaker program | JSON, edited in the same GUI |

## Not included

- TCP communication with real AGVs (implemented in the Python version), WMS/MES/CPLine communication, the database (Entity Framework) and the Hannover demo scripts
- links between map zones (LinkNode / DFS)
- queue-type station templates (NormalRotate12 / NormalRotate8 / SpecialRotate) and NewTable tasks

## Self-test

`test.bat` (`AgvVcs.exe --selftest`) runs the same scenarios as the Python version's `tests/test_sim.py`: a rack to a station and back to storage after processing, turning the rack face towards the station, dropping and returning to parking, automatic charging on low battery, the state fields (one move report per straight run, turn angles, lift time and estimate), no tasks in manual mode, per-task processing time overriding the station's, and processing time 0 waiting for manual completion. It then runs a 10-AGV, 3000 s stress test that checks at every step that there are no collisions, no skipped cells, correct headings and no idle AGVs parked under racks.

## Performance

10 AGVs over 3000 simulated seconds (6000 steps) take about 0.3–1 s, roughly 8× faster than the Python version.
