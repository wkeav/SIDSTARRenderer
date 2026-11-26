# SID/STAR Procedure Renderer

An Avalonia (cross-platform .NET) app that parses FAA CIFP (ARINC 424) data
and renders SID/STAR procedures on an interactive map.

Originally planned as WPF, switched to Avalonia so it builds and runs on
macOS/Linux too, not just Windows — same XAML + MVVM model, and Mapsui has
an Avalonia control so the map layer carries over unchanged.

---

## Setup

### 1. Install the .NET 8 SDK

### 2. Download the CIFP Data

Go to: https://www.faa.gov/air_traffic/flight_info/aeronav/digital_products/cifp/

Download the latest **FAACIFP18.zip**, extract it, and place the raw file named
`FAACIFP18` into `Data/`. For the attached cycle, the expected path is:

```
Data/CIFP_260903/FAACIFP18
```

The file is ~60MB and updates every 28 days (AIRAC cycle).

### 3. Run it

```sh
dotnet run
```

Launches the app: type a CIFP path (defaults to the path above) and click
**Load**, then search for an airport (e.g. `KOKC`), pick a SID or STAR, pick
a runway/enroute transition, and the path draws on the map with altitude/
speed labels at each waypoint.

To run the console smoke test instead (no UI):

```sh
dotnet run -- --test Data/CIFP_260903/FAACIFP18
```

It loads the file, finds KOKC, finds both SIDs and STARs, resolves legs to
coordinates, assembles a full runway-transition → common-route → enroute-
transition path without tangling, and checks altitude/speed constraints
parse correctly. **Status: passing** against the 2609 cycle.

---

## Project Structure

```
Models/
  Waypoint.cs           — A nav fix with lat/lon
  ProcedureLeg.cs       — One step in a procedure: fix, leg type, transition,
                          route type, altitude/speed constraints
  Procedure.cs          — A full SID or STAR (list of legs)

Parsers/
  Arinc424Parser.cs     — Reads the raw CIFP file, extracts waypoints + procedures

Services/
  CifpService.cs        — Clean API: GetSIDs("KOKC"), GetRunwayTransitions(proc),
                          GetTransitionPath(proc, runway, enroute), etc.

ViewModels/
  MainWindowViewModel.cs — Loads data, drives airport/procedure/transition
                          selection, owns the Mapsui Map
  LegRowViewModel.cs      — Display-friendly formatting for one leg
  ProcedureMapBuilder.cs  — Turns a leg path into Mapsui dots/line/labels

Views/
  MainWindow.axaml       — The window: airports | SIDs/STARs | transitions |
                          legs | map

Tests/
  ParserSmokeTest.cs     — Validates parser + service layer against real data

Data/
  FAACIFP18              — Put the downloaded CIFP file here (not in git — too big)
```

---

## How a SID/STAR is actually structured (and why the code has "transitions")

A SID isn't one straight line — it's a **fan-in, then a fan-out**:

```
RW13  ─┐
RW17B ─┤                              ┌─ PHARA
RW18  ─┼─→ [common route legs] ───────┼─ (other enroute transitions, if any)
RW31  ─┤
RW35B ─┘
```

Any runway can join the same common route (its own short climb segment,
ARINC route type `4`), then the common route (route type `5`) is shared by
everyone, then it may fan back out to different enroute transitions (route
type `6`) depending on which direction the flight is headed. `CifpService.
GetTransitionPath` assembles one complete flyable path from a chosen runway
+ chosen enroute transition; drawing the "common route" alone would show a
partial procedure, and merging all transitions together (the original bug)
produced a tangled path since every raw record restarts leg numbering at 010.

---

## Status

- **Phase 1 (parser)** — done. Fixed-width field mappings corrected: section/
  subsection code position, airport ICAO extraction, SID/STAR/Approach
  classification, altitude/speed constraint columns, and transition/route-type
  parsing.
- **Phase 2 (UI shell)** — done. Avalonia window with airport search and a
  SID/STAR list backed by `CifpService`.
- **Phase 3 (map)** — done. Mapsui.Avalonia renders the selected transition's
  path as dots + a connecting line over an OpenStreetMap basemap, with each
  waypoint labeled by its altitude/speed constraint. SID paths draw in
  orange, STARs in blue.

- **Phase 4 (accuracy)** — done.
  - Coordinates decode seconds with their two implied decimals (previously
    off by up to ~1.6°).
  - VORs, NDBs, runways and airports are parsed, and fixes resolve through
    the table the leg record points at (100% of SID/STAR fixes resolve).
  - SIDs start at the departure end of the runway.
  - Legs without a fix are drawn as dashed estimates: VA/CA/FA (climb to
    altitude), VI/CI (intercept), VD/VR (DME/radial), VM/FM (vectors).
  - RF and AF legs are drawn as arcs, and HA/HF/HM holds as racetracks.
  - Fly-over fixes are drawn as rings.
  - Route types follow the SID vs STAR tables, so conventional SIDs get
    their transitions, STARs fly enroute → common → runway, and "ALL"
    common routes are included.

### Possible next steps
- Legend/key for the SID (orange) vs STAR (blue) coloring.
- Click a waypoint dot to highlight the corresponding row in the legs list.
- Cache parsed CIFP data so switching airports doesn't require a full reload.
