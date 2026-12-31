# Tetz's Running Orders

A mod for Railroader (0.6.3 or later) that gives the Auto Engineer's waypoint mode a queue: line up waypoints for a
locomotive, each with its own orders (couple, cut, set brakes, refuel, wait, change speed or timetable symbol), and the
train works through them one after another. Queues can be saved as routes and sent to any locomotive.

Until 2026-11 it was called Waypoint Queue (Tetz fork). It began as Tetz95's fork of [PrinceOfPluto's Waypoint Queue](https://github.com/PrinceOfPluto/WaypointQueue) and is now
developed on its own. Thanks to PrinceOfPluto for the original; it is MIT-licensed, and its [LICENSE.txt](LICENSE.txt)
applies here too.

## Installing

Download it from [Nexus Mods](https://www.nexusmods.com/railroader/mods/2461) or from [Releases](https://github.com/Tetz95/RunningOrders/releases) and install it with your mod manager,
or unpack it into the game's `Mods` folder (one folder, `Tetz's Running Orders`). It loads as `tetz95/running-orders` and can't
run alongside the original (`princeofpluto/waypointqueue`): install one or the other.

Settings (3.3.0): Preferences > Mods, *Running Orders* (coupling and cutting defaults, hand brakes, speeds) and
*Running Orders key bindings*. They're drawn with ashenmare's shared settings section
([ashenmare.com/mods/railroader/settings](https://ashenmare.com/mods/railroader/settings/), MIT;
`Settings/SettingsSection.cs`, copied unchanged but for its namespace, `RunningOrdersSettingsSection`, kept outside
`RunningOrders` so its use of Harmony's `Patches` type doesn't meet this mod's `Patches` namespace); the zip carries
`Settings section LICENSE.txt`. Until 3.2.4 they were in a window opened from the Company window's Settings tab. The
three default modes are saved as their text since 3.3.0 (the section reads choices as text); older files are converted
at load.

## What it does

- **A queue per locomotive.** Pick waypoints with the game's waypoint picker; they're added to the end of the queue (or
  inserted, or made next). The Waypoints window shows the queue, what each waypoint will do and how the train is doing.
- **Coupling** to a picked car, the nearest car on arrival, or a car you choose, then air and hand brakes,
  and optionally a cut right after: pick up or set out cars by count, destination, waybill status or a particular car.
- **Cutting** by count from either end, by destination (track, industry or area), at a particular car, by waybill status
  (spotted or not), or everything but the locomotives; with hand brakes, bled air or bottled air as you choose. Hand
  brakes go on from the cut outward. Air that isn't bottled vents at the cut, as a crew does it: the engine's side is
  closed, the cut's side opened, and the cut's far end is left closed (3.2.3). The hoses are left connected and pull
  apart as the cars separate, as on a real railroad (3.2.4).
- **How the train stands.** The pose chosen in the picker (Space: which end of the train arrives on the mark, and on
  which side) is kept for every queued waypoint. When picking a waypoint later in the queue, the picker draws the train
  as it will be by then, after the earlier couplings and cuts, and each waypoint in the window says what the train leaves
  it with. Cars the queue sets out on the way are found again where it sets them out. What can't be known ahead (which
  car is the nearest when the train gets there) shows as "or more", with the reason.
- **Stopping or passing.** A waypoint can be passed without stopping, at a speed of your choice; the train is handed on
  to the next waypoint before it would brake.
- **Refueling** at a nearby coal, water or diesel loader, slot by slot. With ashenmare's
  [Aux Fuel Cars and Remote MU](https://www.nexusmods.com/railroader/mods/475), also the fuel tenders and aux fuel cars that feed the
  locomotives (3.4.0; *Refuel Fuel Cars* on the waypoint, on by default): those coupled to an engine through engines,
  tenders and other fuel cars, with their Feed box on and no waybill.
- **Waiting** for a number of minutes, until a time of day, or until no car in the train is spotted. The game's Fast
  Forward runs through a timed wait and stops just before the train leaves (setting: *Fast Forward through waits*).
- **Speed and timetable symbol** changes once a waypoint is reached. With the symbol, the passenger cars in the train that
  have Auto Dest on get the new train's stops at once (3.5.0), wherever the train stands; the game does it only for cars
  that have stood at a station for 10 seconds. A car with a crew of its own follows that crew's symbol. *Next number*
  (3.5.0) counts the train's own symbol up (1 to 2, P7 to P8; by 1, or up to 10), so a route can be run again under the
  next numbers. *Same number, other name* is for trains with a name for each direction: with PWHEL1 out and PELWH1 back,
  choose it with *Train name* PELWH# at the far end, and Next number with PWHEL# back home, and the next round is PWHEL2 and
  PELWH2. If the new symbol isn't in the timetable, the queue holds with an error; as the last waypoint, with nothing to
  hold, the train keeps its symbol.
- **Work cars** switched on or off at a waypoint, stopping or passing: the game's MoW work cars (Enabled, Same Route
  Only) and, with ashenmare's [Weed Sprayer](https://www.nexusmods.com/railroader/mods/1996) 0.3.0 or newer, its spray cars (Spray, Route only). Every such car in the
  train is switched, after any coupling there and before the cut.
- **Switches** the engineer threw are put back once the train is clear. Under CTC, a route that turns back beyond an
  interlocking runs clear of the plant first (setting: *Turn back clear of CTC interlockings*).
- **Saved routes** (the Routes window): save a queue as a route, sort routes into sections and order them, and send a
  route, one waypoint of it, or a waypoint and the rest to the selected locomotive. A locomotive can loop a route: when
  its queue runs empty, the route is added again.
- **Start times** (3.5.0; the Start Times window, opened with *Edit* in the Routes window or a locomotive's Operations tab): a
  locomotive starts a route by itself at a time of day, once or every day, optionally as a given train and for up to 10
  runs. The runs are added to its queue once and don't come back until the next start. The locomotive has to be in Waypoint
  mode with an empty queue; until it is, the start waits, up to two hours, and then that day is skipped (messages say so).
  A last waypoint that only holds with a steam engine's fire banked or out doesn't keep the start waiting, and the fire is
  lit early enough to have steam at the start time (3.5.1, with Realistic Steam and Fuel Use).
  A start goes before a loop's next round. With a start train set, the last waypoint of the last run doesn't count up.
- **Stop pauses the queue** (3.3.14). The Stop button in the locomotive's window stops the train where it is and pauses
  its queue: nothing is sent, however long the train stands or if the game is saved and loaded, until you press Resume in
  the Waypoints window (or replace the queue). Waypoints added meanwhile wait with the rest.
- **Errors pause the queue.** If an order can't be carried out (a car to couple to is gone, say), the waypoint shows the
  error and the train waits until you resume or change it.

## Upgrading from 2.2.x

Running Orders is the new name of Waypoint Queue (Tetz fork): remove the old `WaypointQueue` folder from `Mods` (your
mod manager may do it: the two are marked incompatible). The versions after 2.2.x are a rewrite: queues in saves and saved routes from 2.2.x and earlier aren't read. Finish or note your queues,
and re-make your routes after updating. Settings and key bindings carry over.

## Reporting a problem

Open an [issue](https://github.com/Tetz95/RunningOrders/issues) with what happened, what you expected, and your
`Player.log` (`%USERPROFILE%\AppData\LocalLow\Giraffe Lab LLC\Railroader\Player.log`, right after the problem). When a
waypoint shows an error, its *View error* button has a link here too.

## Building

The projects are SDK-style: `dotnet build RunningOrders/RunningOrders.csproj` builds without Visual Studio. Copy
`Paths.user.example` to `Paths.user` and set `RrInstallDir` (the game folder) and `RrHomeDir` (the folder whose `Mods`
the build installs into, normally `Documents\Railroader`); `-p:NoInstall=true` builds into `bin\` instead.

Tests: `dotnet test RunningOrders.Tests/RunningOrders.Tests.csproj`. They run outside the game: the cut selection
(which cars a cut takes) works on plain lists of cars, so the tests use simple test cars.

Code layout:
- `Model\` - a waypoint is the player's order (`WaypointOrder`, never changed by the mod) plus its progress
  (`WaypointProgress`, saved with the queue so a reload carries on).
- `Steps\` - what happens on arrival, one step at a time: start, couple, refuel, halt, cut, speed, wait.
- `Services\` - the game side of coupling, cutting and refueling; `Services\CutSelection.cs` is the pure part.
- `Picker\` - the game's waypoint picker: poses, and the train drawn as it will be (`TrainPrediction`, with
  `PredictedYard` for the cars the queue moves; `TrainPredictions` keeps the results). Which cars a cut takes comes from
  `UncouplingService`, for the preview as for the cut itself. `PredictionCheck` logs "Prediction check" when a train
  leaves a waypoint with other cars than were predicted.
- `Model\RouteSchedule.cs` and `Services\ScheduledRoutes.cs` - start times: the first holds the times, the second starts the
  routes from the queue tick (host). `Services\TrainSymbol.cs` and `SymbolCount.cs` - symbol changes and "Next number".
- `UI\` - the Waypoints window (`WaypointWindow.*.cs`, one file per section), the Routes window and the Start Times window.
- `Settings\` - the settings and key bindings (`WaypointQueueSettings`), and their place in Preferences > Mods
  (`SettingsUi`, `KeybindingSettings`, `SettingsSection`).

Releasing: set the version in `RunningOrders/Properties/AssemblyInfo.cs`, build with
`dotnet build RunningOrders/RunningOrders.csproj -c Release -p:NoInstall=true -o <out>`, package with
`python tools/package.py . <out> "Tetz's Running Orders.zip"` (one top folder `Tetz's Running Orders`), tag `v<version>`
and attach the zip to a GitHub release.
