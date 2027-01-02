# Dead Ground: Technical Design

Status: draft v0.6, M0 client exports implemented, native Windows gameplay check pending

This document fixes the technical decisions that are expensive to change later. It does not describe balance, unit stats or content. Each decision should be either fixed, or marked as open with the experiment that will decide it.

Good architecture does not mean "we can add anything without rewriting". It means a new feature touches the systems we expect, and does not break networking, saves, AI and UI at the same time.

## 1. Game in one paragraph

A real-time tactical RTS set in an alternative Cold War (1960s to 1980s). Each player commands a limited battlegroup of about 20 to 40 units, with a small reserve. There is no base building and no unit production. Victory comes from reconnaissance, use of terrain, combined arms and supply, not from out-producing the enemy. Units counter each other. Multiplayer PvP (1v1, later 2v2) and games against a bot are the primary modes.

Reference games: World in Conflict, Broken Arrow, Company of Heroes. The goal is our own mix with a stronger focus on logistics and tactics.

## 2. Goals and non-goals

Goals:

- Server-authoritative multiplayer with server-side fog of war.
- Windows and macOS clients that play against each other.
- Dedicated server on Linux.
- A bot that plays by the same rules and sees only what its side knows.
- Content defined by data. A new tank is a data file, not a class.
- Clear seams so rules can be disabled or replaced (see section 19).

Non-goals for now:

- Deterministic lockstep.
- Maps larger than 15 x 15 km.
- Thousands of individually simulated soldiers.
- Full physics simulation of vehicles or projectiles.
- Streaming, floating origin, simulation LOD, sleeping entities, multithreaded systems. We keep a place for them in the architecture but do not build them until a profiler asks for them.

## 3. Fixed decisions

1. 1 world unit = 1 meter. Time in the simulation is measured in ticks.
2. The simulation core (`Engine.Core`, `Game.Rules.*`) has no dependency on Godot. This is enforced by project references.
3. Server-authoritative. Clients send commands, the server sends state.
4. Networking uses snapshots and interpolation, not lockstep.
5. Single player runs a local server in the same process and talks to it through the same transport interface (in-memory implementation).
6. Fixed simulation tick of 20 Hz. Slower systems run on a schedule inside it.
7. Stable entity IDs that are never reused within a match.
8. Three separate views of the game: `WorldState`, `PlayerKnowledge`, `ClientReplica` (section 7).
9. Persistent facts live in state. Events are hints for effects and may be lost (section 13).
10. The simulation world is 2.5D: heightmap plus raster layers plus structures with height (section 8).
11. Infantry squads are one entity. Soldiers are data inside the squad (section 11).
12. One generic container component for transports and buildings.
13. The bot uses the same command API as players and reads only its own `PlayerKnowledge`.
14. Components are registered with save, replication and quantization rules (section 6.2).
15. Determinism is required only for the same build on the same machine. Replays are recorded snapshot streams.
16. No allocations in the per-tick hot path.
17. Path planning uses our own cost grid and graphs in `Engine.Core`, not Godot navigation (section 9). Reason: per-side knowledge layers (known minefields) and cheap updates when the world changes.
18. The dedicated server is a plain .NET console app. Godot is never needed on the server.
19. Clients never receive enemy `EntityId` values, not even for identified units. Enemies are always contacts (section 7.1).
20. Ground units have a support surface: terrain or a structure deck such as a bridge (section 8.3).
21. Every save, replay and command log starts with a `MatchSetup` header that pins all match inputs (section 15).

## 4. Open questions

| Question | Options | How we decide |
|---|---|---|
| Entity storage | Arch ECS (provisional choice), or plain arrays per component | Start with Arch. Storage stays hidden inside `Engine.Core`, so a switch is local. Revisit if it gets in the way of saves or snapshots. |
| Allied intel in 2v2 | Full sharing, or delayed or limited sharing | Game design decision. Hostility is evaluated by team mapping (allies on the same team are never tracked as enemy contacts), but how contact intelligence is shared or grouped across allied players is deferred to 2v2. |
| Contact correlation tuning | Time window and same-position tolerance gate for keeping the same contact ID | Play testing in M1 (section 7.1). |
| Save format | MemoryPack in version-tolerant mode, or our own binary writer | Decided in M1 when the first save is implemented. |
| Automatic reverse | Reverse only on explicit order, or also when the destination is close behind the vehicle | Play testing after heading lands (section 9.5). |
| Direct fire numbers | Hit probability curves, movement penalties, ranging bonus, armor values per side | First values from period sources, then play testing (section 12.3). |
| Historical estimates | Off-road and reverse speeds, light weapon ranges and visual detection ranges without a period source | Replace with period sources when found (`docs/unit-sources.md`); until then tune in play inside the stated range (section 17.1). |
| Blind fire feedback | What the shooter learns from area fire at an unseen target | Must never reveal an unobserved hit; decided with section 12.3. |

## 5. Architecture overview

### 5.1 Layers

```
Content          data files, models, sounds, maps, UI theme
Presentation     Godot: views, effects, audio, camera, UI
Game rules       combat, detection rules, logistics, objectives
Engine           entities, time, commands, space, terrain, navigation,
                 LOS, networking, saves, replays
```

The engine knows nothing about the Cold War. No "tank", "diesel" or "Soviet" in engine code.

### 5.2 Projects

```
deadground/
  src/
    Engine.Core/          entities, components registry, scheduler, time,
                          RNG, commands, events, spatial index, terrain,
                          navigation, LOS, knowledge model, serialization
    Engine.Net/           transport interface, LiteNetLib and in-memory
                          transports, snapshot building, knowledge filter
    Game.Rules.Ops/       main rule set: combat, damage, detection rules,
                          logistics, artillery, objectives, AI
    Game.Rules.Sandbox/   test rule set: no logistics, infinite ammo
    Game.Server/          dedicated server host (console app)
    Game.Godot/           Godot client: presentation, UI, input, local host
  content/
    coldwar/              unit, weapon, sensor, faction definitions
    prototype/            test unit data for the small test maps
  maps/                   exported map data for the simulation
  tests/
    Engine.Core.Tests/
    Game.Rules.Tests/
    Benchmarks/
  tools/
    MapExport/            exports map data from the editor
  docs/
```

### 5.3 Dependency rules

- `Engine.*` must not reference `Game.*` or Godot.
- `Game.Rules.*` may reference `Engine.*`, never Godot.
- `Game.Godot` may reference everything.
- `Game.Server` must not reference Godot.
- Core math uses `System.Numerics`. Conversion to Godot types happens only in `Game.Godot`.

### 5.4 Data flow

```
input / bot / network
        |
     command
        |
   simulation tick  ---->  WorldState
        |
   knowledge update ---->  PlayerKnowledge (per side)
        |
   snapshot + events (filtered by knowledge)
        |
   ClientReplica  ---->  presentation
```

Presentation never writes to the simulation. Deleting a view does not change the game.

## 6. Simulation model

### 6.1 Entities

- `EntityId` is a 32-bit integer, assigned by the server, never reused within a match.
- Internal storage handles (for example Arch entities) are separate and never leave the core.
- An entity is a set of components. No class hierarchy like `Vehicle > Tank > T62`.

### 6.2 Component registry

Each component type is registered with its rules:

```csharp
Components.Register<Fuel>(
    save: SaveMode.Full,
    replicate: Replicate.OwnerOnly,
    quantize: Quantize.Byte(0, capacity),
    changeRate: ChangeRate.Low);

Components.Register<Position>(
    save: SaveMode.Full,
    replicate: Replicate.OwnerAndObservers,
    quantize: Quantize.Grid(0.1f),
    changeRate: ChangeRate.High);
```

Networking and saves work through the registry. They never know what `Fuel` means. Fog of war applies per field: the enemy can know a unit is a T-62 without knowing its ammo or exact health.

### 6.3 Systems and scheduling

- A system is a plain class with `Update(tick)` over the components it needs.
- A rule set registers its systems and their rate.
- Slow systems are spread across ticks by entity bucket (`id % N == tick % N`), not run all at once every N ticks.

### 6.4 Time

- The base tick is 20 Hz (50 ms).
- The simulation clock is `int Tick`. No `DateTime`, no accumulated float time.
- Data files use seconds. They are converted to ticks on load.

Tick order:

1. Apply validated commands.
2. Orders and AI decisions (scheduled).
3. Movement.
4. Detection (scheduled).
5. Knowledge update.
6. Weapons fire.
7. Damage resolution.
8. Logistics.
9. Objectives.
10. Destroy and cleanup.
11. Build snapshots.

The order is fixed and covered by a test.

### 6.5 Randomness

Status: landed in Engine.Core (DeterministicRandom based on SplitMix64).

- One match seed, set when the simulation is created (stored in Simulation.MatchSeed).
- Separate streams per domain: combat, artillery, AI, map events. Changing the AI does not change artillery spread or combat rolls.
- Derived domain streams use domain-specific 64-bit prime salts.
- The PRNG is allocation-free and exposes explicit state (ulong State) that can be read and restored for saves and replays.
- No System.Random, no Random.Shared, no GetHashCode based logic, no dependency on thread completion order.

## 7. Three views of the game

| View | Lives on | Contains |
|---|---|---|
| `WorldState` | Server | The full truth: all units, mines, orders, ammo, timers, AI state |
| `PlayerKnowledge` | Server, one per side | What a side is allowed to know: own forces, enemy contacts, last known map object states, objective state and observed area effects |
| `ClientReplica` | Client | What arrived over the network, enough for UI and rendering |

Rules:

- Saves are built from `WorldState` plus all internal state needed to continue.
- Snapshots are built from `PlayerKnowledge`, including allowed map object states, objective state and area effects (section 14.1).
- In single player the UI also reads only `ClientReplica`. Fog of war bugs must show up without a network.
- The bot reads only its side's `PlayerKnowledge`.

### 7.1 Contacts

Clients see enemies only as contacts. A contact has its own `ContactId`, issued per side. Enemy `EntityId` values never reach a client, even for a fully identified unit. Otherwise a modified client could follow an identified tank by its ID after it hides again.

A contact holds: vehicle type (definition index), classification (`Vehicle`, `Tank`, `Recon`, `CommandVehicle`, `Apc`), state (`Current`, `LastKnown`), last known position, last seen tick, and what the side may know about its state (for example "damaged", never exact health).

Seen means known:

- A contact has no "detected but unknown" stage. As soon as a side sees an enemy unit, its contact carries the classification (role) and the vehicle type. Fog of war stays: only what own units see.
- There is no separate identification progress counter, no identify range, and no identify duration.
- When a contact is lost (`Current` becomes `LastKnown`), it retains the vehicle type and classification last seen without updating while unseen.
- When a contact is re-correlated, its track resumes under the existing `ContactId` and retains its vehicle type and classification.

Contact lifecycle:

- A contact stays the same while the side keeps a continuous track.
- When the track is lost, the contact transitions to `LastKnown` and ages based on `LastSeenTick` and current server tick. Marker coordinates, vehicle type, and classification remain frozen.
- While the previous position A is hidden in fog of war, any new detection at position B creates a separate `Current` contact. The old marker at A remains, regardless of vehicle type or proximity. Vehicle type match alone never links separate positions.
- Rediscovery at same position: When a detected unit matches the observed position of an existing `LastKnown` marker within `SamePositionTolerance` (default 3.0 m) on the identical `SupportSurface` within the correlation time window (`CorrelationWindowTicks`, default 60 ticks / 3.0 s), the contact resumes under the existing `ContactId` and transitions back to `Current`. The old position must have confirmed line of sight by a friendly observer; while the old position remains occluded in fog of war, any new sighting receives a separate contact.
- Empty position confirmation: Friendly observers actively recheck `LastKnown` contact positions during perception evaluations. If a friendly observer has the marker within sensor range, on the matching support surface (or with appropriate bridge volume checks), and has unobstructed line of sight to the target observation points, but detects no target there, the position is confirmed empty and the `LastKnown` contact is removed immediately without waiting for timeout. If the position is actively occupied by an observed target on that support surface, it is not empty.
- Occlusion and multi-surface isolation: If the marker position remains occluded by terrain, buildings, or outside friendly sensor range, the marker is preserved. An observer under a bridge deck (`SupportSurface == 0`) looking up at a deck marker (`SupportSurface > 0`) cannot confirm the deck empty because the underside structure blocks line of sight.
- Fallback expiry: Unverified markers expire after a configurable duration (`MemoryDurationTicks`, default 100 ticks / 5.0 s). Hidden destruction never removes markers early; empty position recheck or fallback expiry handles removal.

The correlation window, same-position tolerance (3.0 m), and memory duration are tuned in data (`DetectionTuning`).

### 7.2 Known world state

`PlayerKnowledge` also holds persistent facts about the world, not just units and contacts:

- Known states of bridges, buildings and other map objects, keyed by stable `MapObjectId` from the map package. This is not an enemy `EntityId`.
- Objective ownership, progress and other fields that the rule set allows the side to know.
- Observed area effects such as smoke, with the allowed position, extent and lifetime.
- Persistent vehicle wrecks (section 13): destroyed vehicles remain on the battlefield as motionless wrecks with a stable `WreckId`, position, support surface, vehicle definition, hull heading, and turret yaw. The owner immediately knows of their wreck; opponents discover wrecks when observing destruction or upon scouting the wreck location with line of sight. Once discovered, wrecks remain persistently known in `PlayerKnowledge` even if LOS is lost. Wrecks are capped at `MaxWrecks = 128` per side without leaking enemy EntityIds.

Initial knowledge comes from the map and rule set. Later observations update known fields and their observation tick. A known bridge state stays in knowledge when the bridge leaves view; an unseen change does not update it. Hidden world state is never copied into knowledge just to make a snapshot complete.

Observable changes during damage resolution, objectives or cleanup update knowledge before the snapshot is built. A presentation event may be lost; the corresponding allowed fact still reaches the client as state.

## 8. Map contract

The simulation owns the terrain. Godot builds the visual terrain from the same source data.

### 8.1 Queries

What the simulation can ask the map:

- surface height at (x, z) on a given support surface
- terrain type and movement cost per movement class
- obstacles and cover zones
- line of sight between two points
- state of bridges, buildings and other changeable objects

### 8.2 Map file

A map export tool writes a binary map package from the editor scene, so the server checks the same geometry the player sees. Vector data from the editor (forest, road and water polygons) is rasterized at export. Raster layers are fast to read for path finding and LOS.

| Block | Content |
|---|---|
| Header | Format version, map ID, content hash, size W x H, cell size in meters, height range |
| Heights | `ushort` per point, scaled to the height range. 10 x 10 km at 5 m is 4M points, 8 MB. |
| Surface | 1 byte per cell: ground type (grass, mud, asphalt, water, swamp...) |
| Cover | 1 byte per cell: forest or urban density, used for LOS attenuation and cover |
| Road graph | Nodes and edges with road class |
| Structures | Bridges, buildings, walls: footprint, height, deck profile for bridges, initial state |

Layers that change during a match (craters, mines, destroyed structures) live in `WorldState`, not in the map file. The map file is read-only after load.

### 8.3 Support surfaces

A heightmap cannot tell "on the bridge" from "under the bridge". Every ground unit and contact has a support surface:

- `Terrain` (`0`): height comes from the heightmap.
- `Structure(id)` (`> 0`): height comes from that structure deck, for example a bridge.

Rules and contracts:

- Support surface representation: `uint SupportSurface` on `UnitState`, `OwnUnitObservation`, `ContactObservation`, and `ClientReplica`.
- `TraversabilityCapabilities`: bitmask flags (`Ground = 1 << 0`, `DenseForest = 1 << 1`, `Water = 1 << 2`, `Bridge = 1 << 3`, presets `DefaultVehicle`, `Foot`, `Amphibious`).
- Distinction from `MovementClass`: clearance radius and physical footprint remain defined by `MovementClass` (`Foot` 0.4 m, `Wheeled` 0.8 m, `Medium` 1.0 m, `Tracked` 1.4 m). Traversability capabilities govern which terrain features are passable. Two units of identical radius take different routes (for example, foot infantry through dense forest vs a mini-vehicle of identical 0.4 m radius routing around). Global corridor cache keys (`GlobalPlanKey`) include capabilities.
- Bridge geometry (`BridgeStructure`): elevated deck defined by start/end coordinates, deck width, start/end elevation, thickness, deck height interpolation (`GetHeight`), side clearance (`GetSideClearance`), and longitudinal ramp entry corridors (`IsNearEntry`). Units can only enter or leave the bridge via its ends; lateral edges act as clearance obstacles.
- Movement switches `SupportSurface` dynamically when a unit crosses the ramp threshold onto or off the deck.
- Authoritative snapshot protocol: bumped to wire version 16. Contact payload size is 28 bytes, adding 4 bytes for observed `SupportSurface`.
- Replicated contact state: `ContactObservation` includes observed `SupportSurface`. `SideContactTracker` preserves the observed support surface in `LastKnown` when a contact leaves direct sight, without polling hidden simulation state. No entity IDs leak across the wire.
- Direct fire and line of sight: `DetectionSystem` and `CombatSystem` evaluate 3D sensor, muzzle origin, and impact positions via `StaticGeometry.GetSurfaceHeight(pos, supportSurface)`. The client preserves authoritative 3D combat impact and tracer coordinates without squashing them back to the heightmap.
- Demonstration scenario: `bridge-crossing` (200 x 200 m map with river bed, elevated bridge deck at 4.0 m, dense forest obstacle, and opposing forces).

Test scenes: observing through a forest edge, firing over a ridge, a road under a bridge, a unit on a bridge above another unit, a bridge destroyed with units on it.

### 8.4 Ustye planning artifact

Ustye (`docs/maps/ustye/layout.json`) is the canonical 5000 x 5000 m map design schematic.
The layout combines a synthetic coastal estuary terrain model (base elevation 4 m, Gaussian moraine peaks),
a winding 100 m wide river course, a bay, three river crossings, riverside panel town quarters,
dense and sparse forest zones, and landmark sites (church, radio mast, lighthouse, ammunition depot, sawmill with water tower).

The single editable source is `docs/maps/ustye/layout.json`.
Authoring checks and derived diagrams are verified by `tools/map-authoring/`.
A standalone visual preview mode in Godot provides free camera inspection and landmark transitions:

```sh
./tools/run-client.sh -- --map-preview ustye
./tools/run-client.sh --headless -- --map-preview ustye --smoke-test
```

The preview partitions terrain into 10 x 10 chunks of 500 x 500 m. Inland chunks use 25.0 m grid spacing (800 triangles per chunk), while riparian and coastal chunks along the watercourse use fine 6.25 m grid spacing (12,800 triangles per chunk, ~608,000 total terrain triangles) with zero-gap linear boundary stitching for frustum culling and smooth riverbanks.
Forest foliage is batched into `MultiMeshInstance3D` instances without per-tree scene nodes.
This inspection mode is visual only; combat units, occupation, destruction, and fake gameplay collisions are not introduced.

### 8.5 Ustye playable ground scenario (ustye-ground)

The playable ground mode (`ustye-ground`) connects the canonical 5000 x 5000 m Ustye map to authoritative gameplay simulation and rendering:

```sh
./tools/run-client.sh -- --scenario ustye-ground
```

#### Authoritative geometry and environment
- **Authoritative HeightMap**: 2001 x 2001 grid resolution with 2.5 m cell spacing (5000 x 5000 m total extent). Elevation is sampled directly from `UstyePlanData.SampleTerrainElevation()`.
- **Three bridge structures**:
  - `CROSS-N`: Span 240 m (X=2280..2520, Z=1000), deck width 8 m, deck height ~4.5 m (SupportSurface 1).
  - `CROSS-C`: Span 260 m (X=2520..2780, Z=2450), deck width 14 m, deck height ~4.5 m (SupportSurface 2).
  - `CROSS-S`: Span 240 m (X=2740..2980, Z=3550), deck width 6 m, deck height ~4.5 m (SupportSurface 3).
  All bridges enforce deck height >= 3.0 m, longitudinal ramp entry/exit geometry, lateral side clearance, and traversability over water.
- **23 opaque structures**:
  - 12 residential panel blocks: `BLOCK-WEST-1-1` to `1-6`, `BLOCK-EAST-1-1` to `1-6`.
  - 6 warehouses: `WH-W1` to `W3`, `WH-E1` to `E3`.
  - 4 timber log stacks: `STACK-1` to `STACK-4`.
  - 1 industrial water tower: `TOWER-SAW`.
  All 23 buildings are grounded obstacles with structure IDs starting at 101 (to prevent collisions with bridge deck IDs 1..3) that block land vehicle traversal and occlude direct line of sight.
- **590 terrain water slices**:
  - 200 river slices along the winding river channel (step Delta Z = 25 m, half-width 50 m).
  - 390 bay slices along the southeastern coastal bay (step Delta Z = 5 m, extending to map boundaries X=5000, Z=5000).
  - Water blocks all non-amphibious units on surface 0, requiring units to traverse crossings on elevated deck surfaces.
- **Vegetation**: Multi-mesh visual canopy trees and shrubs are rendered by the client for landscape appearance without occluding movement paths or blocking line of sight.
- **Fog of war visibility shroud**: Terrain shading on all 100 terrain chunks is hooked up to `_fogOfWar.Material`, dynamically revealing explored territory and desaturating/shading unobserved ground while preserving vertex hillshade.

#### Tactical setups (F1-F4 direct switch, F5 cycling)
- **Setup 0 (Central Crossing)**: Soviet column deployed on the western bank approaching CROSS-C (2x T-62, 2x BTR-70, 2x BRDM-2); US defense across the river (2x M60A1, 2x M113A1, 2x M151A2).
- **Setup 1 (Narrow Southern Crossing)**: Single-file column approaching CROSS-S narrow bridge on the southern road.
- **Setup 2 (City Maneuvering and Head-on Engagement)**: Close-quarters urban maneuvering and street defense around western panel blocks with open engagement corridors.
- **Setup 3 (Reconnaissance and Occlusion)**: Reconnaissance units separated by panel block `BLOCK-WEST-1-1` testing line-of-sight occlusion.

#### Performance and build limits
- The 5000 x 5000 m map uses 100 x 100 navigation sectors (50 m sector size). To prevent allocation truncation, `NavigationBuildLimits` configures:
  - `MaxDetailedCells = 16_000_000`
  - `MaxPortals = 65_536`
  - `MaxSectorEdges = 262_144`
- `NavigationTuning` sets `MaxLocalWindowSize = 320.0f` to accommodate long-distance directional maneuvers.
- Payload memory footprint: NavigationGrid (clearance grid + multi-class hierarchical sectors/portals) and NavigationSystem combine for ~309 MiB array payload (excluding double-counting). Steady-state navigation updates for active units require zero dynamic heap allocations.

### 8.6 Ustye reconnaissance raid mission (ustye-raid)

The playable mission mode (`ustye-raid`) connects the canonical 5000 x 5000 m Ustye map to authoritative mission rules, historical Cold War rosters, and automated enemy bot tactics:

```sh
./tools/run-client.sh -- --scenario ustye-raid
```

#### Scenario structure and tactical environment
- **Map and operational sector**: Canonical 5000 x 5000 m Ustye terrain with three bridges (`CROSS-N`, `CROSS-C`, `CROSS-S`), 23 static buildings, and river/bay water slicing. Primary tactical focus spans ~1.5 - 2 km across the central river corridor (`CROSS-C` at Z = 2450) and the eastern Ammunition Depot (`WH-E1` to `WH-E3`).
- **Forces and equipment**:
  - Player (Side 1, Soviet): 1x BRDM-2 (`brdm2`, 3000 m sensor range, 14.5 mm KPVT, 50 HP) and 2x T-62 medium tanks (`t62`, 2000 m sensor range, 115 mm U-5TS gun with 40 rounds, 100 HP).
  - Opponent (Side 2, US, AI bot): 1x M577 Command Post Carrier (`m577`, unarmed, 1500 m sensor range, 50 HP) sheltered in the Depot courtyard at (3560, 2690) facing North, 1x stationary M60A1 guard tank (`m60a1`, 2000 m sensor range, 105 mm gun with 63 rounds, 100 HP) at (3330, 2690) facing West, 1x patrol M60A1 tank (`m60a1`, 2000 m sensor range, 105 mm gun, 100 HP), and 1x patrol M151A2 recon vehicle (`m151a2`, 3000 m sensor range, 7.62 mm machine gun, 30 HP).
- **Spawn occlusion, orientation, and routes**:
  - Player vehicles spawn in Town-West at (2140..2180, 2325) facing East towards the river crossing avenue, completely occluded by panel block `BLOCK-WEST-2-2` (100% line-of-sight blockage to all enemy positions at tick 0).
  - Enemy command post faces North and guard tank faces West towards the approach road.
  - Initial contact occurs within 10-30 seconds if advancing onto the avenue (130 m advance), opening sensor line-of-sight across the river to enemy patrol vehicles (2000-3000 m sensor range).
  - Two distinct tactical approaches:
    1. Direct frontal approach across bridge `CROSS-C` (Z = 2450) with ~1.5-2.5 minute transit time under heavy patrol engagement.
    2. Detour/flank via northern bridge `CROSS-N` (Z = 1000) or open northern ground (~5-8 minute deliberate maneuver) for covered infiltration into the Depot courtyard.
- **Mission lifecycle rules**:
  - Reuses authoritative `ReconRaidMissionSystem` and `ReconRaidBot` with custom patrol routes and armed recon vehicle handling.
  - Objective: Locate and destroy the enemy command vehicle (M577); preserve the player reconnaissance vehicle (BRDM-2).
  - Target area: Search indicator radius 180 m centered at (3450, 2700) displays until the M577 is spotted by player sensors.
  - Victory: Enemy command vehicle destroyed AND player reconnaissance vehicle alive.
  - Defeat: Player recon vehicle destroyed, OR both player tanks destroyed, OR mission timer reaches 12:00 limit (14,400 ticks). Defeat takes strict priority if victory and defeat conditions trigger on the same tick.
  - Cessation: Immediate order rejection, unit halt, and combat cancellation upon mission completion. Immutability guarantees that once Victory or Defeat is reached, the outcome never changes.
  - Dedicated server hosting: Reserves player slot 2 for the bot (`reservedBotPlayer = 2`), accepts 1 connecting client on player slot 1 (`maxClients = 1`), and rejects remote client scenario restarts.

## 9. Navigation and movement

### 9.1 Planning

- Global level: road graph, region graph and structure links (bridges).
- Local level: cost grid at 5 to 10 m per cell, one cost layer per movement class (tracked, wheeled, foot, amphibious). 10 x 10 km at 10 m is 1M cells, 1 MB per layer.
- Per-side layers on top of the base costs: known minefields, known destroyed bridges, known danger areas.
- Precise vehicle movement uses obstacle footprints and local steering in addition to the grid.
- Planning uses what the side knows. Actual movement and collisions use the real world. A route must not silently avoid a minefield the player has not found.
- Group orders produce one route plus formation slots, not one route per unit.
- Group routes respect the most limited member (width, fording, bridge weight).
- Path requests are synchronous with a per-tick work budget. Async comes later, only with a clear rule for late results.
- M1 static navigation prototype slice:
  - Flat grid resolution: 0.5 m cells with continuous clearance field built from static grounded obstacles (IsGrounded == true).
  - Allocation limit: flat prototype grid enforces MaxSupportedCells = 262_144 cells (e.g. 512x512 cells or 256 m x 256 m). Maps larger than 256 m require hierarchical navigation.
  - Swept-capsule safety checks: continuous segment clearance prevents corner cutting and wall tunneling.
  - Time-sliced A* planning: bounded per-tick node expansion budget with an indexed min-heap supporting decrease-key for admissible shortest path extraction without priority corruption.
  - Virtual goal node: connects exact destinations to nearby passable anchor cells via continuous swept clearance, incorporating exact final segment costs.
  - Direct order decoupling: unobstructed straight-line orders are satisfied immediately and do not block behind multi-tick search expansions.
  - Authoritative slot reclamation: navigation slots are recycled using world entity removal version tracking (WorldState.RemovalCount).
  - In-flight route retention: moving units continue following their previous route during multi-tick search until the new route is ready.
  - Stand-off destination snapping: obstructed destinations snap to the nearest passable cell center within 3 m; deep interior destinations report InvalidDestination and halt.
  - Owner-only status replication: snapshots carry navigation outcome to the unit owner without leaking intent to enemy contacts.

### 9.2 Hierarchical navigation slice for kilometer-scale maps

- Movement classes and dedicated coarse graphs:
  - Four explicit movement classes: `Foot` (radius 0.4 m), `Wheeled` (radius 0.8 m), `Medium` (radius 1.0 m), and `Tracked` (radius 1.4 m).
  - Dedicated region-portal graph per movement class: narrow passages (such as a 2 m gap in a wall) correctly split sectors into disconnected components for heavy vehicles (forcing detour routing), while remaining passable in a single component for light vehicles.
  - The headless 5x5 km probe measures open terrain, a 900-building district and a long barrier. See [navigation-5km.md](navigation-5km.md) for scope, memory, request latency and reproducible measurements.
- Region-portal graph (`HierarchicalNavGraph`):
  - Partitions static geometry into uniform 50 m sectors. The playable `navigation-large` scenario remains 2x2 km; headless scale fixtures cover 5x5 km.
  - Boundary portal extraction: samples sector border clearance at 0.5 m intervals and extracts centered portal nodes with bottleneck clearance. Fast-path midpoint portal emission for obstacle-free boundaries.
  - Portal arrays and global search scratch are sized to the actual extracted portal count. Per-sector indexing uses CSR. Explicit load budgets reject excessive sectors, detailed cells, portals and intra-sector edges with a diagnostic error.
  - Obstacle-free sectors store no detailed cells. Their implicit component preserves map-boundary clearance. Obstacle-adjacent sectors use flood-fill `ushort` labels (up to 65,534 components per sector), preventing false edges across interior walls.
  - At load, union sector components through portals and flatten global connectivity labels. Disconnected pairs return `NoPath` before A* with O(1) label comparison. This is an optimistic coarse precheck; exact-radius portal and swept-clearance checks still apply.
  - Grid load preflight and class graphs use the same requested sector size, including `NavigationTuning.SectorSize` passed by `OpsRules`.
  - The reconstruction trace is sized to the loaded portal count. Per-unit output remains limited to 1024 portals. An undersized route buffer reports `CapacityExceeded` instead of a partial successful route.
- Resumable time-sliced planning stages (`NavigationSystem`):
  - `GlobalPlanning`: A* search over the region-portal graph using min-heap and decrease-key with `MaxGlobalExpansionsPerTick = 500`. Deduplicates consecutive identical portals and skips portals within 1.0 m of start or target.
  - `AreaPreparation`: Row-by-column clearance evaluation over bounded local window (up to `MaxLocalWindowSize = 160 m`, `MaxAreaPrepCellsPerTick = 40000`). Dynamic obstacle buffer scales to total map obstacles.
  - `LocalPlanning`: Fine grid A* in pre-allocated scratch buffers (`MaxLocalExpansionsPerTick = 1000`).
  - `PathSmoothing`: Resumable initial splicing and shortcut scans (`MaxSmoothingRaycastsPerTick = 200`) preserve the candidate index across ticks. Robust fallback ensures valid raw waypoints are never discarded with false capacity errors.
- Static corridor reuse:
  - A deterministic FIFO cache holds 16 successful global portal plans by start sector/component, target sector/component and exact radius. It can be disabled with `GlobalPlanCacheEntries = 0`.
  - The probe compares clustered and fixed-seed scattered orders with cache on and off. The 637-tick barrier/200 p99 applies only to clustered group orders; unrelated queries need their own searches.
  - Neighbors with equivalent connectivity reuse a corridor. Exact destinations, fine path clearance, local smoothing and unit routes remain independent. Reused corridors need not be globally shortest for every start position.
  - The cache belongs to one immutable navigation instance. Future geometry changes must rebuild or invalidate both graph and cache. This is not a group-order or dynamic-obstacle implementation.
- Multi-chunk sequential traversal:
  - Long routes (>64 waypoints) stream across multiple chunks without exceeding waypoint buffer limits.
  - Lookahead prefetching: enqueues the next chunk before the current chunk completes (`ChunkLookaheadWaypoints = 2`), guarded against redundant duplicate requests while a chunk is staged.
  - Seamless swapping: when the vehicle reaches the end of its active chunk, staged waypoints swap in immediately, avoiding motion interruption.
  - Final target preservation: preserves initial user destination across intermediate chunks without premature stopping.
- Memory and allocations:
  - `EstimatedMemoryBytes` includes the grid, all four class graphs, search scratch, route storage and corridor cache. It counts array payload, excluding object headers and load-time temporaries. The probe separately reports retained managed heap change and cumulative load allocations.
  - Open sectors have implicit components. Stored fine detail depends on obstacle-adjacent sectors, subject to a per-class load budget. Fine local searches retain bounded windows.
  - 0 B allocations in steady state during simulation ticks.
- Performance gate:
  - The 5 km probe checks navigation-only p99 < 15 ms, load < 3 seconds, array payload < 128 MiB at 1024 unit slots, zero measured tick allocations and per-stage work limits. Request latency is reported separately; low tick cost does not imply immediate orders.
  - Scale footprint and memory footprint on playable 5x5 km maps (Ustye):
    - While synthetic prototype fixtures with uniform ground conformed to the early 128 MiB target, the production 5000 x 5000 m Ustye terrain (6,250,000 fine cells at 2.0 m resolution) with expanded local search buffers (MaxLocalWindowCells = 524,288) requires approximately 300 to 310 MiB of array payload.
    - Payload breakdown for 5x5 km production geometry:
      - Fine clearance grid: 6.25M cells * 4 bytes = 25.0 MB.
      - Spatial bucket obstacle partitioning (590 terrain obstacles and buildings, bucket offsets, window scratch): ~2.5 MB.
      - Multi-layer hierarchical navigation graphs across 4 mobility classes (tracked, wheeled, light vehicle, amphibious): 10,000 sectors (50 x 50 m) with sector component grids (supporting Layer 0 ground and Layer 1 elevated bridge decks), boundary portals, and intra-sector connectivity edges: ~225 MB total across all mobility graphs.
      - Navigation system runtime buffers (4096 unit slots, chunk continuation buffers, global plan LRU cache, separation scratch, expanded 524K-cell local search buffers): ~56 MB.
    - Metric reporting note:
      - `NavigationSystem.EstimatedMemoryBytes` already includes `NavigationGrid.EstimatedMemoryBytes`. External diagnostic scripts summing `(grid.EstimatedMemoryBytes + nav.EstimatedMemoryBytes)` double-count the grid payload (~207 MiB grid counted twice) and report ~516 MiB. The actual retained navigation payload is ~309 MiB.
- Prototype limitations for this slice:
  - Static geometry only. Vehicle-vehicle dynamic avoidance, formation spacing, and moving obstacles are deferred to subsequent slices. Headless static geometry fixtures cover 5x5 km. Forest/water movement rules, bridge support surfaces and a playable 5 km map remain separate work. Neither 10 km support nor 50 km streaming is claimed.

### 9.3 Following the path

Path following is a separate problem from path planning and needs as much attention:

- turning radius and reversing for vehicles
- columns with spacing on roads
- stopping behind friendly units
- local avoidance

Known limitation after the vehicle-motion slice (manual playtest, 2026-10-27):
vehicles do not yet block one another. Allied vehicles ordered to the same destination can
occupy the same position, and vehicles can drive through hostile vehicles. Static obstacle
clearance and kinematic steering do not provide unit-to-unit collision handling.

Next dynamic movement slice, planned:

- Enforce server-authoritative non-penetration for allied and hostile vehicles on physically
  intersecting support levels. Keep acceleration, braking and steering constraints intact.
- Assign separate valid destination slots for a group order. Destination spacing alone does
  not prevent overlaps while travelling; local following and yielding are also required.
- Use side knowledge for proactive planning and true geometry for actual collisions, as in
  section 9.1. Never send hidden enemy positions to the client to implement avoidance.
- Cover a shared destination, a parked ally, a parked enemy, intersecting routes and opposing
  bridge traffic. Verify bounded work, deterministic results and zero steady-state allocations.
  Full formations, vehicle pushing and wreck physics remain separate work.

### 9.4 Required test scenarios

1. Two columns meet on a narrow road.
2. A group crosses a bridge.
3. The lead vehicle of a column is destroyed.
4. A bridge is destroyed after the move order is given.
5. A group turns around and retreats.

### 9.5 Vehicle heading and steering

Status: kinematic vehicle motion, acceleration and deceleration, smooth path steering, reverse gear,
and final facing are implemented. The server limits hull rotation to the catalog turn rate and kinematic
curvature, and replicates the resulting heading. Displacement is strictly collinear with hull heading and
gear mode. Tracked vehicles can pivot on the spot; wheeled vehicles obey minimum turning radius limits
(|omega| <= v / R_min) and cannot rotate while stationary. Collision uses the current circle model.
The client provides an RMB drag gesture with an arrow preview, R + RMB for reverse movement, [REVERSE]
cursor badges, reverse wheel and track roll, and Escape cancellation.

State and convention:

- Vehicles get a `HullHeading` component: an angle in radians, wrapped to (-pi, pi]. Heading 0 faces
  -Z (map north); positive angles turn counterclockwise seen from above. The forward vector on the
  (X, Z) plane is `(-sin h, -cos h)`. This matches Godot `rotation.y`, so the client applies it as is.
- Spawns set an initial heading. Scenarios state it explicitly instead of relying on a default.
- Infantry units (such as `us_rifleman`) represent dismounted soldiers using foot mobility (`TraversabilityCapabilities.Foot = Ground | DenseForest | Bridge = 11`). They traverse dense forest and cross bridges, while water and buildings block movement. They pivot freely on the spot (`can_pivot: true`, 0 minimum turn radius). Their body heading aligns with movement direction during navigation and snaps to aim bearing during small arms engagements.

Turret yaw and traverse:

- Armed units have a turret yaw as simulation state, stored as an angle in radians wrapped to (-pi, pi].
  Heading 0 faces -Z (map north); positive angles turn counterclockwise seen from above. The forward
  vector on the (X, Z) plane is `(-sin yaw, -cos yaw)`.
- Turret yaw is stored and replicated as a world angle. The client derives the model-local turret
  angle as `TurretYaw - HullHeading`.
- Turret turning follows the shorter arc across the -pi / +pi wrap.
- Armed units specify a powered turret traverse rate in degrees per second from period sources:
  - T-62: 18.0 deg/s (full 360 degree powered traverse in 20.0 s, US Army TRADOC Bulletin 10 / DTIC ADA392790).
  - M60A1: 22.5 deg/s (full 360 degree powered traverse in 16.0 s, TM 9-2350-215-10).
  - Prototype tank: 24.0 deg/s (full 360 degree turn in 15.0 s, plausible estimate for 128 m prototype test map).

Unit mobility data (section 17):

- `speed`: forward cruising speed in meters per second.
- `reverse_speed`: reverse speed in meters per second.
- `acceleration`: linear acceleration in m/s^2.
- `deceleration`: braking deceleration in m/s^2.
- `turn_rate`: maximum angular velocity in degrees per second.
- `can_pivot`: boolean indicating whether the vehicle can pivot in place (true for tracked tanks and APCs, false for wheeled vehicles).
- `min_turn_radius`: minimum turning radius R in meters for wheeled vehicles.

Kinematic steering and path following:

- Polyline lookahead: vehicles steer toward a lookahead point projected along the route polyline
  at distance `lookahead = clamp(v * LookaheadTime, MinLookaheadDistance, MaxLookaheadDistance)`.
  This allows smooth navigation around gentle curves without stopping at intermediate waypoints.
- Collinear displacement: displacement per tick is strictly along `moveDir * stepDist`, where
  `moveDir` is `(-sin h, -cos h)` in forward gear and `(sin h, cos h)` in reverse gear. Lateral
  skidding and crab-walking are eliminated.
- Speed ramp and deceleration: vehicles accelerate at `acceleration` toward cruising speed and
  brake at `deceleration` governed by stopping distance: `v_stop = sqrt(2 * decel * s_rem)`.
  Vehicles come to a smooth halt precisely at the destination.
- Wheeled kinematic limits: wheeled vehicles (`can_pivot = false`) cannot rotate while stationary
  (turn rate is 0 at v = 0). When moving, turning velocity is bounded by `|omega| <= min(turn_rate, v / R_min)`.
- Final facing:
  - Tracked vehicles (`can_pivot = true`): upon arrival at the destination point, the vehicle stops
    and pivots in place to the commanded final facing at its catalog turn rate.
  - Wheeled vehicles (`can_pivot = false`): when kinematic approach is clear, the vehicle plans an
    approach corridor point `target + approachDir * approachDist` and drives into the target with the
    corridor aligned to the commanded facing. If approach geometry is blocked or unachievable, the
    order completes with natural arrival heading without angle teleportation or infinite orbits.
- Reverse gear:
  - Commanded via `R + RMB` click or drag gesture.
  - Hull maintains its forward-facing orientation; displacement moves toward the rear.
  - Maximum speed is capped at `reverse_speed`.
  - Direction transitions between forward and reverse brake smoothly through zero speed before
    reversing travel direction.
- On-the-fly order redirection: new orders preserve the current vehicle velocity and momentum,
  splicing the new path directly from the vehicle's live state without unnecessary stops.
- Each traversed route segment uses the remaining angular budget for the tick. Future local
  avoidance (section 9.3) must respect the same steering constraints.

Replication (sections 7.1, 14.1):

- Own units carry heading in every snapshot, quantized to 16 bits (about 0.0055 degrees).
- Contacts carry heading only while `Current`; a real observer sees which way a visible hull points.
  The heading is copied into the side's contact tracker together with the position, at the moment of
  an observation. The snapshot builder reads contact heading only from the tracker, never from the
  world, even while the contact is `Current`. A `LastKnown` contact keeps the last observed heading.
  This adds no knowledge beyond what the observer saw.
- About 2 bytes per unit or contact record. The protocol version increases by one.

Client:

- Uses the replicated heading, interpolated along the shorter arc, instead of inferring it from
  movement. Both replicated angles are world angles; the view converts turret yaw to hull-local rotation.
- Track motion (section 18.7) uses the real heading change for the turn differential, so a pivot
  turn runs the tracks in opposite directions.

Determinism: heading is server-authoritative state like position. It is saved, replayed and restored
on reconnect with the rest of the unit state.

Required tests: turn rate is never exceeded; a large heading error stops and pivots before moving;
final facing is reached
before the order completes; angles wrap correctly across pi; snapshot round trip and quantization
error; contacts expose heading only while `Current` and freeze it as `LastKnown`; contact heading
comes from the tracker even when the world heading changes after the last observation; replay of the
same commands gives the same headings. The reverse slice adds checks that the hull faces opposite
to travel and respects `reverse_speed`. Stage 2 adds the wheeled tests listed above.

### 9.6 Server-authoritative vehicle separation and distance keeping

Status: dynamic vehicle separation, lookahead braking, and continuous swept collision resolution are implemented on the dedicated server. Vehicles do not pass through friendly or enemy hulls; following vehicles maintain distance and brake smoothly before leaders; halted units enter an explicit waiting state without failing path requests.

Architecture and kinematics:
- Two-phase motion integration in `NavigationSystem`:
  - Phase 1 Corridor Lookahead: evaluates route waypoints and movement corridor within dynamic stopping distance using `VehicleSeparationSystem.ComputeLookaheadClearance`. Imposes a discrete safe speed ceiling `ComputeBrakingCeiling(sFree, deceleration, dt)` so the following vehicle slows down smoothly using its historical deceleration limit without abrupt jerk.
  - Phase 2 Continuous Swept Step: resolves candidate step displacements against neighboring vehicles over the normalized interval tau in [0, 1] using quadratic swept circle intersections. Deterministic yield rules clamp step distance slightly before impact, preventing hull penetration and tunneling.
- Allocation-free 2D spatial grid (`VehicleSpatialGrid`):
  - Preallocated uniform grid with 16.0 m cells indexes vehicle positions every tick with zero managed heap allocations.
  - Neighbor radius queries bound lookahead and swept collision checks to O(1) local candidate density, eliminating O(N^2) pairwise scanning.
- Vertical elevation isolation:
  - Vertical span check verifies surface elevation and vehicle height (`GetSurfaceHeight(pos, surface) + height`).
  - Multi-level structures (such as bridge decks vs ground under-span) allow vehicles on different vertical layers to cross without false collision interference.
- Observable waiting lifecycle:
  - When blocked by a vehicle ahead, the unit decelerates to rest and transitions to `PathRequestStatus.WaitingForClearance = 7`.
  - While waiting, progress watchdog timeouts are suspended and the active route is preserved.
  - When the obstacle moves or clears, movement resumes automatically along the remaining route without reissuing orders.
  - Player orders replacing destination while in waiting state transition immediately to path planning without getting stuck.
- Historical vehicle dimensions in `content/coldwar/units.json`:
  - T-62: collision_radius 3.7 m, height 2.4 m.
  - M60A1: collision_radius 3.9 m, height 3.3 m.
  - BTR-70: collision_radius 4.0 m, height 2.3 m.
  - M113A1: collision_radius 2.8 m, height 2.5 m.
  - BRDM-2: collision_radius 3.1 m, height 2.3 m.
  - M151A2: collision_radius 1.9 m, height 1.8 m.
- Protocol and replication:
  - Protocol version bumped to 20 (`MatchSetup.CurrentProtocolVersion = 20`).
  - Wire protocol snapshot records serialize `PathRequestStatus.WaitingForClearance` (offset 18 of unit record).
  - Client SelectionCard displays `[Waiting for clearance]` on line 3.
  - Order preview and unit view render status correctly without error styling.
- Verification and benchmarks:
  - 12 comprehensive unit test scenarios in `VehicleSeparationTests.cs` cover column braking, resume, parked allies/enemies, narrow passage deadlock safety, reverse gear obstruction, shared destination queuing, bridge vertical clearance, and order replacement.
  - Benchmark measuring 1, 20, 200, and 1000 vehicles with dynamic motion active: achieves 0 B allocations per tick and p99 < 1.0 ms for 1000 units (far below the 15.0 ms budget).
  - Interactive playground: `./tools/run-client.sh -- --scenario vehicle-traffic` with F8 collision overlay and Ctrl+R / F5 instant scene reset.

## 10. Detection and fog of war

- Sensors and signatures, not `canSee()`. Start with visual only. Radar, thermal and SIGINT are new sensor types later.
- Line of sight geometric foundation: checks finite 3D segments against continuous bilinear terrain and opaque structures without engine dependencies or Godot calls.
- Exact bilinear surface intersection: solves the quadratic equation A*tau^2 + B*tau + C <= 0 across traversed heightmap cells using numerically stable formulations. Convex curves dip below zero only when the vertex lies inside the traversed interval. This avoids discrete step sampling artifacts and catastrophic cancellation.
- Surface contact rule: Contact with a surface does not block. Only penetration deeper than the tolerance (1 cm) blocks. Targets on the terrain surface (within 5 cm endpoint contact tolerance of the ground) remain visible to observers above without false obstruction.
- Start-point interior rule: Start points on boundaries (such as rooftop observation posts or units flush against a wall) use a strict interior test (`ContainsInterior`). Exterior contact does not make an observer blind. Penetration entering a structure volume blocks at distance zero.
- Grounded structures: Structures marked `IsGrounded` (the default) verify at construction that their base height does not exceed the lowest terrain point under their horizontal footprint, evaluating footprint corners, interior grid vertices, and edge intersections with terrain grid lines. Elevated structures such as bridge decks declare `IsGrounded = false`.
- Spatial index: flat uniform grid with compressed sparse row (CSR) indexing caches structure bounding boxes.
- Zero allocation query hot paths: returns readonly struct `LineOfSightResult`.
- Vegetation visibility attenuation:
  - Data-driven regions (`VegetationZone`) define 2D boundary polygons, canopy height above terrain, and optical attenuation density per meter.
  - Optical depth formula: tau = integral mu(s) ds <= 1.0. If accumulated optical depth exceeds 1.0 along the 3D ray segment, line of sight is obstructed (`ObstructionKind.Vegetation`).
  - Default presets:
    - Dense forest: canopy height 12.0 m, maximum penetration 25.0 m (mu = 0.04 m^-1).
    - Sparse forest: canopy height 8.0 m, maximum penetration 75.0 m (mu ~ 0.013333 m^-1).
  - Multi-belt accumulation: multiple shelter belts and forest fragments along the ray path accumulate optical depth sequentially.
  - Canopy clearance: ray path segments above the local canopy elevation (ray Y > ground Y + canopy height) suffer zero attenuation (mu = 0). Elevated observers on ridges or hills can look over canopy tops to detect lower targets behind forest zones if the geometric ray stays strictly above the canopy.
  - Separation of line of sight and line of fire: `CheckLineOfSight` and `IsLineOfSightClear` evaluate visual observation including vegetation attenuation. `CheckLineOfFire` and `IsLineOfFireClear` evaluate physical ballistic trajectories against terrain, structures, and bridges; vegetation obscures targets visually, but does not act as a physical collision obstacle for fire.
  - Clearings and road corridors (`VegetationClearing`): roads (14 m radius), structure clearances (12 m margin), and non-forest polygons (sawmill yard, depot, towns) zero out optical attenuation so paths and open yards remain clear.
  - Spatial indexing and vertical pruning: zones are indexed with 2D AABB bounding boxes (`MinX`, `MaxX`, `MinZ`, `MaxZ`) and a precalculated vertical upper bound cached inside `StaticGeometry`. Zone definitions remain strictly immutable and reusable across geometries.
  - Symmetrical midpoint interval clipping: robust subsegment classification ensures bidirectional symmetry and eliminates false intervals from tangent vertex touches.
  - Dynamic capacity context: `LineOfSightContext` provisions interval buffers dynamically based on geometry zone counts, preventing interval truncation and ensuring zone order independence.
  - Zero managed heap allocations: 2D ray-polygon segment clipping, interval sorting, and numerical step sampling (delta s = 2.0 m) execute on stack memory or reusable context buffers without heap allocations in the query hot path.
  - Unified line-of-sight rule: integrated into `DetectionSystem`, LastKnown confirmation rechecks, `SideWreckTracker`, and client `FogOfWarView`.
  - Map hash canonicalization: `MatchSetup.ComputeMapHash` sorts and hashes all vegetation zones (Kind, CanopyHeight, Density, Polygon vertices) to guarantee simulation and client parity.
- Current geometric limitations: structures are modeled as axis-aligned bounding boxes (AABBs). Rotated bounding boxes (OBBs), triangle meshes, and dynamic entity obstacles will be integrated in later milestones.
- Target visual signature by unit size: each unit definition specifies a positive `visual_signature` multiplier (default `1.0` for a main battle tank baseline; smaller silhouettes such as `us_rifleman` use `0.35`, light recon `m151a2` `0.65`, `brdm2` `0.80`, APCs `0.90`, command/artillery vehicles `0.95`, and large helicopters like `ch47d` `1.40`). `DetectionSystem` scales the effective visual detection range for each candidate target to `observer.SensorRange * target.VisualSignature` (and expands spatial candidate queries by the maximum active visual signature so targets with signature > 1.0 are never clipped). The same signature scaling governs `LastKnown` empty-position confirmation rechecks so an observer outside effective spotting range cannot falsely clear a small target's last-known marker.
- Scheduled server-side detection: visual sensors evaluate at 10 Hz (every 2 ticks on the 20 Hz simulation clock), distributing observers across ticks using `EntityId.Value % EvaluationIntervalTicks == tick % EvaluationIntervalTicks`. This avoids CPU spikes on any single tick while maintaining timely detection updates.
- Spatial candidate lookup: candidate targets come from an allocation-free uniform 2D grid (`UnitSpatialGrid`), never from iterating all entities in the world. Observers query hostile candidates within their maximum sensor range using team mapping (`AreHostile` between players of different teams; friendly units on the same team are never tracked as enemy contacts).
- Target observation points: each unit definition specifies vertical target observation points (such as lower hull and upper turret/roof). A target is considered detected if any point has an unobstructed line of sight to the observer. Infantry defines human-height sensor elevation (1.6 m) and body observation points (0.6 m torso, 1.4 m head).
- Strongly typed contact identity: each perceived enemy track is identified by a strongly typed `ContactId`, generated by the server and strictly decoupled from the underlying `EntityId`. Clients and replicas never learn truth entity IDs for enemy contacts.
- Authoritative per-side tracking (`SideContactTracker`):
  - `Current`: live observation continuously updates position and `LastSeenTick`.
  - `LastKnown`: when all line-of-sight checks to a target fail, the contact transitions to `LastKnown` with frozen coordinates.
  - Correlation on rediscovery: when an enemy is spotted near an existing `LastKnown` marker within the correlation time window (default 60 ticks / 3.0 s) and dynamic distance gate `min(MaxGate, Slack + elapsedSeconds * MaxCorrelationSpeed)` (using global plausible speed from tuning, default 10.0 m/s, slack 5.0 m, max gate 35.0 m), the track is correlated and resumes `Current` state under the existing `ContactId`. Detections outside the dynamic gate allocate a new contact track.
  - Expiration: `LastKnown` contacts age out and are permanently removed once unobserved for longer than `MemoryDurationTicks` (default 100 ticks / 5.0 s).
  - Overflow eviction policy: each side supports up to 256 contacts. If capacity is exceeded, the oldest `LastKnown` contact is evicted first. `Current` contacts are never evicted in favor of `LastKnown` markers.
  - Canonical export: exported contacts are sorted deterministically by `ContactId` for consistent network serialization.
- Snapshot wire protocol:
  - Protocol version is 14.
  - Header is 48 bytes: `Version` (1 byte), `SnapshotKind` (1 byte), `uint Sequence` (4 bytes), `int ServerTick` (4 bytes), `ushort UnitCount` (2 bytes), `ushort ContactCount` (2 bytes), `ushort EventCount` (2 bytes), plus session header fields.
  - Own unit record is 35 bytes: `uint Id` (4 bytes), `ushort Definition` (2 bytes), `Vector2 Position` (8 bytes), `uint SupportSurface` (4 bytes), `byte NavStatus` (1 byte), `ushort Health` (2 bytes), `ushort Ammunition` (2 bytes), `ushort ReloadTicksRemaining` (2 bytes), `byte AttackStatus` (1 byte), `uint TargetContactId` (4 bytes), `byte Stance` (1 byte), `ushort TurretYaw` (2 bytes), `ushort HullHeading` (2 bytes).
  - Contact record is 24 bytes: `uint ContactId` (4 bytes), `byte State` (1 byte), `byte Classification` (1 byte: Tank = 1, Apc = 2, Recon = 3, Truck = 4, Command = 5, Infantry = 6), `ushort Type` (2 bytes), `Vector2 Position` (8 bytes), `int LastSeenTick` (4 bytes), `ushort TurretYaw` (2 bytes), `ushort HullHeading` (2 bytes).
  - Combat event record is 40 bytes: `uint EventId` (4 bytes), `int ServerTick` (4 bytes), `byte Kind` (1 byte), `ushort PresentationId` (2 bytes), `Vector3 Origin` (12 bytes), `Vector3 Target` (12 bytes), `uint ShooterUnitId` (4 bytes), `byte Result` (1 byte: 0 None, 1 Penetrated, 2 Deflected).
  - Commands: `MoveCommand` is 32 bytes (`MoveKind = 1`: `Version` (1), `Kind` (1), `Sequence` (4), `ClientTick` (4), `Unit` (4), `Target` (8), `HasFacing` (1), `FinalFacing` (4), `Mode` (1), `TargetSurface` (4)), `AttackCommand` is 18 bytes (`AttackKind = 7`: `Version` (1), `Kind` (1), `Sequence` (4), `ClientTick` (4), `Unit` (4), `TargetContactId` (4)), `SetFireStanceCommand` is 15 bytes (`SetFireStanceKind = 8`). All commands share a single sequence stream per player.
  - Information isolation: server-filtered snapshots only contain permitted observations and knowledge-filtered events for the recipient player. Foreign truth state and hidden firing origins are never transmitted.

Detection is a measured CPU hotspot that fits the per-tick simulation budget: steady-state detection, combat resolution, and snapshot serialization execute with zero managed heap allocations.

## 11. Infantry and containers

### 11.1 Squads

A squad is one entity. Soldiers are data inside it:

```
Squad
  members:
    - role: rifleman,   hp, weapon
    - role: at_soldier, hp, weapon: rpg7
    - role: mg,         hp, weapon: pkm
```

- Losing the AT soldier removes the squad's AT capability.
- `Split` and `Merge` commands create and remove squad entities.
- A single sniper or observer is a squad of one.
- Clients draw individual soldiers around the squad position.
- The same pattern works for any group with many visual members.
- Soldier models: `Assets/Infantry/US/us_rifleman.glb` (low-poly, faceted, one skinned mesh, clips
  for idle, aiming standing, kneeling and prone, walk and run) is built by
  `tools/model-authoring/infantry`. It is now active as the first playable infantry unit (`us_rifleman`),
  representing a squad of one. The unit moves on foot, crosses bridges, traverses dense forest, aims
  and fires the 5.56mm M16A1 rifle, and animates with `Idle`, `Walk`, `Run`, and `AimStanding` clips.
  When destroyed, it produces zero vehicle wrecks. A Soviet rifleman in the same style comes next.

### 11.2 Containers

Authoritative containment model for transports and buildings:

```
Container { capacity_seats, passengers: [EntityId] }
```

- **Data-driven capacity**: Configured in unit data separate from crew (`passenger_capacity`: 11 on M113A1, 8 on BTR-70, 8 on prototype APC). Capacity counts people.
- **Containment state**: Passengers keep their `EntityId`, health, and ammunition. They leave vehicle spatial collision indices, vision sweeps, and auto-fire target evaluation. Passenger position and support surface follow the transport in lockstep.
- **Boarding**: Initiated by `BoardTransportCommand`. Infantry approaches the stationary vehicle. Capacity is reserved upon command acceptance to prevent overbooking from concurrent orders. Reserved seats are freed if the passenger changes orders, dies, or navigation fails. If the transport starts moving before boarding completes, the boarding order is aborted without endless pursuit.
- **Disembarkation**: Initiated by `DisembarkCommand` targeting terrain or bridge decks. The transport stops, and `PassengerDistribution` deterministically places passengers using radial candidate rings with safety clearance from vehicles, structures, water, and each other. If available space is constrained, partial disembarkation occurs and unplaced passengers stay aboard. Disembarking on elevated bridges preserves bridge deck support surface (`SupportSurface = bridge_id`), preventing units from falling through into water.
- **Container destruction**: When a container is destroyed, passengers take configured damage (`DefaultContainerDestructionDamage = 50`). Survivors evacuate onto adjacent valid ground. Casualties with depleted health receive infantry death presentation without leaving vehicle wrecks.
- **Fog of war confidentiality**: Contained units produce no independent sensor sweeps or contacts. Enemy observations of transports never leak passenger counts or identities in network snapshots.
- **Wire protocol (v25)**: Units replicate `ContainerId` (4 bytes), `PassengerCount` (1 byte), and `PassengerCapacity` (1 byte). State restores accurately on fresh client replicas without event history.
- **Performance budget**: Zero managed heap allocations in simulation tick and UI presentation steady-state frames. Dedicated test ground `infantry-transport` covers the full cycle.

## 12. Commands and orders

- A command is a network message. An order is persistent state on a unit (an order queue).
- Commands carry player ID, sequence number and the client tick as a hint. The server assigns the execution tick.
- The server validates: the player owns the units, targets are known contacts, parameters are in range.
- Commands are delivered reliably and executed once (deduplicated by sequence number).
- Clients give instant UI feedback (marker, radio reply). Unit positions are not predicted.

M0 sends a sequence-numbered queued/rejected reply for a well-formed command.
Queued means admission to the next simulation tick, not successful execution or
arrival. Rejections include no unit ID or reason that could expose hidden state.
Malformed packets are discarded. These replies use the bounded local transport;
reliable acknowledgement, retries and reconnect reconciliation remain M1 work.

### 12.1 Attack orders and fire stances

An attack order targets either a `ContactId` or a ground position. Never an enemy entity ID.

#### Fire stances and auto-fire

Every unit has a fire stance: `FireAtWill` (default), `ReturnFire`, or `HoldFire`. Players set stances per unit via commands, and stances are replicated in own unit snapshots.

- `FireAtWill`: An armed unit without an active attack order, and not moving, engages autonomously. It picks a `Current` hostile contact of its side within weapon range that it has its own line of sight to. Firing checks follow the same rules as an attack order.
- Target prioritization: The unit evaluates whether its weapon can penetrate the candidate contact at current range against the observed aspect and catalog armor (seen means known). Candidate targets that the weapon cannot penetrate are skipped for auto-fire, avoiding wasted bursts against impenetrable armor (such as heavy machine guns against tank fronts). Among penetrable candidates, the unit prefers tanks over APCs over recon over other classes, then the nearest contact. Explicit attack orders given by a player still engage and fire even against impenetrable targets (producing deflection effects).
- Threat-based re-evaluation: When the weapon is ready to fire, if a visible, penetrable contact of strictly higher priority exists (such as an enemy tank appearing while engaging an APC), auto-fire switches to it immediately. When candidates have equal priority, the unit keeps its current target to prevent flip-flopping. Switching occurs at most once per reload cycle. Explicit attack orders given by a player never switch autonomously. Target evaluation uses only observed contact knowledge (position, type classification, observed heading and catalog armor), never world truth.
- Target retention: The unit keeps its chosen auto-fire target until a higher-priority threat is selected during ready-to-fire re-evaluation, the contact is lost, moves out of weapon range, is destroyed, or maneuvers such that its observed aspect becomes impenetrable to the weapon.
- Auto-fire never moves the unit.
- `ReturnFire`: Behaves like `FireAtWill`, engaging only contacts that fired at this unit (`TookFire`), that the unit can see with its own line of sight, and that its weapon can penetrate based on the observed aspect.
- `HoldFire`: Never fires autonomously.

#### Attack orders and pursuit

- Attack orders out of range are accepted. The unit drives toward the target position until it is within weapon range (with a 0.5 m margin) and has its own line of sight, then halts and fires.
- If the target transitions to `LastKnown`, the unit drives to the last known position and holds there.
- The attack order is dropped when the target contact expires from the tracker (after `MemoryDurationTicks`) or when an observed target is destroyed. If a target is destroyed outside line of sight, the unit holds at the last known position until contact expiry without leaking unobserved destruction.
- A new movement order cancels an active attack order.
- Firing line of sight and weapon range are rechecked before each shot. Moving units do not fire.
- Invalid commands are rejected and never cancel an existing valid order.

#### Turret traverse and alignment

- With an active target (attack order or auto-fire), the turret turns toward the target at most at its traverse rate per tick, along the shorter arc.
- A shot is fired only when the turret points at the target within `TurretAlignmentTolerance` (0.05 radians, about 2.86 degrees).
- Reload continues while turning. If the weapon is loaded and line of sight is clear, firing occurs on the tick the turret enters alignment tolerance.
- The hull heading (section 9.5) is steered by simulation at `turn_rate`. Spawned units start with hull and gun along the scenario facing (toward the enemy side by default in battle and combat scenarios).
- The turret rides on the hull. With no target, a hull turn carries the gun along, so a tank driving without a target keeps its gun over the front. With a target, the gunner keeps the gun on it through hull turns (a real hull turns over seconds and the gunner tracks through it).
- Without a target the gunner lays the gun back over the front at the traverse rate.
- A move order drops an ordered attack target, not a target picked by auto-fire. A unit driving off keeps its gun on that target while it stays valid (in sight and range), for example watching the enemy over the rear deck when pulling back. Moving units still do not fire; mobile fire is a later rule.
- Turret yaw goes over the wire in 65536 steps per turn, so 0 and the quarter turns are exact.
- The client takes both the hull heading and the turret yaw from the same snapshots with the same interpolation, so a gun riding on the hull stays fixed to it on screen.
- Infantry aiming: Dismounted infantry units have zero turret traverse rate (`turret_traverse_rate: 0`). When engaging or aiming, the soldier's body aligns directly with the target azimuth without turret delay, immediately entering the `AimStanding` animation state.

#### Cued fire

A unit may fire at any `Current` contact known to its side, including targets spotted only by an allied unit, provided the target is within weapon range and the shooter has its own line of sight to it. The shooter's own sensor range does not limit weapon fire (a gunner sight reaches further when told where to look).

#### Area fire and limitations

- Area fire on a ground position (suppression, artillery) does not need a contact. When a lost contact is linked again (section 7.1), the order continues.
- Prototype limitation: instantaneous shot resolution without ballistics simulation or dispersion. Visual tracers are presentation effects and do not determine damage.

### 12.2 Move orders

Status: move order preview, destination snapping, sequence correlation, final facing, reverse gear,
and on-the-fly redirection are implemented. User waypoint queues below remain planned.

- Final facing: a move order may carry a facing angle. Tracked units turn to it on arrival at the catalog
  turn rate; wheeled units use an approach corridor when kinematic space is clear.
- Reverse gear: a move order may specify `MoveMode.Reverse` via `R + RMB` hold or click. The hull maintains
  forward facing while displacement moves toward the rear, with maximum speed capped at `reverse_speed`.
  Transitions between forward and reverse brake through zero speed before reversing direction.
- On-the-fly redirection: issuing a new move order to a moving unit splices the new path from the unit's
  current kinematic state, preserving cruising speed and momentum without stopping.
- Planned waypoint queue: a move order may append to the unit's order queue instead of replacing it. A plain
  order clears the queue. The queue length is capped in data (start value 16); longer queues are
  rejected without cancelling the current orders.
- The order queue and the navigation route are different things. Each queued move order is one user
  destination. Navigation plans its own internal waypoints and chunks toward the current destination
  (section 9). Reaching an internal waypoint or finishing a navigation chunk never completes a user
  order; only arriving at the destination (and the final facing, if any) does, and then the next
  queued order starts.
- Group move destinations:
  - Authoritative group move destination distribution assigns distinct, non-overlapping arrival positions to a selected group of vehicles around a common target area.
  - Wire protocol version 21 (`MatchSetup.CurrentProtocolVersion = 21`):
    - `GroupMoveCommand` (Kind 9): client intent specifying `Sequence`, `ClientTick`, `Target` (Vector2), `TargetSurface`, `FinalFacing` (nullable float), `Mode` (Forward / Reverse), and `UnitIds` list (up to `WireProtocol.MaxUnits = 1024`).
    - `GroupMoveResult` (Kind 10): server-authoritative response returning `Sequence`, `ServerTick`, `Target`, `TargetSurface`, `Mode`, `Placed` assignments (`UnitId`, `Target`, `TargetSurface`, `FinalFacing`), and `Unplaced` diagnostics (`UnitId`, `Reason`).
  - Distribution algorithm (`GroupDestinationDistribution`):
    - Conservative cell size S = 2 * max(R_collision) + destinationGap (where destinationGap = 1.0 m), ensuring physical separation clearance between any two adjacent slots.
    - Concentric spiral candidate generation with lateral bias: offsets (c, r) ordered by c^2 + 1.5 * r^2 so vehicles expand into a line abreast before deepening formation depth.
    - Lateral ordering preservation: projects vehicle starting positions onto the formation right axis R and forward axis F. A three-pass ordering pipeline ensures strict weak ordering independent of input array permutation:
      - Canonical sort strictly by lateral offset and EntityId.
      - Discrete lateral lane clustering (lane width based on collision radius, grouping vehicles in single-file columns).
      - Strict ordering by lane index (left to right), longitudinal coordinate descending (leading vehicles first), and EntityId.
    - Candidate validation via `DestinationEvaluator`: verifies static terrain bounds, building boundaries, water traversability, dense forest, and bridge deck vs under-span surfaces.
    - Target snapping and anti-collapse rule: when target is near obstacle perimeter (<= 3.0 m), candidate positions snap to clear ground; snapped slots are rejected if closer than S to any previously accepted candidate.
    - Dynamic clearance verification: for each placed vehicle u and previously placed vehicle p, enforces distance >= R_collision,u + R_collision,p + destinationGap.
    - Partial placement policy: when slots are constrained, available slots are allocated to closest suitable units; unplaced vehicles receive explicit diagnostic reasons and preserve their active existing orders.
    - Steady-state allocation characteristics:
      - Client hover preview (`GroupDestinationDistribution.ComputePreview`) executes every frame with 0 B heap allocations via pre-allocated thread-static buffers.
      - Server-authoritative command execution (`GroupDestinationDistribution.Distribute` and `NavigationSystem.ExecuteGroupMove`) allocates ~504 B per order for 20 units (one owned `GroupMoveAssignment[]` result array to guarantee memory isolation across concurrent players without result corruption, eliminating intermediate list and LINQ allocations).
    - Known scale constraints and limitations:
      - Group sizes up to 300 units are fully supported in a single order. Under standard configuration (`DefaultMaxPendingRequests = 512`), a maximum-sized group of 1024 units receives 512 placed assignments and 512 capacity rejections (`CapacityExceeded`) communicated in the result; full single-step execution of 1024 units is not yet supported.
      - While typical distribution operations complete in 5-9 ms, the strict p99 < 15 ms latency budget for maximum 1024-unit groups showed occasional spikes above the budget during heavy obstacle scenes; root-cause localization remains open.
  - Multi-unit client preview and visualization:
    - `OrderPreviewController` invokes `GroupDestinationDistribution.ComputePreview` during mouse hover and drag gestures.
    - `OrderDestinationView` pools up to 128 destination markers and facing arrows, rendering candidate slots (amber for valid, cyan for processing, green for path found, orange for partial, red for failed).
    - Ghost preview rings indicate positions adjusted by obstacle edge snapping.
    - HUD notification displays exact placement summary: "Move order: destinations assigned to X of Y units; Z could not be placed."
- Destination pre-evaluation (`DestinationEvaluator`):
  - Shared allocation-free evaluation engine shared by client pre-click validation and server snapping.
  - Distinguishes destination validity from route reachability: pre-evaluation checks local point traversability and obstacle clearance, but does not guarantee the existence of an unobstructed transit corridor (for example, land across an unbridged river).
  - Diagnostic rejection reasons:
    - `Water`: "Water blocks this unit." (reported when non-amphibious units target water on ground surface).
    - `DenseForest`: "Dense forest blocks this unit."
    - `Building`: "Building blocks this position."
    - `InsufficientClearance`: "Not enough clearance."
    - `OutsideMapBounds`: "Outside map bounds."
    - `NoReverseGear`: "Unit cannot move in reverse."
  - Target snapping: when hovering within `MaxSnapDistance` (3.0 m) of an obstacle perimeter or boundary, the candidate destination snaps to the nearest clear point (`DestinationValidity.Adjusted`). The client renders a ghost preview ring at the snapped spot.
  - Bridge deck vs ground under span:
    - Vertical raycast determines target `SupportSurface`.
    - If hitting a bridge slab, target `SupportSurface = bridge.Id`, elevation is deck height, checking deck clearance and no water blockage.
    - If passing under a bridge or targeting terrain under the span, target `SupportSurface = 0`, checking ground elevation, water obstacle, and overhead deck clearance.
  - Group profile deduplication:
    - When evaluating moves for groups (up to 200 units), units are clustered by `(Radius, TraversabilityCapabilities, SupportSurface)`. Evaluating 1, 20, or 200 units requires at most 1 to 3 queries, completing in under 1 microsecond per frame with zero steady-state heap allocations.
  - Mixed selection handling:
    - If destination is valid for all selected units: standard reticle.
    - If valid for a subset: mixed reticle with tooltip "Destination suitable for X of Y units."
    - Right-click move sends orders only to valid units; invalid units remain untouched and a client notification is displayed: "Skipped N units unable to reach destination."
    - If invalid for all selected units: move command is not sent and existing orders remain untouched.
  - Order outcome correlation:
    - Protocol version bumped to 17 (`MatchSetup.CurrentProtocolVersion = 17`).
    - Added `uint NavOrderSequence` to `OwnUnitObservation` (wire packet `UnitSize` 39 bytes).
    - `NavigationSystem` tracks unit order sequence upon queue admission and immediate rejection (`GetUnitOrderSequence`).
    - Client correlates `OwnUnitObservation.NavOrderSequence` with tracked command sequence (`LastSubmittedCommandSequence`) to discard stale server responses and advance the destination marker through lifecycle states:
      - `Sent`: amber marker, order dispatched to server.
      - `Processing`: cyan marker, server received order and pathfinding is active.
      - `PathFound`: pulsing green marker, path computed and movement started.
      - `Failed`: red marker, no path, rejected, or capacity exceeded.
      - `Partial`: orange marker, mixed selection where some units found paths and others failed.

### 12.3 Direct fire accuracy and armor

Status: armor by side, penetration falloff, deflection, and static direct fire accuracy landed. Fire on the move, move-and-engage orders, and short halts are planned for a later PR.

- Hit probability depends on range, target movement, the visible share of the target, and a ranging bonus for repeated shots at the same target:
  - Base hit chance: defined as a piece-wise linear curve in weapon data (`accuracy_curve`), clamped to the near value at short range and far value at long range.
  - Target movement penalty: if the target moved during the last `TargetRecentlyMovedWindowTicks` (20 ticks / 1.0 s), weapon `target_movement_penalty` is subtracted from the hit chance. Movement tracking updates on real displacement in both `MovementSystem` and `WorldState.UpdateUnitNavigation`.
  - Visible share: computed from the weapon muzzle height to the target observation points (`target_points`). Both visible share and line of sight checks evaluate from the weapon muzzle position (`weapon.MuzzleHeight`), ensuring consistency. If all target points are blocked (visible share is 0), firing is skipped without expending ammunition and weapon status reports `AttackExecutionStatus.Obstructed`. Obscured points reduce visible share proportionally (`baseAccuracy * visibleShare`), so a hull-down tank showing only its turret is significantly harder to hit.
  - Ranging bonus: consecutive shots at the same target accumulate `ranging_bonus` up to `max_ranging_bonus`. This bonus resets to 0 if the target changes, the target moves more than `TargetMovedRangingResetDistance` (10.0 meters), or the shooter moves (real displacement in `MovementSystem` or `UpdateUnitNavigation`).
  - Clamping: when visible share is positive, final hit probability is clamped to [`MinHitProbability` (0.02), `MaxHitProbability` (0.98)].
  - Machine gun bursts: one accuracy roll is made per burst using its own curve.
  - Rolls use the combat random stream only, guaranteeing deterministic replays across clients and servers.
- Misses:
  - A miss calculates an angular dispersed impact point along the line of fire and lateral offset based on weapon `dispersion_mils`. One mil corresponds to 1 meter lateral or vertical displacement per 1000 meters range, so dispersion grows linearly with range. The impact lands strictly outside the target bounding radius (`targetRadius + 0.3 m` margin), hitting the ground or an obstacle.
  - Misses deal zero damage and produce a miss result (`HitResult.Miss`). Target retention is preserved so units and bots continue firing without dropping the target.
  - Combat events carry `HitResult.Miss` and the real impact point. Protocol version is 15.
  - Client presentation shows a ground impact dust puff with synthesized dull ground thud audio (filtered noise thump distinct from metallic armor impacts), and flies tracers to the true miss coordinates, with zero vehicle sparks and zero penetration mesh.
- Fire on the move is allowed with a large accuracy penalty. A "short halt" behavior stops, fires and
  continues, as period crews did with weak stabilizers.
- Moving and firing changes the section 12.1 contract, so the new rules replace these points of it:
  - A new "move and engage" order carries a destination and a target contact. The unit follows its
    route and fires at the target whenever it is in range and in its own line of sight.
  - A per-unit fire mode chooses between firing on the move (with the penalty) and short halts. A short
    halt stops for at most a data-set number of ticks to fire one round, then resumes the same route;
    the route and the queued orders are kept.
  - The plain attack order keeps the 12.1 behavior: it halts the unit and fires from the spot.
  - A plain move order cancels the target of a move and engage order, as it cancels an attack order
    today. A new move and engage order replaces both route and target.
  - Target loss follows 12.1: `OutOfRange` and `TargetLost` hold fire without stopping the move, and
    the target is dropped when the contact expires or the observed target is destroyed.
- Armor by side (landed):
  - Unit data specifies armor in mm RHA equivalent for front, side and rear (`armor_front`, `armor_side`, `armor_rear`). In M1, hull and turret share values as a documented simplification.
  - The hit side is chosen from the angle between the shot direction and the target's hull heading (`CombatState.HullHeading`). Sector widths come from data with default front 90 degrees (+/- 45 deg), rear 90 degrees (+/- 45 deg), flanks 90 degrees each side.
  - Weapon data defines penetration at two ranges (`penetration_near` at `penetration_near_range`, `penetration_far` at `penetration_far_range`), linearly interpolated with 2D distance.
  - Penetration exceeding the target's armor applies weapon damage. Non-penetrating hits do zero damage and produce a deflection result (`HitResult.Deflected`).
  - Burst weapons: heavy machine guns and light machine guns fire in bursts (`rounds_per_burst`, burst reload interval, ammunition). One combat event is recorded per burst. Partial bursts scale damage proportionally to rounds fired: `Math.Max(1, (damage * roundsFired) / burstRounds)`.
  - Presentation kinds: weapon catalog definitions require explicit `presentation_kind` (`"cannon"` or `"machine_gun"`), encoded into opaque presentation IDs (`WeaponPresentationKind`). Content validation rejects missing, invalid kinds, or non-positive penetration values.
  - Combat events carry `HitResult` (1 Penetrated, 2 Deflected, 3 Miss) replicated over the wire protocol (offset 39 of the 40-byte event record, protocol version 15).
  - Information isolation: enemy armor thickness and remaining health are never leaked to contacts or foreign players. Observers receive only the visual hit result at the impact point. Deflections produce ricochet sparks and deflected tracer lines angled forward and away from the target; audio priorities ensure heavy cannon shots are never evicted by rapid machine gun bursts.
- Blind fire: area fire at a ground point or at a `LastKnown` position has a low hit chance and needs
  no contact. The shooter sees only impacts it can observe. It never learns that an unseen target was
  hit or destroyed (sections 7 and 12.1).

### 12.4 Smoke

Status: implemented (vertical slice for T-62 TDA; data-driven contract ready for future dischargers, grenades, and artillery smoke).

- Smoke is an observed area effect (section 7.2) with position, support surface, extent, bloom/fade timings, optical density, and lifetime, acting as a dynamic blocker for line of sight (section 10, `ObstructionKind.Smoke = 4`).
- Sources from data: any unit type may declare a `"smoke"` block in `content/coldwar/units.json`. The T-62 engine smoke system (`engine_screen`, TDA) lays overlapping clouds from its rear exhaust while driving or stationary (2 charges x 20 s emission, 16 m radius, 7 m height, 3 s bloom, 90 s opaque sustain + 15 s fade = 105 s lifetime, 45 s cooldown). Early M60A1 tanks had no smoke dischargers and omit the block. Grenade launchers and artillery smoke reuse the same `DeploySmokeCommand` and `SmokeSystem` once those units carry them.
- Symmetric two-way blocking: `SmokeLos` integrates exact 3D ray-cylinder optical depth (`tau >= 1.0`) symmetrically in both directions, so smoke hides the layer as well as the target. Elevated observers can still look over the 7 m cloud top.
- Sight vs ballistics: smoke blocks `CheckLineOfSight` / `IsLineOfSightClear` (`DetectionSystem`, `LastKnown` empty-position recheck, `SideWreckTracker`, `CombatSystem.HasLineOfSightToTarget`, and client `FogOfWarView`), while `CheckLineOfFire` ignores smoke so projectiles are not physically stopped by fog.
- Fog of war and information isolation: `SmokeCloudObservation` carries only `SmokeCloudId`, geometry, and timing (never owner or source `EntityId`). Friendly smoke is known immediately; hostile smoke enters a player's snapshot only while observed with unobstructed line of sight.
- Wire protocol v26 (`MatchSetup.CurrentProtocolVersion = 26`): adds `DeploySmokeCommand` (`DeploySmokeKind = 14`, 27 bytes), extends `OwnUnitObservation` to 49 bytes (`SmokeCharges`, `SmokeCooldownTicks`, `SmokeFlags`), adds `SmokeCount` to `SnapshotHeaderSize` (52 bytes), and replicates up to `MaxSmokeClouds = 64` `SmokeCloudObservation` records (40 bytes each).
- Client presentation and controls: `SmokeView` renders all active clouds in a single shadow-free pooled `MultiMeshInstance3D` (1 draw call, zero steady-state allocations). `ContextActionPanel` shows a data-driven `SMOKE [G]` button driven by `OwnUnitObservation`, and pressing `G` activates smoke for ready selected units without cancelling movement or attack orders.

### 12.5 Weapon slots

Status: planned for M2. M1 units keep one weapon each, so the M1 exit does not depend on this.

- A unit has several weapons, each with its own target, allowed target classes, ammunition and
  reload. The main gun takes vehicles; machine guns take infantry and soft targets.
- Period fits: T-62 with a coaxial PKT (the 1972 model adds a DShK on the loader's hatch); M60A1 with
  a coaxial M73 and an M85 .50 in the commander's cupola.
- Anti-aircraft fire waits for aviation (section 22, Later). Heavy machine guns would then get a small
  chance against helicopters at short range.

## 13. State and events

- Anything that must survive reconnect, save or late join is state. Example: `Bridge.State = Destroyed`, unit health, ammunition, reload timers, and persistent vehicle wrecks (`WreckObservation`).
- Events are hints for presentation. Example: `BridgeDestroyed` triggers the explosion effect; `ShotFired` triggers muzzle flash and tracer; `TookFire` triggers target impact effect; `UnitDestroyed` triggers explosion and debris.
- Presentation events are optional hints: dropped events never alter authoritative combat outcomes. Persistent wrecks are reconstructed by clients from snapshot state even when a `UnitDestroyed` event was dropped or missed during reconnect, without replaying the explosion effect.
- Duplicate events are ignored by clients using a ring buffer of processed event IDs.
- Events have stable sequential identifiers and a server tick.
- Every event sent to a client passes the recipient knowledge filter:
  - `ShotFired`: sent to the attacker owner and to any opponent who currently observes the attacker (`State == ContactState.Current`). If the shooter is unobserved, the event is omitted entirely to prevent disclosing hidden firing coordinates.
  - `TookFire`: sent to the victim owner when hit by an unobserved shooter. Carries the victim impact position and a coarse quantized 16-sector incoming bearing, without revealing the shooter ID or exact firing coordinates.
  - `UnitDestroyed`: sent to the owner, and sent to opponents only if they currently observe the target when it is destroyed. Destroying an unobserved enemy never provides the opponent with a destruction event.
  - Bounded ring buffers per player (capacity 64 events per snapshot) with documented overflow drop behavior.
- Infantry casualties without vehicle wrecks: Units configured with `LeavesWreck: false` (such as `us_rifleman`) do not produce a persistent vehicle wreck entity upon destruction. Their `UnitDestroyed` combat event emits `WreckId = default` (0). Clients suppress vehicle destruction effects (no hull explosion, no burning hull mesh, no smoking crater residue) when an infantry unit or contact is destroyed.
- Known leaks to avoid:
  - weapon fire from a hidden unit revealing its exact position
  - artillery impact point sent before impact
  - exact enemy health
  - destruction of hidden objects
  - command rejection reasons that reveal hidden enemies

## 14. Networking

- Transport behind `ITransport`. Implementations: in-memory (single player, tests) and LiteNetLib (UDP). Steam Networking Sockets later.
- No Godot high-level multiplayer or RPC.
- Handshake compares the `MatchSetup` header (section 15.1): protocol version, content hash, map hash, rule set.
- Handshake timeout: connections that do not complete admission within the timeout window (default 5.0 s) are disconnected with `HandshakeReason.Timeout`, freeing the slot for other clients.
- Reserved bot slots reject incoming client handshakes with `HandshakeReason.ServerFull` without resetting the local bot simulation state.
- Commands, snapshots and saves use explicit message types, not serialized game classes.

### 14.1 Snapshots

- 10 Hz to start, with a sequence number and server tick.
- Snapshots contain own units, enemy contacts, known map object states, allowed objective state and observed area effects. Every field follows its registry rules and the side's knowledge.
- M1 sends sparse full snapshots: the complete allowed view each time, no deltas. A unit or contact missing from a complete snapshot is gone from the client's view. World state blocks are also complete for that side, including facts kept from earlier observations.
- Map objects use `MapObjectId`. Their static geometry stays in the map package; snapshots carry allowed mutable fields such as bridge condition and objective ownership. A missing knowledge entry does not mean the object was destroyed or restored to its initial state.
- Clients apply a full snapshot only after the complete message is received. On reconnect the same state blocks restore the allowed view without needing earlier presentation events.
- Protocol version 15: own unit records are 35 bytes (`ushort TurretYaw` (2) at offset 31, `ushort HullHeading` (2) at offset 33). Contact records are 24 bytes (`ushort TurretYaw` (2) at offset 20, `ushort HullHeading` (2) at offset 22). Both angles are quantized to 65536 steps per turn. Contacts carry the turret yaw and hull heading observed at the moment of sighting; `LastKnown` contacts freeze the last observed values. Combat event records are 40 bytes (`byte Result` (1) at offset 39: 0 None, 1 Penetrated, 2 Deflected, 3 Miss).
- Protocol version 20: bumps wire protocol to version 20 (`MatchSetup.CurrentProtocolVersion = 20`), serializing `PathRequestStatus.WaitingForClearance = 7` in snapshot unit records to observe dynamic vehicle separation states across network clients.
- Protocol version 22: bumps wire protocol to version 22 (`MatchSetup.CurrentProtocolVersion = 22`), adding persistent vehicle wrecks to snapshots. `SnapshotHeaderSize` is 50 bytes (`18 + MissionSize`, bytes 16..17 encode `ushort WreckCount`). Each wreck record is 22 bytes (`uint WreckId` (4), `byte SupportSurface` (1), `ushort Definition` (2), `float X` (4), `float Y` (4), `ushort TurretYaw` (2), `ushort HullHeading` (2), `byte Reserved` (1) for 2-byte alignment). Bounded up to `MaxWrecks = 128` wrecks per snapshot (`MaxMessageSize = 52,530` bytes).
- Protocol version 23: bumps wire protocol to version 23 (`MatchSetup.CurrentProtocolVersion = 23`), adding `MissionStatus.Draw = 4` to snapshot mission observations. Handshake rejects legacy version 22 clients with `HandshakeReason.ProtocolVersionMismatch` before snapshot delivery, preventing clients with older mission status parsers from failing on unhandled draw snapshots.
- Protocol version 24: bumps wire protocol to version 24 (`MatchSetup.CurrentProtocolVersion = 24`), adding `ContactClassification.Infantry = 6` and `WeaponPresentationKind.Rifle = 3` to snapshot streams. Handshake rejects legacy version 23 clients with `HandshakeReason.ProtocolVersionMismatch` before snapshot delivery, preventing clients with older classification or presentation decoders from failing on infantry snapshots.
- Delta compression (acknowledged baselines, dirty fields) is added only if measurements exceed the budget.
- Quantization: ground units send X, Z and support surface. Height is computed on the client (section 8.3). 10 cm precision on a 16 km map is 18 bits per axis.
- Clients render about 100 to 150 ms behind the server and interpolate.
- Later option: replicate movement as intent (path, speed, start tick) instead of positions. The snapshot format must allow adding this.

### 14.2 Reconnect

- The player gets a session token at connect. Reconnect uses it to identify the player, not the network address.
- In the reconnect handshake the server sends the last command sequence number it executed for this player.
- The client drops acknowledged commands and resends the rest. Deduplication by sequence number prevents double execution.
- Commands older than a short limit are dropped instead of resent, because the situation has changed.
- The server then sends a full snapshot of the player's allowed view and current orders.

### 14.3 Transport receive buffers and overload policy

Bounded native event polling: LiteNetLib 1.3.5 is vendored in a dedicated project `src/Engine.ThirdParty.LiteNetLib/` with a reproducible patch that restores the unread event tail when `PollEvents(maxProcessedEvents)` hits its budget. Restoring preserves the detached tail pointer in O(1) time without scanning the backlog under lock. Lifecycle transitions on Stop recycle unread events and packet buffers immediately without resurrecting callbacks. Application transport code in `src/Engine.Net/` remains fully checked under the repository warnings-as-errors and nullable rules. Unread events are preserved for subsequent polls in strict FIFO order, with zero managed heap allocations. The diagnosis, patch details and verification are recorded in [network-polling-follow-ups.md](network-polling-follow-ups.md).

- Application-owned transport receive storage is strictly bounded and preallocated. Steady-state packet reception and queue operations perform zero heap allocations in application receive storage. The configured limits bound application-owned receive queues and buffer pools; they do not bound internal LiteNetLib library buffers (such as socket receive buffers, reliable retransmission state, or internal packet pools).
- Fixed storage allocation per peer:
  - Server maintains an isolated `ReceiveBufferQueue` for each player slot (default 64 packets, 64 KB payload budget per peer).
  - Client transport maintains a dedicated `ReceiveBufferQueue` (default 128 packets, 256 KB payload budget).
  - Preallocated pools use standard buffers (1,280 bytes) and large buffers (44,592 bytes for `WireProtocol.MaxMessageSize`).
  - Total memory footprint:
    - Server per peer: 64 standard buffers (81,920 bytes) + 2 large buffers (89,184 bytes) + queue descriptors (~6 KB) = ~177 KB. For 2 players: ~354 KB.
    - Client: 128 standard buffers (163,840 bytes) + 4 large buffers (178,368 bytes) + queue descriptors (~8 KB) = ~350 KB.
- Overload behavior:
  - When either packet count limit or payload byte limit is reached, incoming packets cannot be queued.
  - Unreliable packets (such as state snapshots) are dropped. Counters `DroppedUnreliablePackets` and `DroppedUnreliableBytes` are incremented.
  - Reliable packets (such as handshakes, commands, and command results) trigger reliable overflow handling: the offending peer is disconnected to prevent protocol desynchronization, and counters `ReliableOverflowFailures` and `ReliableOverflowDisconnects` are incremented.
- Fair scheduling:
  - `LiteNetLibServerTransport.TryReceive` polls connected player queues using round-robin scheduling. A flood of traffic on one slot cannot starve reception from another player.
- Slot reuse and stale connection protection:
  - Player disconnection immediately clears the slot queue and returns all buffers to the pool.
  - Any packets delivered with an obsolete connection ID on slot reassignment are discarded before surfacing to the game simulation.
- Bounded processing loops:
  - `SimulationHost.Advance` bounds incoming transport messages to `MaxMessagesPerAdvance = 128` per call.
  - `ClientSession.Poll` bounds incoming transport messages to `MaxMessagesPerPoll = 128` per call.
  - Remaining messages stay queued in the bounded receive ring for subsequent calls, preventing frame stalling during network bursts.
- Diagnostic counters:
  - Transports expose diagnostic counters for queued packets, queued payload bytes, peak watermarks, dropped unreliable packets and bytes, and reliable overflow events.

### 14.4 Client session lifecycle and user interface

- Application entry modes:
  - Standard client launch defaults to the Start Menu (`SessionMenu`) without joining a match or running simulation ticks.
  - Command-line flags preserve direct entry without showing the start menu: `--scenario <name>`, `--connect <host:port>`, `--smoke-test`, `--map-preview`, `--los-sandbox`, `--vehicle-preview`, `--perf-microbench`, `--combat-feedback-probe`, `--combat-feedback-capture`, `--vehicle-effects-capture`, `--order-preview-capture`, and `--minimap-demo`.
- Start Menu features:
  - `Local Battle`: Launches a local single-player match on the 2000 x 2000 m (2 x 2 km) battle terrain against an in-memory simulation host.
  - `Multiplayer`: Opens the connection card with Host/IP and Port inputs (defaults to `127.0.0.1:7777`). Validates host and port bounds before initiating network handshakes. Displays real-time connection state (`Connecting`, `Connected`, `Failed`, `Timed out`).
  - `Settings`: Opens the graphical settings panel (also toggled via F10 or O).
  - `Exit`: Quits the application.
- Session lifecycle and reconnection:
  - `ClientLifecycleController` governs state transitions (`Inactive`, `Connecting`, `Connected`, `Disconnecting`, `Failed`).
  - In-match players can open the pause menu via Escape and select `Leave Battle` to disconnect cleanly, tear down match state, and return to the Start Menu without restarting the client process.
  - When a match finishes (Victory, Defeat, or Draw), the end-game summary screen displays a `Leave Battle` button that returns players to the Start Menu.
  - If a connection drops, a connection lost modal notifies the player and provides a button to return to the Start Menu.
  - Players can connect to a freshly restarted server or re-enter local matches immediately without application restart.
  - Transitioning between different scenarios (such as `prototype`, `recon-raid`, or `battle`) cleans up visual environment nodes and rebuilds map geometry, heightmaps, unit catalogs, views, fog of war, and camera bounds.
- Modal input precedence:
  - Input events process the topmost active layer first: `SettingsPanel` (layer 10) takes precedence (Escape closes settings, F10 toggles settings), followed by `PauseMenu` (layer 9) (Escape toggles pause), `SessionMenu` (layer 8) (Escape returns from subcards or modals to main menu), and finally gameplay selection and camera controls.

## 15. Saves, replays, debug logs

Three different goals with three formats:

| Goal | Format |
|---|---|
| Continue a match | Full `WorldState` plus internal state: orders, timers, RNG state, AI state. Versioned. |
| Watch a match | Recorded snapshot stream from an observer who sees everything. Versioned by protocol. |
| Reproduce a bug | Initial state, command log and periodic state hashes, same build on the same machine. Verified by tests, not assumed. |

AI state and order queues must be plain data so they can be saved. No `async` or coroutine-based AI.

### 15.1 MatchSetup

Every save, replay and command log starts with the same header:

- build version and protocol version
- content hash
- map ID and map file hash
- rule set ID and version
- match seed
- players, sides, factions and starting forces
- match settings

Loading checks the header first. A mismatch is an explicit error, never a silent load with different rules or data. The network handshake uses the same header.

Implemented now: `MatchSetup.PlayerFactions` holds one faction content ID per player, next to `PlayerTeams`. Scenarios assign `soviet` to player 1 and `us` to player 2, and fail if the catalog lacks either faction. Like teams, factions are compared when both setups carry them, but the network handshake does not send them yet. Factions are public match information: a client may use the enemy faction for presentation without learning anything a contact does not already reveal. The match seed is chosen per match by the server, exposed on `Simulation.MatchSeed`, and logged at startup; full save and replay format serialization of `MatchSeed` is reserved for when disk persistence lands.

## 16. AI

Three levels, each with its own rate:

- Operational (0.5 to 1 Hz): goals such as "take the bridge".
- Tactical (1 to 2 Hz): plans for groups such as "recon north, tanks through the west forest".
- Unit (2 to 5 Hz): targets, positions, small movements.

The AI sends normal commands and reads only its side's knowledge. Headless bot vs bot matches are used for balance and regression tests. The technique (behavior trees, utility, HTN) is decided later. Its state must be serializable whatever we pick.

## 17. Data and content

- Simulation definitions live in `content/` as JSON files, read with `System.Text.Json` source generators. Comments and trailing commas are allowed. Data: speed, armor, weapons, sensors, crew, capacity.
- Presentation definitions live in the Godot project: model, materials, sounds, icon. They link to simulation definitions by `def_id`.
- Roles and types are strings or tags from data, never engine enums.
- Factions are data: `content/coldwar/units.json` lists them under `factions` (ID and display name). The catalog rejects blank or duplicate IDs.
- Resource types (fuel, ammo) are defined in data.
- Every data file has `schema_version`.
- A test loads and validates all content.
- Data hot reload in development builds.
- Mods are data only for now. Code mods are a security question for later.

### 17.1 Historical unit data

Status: step 1 of the implementation order below is done. `content/coldwar/units.json` holds the
historical types and the `battle` scenario uses them. The prototype units (`prototype_tank`,
`recon_vehicle`, `apc`) moved to `content/prototype/units.json`: their numbers are tuned for 128 m
test maps (a tank gun reaches 60 m, a tank drives at 5 m/s) and faction models only change their look.

Scale and time:

- Distances and speeds are 1:1 (section 3: 1 world unit = 1 meter). Weapon and sensor ranges are
  the period values, not shortened for the map. Gameplay changes come from rules (section 12.3),
  not from shrinking the numbers.
- Time is real time at the fixed 20 Hz tick. A tank crossing 2 km of open ground takes about four
  minutes. A faster game speed may exist later for single player and tests only; it never changes
  the data.
- Battles need maps of at least 2 x 2 km, up to the 15 x 15 km limit of section 2. The 128 m maps
  stay as test maps with their own test unit data, loaded through `PrototypeScenario.LoadCatalog`;
  historical data loads through `ColdWarContent.LoadCatalog`. The client picks the catalog by scenario.

Vehicle types:

- Each unit type is one real vehicle of one faction: `t62`, `m60a1`, `btr70`, `m113a1`, `brdm2`, and
  later `m151a2`, `brdm2u`, `m577`, `ural375d`, `m35a2` (era about 1976 to 1982). A type replaces the
  "prototype unit plus faction model" pairs; `visuals.json` maps each type to its model directly.
- Unit data gains `name` (display name, for example "T-62") and `faction`. The existing
  `classification` field holds the role (`tank`, `apc`, `recon`, `command`, `truck`), which becomes
  the contact classification when the unit is seen. The catalog rejects a blank name or an unknown
  faction.
- Scenarios spawn the types of each player's faction. A scenario names the types it uses, so a
  missing model or a missing type fails at load, not in play.
- The client shows the type name in the selection card ("T-62 [Tank]") and on the badge of
  own units and enemy contacts ("T-62", "BTR-70") immediately upon sighting. Prototype units show
  their role ("TANK", "RECON", "CMD").

Numbers and sources:

- Every value comes from `docs/unit-sources.md`, with a numbered source. A value without a period
  source is marked as an estimate there, with the reason for its choice.
- Mobility: `speed_road`, `speed_offroad` and `reverse_speed` in m/s, plus water speed for amphibious
  types. Until the map has a road layer, units move at `speed_offroad`; a type gives `speed_offroad`
  instead of `speed`, never both. The catalog rejects a type that is faster off-road than on the road
  or reverses as fast as it drives. Foot infantry (`us_rifleman`) moves at `speed_road: 4.0` m/s and
  `speed_offroad: 3.2` m/s with 0 minimum turn radius and in-place pivoting. `turn_rate` comes with hull heading (section 9.5).
- Weapons: effective range from period sources. Hit probability by range is section 12.3, not the
  range field. Penetration at near and far ranges is a game value tuned for balance; the sourced or estimated period values sit next to it in `docs/unit-sources.md`. Tank guns fire single kinetic rounds (Soviet 115 mm 3BM-6 APFSDS, US 105 mm M392A2 APDS); APCs and scout vehicles fire heavy machine guns in 5-round bursts (Soviet 14.5 mm KPVT on BTR-70 and BRDM-2, US 12.7 mm M2HB on M113A1); M151A2 armed recon fires 7.62 mm M60 in 5-round bursts; infantry small arms fire the 5.56mm M16A1 rifle in 3-round bursts (5.56x45mm M193 ball, effective range 400 m, 3-4 mm RHA penetration, presentation kind `Rifle`).
- Armor by side: `armor_front`, `armor_side`, `armor_rear` in mm RHA equivalent from period sources (`docs/unit-sources.md`). In M1, hull and turret share values as a documented simplification.
- Turret traverse: traverse rate in degrees per second from period sources (`docs/unit-sources.md`). T-62 has 18.0 deg/s electric powered traverse (full turn in 20.0 s, source [15]), M60A1 has 22.5 deg/s hydraulic powered traverse (full turn in 16.0 s, sources [6] [19]), BPU-1 turret (BTR-70, BRDM-2) has 15.0 deg/s manual traverse estimate (source [20]), M113A1 cupola has 30.0 deg/s manual traverse estimate (source [21]), M151A2 pedestal mount has 60.0 deg/s manual traverse estimate (source [22]), prototype tank has 24.0 deg/s estimate.
- Sensors: visual sensor range per observer type, for a clear day, open ground and a moving target.
  Cover, a halted target, dust, smoke and weather reduce them later (section 10). Seen means known:
  any visible unit reveals its vehicle type at once.

Seen means known (section 7.1):

- A visible enemy shows its vehicle type at once. The separate identification stage and progress
  counter (identify range, identify duration, reset on loss) are removed.
- The contact record carries the vehicle definition index (`ushort Type`), revealing the vehicle type
  and role immediately. Protocol version is 10.
- Enemy contacts render with their vehicle type's model (1:1 scale with hostile affiliation marker)
  instead of an unknown diamond marker.

Presentation:

- The camera must zoom out far enough to see about 3 km. At that zoom a 7 m tank is a few pixels, so
  units and contacts read through role badges, and later NATO symbols (section 18).
- Effects and models are already in meters. Sound gets a delay from the speed of sound and a profile
  per weapon in a later client audio change.

Implementation order:

1. Done. Unit types, names, period numbers and the 2 km `battle` scenario (a meeting engagement: a
   ridge with two saddles hides the start areas from each other, and a village sits on one saddle).
   The client shows type names for own units, draws historical models at 1:1 scale and a 100 m grid
   on kilometer maps.
2. Done. Seen means known: contacts carry vehicle type immediately, protocol version 10, real models
   and type badges on enemy contacts without identification delay.
3. The 2 x 2 km recon raid battlefield (milestone M1) with the new data.
4. Done. First playable infantry unit (`us_rifleman`): squad of one, foot mobility through dense forest
   and across bridges, 5.56mm M16A1 rifle, animated 3D presentation, casualties without vehicle wrecks,
   and compact `infantry-playground` test scenario.

## 18. Presentation

Visual style, materials, terrain priority, lighting/weather, and VFX rules are defined in [docs/art-direction.md](art-direction.md).

- Godot reads `ClientReplica` and interpolates. It never changes the simulation.
- Animation is driven by state (velocity, turret angle), never the other way around.
- Level of detail by distance (distances are starting guesses):

| Level | Distance | Rendering |
|---|---|---|
| LOD0 | up to about 150 m | Light `Node3D` per unit with parts (hull, turret, gun), visuals and audio only |
| LOD1 | about 150 to 600 m | Simplified meshes, wheels turn in the vertex shader, no individual track links |
| LOD2 | beyond about 600 m | `MultiMesh`, one mesh per unit type |
| Strategic zoom | camera height | NATO-style symbols as instanced billboards |

- Views never run game logic. Transforms come from the `ClientReplica` interpolator.
- Static and identical objects (trees, wrecks, far units) use `MultiMesh`, split by map chunk because a MultiMesh is culled as a whole.
- Infantry: skeletons close up, vertex animation textures with MultiMesh at a distance.
- Strategic zoom is also a performance tool, not just style.
- Terrain: Terrain3D or a custom clipmap, decided in milestone 1. Pin an engine and plugin version pair that works on both platforms.

### 18.1 Camera controls

- Perspective projection camera by default (`CameraRig.DefaultPerspectiveFov = 43 deg`, tunable baseline calibrated against both proving ground and Ustye), with a `Shift+P` debug toggle to switch between `Perspective` and `Orthogonal` at runtime (and `--projection <perspective|ortho>` CLI override).
- Unified WASD and arrow key panning with normalized diagonal displacement, speed scaling proportionally to `CurrentSize / ReferenceSize`, clamped to map boundaries `[0, MapWidth]` and `[0, MapDepth]`.
- Immediate stop on key release without inertia or drift.
- Free camera orbit (`MMB` or `Alt+LMB/RMB`) within pitch bounds `[15 deg, 85 deg]` (default pitch `~55.2 deg`, no automatic zoom-pitch curve in v1 so manual orbit stays unambiguous). `Space` restores default focus, zoom size, yaw, and pitch.
- `CameraRig.EffectivePitch` is derived from the actual camera-to-focus transform after terrain clearance clamping (`GroundHeight + 6 m`), so sky background and atmospheric haze always follow the real camera sightline over hills.
- Perspective distance scales from `CurrentSize / (2 * tan(fov / 2))` with dynamic `Near` (`0.25..8.0 m`) and pitch-scaled `Far` planes; Orthogonal mode keeps the camera backed off behind the full visible view.
- Ground-click picking guards against near-horizon rays (`dir.Y > -0.035`) and excessive click ray distances at low pitch angles so grazing clicks near the horizon do not issue accidental multi-kilometer orders.
- Role badges and tactical unit icons render at fixed screen-space pixel sizes via `Camera3D.UnprojectPosition` (culled behind the camera).
- Panning and zooming remain active while issuing move/attack orders and selecting units.

Selection and control groups (client presentation only):

- Click selection on release: releasing the left mouse button without dragging selects a hit role badge, or the nearest own unit or enemy contact within 24 px of its projected center. Shift adds to the selection; clicking empty ground without Shift clears the selection.
- Box selection: dragging the left mouse button more than 6 px draws a translucent rectangle and selects all own units whose projected centers (Root + 1 m up, in front of the camera) lie inside the rectangle on release. Shift adds to the current selection; without Shift it replaces it. Contacts are never box selected, and box selection clears contact selection.
- Same-type selection: double-clicking an own unit selects all on-screen own units with the same `UnitId` (Shift adds). Double-clicking a contact or empty ground behaves like a normal click.
- Control groups: `Ctrl+1..9` or `Cmd+1..9` on every platform stores the current own selection in group 1..9, `Shift+1..9` adds to the group, and `1..9` recalls it. Pressing the same group number again within 0.35 s centers the camera on the group's average position (`CameraRig.CenterOn`) without changing zoom. Disappearing units are removed from all groups in `UnitViewSet.Sync`.
- Selection display: each unit's role badge shows its lowest control group number, and the selection card and status line show the selected count and `"Group N"` when the selection matches a group.

Planned controls (client only unless a section is named):

- Right drag sets the final facing of a move, with an arrow preview (sections 9.5, 12.2).
- A modifier with right click orders a reverse move (section 12.2).
- Shift with right click appends a waypoint, with markers along the queued route (section 12.2).

### 18.2 Display settings and frame pacing

- Anti-aliasing defaults to `Auto` (`2x` MSAA at or below ~3.7M internal 3D pixels, screen-space `FXAA` fallback above ~3.7M), with explicit `Off`, `FXAA`, `2x`, and `4x` overrides.
- Ambient occlusion (SSAO) defaults to `Auto` (enabled on `< 4.0M` output windows when profile SSAO is enabled and quality is above `Low`; disabled automatically on `>= 4.0M` WQXGA/Retina/UWQHD/HiDPI output buffers, including `2560x1600`), with explicit `Off` and `On` overrides.
- Terrain, road, foliage, and matte structure surfaces default to `diffuse_lambert` without specular highlights.
- 3D Render Scale defaults to `100%` (`Native100`), with optional `Auto` pixel-budget scaling (`clamp(sqrt(3,686,400 / windowPixels), 0.35, 1.0)`), `85%`, `75%`, and `50%` modes (`Bilinear` scaling for large/HiDPI output buffers `>= 4.0M` output pixels or `1.0` scale, `FSR` for smaller `< 1.0` outputs); 2D HUD, minimap, and role badges stay at native resolution.
- VSync toggle (On/Off) and Max FPS cap (0 = Unlimited, 30, 60, 120, 144, 165, 240 FPS).
- Display settings persisted to `user://display_settings.cfg`.
- Command line overrides: `--vsync <on|off>`, `--max-fps <fps>`, `--render-scale <auto|100|85|75|50>`, `--msaa <auto|off|fxaa|2x|4x>` (aliases `--anti-aliasing`, `--aa`), `--ssao <auto|off|on|half|full>`, `--fullscreen`, `--benchmark-frames <N>`, `--benchmark-seconds <S>`.
- In-game settings overlay panel (F10 / O / HUD button), with Escape key closing the panel first before clearing unit selections.
- Unfocused window throttling to 30 FPS, restoring saved settings when window focus returns.
- Clamped delta (max 0.1 s) on window focus return and long frame hitches to prevent camera teleportation.
- Simulation invariance: simulation runs at fixed 20 Hz, snapshots at 10 Hz; rendering at 30, 60, 120, 144 FPS only interpolates client replicas (`ClientReplica.SamplePosition`), with `LastKnown` contact markers strictly motionless.
- Zero steady-state heap allocations during active camera model updates and frame pacing metric collection (`FramePacingMetrics` preallocates percentile arrays up front and maintains exact streaming summary/histogram counters without resizing on overflow).

### 18.3 Prototype vehicle presentation

- Own tanks and reconnaissance vehicles load original GLB assets through the client-only
  `Assets/Vehicles/visuals.json` mapping, keyed by content unit ID rather than numeric catalog order.
- Imported scenes are cached and instantiated per unit. Static parts are combined by material
  within each functional pivot. The tank has 14 mesh surfaces and the recon vehicle has 10.
- Presentation takes hull facing from the replicated hull heading (section 9.5) and the turret
  from the replicated turret yaw. This does not change server movement or combat.
- Selection, health bars, event recoil and view cleanup remain independent of imported meshes.
- Enemy contacts retain their existing knowledge-filtered markers. Unknown enemy types are
  never resolved through the own-unit visual mapping.
- The client launchers import Godot assets before running. Export presets include the visual mapping.
- Gun pitch, dedicated barrel recoil and destruction models remain future work. Faction tanks
  turn their wheels and run their tracks (section 18.7); the prototype assets stay static.
  These assets are a first playable visual prototype, not a validated large-battle rendering budget.

### 18.4 Unit, contact, and combat readability

- Visual contact classification and identity presentation ("seen means known"):
  - A visible enemy contact (`ContactState.Current`) is drawn directly with the 3D model of its vehicle type, or its classification fallback model if the type is outside the visual catalog.
  - To prevent sharing or mutating shared material instances, enemy vehicle models are distinguished with hostile affiliation ground markers (`HostileAffiliationMarker`) and distinct badge themes.
  - Lost contacts (`ContactState.LastKnown`) immediately hide live 3D models and display stationary uncertainty ghost markers at frozen coordinates with observation age, showing the ghost base and the last seen type on the badge.
  - State transitions strictly clear stale models: transitioning to `LastKnown` hides the vehicle model and shows the ghost base; re-establishing line of sight restores the 3D model for the visible vehicle type.
- Screen-space role badges:
  - Role and vehicle name indicators (for example "T-62", "BTR-70", or prototype roles "TANK", "RECON", "CMD") anchored in screen space above units and contacts.
  - Text and badge shapes distinguish units without relying solely on color tinting.
  - Dynamic culling hides badges that are behind the camera, off-screen, or occluded by main UI panels (`_topHud`, `_bottomHud`, `_selectionCard`, `_settingsPanel`, `_missionPanel`).
  - Opacity scales smoothly with camera zoom to prevent popping.
  - Direct interaction: left-clicking a visible badge selects the unit or contact; right-clicking an enemy badge issues an attack order.
- Tactical selection card and order feedback:
  - Persistent bottom-left `SelectionCard` details current selection:
    - Single friendly unit: HP bar with percentage, weapon readiness distinguishing unarmed scouts (`Armament: Unarmed`) from tanks with depleted ammo (`0 / 10 (Depleted)`), reload timer in seconds (`0.8s`), and server attack execution status (`Aiming`, `OutOfRange`, `Obstructed`, `NoAmmo`, `TargetLost`, `None`).
    - Multiple friendly units: composition breakdown (`2 Tanks, 1 Recon`) without aggregated weapon readiness.
    - Enemy contact: ContactId, observation state (`Current` vs `Last Known`), classification, and age in seconds without leaking health or ammunition.
  - Independent `OrderNotification` displays queued or rejected orders for 3.0 seconds, independent of selection card updates.
- Cached presentation state minimizes heap allocations during badge updates, refreshing label strings and styles only when contact state, role, or integer seconds elapsed change.

### 18.5 Weapon and impact feedback

- Event presentation semantics and information privacy:
  - `ShotFired`: Presentation effect attached to firing unit only when observed by client. Queries shooter view for muzzle transform (`TryGetMuzzleTransform`); if present, spawns directional muzzle flash and expanding smoke puff aligned with weapon bore, and triggers local barrel recoil. If shooter is not in client view, effect begins from server-provided event origin without revealing hidden unit node.
  - `TookFire`: Target hit feedback only (impact flash, spark burst, rising dust puff, metallic strike sound). Does not display synthetic muzzle flash or trace line from unseen firer, preserving shooter location secrecy.
  - `UnitDestroyed`: Triggers distinct destruction explosion, temporary ground scorch residue, and destruction rumble. Cancels any pending in-flight cosmetic impacts within 3.0 m to avoid double-hitting dead vehicles. Live views are removed authoritatively via snapshots and never recreated or revived by visual effects.
- Visual feedback components:
  - Barrel recoil: Dedicated `BarrelRecoil` node translates along local +Z axis into turret mantlet (-0.35 m max displacement) and smoothly interpolates back to bind pose over ~0.10 s at 3.5 m/s. Fallback models displace `Model` node only. The `Root` node remains completely stationary, ensuring health bars, role badges, and selection rings never jolt.
  - Directional muzzle flash: Unshaded bright yellow sphere scaled along firing vector (0.08 s lifetime, shrinks to zero).
  - Muzzle smoke puff: Semi-transparent expanding smoke (0.40 s lifetime, drifts upward at 0.7 m/s, scales from 0.55 m to 1.7 m, fades alpha).
  - Moving shell streak: Timed transient tracer mesh traveling along flight path at 160 m/s with compact 3.2 m streak length and bounded duration [0.08 s, 0.22 s]. Avoids full-length static laser lines across the map.
  - Impact flash and sparks: Unshaded orange flash (0.16 s lifetime) and spark burst (0.20 s lifetime, 2.0 m/s upward velocity, 0.70 m radius).
  - Impact dust and smoke: Expanding dust cloud (0.40 s lifetime, rises at 1.2 m/s, expands to 2.2 m).
  - Destruction fireball: Large unshaded orange explosion sphere (0.60 s lifetime, rises at 0.9 m/s, scales up to 3.6 m radius).
  - Ground scorch residue: Dark circular scorch disk (`CylinderMesh`, radius 1.9 m, height 0.02 m) clamped to terrain surface +0.03 m. Persists for 15.0 s, smoothly fading out over its final 4.0 s.
- Dedicated object pooling and memory budget:
  - Fixed pre-allocated pools: 16 Tracers, 16 Muzzle Flashes, 24 Smoke Puffs, 16 Sparks, 16 Impacts, 8 Explosions, 16 Ground Residues, 16 Pending Impacts, 6 Audio Players.
  - Over-budget handling: Oldest active instance is reclaimed gracefully without visual pops or log errors.
  - Zero heap allocations: All pool elements use pre-allocated node arrays and value-type struct slots (`TimedMesh`, `TimedTracer`, `PendingImpact`, `ActiveVoice`). The warmed update loop produces strictly 0 bytes of managed heap allocations.
- Spatial audio and voice stealing:
  - `AudioListener3D` is positioned at the camera ground focus point (`CameraRig.Focus`), completely eliminating volume loss from RTS camera altitude offset (~140 m) while maintaining horizontal stereo panning.
  - Priority-based voice stealing: `Explosion (3) > Cannon (2) > TookFire (1)`. When all 6 audio channels are occupied, incoming requests can only preempt active voices of strictly lower priority; equal or lower priority requests are dropped cleanly without disrupting playing voices.
  - Procedural sound synthesis: `CannonSound` builds the cannon report from filtered noise: a blast wave, a short crack, a boom that sweeps from bright to dull, a short low thump, two quiet dull echoes and a rolling rumble over 3 s. Ground impact thuds are likewise built from swept filtered noise with punch, thud and debris layers, no tonal sine oscillators, and over 99% of energy above 60 Hz so small speakers can play them. There are no sine beeps, and most energy sits above 60 Hz so small speakers can play it. Three seeds give three variants, picked at random per shot. Metallic impact snap and explosion rumble are synthesized in `CombatEffects`. All sounds get random pitch variation (+-4%), and Godot's default distance filter on `AudioStreamPlayer3D` makes far shots duller.
- Frame pacing and stall resilience:
  - Frame delta clamping and elapsed overshoot compensation prevent stuck effects or visual artifacts after large frame stalls or backgrounding. If overshoot exceeds effect lifetime during stalls, mesh instances are discarded immediately without spawning.

### 18.6 T-62 asset study

The T-62 preview explores restrained stylized realism with physical meter-scale
proportions, rounded cast-turret profiles, hard armor plate edges and matte materials.
There is no deliberate pixelation. Map palette and atmosphere can vary independently;
vehicle scale, presentation pivots and readable shot feedback remain consistent.

The asset is generated from original source with three explicit LODs. Shared material
palettes and linear per-part vertex tints keep material/surface counts bounded.
sRGB authoring colors are converted to glTF linear factors, with an import script
enabling vertex-color multiplication, seeded triplanar paint variation and roughness.
Broad height-dependent dust is baked into the linear vertex colors.
The generated manifest records actual counts and close/RTS/distant roles.
The current models share a broad cast-turret roof, more upright cheeks, rolled front
mudguards and lower fender stowage. Close detail adds pressed wheel depressions,
towing loops, turret rails, individual track shoes and procedural surface relief.
The RTS material omits that normal texture, and its mesh removes those small fittings.
The model includes dished wheels, a toothed rear sprocket, tangent track runs,
exposed fender fuel cells and removable rear drums behind the armor. External layout is checked against operator-manual
views and museum photographs; local dimensions and curvature remain approximations.
Automatic import LOD generation is disabled for this three-LOD authored asset.
The concept image is an art reference; its printed polygon count is not an asset measurement.

The isolated preview uses fitted orthographic cameras, gameplay camera sizes 38/75/160,
optional scale/grid/comparison views, articulation and shot feedback. Normal mission
visual mappings and authoritative simulation data are unchanged. These asset studies
still require large-battle render validation before setting production GPU budgets.

### 18.7 Faction vehicle presentation

- Own tanks use the faction of their player from `MatchSetup`: player 1 (Soviet) gets the T-62,
  player 2 (US) the M60A1. `visuals.json` holds per-faction overrides of a unit's scene, LODs and
  track gauge. A match without factions, or an unknown faction, keeps the base prototype scene.
- Identified enemy tank contacts use the RTS model of the single hostile faction from the setup
  (`contact_tank` in `visuals.json`). The contact classification decides whether a model is shown at
  all, as before; with mixed hostile factions the generic model is used.
- Both tanks come from `tools/model-authoring` (`build_t62_alt.py`, `build_m60.py`, shared
  `vehicle_kit.py`). Proportions were checked by overlaying orthographic renders on published 1:35
  and dimensioned drawings. Vertex colors carry baked ambient occlusion and a dirt mask; markings are
  textured decals projected onto the armor.
- `Assets/Vehicles/Shared/vehicle_import.gd` puts the shared `vehicle_weathering.gdshader` on these
  assets at import: procedural mottling, dirt, streaks, sun fade and, for the M60, MERDC Winter Verdant
  camouflage, all without UVs. Import compression, automatic LODs and shadow meshes are disabled for
  them because running gear meshes carry motion data in UV and UV2.
- Each unit view holds the three authored LODs and switches by screen-equivalent camera scale: in `Perspective`, each unit evaluates `2 * distToCamera * tan(fov / 2)` (matching `CurrentSize` at the focus while giving closer foreground units higher detail and far horizon units coarser LODs); in `Orthogonal`, it uses `camera.Size`. Thresholds are LOD0 below 45, LOD1 below 95, LOD2 beyond. Turret aim and barrel recoil are applied to every LOD.
- Track motion is presentation only. The view accumulates travel per side from interpolated
  displacement, with a turn differential from the change in replicated heading, clamped so heading snaps
  do not spin the tracks. The travel goes to the shader as a per-instance parameter. Wheels rotate
  about their axles; LOD0 track links move along the run and repeat seamlessly after one pattern cycle.
  No nodes or draw calls are added for this.
- LOD0 is about 24k triangles per tank and is visible at the close RTS zoom. A large-battle render
  budget has not been measured yet.
- The `apc` unit is an armored personnel carrier. Soviet APCs use the BTR-70 from `build_btr70.py`,
  with three LODs (LOD0 about 11.5k triangles). Its bow, roof and turret were checked against the
  V. Brovkin 1:35 drawing in side, front and top views. US APCs keep a placeholder until the M113A1
  exists. Identified enemy APC contacts use `contact_apc` in the same way as tanks.
- The APC carries no weapon yet; its 14.5 mm KPVT comes with machine guns in M2. Troop capacity
  comes with infantry and containers (section 11.2). Its speed and sensor values use the same
  prototype scale as the other units.
- The Soviet `brdm2` type uses the BRDM-2 model from `build_brdm2.py` (three LODs, checked against a
  dimensioned drawing). Identified Soviet recon contacts use its LOD1 through `contact_recon`. The
  prototype `recon_vehicle` on the test maps keeps the prototype model.
- Wheels use the same motion data as track wheels: they turn with the travel of their side, and the
  wrap period is a whole number of wheel turns.

### 18.8 Vehicle effects

- All vehicle effects are presentation only. They read the same events and interpolated positions
  as the rest of the view and never feed back into the simulation.
- Particles are `GpuParticles3D` emitters built in code (`ParticleEffects`): one procedural soft
  round sprite, a color ramp and a size curve per effect, unshaded billboards that keep the
  per-particle scale, soft edges against the ground, world-space emission and no shadows.
- Muzzle blast dust: a `ShotFired` event raises a low fan of brown dust in front of the muzzle,
  starting on the ground just behind it. Strength falls with muzzle height above the terrain and the dust
  is skipped above 3.5 m. It starts at the same event origin as the muzzle flash, so it shows nothing
  the flash does not already show.
- Barrel smoke: gray gun gas drifts up from the muzzle for about 1.5 s after each shot.
- Both shot effects use fixed pools of 6 emitters each in `CombatEffects`; the oldest is restarted
  when all are busy. `Clear` stops them. Shot events older than 0.2 s skip them; younger events
  fast-forward the particles by their age, like the muzzle flash.
- All emitters share one draw pass (quad and material), and the shot effects share their process
  materials. Movement dust only has its own emission box per vehicle type.
- Hull rock: barrel recoil also starts a damped spring (1.8 Hz, damping ratio 0.28) that tilts the
  model about the axis across the shot direction, so a shot over the front lifts the nose. The spring
  runs in fixed 1/120 s substeps with a frame cap and settles back to the pure heading pose. `Root`
  stays still, as with barrel recoil.
- Movement dust: tracked vehicle models get one continuous emitter per side, sized from the bounds of
  that side's running gear in LOD0. The emission rate follows the smoothed ground speed (full at
  6 m/s), stops when the vehicle halts and is off at LOD2. A step longer than 2 m between two
  position updates is a correction, not driving, and raises no dust.
- `--vehicle-effects-capture <directory>` drives one tank, fires it and saves frames of the dust,
  shot, blast and smoke for visual review.
- Open rules questions, not implemented: whether a shot briefly reveals the shooter, and whether
  muzzle dust briefly blinds the shooter on dry ground. Both need a TDD rules change first.

### 18.9 Fog of war and relief

- Terrain relief shading in `TerrainView` scales height tinting to the map height range (`MinHeight` to `MaxHeight`) rather than a fixed ceiling, keeping height variations discernible across maps of all sizes.
- Hillshade lighting from terrain normals uses conventional cartographic northwest light (azimuth 315 deg, altitude 45 deg, direction `(-0.5, 0.70710678, -0.5)`). Normal dot lighting scales with increased slope contrast, rendered unshaded so scene lights do not wash out subtle relief.
- Fog of war on the map (`FogOfWarView`) visualizes terrain currently observed by friendly units. It operates strictly on client-known state: own units from `ClientReplica`, perception limits (`sensor_range`, `eye_height`) from the unit catalog, the terrain heightmap, and scenario static geometry. It never inspects server simulation state or hidden enemy truth.
- A 2D visibility grid covers the terrain: 20 m cells on kilometer maps and 4 m cells on small test maps. Visibility is evaluated using a per-cell viewshed (XDraw) that visits every cell in range exactly once in square rings outward from the observer. Each cell interpolates its horizon from closer neighbor cells, and ground points not below that horizon are seen. Structures raise the horizon of cells they cover to their top.
- Recomputation runs at approximately 4 Hz (every 0.25 s). Units are swept within a frame time budget of 0.85 ms and the sweep continues in the next frame, so per-frame CPU time stays under 2 ms.
- Each own unit keeps the cells it saw at its last sweep, and the grid counts how many units see each cell. A unit that moved less than 2 m keeps its viewshed and is not swept again; a moved unit removes its old cells and adds the new ones; a unit that left the replica removes its cells. A force that holds its ground costs almost nothing per cycle, and only movers are swept.
- When publishing visibility, the fog texture is blurred by one cell into a preallocated R8 image and texture, ensuring zero managed heap allocations in steady state while providing smooth, soft boundaries at any camera distance.
- Vehicles, contacts, ghost markers, role badges, projectile tracers, and combat effects remain fully visible regardless of map fog.
- The overlay can be toggled in game using F9 or V for comparative inspection and debugging.

### 18.10 Local tank battle observer experiment

The separate `TankBattleDemo.tscn` scene runs 100 T-62 against 100 M60A1 on an open 3.2 x 3.2 km map.
The Game.Rules.Ops scenario owns spawning, bot decisions and elimination/time-limit termination.
Godot owns presentation and a local composition root with two normal ClientSessions and one
SimulationHost. The two private side views are shown together only in this local observer scene;
network player knowledge and wire messages are unchanged. Each bot consults only its own
PlayerKnowledge and submits ordinary movement commands. Auto-fire uses the existing combat rules.
A fixed seed and deterministic initial reload offsets provide a reproducible opening. Restart uses
the same seed. Pause freezes simulation and effects while leaving the camera active. Cosmetic
lighting presets do not introduce night detection rules. The observer shares fractional wheel/pinch
handling with the normal client. Middle drag, Alt+mouse or Q/E rotates the view; T/G changes pitch within
8 to 85 degrees. Right/down mouse motion increases yaw/pitch. V toggles perspective for
cinematic horizon views and the orthographic RTS view. Perspective camera height is clamped
above the visual terrain. Health bars face the camera, preserving their left fill anchor. Panning follows the rotated screen axes. Zoom size is limited to 35 to 3200 m.
A visual terrain apron continues beyond the playable boundary and fades into atmospheric haze;
it supplies neither navigation nor spotting cover. The normal client's initial fixed view is preserved.
Two staggered rows of 50 tanks per side start 2.5 km apart, outside catalog sensor range.
Bots advance each formation slot up to 900 m toward the center. They interrupt movement with a
normal move-to-current-position command when a Current contact is within their weapon range,
penetrable according to the existing observed-contact armor check, and has clear LOS from the
muzzle to a known target observation point. These checks use only PlayerKnowledge, catalog data
and static geometry. Normal auto-fire retains target selection, aiming, reload and damage rules.
Tanks hold through reloads, without repeating accepted halt commands. After one second without
a usable target, they resume their original formation destination. The planned front-row destinations
are 700 m apart, but engagement can halt units earlier. The existing rules prevent fire on the move.
The 3.2 km extent stays below the current 8192-portal hierarchical navigation limit;
a 4 km map exceeds it with the default 50 m sectors. This is a scripted formation experiment, without dynamic
formation management or coordinated target assignment.
Two existing FogOfWarView instances consume only each side's own replica, catalog and static
geometry at 40 m resolution. The ground shader shows amber/cyan viewshed boundaries and dims
unseen ground. F cycles combined, Soviet, US and off. This is an approximate ground viewshed;
unit detection still comes from authoritative contacts. All vehicle models remain visible to this
local observer regardless of the selected ground layer. Lighting haze is separate from visibility.
The renderer reserves 262144 sixteen-byte global shader slots (4 MiB). Each instance using
instance uniforms reserves 16 slots, giving an upper bound of 16384 instances before other
consumers. The real-renderer regression loads all vehicle LODs and three deferred restarts:
200 tanks retain 4400 motion mesh instances and peak at 8800 during restart overlap. It requires
25 percent slot headroom and fails on engine errors. Headless smoke does not replace this check.
The separate `tests/vehicle-rendering-smoke.sh` opens an actual rendering window.
The demo does not implement dynamic
avoidance, a network spectator protocol, unlimited ammunition, artillery or aircraft.

### 18.11 Move order preview, cursor overlay, and destination marker

- Move order cursor overlay (`OrderCursorOverlay`):
  - CanvasItem overlay rendering responsive 2D vector reticles aligned with mouse position during terrain hover:
    - Valid: green reticle with center pip.
    - Blocked: red reticle with diagonal slash and dark HUD tooltip detailing rejection reason ("Water blocks this unit.", "Dense forest blocks this unit.", "Building blocks this position.", "Not enough clearance.", "Outside map bounds.").
    - Adjusted: amber reticle with target dot indicating snapped destination.
    - Mixed: split green and red reticle with dark tooltip ("Destination suitable for X of Y units.").
  - Input occlusion: cursor preview and tooltip suppress completely when mouse coordinates intersect interactive UI panels (`InputOccludingPanels`: `TopHud`, `SelectionCard`, `SettingsPanel`, `MissionPanel`, `BottomHud`).
  - Zero heap allocations: reticle geometry, tooltip layout, and cached text buffers avoid managed allocations during hover.
- 3D destination marker (`OrderDestinationView`):
  - Spatial ground marker rendered at the target location with concentric animated indicator rings:
    - Concentric pulses indicate lifecycle status: `Sent` (amber), `Processing` (cyan), `PathFound` (green pulse), `Failed` (red, with quick decay), and `Partial` (orange).
    - Ghost preview ring: renders an amber preview circle at the snapped position when destination adjustment is suggested.
    - Auto-dismiss: smoothly fades out upon path resolution or timeout.

### 18.12 Tactical minimap

- Tactical minimap presentation (`TacticalMinimap`):
  - 240 x 240 px interactive HUD control anchored at the bottom-right corner of the screen.
  - Visual styling derived from Cold War era military topographic staff maps:
    - Land: muted olive-gray palette.
    - Water: cool gray-blue tint for rivers and lakes.
    - Contours: subtle elevation isolines rendered across varying relief.
    - Urban features: dark rectangular settlement blocks.
    - Infrastructure: light main roads with dark casings and reinforced river crossings / bridge spans.
    - Outer presentation: dark military bezel, subtle margin grid ticks, and letterbox / pillarbox margins preserving the world map aspect ratio.
  - Background rasterization:
    - Pre-rendered into an `ImageTexture` at map load time (`GenerateBackground`) from scenario geometry (`ScenarioGeometry`, `HeightMap`, `TerrainObstacles`, `Bridges`, and Ustye civil plan data).
    - Preserves aspect ratio with letterbox/pillarbox fields when maps are non-square.
  - Coordinate transformations and viewport:
    - Bidirectional world-to-minimap and minimap-to-world mapping with boundary clamping and epsilon edge tolerance.
    - The finite camera frustum intersects the plane at the camera focus height and is clipped against map bounds using Sutherland-Hodgman convex polygon clipping (`ClipConvexPolygonToRect`).
    - Left-click or left-drag navigation centers the camera view (`CenterOn`), preserving pitch, yaw, zoom distance, and current unit selections.
    - Clicks on letterbox/pillarbox margins do not reposition the camera.
    - Occlusion: the minimap absorbs mouse input to prevent accidental terrain move orders or selection clearing underneath.
  - Tactical scouting markers and contact lifecycle:
    - Friendly units: filled circular dots with selection highlight rings for selected units.
    - Hostile contacts: distinguished purely by geometric shape:
      - `Current` (actively spotted): solid filled diamond.
      - `LastKnown` (memory ghost): hollow square.
    - Interactive contact tooltips: hovering over `LastKnown` contacts displays an age readout ("LAST SEEN: X.Xs AGO") matching tactical HUD conventions.
    - Contact transitions: when an enemy breaks line-of-sight and reappears in a new position, both markers remain visible until correlation or observation updates occur, with tooltips and counts updating synchronously.
  - Performance and allocations:
    - The headless regression measures managed allocations for marker updates, contact hover and coordinate math with 100 markers over 100 frames. Contact age labels are cached at map load.

### 18.13 Persistent vehicle wrecks and smoldering smoke

- Motionless vehicle wrecks on the battlefield:
  - When destroyed, vehicles play the existing explosion visual and audio effects, leaving behind a motionless wreck with a recognizable silhouette.
  - Distinct models for T-62 and M60A1 are reused from existing vehicle catalog assets across LOD0, LOD1, and LOD2.
  - A charred dark matte material is recursively applied to hull and turret meshes, oriented in their final destroyed poses (`HullHeading` and `TurretYaw`).
  - Wrecks have no health bars, role badges, selection rings, or order acceptance.
  - On bridges, wrecks remain supported at bridge deck elevation matching their authoritative `SupportSurface`.
  - Client presentation lifecycle is managed through `WreckViewSet` and `WreckView`, synchronizing against `ClientReplica.Wrecks`.
  - Reconstructed from snapshot state on reconnect or when presentation destruction events are lost, without replaying destruction explosions.
  - Scenario reset clears all visual wreck instances.
- Wreck fire and smoldering smoke effects:
  - Following the initial destruction explosion, an observed destroyed vehicle burns briefly (`FireDuration = 8.0s`), transitions into smoldering drifting light gray smoke (`SmokeDuration = 45.0s`), and gradually cools completely, leaving the charred hull on the field.
  - The vehicle silhouette and adjacent combat units remain clearly recognizable and readable from standard RTS camera perspectives.
  - Smoke and flame particles (`CreateWreckFire`, `CreateWreckSmoke`) attach directly to the vehicle hull (including elevated bridge decks matching `SupportSurface`).
  - Destruction event binding: `UnitDestroyed` events carry authoritative `WreckId` (`ShooterUnitId` slot in wire protocol), binding effects directly to the matching wreck view without leaking internal enemy `EntityId`s. Wrecks at identical 2D coordinates on different vertical elevations (bridge deck vs ground) resolve unambiguously.
  - Scene-wide unified emitter limit: active emitters are capped globally across all sets in the scene at `MaxActiveEmitters = 16`, counting active fire and smoke emitters together (burning wrecks consume 2 emitter slots, smoldering wrecks consume 1 slot).
  - Multi-view deduplication: when a wreck is observed by multiple factions (e.g. Soviet and US in `TankBattleDemo`), effects are instantiated on only one view per `WreckId`, eliminating duplicate particles and double emitter consumption.
  - Zoom hysteresis: all smoke emitters suppress when camera size exceeds 105 m (LOD2 threshold 95 m + 10 m margin) and re-enable only when zooming in below 85 m, preventing rapid toggling during camera maneuvers.
  - Distance hysteresis: currently active smoking wrecks receive a 15 m virtual distance advantage when sorting nearest candidates, eliminating emitter thrashing and flickering between equidistant wrecks.
  - Timing and fog of war: effect age is tied directly to the authoritative server tick of observed destruction (`ServerTick`). Panning the camera away and returning resumes smoke at its exact current age or displays a cold hull if over 45 s have elapsed. Duplicate snapshots or events never restart fire or smoke. Wrecks destroyed unobserved in the fog of war or restored after reconnect appear cold and charred without triggering explosions, fire, or smoke. Hidden wrecks never reveal their positions through smoke, illumination, or audio.

### 18.14 Playable infantry presentation

- Animated 3D presentation:
  - First playable infantry unit uses the low-poly animated asset `res://Assets/Infantry/US/us_rifleman.glb`.
  - Driven by the unit view and contact view via the model's `AnimationPlayer`, switching clips based on movement and combat state: `Idle`, `Run` (any movement speed >= 0.15 m/s, scaled to speed with a combat-run cadence; falls back to `Walk` only if a rig lacks `Run`), and `AimStanding` (while aiming or holding an engaged target bearing).
  - Model rotations align the soldier's body heading with the movement direction while moving, or with the target azimuth when firing or aiming (`AimStanding`).
  - Vehicle suspension rocking, track travel, and hull recoil are suppressed on infantry views.
- RTS readability and scaling:
  - Compact circular selection ring (radius scaled to 0.65 inner, 0.85 outer) matching human scale.
  - Scaled overhead health bar positioned at soldier height (1.6 m) facing the camera basis.
  - Role badge: labeled "INF" (NATO standard infantry role symbol).
  - Selection card: displays unit name "Infantry" and weapon "5.56mm M16A1 Rifle".
  - Tactical minimap: renders infantry units with the "Infantry" classification label.
- Small arms effects and audio:
  - Scaled muzzle flash: 0.08 m radius mesh (compared to 0.50 m for tank cannon and 0.22 m for heavy machine gun), thin tracer mesh, and procedural small arms rifle sound (`CreateRifleStream`).
  - Suppression of blast dust and barrel smoke on small arms fire.
  - Ricochet effects when 5.56mm rounds impact armor without penetration.
- Casualties without vehicle destruction effects:
  - Defeated infantry units (`LeavesWreck = false`) emit a `UnitDestroyed` combat event with zero wreck ID.
  - Vehicle destruction explosion, crater residue, and burning hull are suppressed on infantry casualties.
- Performance and allocations:
  - Zero managed heap allocations during steady-state animation advance and presentation effect updates.
  - Client scale benchmarks for 20 and 100 active riflemen verify sub-millisecond frame overhead (< 0.25 ms for 100 active models).

### 18.15 Lighting and atmosphere profiles

- Presentation profile schema (`content/environments/<id>.json`):
  - Strict data-driven specification for visual atmosphere loaded client-side via `EnvironmentProfile`:
    - `sun`: directional light pitch, yaw, hex color, energy multiplier, shadow distance, shadow pancake size, and shadow bias.
    - `sky`: procedural sky top, horizon, ground bottom, ground horizon colors, sun disc angle, and energy multiplier.
    - `ambient`: ambient source (`Sky`, `Color`, `Disabled`), hex color, and energy multiplier.
    - `tonemap`: tonemapper mode (`Linear`, `Reinhardt`, `Filmic`, `Aces`), exposure, and white point.
    - `haze`: volumetric depth and height fog, base density, zoom-scaled density range (`close_zoom_density` to `wide_zoom_density`), aerial perspective factor, elevation height and density, depth begin and end.
    - `ssao`: screen-space ambient occlusion toggle, radius, intensity, power curve, and detail level.
    - `glow`: glow toggle, intensity, and bloom threshold.
    - `material_tints`: harmonized albedo tints for terrain, conifer forest, deciduous forest, shallow water, deep water, asphalt roads, gravel roads, and dirt roads.
  - Strict validation: missing fields or out-of-range numerical parameters throw `EnvironmentProfileValidationException` naming the exact violating property.
  - Two primary profiles prove reuse across battlefields: `overcast` (default look: overcast autumn day in Hesse, circa 1980) and `clear_afternoon`.
- Presentation-only guarantee:
  - Visual profiles are purely presentation-level and isolated in `Game.Godot`.
  - Excluded from `MapHash`, `ContentHash`, simulation tick logic, server authority, and network wire protocol.
- Zoom-dependent haze scaling:
  - Camera zoom modulates depth fog density linearly between close inspection zoom and wide battlefield zoom (camera size 40 m to 5500 m).
  - Preserves aerial perspective and contrast up close without washing out tactical readability at wide zoom.
  - Implemented in `EnvironmentView.UpdateHazeForCamera` with zero managed heap allocations per frame.
- Tactical overlay isolation:
  - Tactical HUD elements, selection rings, range circles, destination ghosts, and role badges configure `DisableFog = true` on their unshaded spatial materials, keeping markers crisp and legible through dense fog.
- Graphics quality presets:
  - `Low`: disables SSAO and contact shadows, tightens shadow range, sets minimal fog overhead. Frame time costs no more than main baseline.
  - `Medium`: balanced shadow resolution and distance, activates depth fog.
  - `High`: full procedural sky, dynamic haze scaling, screen-space ambient occlusion, and extended shadow range. Frame budget adds <= 2.0 ms p95 frame time over baseline at play zoom.
- Data-driven shadow zoom tiers (`content/render/render_budget.json`, validated by `RenderBudget`):
  - `Close` (`< 55 m`), `Play` (`55..185 m`), and `Wide` (`>= 185 m`) tiers with `+-5 m` hysteresis control directional light shadow splits, range, smooth `0.3 s` fade on entering/leaving `Wide`, and `IMapShadowLayers` toggles (flat water/road/courtyard layers always `CastShadow = Off`; vegetation shadows on `Close` only; terrain shadows off on `Wide`).
- Interactive switching and inspection:
  - Configurable via CLI flags `--environment <id>`, `--quality <low|medium|high>`, `--render-scale <auto|100|85|75|50>`, `--msaa <auto|off|2x|4x>`, and runtime settings panel UI (`SettingsPanel`).
  - Automated view capture `--capture-views <dir>` renders and saves 6 standardized camera presets (wide map, river bridge, vehicle and infantry inspection, forest edge, combat flashes and smoke, fog-of-war borders) before clean exit.

### 18.16 Graphite tactical HUD

- `HudTheme` owns shared neutral black-graphite panel, surface, text, border, amber accent, danger, modal scrim, and typography (`UiFont` and tabular `MonoFont`) resources across buttons, popups, inputs, tooltips, menus, mission panels, command/selection panels, and notifications. `TacticalMinimapTheme` shares the same dark obsidian tone and amber reticle accents for OLED consistency while preserving map feature readability.
- Modal cards render over a dark translucent scrim, center after their content is populated, and grow symmetrically around center anchors. Connection text has an initial content width before word-wrapped height is measured. Client regressions cover start, multiplayer, disconnect, pause, settings, help, and result cards in 16:10, 16:9, and 21:9 viewports.
- The command deck exposes existing movement, reverse, contact attack, and fire-stance APIs with toggle highlights on active targeting modes and mixed-stance indication. Available movement actions use resolved `OpsMovementCatalog` profiles, including defaults. Empty weapons cannot offer a direct attack. Transport actions retain their existing contextual panel.
- A button starts a client target gesture; clicking the active targeting button again cancels it. Left-click submits through the existing command API; Escape and right-click cancel. Focus loss, selection changes, menus, restart, and terminal mission state cancel both HUD and context targeting. A last-known contact cannot consume the attack gesture or produce a false success message. Attack hover displays distance and catalog range status for observed contacts.
- Selection cards and screen-space own-unit badges show segmented health above a thinner reload progress bar. `WeaponReadinessPresentation` derives unarmed, ready, reloading, and empty states from own-unit observations plus permitted catalog reload duration. Empty ammunition takes precedence over a zero reload counter. Reload progress is not a prediction of aim, line of fire, or damage.
- Single-unit cards display armament, ammunition, stance, order status, and public catalog tactical specs (armor, weapon range, sensor range, passengers). Multi-unit cards classify tanks, recon, APCs, infantry, and command vehicles, provide clickable unit roster chips, and report damaged or empty-ammo counts without inventing aggregate reload state. Enemy contact cards never show private HP, ammo, or reload values, and only add public catalog reference specs for identified types.
- Overhead badges wrap only the NATO symbol and unit name in a compact dark micro-pill with white text and an amber selection border, leaving segmented bars underneath without enclosing boxes. Overhead `READY` text is omitted because a full amber bar already communicates readiness; `RELOADING` and `NO AMMO` text remain visible. Clustered badges de-overlap vertically without steady-state allocations. The main client's badge overlay replaces world-space health indicators and hides embarked units.
- Weapon range is a solid amber ring and sensor range is a dashed neutral ring. The main client hides them until F7 or the Ranges button is used. Hidden rings do not rebuild their terrain meshes. Both indicate catalog limits rather than guaranteed visibility or firing clearance. Unit class symbols and contact outlines do not rely on color alone.
- `HudLayout` shares logical-pixel layout dimensions with native layout regressions. Commands and own/group selection cards align at 102 pixel height (contact card 92 pixels), top-left and top-right bars align at 32 pixel height, left-column panels share a 380 pixel width, and the minimap keeps its 240 pixel size at the bottom margin. Hidden cards and command panels release their input rectangles.
- A top-right toolbar replaces the permanent footer, and toolbar/context buttons disable keyboard focus capture so arrow keys and Space never hijack gameplay. `ControlsHelpPanel` (F1 or Help) holds a two-column controls table and consumes gameplay input while open; opening it cancels targeting. The briefing defaults to a compact goal/timer and expands through its Objective button. F9 or `--debug-hud` exposes diagnostics; hidden diagnostics do not construct periodic tick/network text.
- Scenario catalog transitions rebind selection, transport actions, command capabilities, and badge caches together. Existing event wiring is retained; cached identity, movement, and readiness data are invalidated. The native suite covers leaving a prototype scenario and starting a Cold War battle through the live menu path.
- Role strings and weapon durations are cached when a badge overlay is constructed. Steady-state readiness updates compare managed cached states rather than reading native label strings. Layout, command cancellation, cursor sizing/z-order, theme coverage, and privacy checks are part of the client regression suite.

## 19. Rule sets and modularity

A rule set is a list of systems plus data. Replaceable points:

- movement and navigation
- detection
- shot resolution and damage
- supply or economy
- victory conditions

Turning a system off means not registering it. A unit without a `Fuel` component does not use fuel, without any `if (sandboxMode)`.

We do not write five versions of each system up front. Two cheap experiments check the seams:

- Sandbox rule set (milestone 1): logistics off, infinite ammo. Proves a system can be removed.
- A test unit with different movement and weapon logic (after milestone 2), for example a walker with an energy weapon. Proves behavior can be replaced. If this needs changes in networking, UI and entity code at the same time, the seams are wrong.

### 19.1 Battle scenario victory and match result lifecycle

The 2-player `battle` scenario implements authoritative match conclusion via `BattleMissionSystem : IMissionSystem`:

- **Victory rules**: Evaluated after each tick's combat actions.
  - If a player loses all units, they receive `MissionStatus.Defeat` and the opponent receives `MissionStatus.Victory` (`MissionEndReason.AllArmedUnitsDestroyed`).
  - If both players lose their last remaining units on the exact same tick, the result is `MissionStatus.Draw = 4`.
  - Peaceful matches or matches with surviving combatants remain `MissionStatus.InProgress`.
  - Client disconnection alone does not terminate the match.
- **State immutability**: Once termination conditions trigger, `FinishedTick` and side statuses are fixed. Subsequent ticks do not overwrite the recorded result.
- **Simulation cessation**: Upon completion, `Simulation.Step` halts active unit movement, clears target assignments, stops firing, and rejects any new client movement or combat orders.
- **Wire delivery**: Delivered via the 32-byte `MissionObservation` header in regular snapshots (wire protocol validated up to `MissionStatus.Draw`). Newly connected or late-joining clients receive the finished result on their first snapshot without requiring prior combat event history.
- **Result presentation (`MissionPanel`)**:
  - Modal card centered on screen displaying side-specific `VICTORY` (green), `DEFEAT` (red), or `DRAW` (amber).
  - Displays reason ("All enemy units destroyed." / "All friendly units destroyed." / "Mutual destruction: all units on both sides destroyed.") and duration ("Battle Duration: MM:SS").
  - In network multiplayer, displays verified next-match instructions: restart the dedicated server, then restart both clients (`dotnet run --project src/Game.Server --configuration Release -- --scenario battle --port 7777 --max-clients 2`, `./tools/run-client.sh -- --scenario battle --connect 127.0.0.1:7777`).
  - In local single-player mode, displays the retry button ("RETRY BATTLE [R]").
  - Briefing card and 3D objective indicators are hidden for `battle`.
  - Camera navigation, selection inspection, and minimap remain fully interactive after match conclusion.

## 20. Platforms and tooling

- Use the .NET 10 SDK (LTS). Projects target `net10.0` by default. Use the Godot 4.7 .NET build, version pinned per milestone.
- M0 step 1 verifies that the Godot client can build, export and run with `net10.0` on macOS and Windows.
- If that target is not supported, the fallback is `net8.0` for `Game.Godot` and every shared library it references: `Engine.Core`, `Engine.Net` and `Game.Rules.*`. `Game.Server`, tools and tests may stay on `net10.0` and reference those `net8.0` libraries. A `net8.0` client must never reference a library that targets only `net10.0`.
- The fallback is selected for the solution, not just the client. CI builds the server and the Godot client using the selected targets; exported client builds are tested on both platforms.
- Libraries:

| Need | Choice |
|---|---|
| Entity storage | Arch (provisional, section 4) |
| Content data | `System.Text.Json` with source generators |
| Transport | LiteNetLib behind `ITransport` |
| Math | `System.Numerics` |
| Snapshots and commands | Own bit writer on `BinaryPrimitives`, no reflection |
| Saves | MemoryPack or own writer (section 4) |
| Tests | xUnit, BenchmarkDotNet |
- Test exported builds on macOS (Apple Silicon) and Windows from the first month.
- CI on GitHub Actions: build and test the core on macOS, Windows and Linux.
- Release builds on macOS need signing and notarization. Windows builds should be signed to avoid SmartScreen warnings.
- macOS input: trackpad camera gestures, Cmd instead of Ctrl for control groups, HiDPI UI scaling.
- Debug overlays: navigation, spatial grid, LOS, sensor ranges, AI state, knowledge per side, current paths.
- Performance counters per system, visible in a debug HUD: time per system, allocations per tick, path requests, LOS queries, snapshot size, bytes per second.

## 21. Performance budgets

These are starting hypotheses. They are revised after the first measurements.

| Item | Target |
|---|---|
| Simulation tick | 20 Hz, under 15 ms on the target machine, measured as p99, not average |
| Client rendering | 60 FPS on a mid-range Mac and PC at 1080p |
| Battle size | 1v1 and 2v2, about 20 to 40 units per player plus reserves |
| Stress test | 1000 active entities, separate scene from the gameplay slice |
| Bandwidth | under 30 KB/s per client in a heavy battle |
| Maps | 2 x 2 km test map, 10 x 10 km main maps, 15 x 15 km large |

Heavy scenario for measurements: all units observing, firing, changing orders and requesting paths at the same time. Large empty map and dense battle are measured separately.

## 22. Milestones

No dates. Each milestone ends with something playable.

### Agreed M1 order (vertical slice)
1. Orders: fire stances with auto-fire, attack orders that drive into range, range circles,
   cued fire at targets spotted by allies. Then turret traverse at period rates.
2. Readability: contour lines, adjustable camera pitch, compact zoom-aware badges, health and
   reload over units.
3. Armor and the BTR-70 and BRDM-2 KPVT.
4. Wrecks of destroyed vehicles as known world facts, and area fire with dispersion.
5. Terrain layers: forest (infantry only), roads (speed_road), towns, water with fords and
   bridges (amphibious vehicles swim), buildings with footprint and height.
6. A map builder from open data (Copernicus DEM and OpenStreetMap, licenses recorded) and the
   first real map: Huenfeld and the Haune valley, 5 x 5 km, Fulda Gap 1979 to 1982.
7. A bot for the battle scenario.
8. Atmosphere: engine and track sounds, ambient sound, weather (fog and rain also reduce
   visibility in the rules), sirens.
Then a pause to play full battles. After it: infantry (mounting APCs, occupying buildings),
hull heading and collision, artillery, air, minimap and interface.

### M0. Skeleton

- Solution with the projects from section 5.2. Dependency rules enforced.
- Core and rules test projects run in CI on three platforms.
- Godot project shows a heightmap and moving cubes driven by the core through the in-memory transport.
- The selected framework targets build together. The exported Godot client runs on macOS and Windows. If the fallback is needed, all client-referenced shared libraries use the compatible target from section 20.

Implementation checkpoint:

- The .NET SDK is pinned in `global.json` and Godot .NET in the client project SDK attribute. All projects target `net10.0`.
  The macOS Apple Silicon development client runs on .NET runtime 10.0.12.
  No framework fallback is needed on this machine.
- Arch stores entities behind `WorldState`. Public IDs do not expose Arch handles.
  `MovementSystem` runs an allocation-free inline Arch query. Ops and Sandbox
  select systems through `RuleSet`; a rule set can omit or replace movement.
  MSBuild and regression fixtures check project references, SDK use and resolved
  compile/runtime dependencies, including transitive Godot assemblies.
- The procedural map is 128 x 128 m. Movement is straight-line at 20 Hz.
  Height queries and input raycasts use the same immutable heightmap as the view.
  Picking takes an explicit range from the camera and clips traversal to map bounds.
  Visual grids support rectangular maps.
- Commands and full snapshots cross a bounded byte transport. Snapshots run at
  10 Hz. The client interpolates its replica with a 150 ms delay.
  The M0 wire format uses little-endian fields and float coordinates. Bit packing,
  quantization, contacts, map-object state and protocol negotiation are M1 work.
  M0 session startup rejects a world capacity above the 1024-record snapshot limit.
  The view set adds and removes nodes from full snapshots and clears removed selections.
- The console host measures monotonic elapsed time, rather than counting timer
  notifications. Each advance runs at most five ticks. Remaining time is retained
  and reported as backlog; a delayed wakeup does not silently discard simulation time.
- Forward+ is the default client renderer and has been run through Metal on Apple
  Silicon. Compatibility remains available by command-line override. CPU-only
  movement/snapshot microbenchmarks have no dependency on either renderer.
- Player knowledge currently includes own units only. Hidden enemy IDs and positions
  never enter the client replica. Sensor-driven contacts are M1 work.
- JSON content provides the prototype unit speed. Ops and Sandbox both register
  movement only. This does not yet prove the removable logistics system from section 19.
- The console runner, client smoke test, xUnit projects, allocation checks and
  movement/snapshot microbenchmark are available. CI is configured for three OSes.
  No remote peer, reconnect, save/load or replay implementation is included yet.

- The hosted three-platform CI run on main (Ubuntu, macOS, Windows; run 37940079650)
  succeeded, verifying builds, unit tests, the server smoke test and launcher checks.
  That run did not include export jobs or packaged game artifacts.
- Godot 4.7.2 .NET release export presets and scripts are configured for macOS
  (Universal, covering Apple Silicon and Intel) and Windows x64. The pinned export
  templates package `4.7.2.stable.mono` is installed via automation scripts.
- The exported macOS Universal package was validated locally with ad-hoc code signature
  checks and the headless client smoke test, passing view lifecycle and rectangular grid
  regression assertions.
- Dedicated CI jobs (`export-macos` and `export-windows`) are configured to package the
  clients, run the headless smoke test on the exported executables and upload game artifacts.
  The hosted export CI run (run 38075713603) succeeded, validating packages and headless
  smoke tests on macOS and Windows.

Open exit check: native interactive Windows gameplay on a desktop Windows machine. M0 remains open
until this check passes.

### M1. First battle

- 2 x 2 km map: open ground, cover, a road, a bridge.
- 10 to 20 units per side: recon, tank, infantry squad, AT team, mortar, transport truck.
- Detection, cover, simple combat, smoke, one objective to take and hold.
- Two clients over the network from the start. Plus a simple bot.
- Sandbox rule set.
- Separate stress scene.
- Movement test scenarios from section 9.3 pass.
- Open questions from section 4 that block M1 are closed.

Implementation checkpoint:

- Network session slice implemented. `Game.Server` runs an authoritative dedicated server
  ticking at 20 Hz on a single monotonic clock.
- Two independent Godot clients connect over LiteNetLib UDP transport.
- The server assigns player slots and binds movement commands to the connected peer.
  Client-supplied player identity is never trusted.
- Handshake protocol validates protocol version, content hash, map hash and rule set.
- Rejection of foreign unit commands and duplicate sequence numbers is enforced.
- Fog of war filters full snapshots per player at 10 Hz; hidden enemy units never reach
  the client replica.
- Snapshots larger than one UDP packet are fragmented and reassembled; only complete,
  validated snapshots are applied.
- Automated integration tests cover two-client loopback sessions, foreign unit rejection,
  hidden state preservation, handshake mismatch and multi-packet snapshot reassembly.
- Geometric line-of-sight query foundation implemented in `Engine.Core`.
  `StaticGeometry` provides fast ray obstruction checks against continuous bilinear
  terrain and opaque axis-aligned structures.
- Exact quadratic intersection solves bilinear terrain patches analytically without
  sampling step errors.
- Flat uniform spatial grid indexes structures with zero heap allocation per query.
- Diagnostic `LineOfSightResult` reports obstruction kind, hit coordinate, distance,
  and obstructing structure identifier.
- Standalone visual sandbox in `Game.Godot` (`--los-sandbox`) allows interactive inspection
  and headless automated regression testing across six reproducible scenarios:
  open field, hill occlusion, building occlusion, corner peek, low wall hull-down,
  and elevated vantage.
- Visual reconnaissance slice implemented in `Engine.Core`, `Engine.Net`, `Game.Rules.Ops`, and `Game.Godot`:
  - Data-driven visual sensors (`VisualSensorProfile`) and multi-point target profiles (`TargetObservationPoints`) loaded from `content/coldwar/units.json`.
  - Authoritative scheduled detection running at 10 Hz (interleaved across ticks) with allocation-free spatial candidate lookup (`UnitSpatialGrid`).
  - Authoritative per-side tracking (`SideContactTracker`) with strongly typed `ContactId` decoupled from `EntityId`.
  - Continuous track maintenance (`Current`), track loss to frozen coordinates (`LastKnown`), track correlation on rediscovery within distance and time gates, and expiration after memory duration.
  - Wire protocol v3 snapshot encoding with dedicated 18-byte contact records, 19-byte own unit records with navigation status, and strict information isolation.
  - Client replica contact management (`ClientReplica.Contacts`, `TryGetContact`) with distinct Godot views for own units (recon antenna, tank turret) and contacts (vibrant red diamond vs muted ghost marker with ground ring).
  - Repeatable two-client reconnaissance scenario (`--scenario visibility`) running over dedicated server UDP loopback and local session.
  - Automated test coverage across engine core, rules validation, protocol serialization, UDP loopback network integration, and Godot client lifecycle.
- Server-side static navigation slice implemented in `Engine.Core`, `Engine.Net`, `Game.Rules.Ops`, and `Game.Godot`:
  - Time-sliced A* planning over 0.5 m static clearance grid with per-tick node expansion budget and indexed min-heap.
  - Continuous swept-capsule segment clearance preventing wall tunneling and corner clipping.
  - In-flight route retention: moving units keep moving along their old route during multi-tick search until the new route is found.
  - Obstacle stand-off snapping: targets within 3 m of obstacles snap to the closest passable clearance point; deep interior destinations report InvalidDestination and halt.
  - Owner-only status reporting: snapshots convey navigation outcome to unit owner without leaking to enemy views.
  - Zero steady-state heap allocations during simulation ticks.
- Server-authoritative direct-fire combat slice implemented in `Engine.Core`, `Engine.Net`, `Game.Rules.Ops`, and `Game.Godot`:
  - Data-driven weapon and unit combat profiles loaded from `content/coldwar/units.json`.
  - Explicit attack orders targeting perceived `ContactId`, using a unified sequence stream with movement commands.
  - Stationary firing only: attack orders cancel movement, and movement orders cancel attacks.
  - Tick-based reload durations, finite ammunition capacity, and single-application fixed damage.
  - Per-shot revalidation of range and 3D line-of-sight clearance against terrain and opaque structures from weapon muzzle to vertical target points.
  - Clean authoritative unit destruction: removed from world, navigation, combat, and perception, with deterministic destruction execution order.
  - Recipient knowledge filtering: presentation events (`ShotFired`, `UnitDestroyed`) sent only to observers who perceive the event entities. Hidden shooters omit events to prevent leaking truth coordinates.
  - Wire protocol v6 with 30-byte own unit records (health, ammo, reload progress, attack status, target contact), 39-byte combat events (with 3D endpoints, TookFire coarse bearing, and shooter attribution), and 18-byte attack commands.
  - Presentation effects in Godot: muzzle flash, smoke burst, vehicle recoil, tracer beam, impact effect, and synthesized firing audio.
  - Zero steady-state heap allocations during combat simulation ticks.
  - Prototype limitations for this slice: instantaneous shot resolution without physical projectile simulation, stationary firing only, fixed damage without armor penetration or deflection, no accuracy dispersion, visual tracers are visual effects only, and no persistent wreck obstacles yet.
- Playable reconnaissance raid mission slice implemented in `Engine.Core`, `Engine.Net`, `Game.Rules.Ops`, and `Game.Godot`:
  - Mission observation model (`IMissionSystem`, `MissionObservation`, `MissionStatus`, `MissionEndReason`) with privacy-preserving target representation.
  - Termination rules: Victory upon destroying enemy command vehicle with recon vehicle preserved; Defeat on recon vehicle destroyed, all combat tanks destroyed, or 12:00 time limit expired. Defeat strictly takes precedence on simultaneous conditions. Immutability of announced results.
  - Simulation command gating and halting: game systems halt movement and clear combat orders upon finish; subsequent client orders rejected.
  - Server-side bot (`ReconRaidBot`) executing only through `PlayerKnowledge` and standard commands, rate-limited to 10 ticks (2 Hz), with deterministic target acquisition, stationary firing, approach, and bounded patrol retries. Reacts to unseen `TookFire` combat events and acknowledges events without leaking opponent state.
  - Dedicated server hosting with reserved bot slot rejecting unauthorized clients (`HandshakeReason.ServerFull`).
  - Wire protocol v8: 32-byte `MissionObservation` header in snapshots (status, end reason, time limit, finished tick, search area, detected contact id, flags) and 19-byte contact records (with `DetectionLevel` and `ContactClassification`). Target contact identity is resolved strictly via earned classification without truth links.
  - Client UI in Godot: `MissionPanel` with briefing card, dynamic objective status, 3D search ring, end-game modal, and retry button.
  - Complete local retry cycle (`LocalSession`) re-creating fresh simulation state and clearing visual effects without leaking memory or carrying over old contacts.
  - Zero steady-state heap allocations during simulation ticks.
- Revised M1 implementation order:
  - Visual reconnaissance and sensor line-of-sight (implemented).
  - Server-side static obstacle navigation prototype slice (implemented).
  - Server-authoritative direct-fire combat slice (implemented).
  - Hierarchical navigation for kilometer-scale maps (implemented).
  - Playable reconnaissance raid mission (implemented).
  - Coarse cost layers, formations, multi-unit collisions, dynamic obstacles, and destruction.
  - Reconnect recovery, bots, and save/load.
- Out of scope for M1 combat: artillery, missiles, aviation, armor penetration beyond direct fire armor by side (section 12.3), suppression, building destruction, production, and logistics replenishment.
- Planned order of the next M1 work:
  1. Box selection, control groups and same-type selection (section 18.1, implemented).
  2. Hull heading stage 1: steering, reverse and final facing, with the current circle collision
     (sections 9.5, 12.2).
  3. Order queue for user waypoints (section 12.2).
  4. Play the existing missions, then order the rest by what combat lacks most: hit probability and
     fire on the move, armor by side (section 12.3), smoke (section 12.4), area and blind fire
     (section 12.3).

Exit criteria (technical):

1. Removing a view does not change the simulation.
2. Reconnect restores the state and reveals no hidden enemy.
3. A save in the middle of movement and combat continues correctly after load.
4. The heavy scenario fits the budget on the chosen Mac and Windows machines.
5. With presentation events dropped, snapshots still restore an observed destroyed bridge and allowed objective state, including after reconnect. An unobserved bridge change stays hidden, and the last known state remains when the bridge leaves view.

Exit criteria (gameplay):

1. Players use recon and flanking on their own.
2. Force composition affects the result.
3. After a loss the player can explain why and suggest another plan.
4. Controls let the player carry out that plan.
5. Players want to try a different tactic after a few matches.

### M2. Logistics and fire support

Fuel, ammo, supply trucks with supply radius, artillery fire missions with dispersion and observers, counter-battery, infantry in buildings, repair. Weapon slots and vehicle machine guns (section 12.5). Wheeled vehicle kinematics (section 9.5, stage 2) if M1 play testing does not pull it earlier.

### M3. Operational scale

10 x 10 km map, road network, columns, formations, strategic zoom, reinforcements, map chunks, better bot.

### M4. Online

Internet 1v1, reconnect, replays, dedicated server on Linux. Then 2v2.

### Later

Helicopters, off-map air support, SAM, radar and EW, engineers and mines, destruction, night and weather, chemical and nuclear weapons, amphibious operations.

### Rotorcraft flight slice (protocol v27)

- Server-authoritative rotorcraft simulation in `Engine.Core` (`FlightSystem`, `FlightState.cs`, `WorldState.UnitFlightState`):
  - Data-driven `FlightProfile` (cruise speed, NOE low-altitude speed, acceleration, deceleration, yaw rate, climb/descent rates, low/high AGL bands, landing clearance radius, max landing slope, crash descent/spin rates, and crash splash radius/damage).
  - Flight phases: `Ground`, `TakingOff`, `Airborne`, `Landing`, and `Crashing`.
  - Right-click `Move` orders take off automatically, fly directly across impassable ground obstacles (water, woods, structures), and hover at the destination without auto-landing.
  - Explicit `HelicopterCommand` (`TakeOff`, `Land` in place or at target coordinates, `SetAltitudeBand` for `Low` NOE vs `High` cruise) and `Disembark` while airborne (flies to LZ, lands, and unloads passengers).
  - Deterministic landing zone validation (`FlightSystem.EvaluateLandingZone`): rejects map bounds, water, opaque structures, dense forest outside clearings, terrain slopes exceeding `MaxLandingSlopeDegrees`, ground units, and wrecks. Mid-descent obstructions abort safely back to hover.
  - Zero-allocation pairwise airspace separation for airborne helicopters, while excluding airborne units from ground vehicle separation and spatial grids.
  - 3D line-of-sight and detection elevation: `DetectionSystem` and `CombatSystem` elevate observer eyes and target observation points by `groundY + altitude`.
  - Anti-air engagement rules: weapons declare `CanTargetAir` and `MaxAirTargetAltitude`. Heavy machine guns (`mg_14_5mm_kpvt`, `mg_12_7mm_m2hb`), medium MGs (`mg_7_62mm_m60`, `mg_7_62mm_m60d`), and close-range rifles (`rifle_5_56mm_m16a1`) engage airborne helicopters within their altitude ceilings; tank main cannons (`gun_115mm_u5ts`, `gun_105mm_m68`) cannot engage airborne targets but can destroy landed helicopters.
  - Deterministic crash lifecycle: airborne helicopters reduced to 0 HP enter `FlightPhase.Crashing` (sensors disabled, orders rejected, spinning yaw descent) until ground impact, which spawns a wreck, resolves lethal passenger crash damage, applies radial splash damage to nearby ground units, attributes the kill, and removes the aircraft.
  - Wire protocol v27 (`MatchSetup.CurrentProtocolVersion = 27`): adds `HelicopterKind = 15` (`HelicopterSize = 25`), extends `UnitSize` to 58 bytes (altitude, quantized pitch/roll, flight flags), and extends `ContactSize` to 33 bytes (altitude, flight phase, `ContactClassification.Helicopter = 7`). Enemy `EntityId` and enemy passenger state are never replicated.
  - Client presentation in `Game.Godot`: `ch47d` 3-LOD GLB visual with altitude elevation, ground-projection tether, pitch/roll banking, counter-rotating tandem rotors switching to blur discs at flight RPM, animated `RearRamp` (+42 deg ground loading vs 0 deg flight), crash smoke, and zero-allocation `ContextActionPanel` controls (`L` takeoff/land, `H` altitude band, `LAND AT...`).
  - Playable `helicopter-playground` scenario (1024 m x 1024 m map with staging airfield, hangar, river, dense woods, steep ridge, two US CH-47D Chinooks with embarked/escort US Riflemen, and Soviet BTR-70, T-62, and BRDM-2 forces).

### Rotorcraft cargo, fast-rope, and sling-load slice (protocol v28)

- Data-driven cargo and insertion profiles (`CargoProfile`, extended `FlightProfile`, `content/coldwar/units.json`):
  - Transportable units declare `cargo_weight_kg`, `internal_cargo_slots`, `can_internal_load`, and `can_sling_load`.
  - Cargo helicopters declare `can_load_internal_vehicles`, `can_fast_rope`, `fast_rope_altitude`, `fast_rope_interval_ticks`, `max_sling_weight_kg`, `sling_cable_length`, and `sling_speed_penalty_at_max`.
- Three historical CH-47D transport and insertion modes in `FlightSystem`, `ContainerSystem`, and `Simulation`:
  - Internal vehicle ramp embark/disembark: light vehicles with `can_internal_load = true` (M151A2 taking 8 of 24 cargo slots) drive into landed ramp-capable helicopters via `BoardTransportCommand` and exit cleanly on ground disembark; APCs with `can_load_internal_vehicles = false` continue accepting infantry only.
  - Fast-rope infantry insertion (`HelicopterOrderKind.FastRope`): helicopter hovers at `fast_rope_altitude` (18 m AGL) over open terrain, dense forests, or steep slopes (water and opaque structures blocked), deploying embarked infantry staggered every `fast_rope_interval_ticks` while keeping internal vehicles aboard.
  - External sling-load transport (`HelicopterOrderKind.SlingPickup` / `HelicopterOrderKind.SlingDrop`): helicopter hovers over a valid friendly cargo vehicle within `max_sling_weight_kg` (12,700 kg on CH-47D: M151A2 1.1t and M113A1 11.2t allowed; M60A1/T-62 40-49t rejected), hooks up, and carries it externally beneath the fuselage with continuous weight-based speed/acceleration/climb penalties. Slung vehicles stay visible at `Altitude = max(0, heliAltitude - slingCableLength)`, cannot move or fire independently, are destroyed on carrier crash impact, and can be dropped onto tight clearings/roads (`EvaluateSlingDropZone`).
- Wire protocol v28 (`MatchSetup.CurrentProtocolVersion = 28`): extends `HelicopterCommand` with `FastRope`, `SlingPickup`, `SlingDrop`, and `TargetUnit` (`HelicopterSize = 29`), and extends `OwnUnitObservation` with `SlingLoadId`, `SlungById`, and `FlightStateFlags` (`UnitSize = 66`).
- Client presentation and audio (`Game.Godot`): ground projection ring and low-altitude rotor downwash dust, 3D fast-rope and 4-leg sling harness visuals, terrain-draped green/red LZ/fast-rope/sling-drop preview rings, `FAST-ROPE [F]` and `SLING PICKUP / DROP SLING [K]` HUD controls, and procedural CH-47D tandem-rotor audio (`HelicopterSound`).

### Rocket artillery and ballistic salvo slice (protocol v29)
- Authoritative indirect-fire rocket artillery (`ArtillerySystem` and `ArtilleryBallistics` in `Engine.Core`):
  - Data-driven indirect-fire weapons (`is_indirect_fire`, `min_range`, `salvo_count`, `salvo_interval_seconds`, `dispersion_radius`, `splash_radius`, `projectile_speed`, `setup_seconds`, `elevation_degrees`) in `content/coldwar/units.json`, starting with the Soviet `bm21` (BM-21 Grad) and `rocket_122mm_9m22u` (40 tubes, 20-rocket staggered salvos at 0.5 s cadence, 350 m to 4000 m range, 55 m circular dispersion radius, 22 m HE-Frag splash radius).
  - Explicit area fire mission command (`FireMissionCommand`, cancelable via `Cancel = true` or movement orders): launcher stops, traverses `TurretYaw`, elevates `GunPitchRad`, fires staggered rockets using the `RandomDomain.Artillery` deterministic stream, and resolves authoritative HE-Frag splash damage, armor interaction, wrecks, container casualties, and kill records when each projectile reaches its deterministic `ImpactTick`.
  - Shared deterministic parabolic trajectory (`ArtilleryBallistics.ComputeTrajectory` and `SamplePositionAndTangent`) lets server and client evaluate identical flight paths without streaming per-tick projectile coordinates.
- Wire protocol v29 (`MatchSetup.CurrentProtocolVersion = 29`): adds `FireMissionKind = 16` (`FireMissionSize = 23`), `ContactClassification.Artillery = 8`, `WeaponPresentationKind.RocketArtillery = 4`, `CombatEventKind.RocketLaunched = 4`, and `CombatEventKind.ArtilleryImpact = 5`; extends `OwnUnitObservation` (`UnitSize = 69`) with quantized `GunPitchRad` and `ArtilleryFlags`, and extends `ContactObservation` (`ContactSize = 35`) with quantized `GunPitchRad`. Handshake rejects legacy v28 clients with `HandshakeReason.ProtocolVersionMismatch`.
- Client presentation and audio (`Game.Godot`): 3-LOD BM-21 Grad visual with `GunPitch` elevation and 40 balanced ripple launch tubes (`Launch_01` to `Launch_40`), pooled zero-allocation 3D parabolic rockets with exhaust flames, rear backblast flash/smoke, curved white flight smoke trails, multi-layer 122 mm HE explosions (fireball, expanding ground shockwave ring, rising dirt/smoke plumes, persistent scorched craters), procedural rocket launch roar and 122 mm impact detonation audio, `FIRE BARRAGE [B]` / `STOP BARRAGE [B]` HUD controls, terrain-draped dispersion circle preview, and the playable `artillery-playground` scenario (`--scenario artillery-playground`).

### Unit STOP order (protocol v30)
- Authoritative `StopCommand` (`StopKind = 17`, `StopSize = 14`, `MatchSetup.CurrentProtocolVersion = 30`): cancels active movement, clears explicit attack targets, cancels pending transport boarding and releases reserved seats, cancels pending disembarks and active artillery barrages, and transitions airborne helicopters into an in-place hover with zero managed heap allocations per tick.
- Client controls (`Game.Godot`): adds `STOP [E]` button in `UnitCommandPanel`, `E` hotkey in `Main` (non-conflicting with `WASD` camera pan), immediate cancellation of active targeting modes and tracked order markers, and updated `F1` help overlay.

### Guided SAM and aircraft flare countermeasure slice (protocol v31)
- Authoritative 3D guided missile and aircraft infrared countermeasure simulation (`GuidedMissileSystem`, `GuidedMissileState.cs`, and shared `FlareBallistics.cs` in `Engine.Core`):
  - Data-driven guided weapons (`guidance_kind`, `air_targets_only`, `missile_max_turn_rate_deg_per_sec`, `missile_proximity_fuze_radius`, `ir_countermeasure_resistance`, `missile_max_flight_ticks`, `missile_motor_burn_ticks`) in `content/coldwar/units.json`, starting with the Soviet `strela10` (9K35 Strela-10 on MT-LB chassis, `classification = "anti_air"`) firing `sam_9m37` (9M37M IR SAM, 180 m to 2200 m range, 8 missiles, 4 s reload, 145 m/s cruise speed, 11.5 m proximity fuze, 120 HE-Frag damage).
  - Data-driven aircraft flare dispensers (`flares`: `charges`, `cooldown_seconds`, `active_duration_seconds`, `decoy_radius`, `ir_spoof_probability`, `default_auto_flares`) on `ch47d` (M130 flare dispenser: 8 charges, 4.5 s cooldown, 2.6 s active decoy window, 0.78 base IR spoof probability, auto-flares enabled by default).
  - `GuidedMissileSystem` executes zero-allocation 3D lead-pursuit homing with bounded turn rates, proximity-fuze segment intersection checks, fatal crash triggers via `FlightSystem.TryBeginCrash`, incoming missile warning flags (`CountermeasureFlags.MissileWarning`), close-in automatic reactive flare deployment, manual `[G]` flare release, `ToggleAuto` control, shared deterministic 4-pair staggered `FlareBallistics` decoy tracking, and speed/beaming-adjusted IR decoy rolls where spoofed missiles physically lock onto falling flares, fly past them, and coast unguided until terrain impact or self-destruct.
  - Strela-10 launcher elevation reuses `UnitArtilleryState.GunPitchRad` to smoothly pitch the 4-canister rack (-5 to +80 deg) toward tracked airborne contacts for both own units and spotted enemy contacts.
  - Fog-of-war SAM launch concealment (`CombatSystem.RecordMissileLaunchedEvent` and `DetectionSystem.CopyVisibleGuidedMissiles`): unspotted launchers never emit `CombatEventKind.MissileLaunched` ground origins to hostile sides, and hostile missiles from unspotted launchers stay concealed during initial launch clearance (`HiddenLaunchConcealmentTicks = 14`, ~0.7 s / ~100 m) and require genuine 3D visual LOS (`StaticGeometry.IsLineOfSightClear`) before appearing in snapshots.
  - Client fog-of-war parity and tactical contact persistence: `FogOfWarView` adds airborne unit `Altitude` to observer eye height, re-sweeps when altitude changes, and skips `FlightPhase.Crashing` units to match `DetectionSystem` 1-to-1; Cold War `memory_duration_ticks` is extended to `6000` ticks (5 minutes, still cleared immediately upon confirmed-empty visual inspection); all machine-gun units fire unified staggered 3-round tracer bursts without cannon smoke puffs or whole-body fallback recoil shake, and CH-47D helicopters fire from port/starboard cabin door mounts facing the target.

### Building garrisons and protocol v33 (Stage 2, PR 2.1: Core + Protocol v33)
- Unified building garrison content contract (`content/coldwar/units.json` `"buildings[].garrison"`, covered by `UnitCatalog.ContentHash` and cross-checked against `panelka_1_464.glb` by `tools/model-authoring/test_panelka_1_464.py`):
  - Data-driven `BuildingGarrisonProfile` attached per building via `DestructibleBuildingSpec.GarrisonProfile` (with bounds-sized fallback `BuildingGarrisonProfile.CreateDefault(width, depth)` when omitted, never branching on scenario name): `capacity` (12 per pod'ezd), `entrance_local_offset`, `cover_damage_multiplier` (0.35 interior), `rubble_cover_damage_multiplier` (0.55 collapsed rubble), `roof_cover_damage_multiplier` (0.70 rooftop parapet), `concealment_spot_range` (40.0 m for non-firing interior troops), `firing_reveal_ticks` (60 ticks / 3.0 s), 12 facade `firing_ports` (N/S/E/W window coordinates), and 4 `roof_ports`.
- Authoritative garrison simulation in `Engine.Core` (`GarrisonState.cs`, `GarrisonSystem.cs`):
  - Dedicated per-unit `StructureId GarrisonStructureId` + `GarrisonSlotKind` (`None`, `Interior`, `Roof`), kept strictly separate from vehicle `TransportSystem` (`ContainerId`), mutually exclusive with vehicle containment and sling loads, and hashed (along with pending enter orders and `_unitLastFiredTicks`) into `WorldState.ComputeStateHash()`.
  - `EnterBuildingCommand` and `ExitBuildingCommand` validated at enqueue time using only own-unit and static-building preconditions (owner, infantry eligibility, own-side capacity) so admission never leaks hidden hostile occupancy or unobserved roof collapse as a Fog-of-War oracle; hostile occupancy and roof intactness (`FloorsStanding == FloorsTotal`) are enforced on arrival/commit. Entering units walk to the walkable entrance point (canceling cleanly if navigation reports `NoPath` / `InvalidDestination`), garrison upon arrival, and fan out across 20 distinct passability-checked foot slots using a monotonic per-building `ExitCursor` when exiting.
  - Elevated window/roof LOS and fire (`DetectionSystem`, `CombatSystem`): rotated world firing/roof ports are precomputed at building registration time. Garrisoned units observe and fire from the exterior facade port facing the target at top standing floor height (`bounds.MinY + (FloorsStanding - 1) * FloorHeight + portY`) or rooftop (`bounds.MaxY + portY`), offset +0.25 m outside the face so the building never self-occludes its own garrison while still blocking shots through solid structure interiors.
  - Single-layer cover and structural collapse casualties: direct-fire LOS to an elevated garrison port uses `visibleShare = 1.0` when clear (no hidden double penalty on hit probability) and scales incoming direct-fire damage solely by `cover_damage_multiplier` (`0.35` interior, `0.55` rubble, `0.70` roof). Garrisoned infantry is shielded from open-ground artillery fragmentation splash in `ResolveArtilleryImpact` and instead receives calibrated deterministic structural blast (`max(1, effectiveStructuralDamage / 14)`) plus floor-collapse/roof-collapse/section-collapse casualties via `GarrisonSystem.ComputeStructuralHitCasualties` whenever direct HE or artillery splash damages their occupied section, demoting surviving rooftop troops to `Interior` when the roof fails.
  - Strict Fog of War privacy: own garrisoned units replicate in `OwnUnitObservation` with `GarrisonStructureId` and `GarrisonSlotKind`; hostile `Interior` garrisons remain concealed beyond `concealment_spot_range` until they open fire (direct fire, AttackGround, or guided missile launch, revealed for `firing_reveal_ticks`) or an enemy observer spots the facade within `concealment_spot_range`; hostile `Roof` garrisons are spotted at normal sensor range when 3D LOS to the roof is clear (and re-conceal beyond `concealment_spot_range` if demoted to `Interior` when the roof collapses). Hostile garrisons replicate strictly as `ContactObservation` records without leaking enemy `EntityId`s.
- Wire protocol v33 (`MatchSetup.CurrentProtocolVersion = 33`):
  - Adds `EnterBuildingKind = 20` (`EnterBuildingSize = 19`) and `ExitBuildingKind = 21` (`ExitBuildingSize = 14`), wired through `IGameSession`, `ClientSession`, `LocalSession`, `NullSession`, and `SimulationHost`.
  - Extends `OwnUnitObservation` (`UnitSize = 78`) and `ContactObservation` (`ContactSize = 40`) with `int GarrisonStructureId` and `byte GarrisonSlotKind` (+5 bytes each, validating enum bounds and rejecting non-zero `GarrisonSlotKind` with zero `GarrisonStructureId`), and rejects legacy v32 clients with `HandshakeReason.ProtocolVersionMismatch`.
- Stage 2 PR 2.3 (CQB, adjacent-section interior transfers, and rooftop fast-rope insertion) is implemented in `GarrisonSystem`, `FlightSystem`, `BuildingGarrisonView`, and `UnitView` for both `CH-47D` (rear ramp) and `Mi-8MT` (rear clamshell doors), verified by `UrbanDestructionScenarioTests` and `HelicopterFlightRegressionTests`; dynamic `NavigationGrid` rubble traversal remains deferred.

### Building garrisons client presentation and controls (Stage 2, PR 2.2)
- Data-driven `BuildingGarrisonView` (`src/Game.Godot/BuildingGarrisonView.cs`) driven strictly by `ClientReplica.OwnUnits`, `ClientReplica.Contacts`, and `DestructibleBuildingSpec.GarrisonProfile`:
  - Renders window/rubble/rooftop soldier figures through a single shared `MultiMeshInstance3D` (1 draw call) and Variant A X-Ray silhouettes (`NoDepthTest`, unshaded translucent cyan-green, brightened when selected or hovered) for own interior garrisons through a second `MultiMeshInstance3D` (1 draw call, max 2 draw calls across 120 occupied sections, 0 B steady-state allocations).
  - Strict Fog-of-War isolation: hostile `LastKnown` contacts emit no live figures and hostile contacts never render X-Ray silhouettes; hostile figures appear only for `ContactState.Current` garrison contacts.
  - Pre-pooled clickable tactical garrison badges (`3/12`, `3/12 ROOF`, `! INF`, `! ROOF`, `? INF`) projected over occupied/spotted sections; clicking a friendly badge or section selects the garrisoned infantry inside; ground `UnitView`, `ContactView`, and per-unit `RoleBadgeOverlay` entries hide cleanly while garrisoned.
  - `FogOfWarView` elevates observer viewshed height for own garrisoned infantry above the occupied section's observed roofline (updating automatically on entry, exit, Roof toggle, or floor collapse).
  - Tactical controls (`Main.cs`, `ContextActionPanel.cs`): direct RMB on a garrisonable building (or `GARRISON [N]` targeting mode) orders selected infantry into the building with an entrance hover ring; `EXIT BLDG [U]` exits the building; `TO ROOF [Y]` / `INSIDE [Y]` switches between interior floors and rooftop; RMB on a building with spotted hostile garrison contacts targets the enemy contact inside.
  - Playable urban infantry fireteams added to `UrbanDestructionPlaygroundScenario` (4 friendly riflemen in the south courtyard and 2 concealed OPFOR riflemen behind the central panelka).

### Destructible building core, replication, and client presentation (Stage 1, PR 1-3 of 3, protocol v32)
- Authoritative modular building destruction in `Engine.Core` (`DestructibleStructureState.cs`, `BuildingDestructionSystem.cs`, `SideStructureTracker.cs`):
  - Data-driven `StructureDestructionProfile` (`FloorsTotal` up to 8, `FloorHeight`, `RubbleHeight`, `MaxHealth`, `StructuralArmor`, `DustCloudRadius`, `DustCloudHeight`, `DustCloudDurationTicks`) authored in `content/coldwar/units.json` (`buildings`, covered by `ContentHash`) and bound into `MatchSetup.ComputeMapHash` via `DestructibleStructureBinding`, alongside data-driven weapon `structural_damage`.
  - Bounded `WorldState` storage (`MaxDestructibleStructures = 256`) with per-floor packed integrity (`ulong FloorIntegrityPacked`), `FloorBreachMask`, and deterministic progressive upper-floor collapse when a supporting floor fails or section HP reaches 0. Current structure height is derived deterministically from `FloorsStanding` and `StructureDestructionProfile` via `StructureDestructionMath.ComputeCurrentHeight` without replicating `CurrentHeight`.
  - O(1) allocation-free LOS height override (`LineOfSightContext.SetStructureMaxYOverrides` read in `StaticGeometry.TryTraceStructures`, `TryTraceAnyStructure`, and `TryGetContainingStructure`) keeping `StaticGeometry` and `MapHash` immutable.
  - Collapse dust clouds spawn or refresh a single per-section neutral `SmokeVolume` entry via `SmokeSystem` (0 bloom ticks so LOS never flickers on the collapse tick, never evicting active player smoke when full) and open LOS over rubble once dust clears.
  - Direct-fire `AttackGroundCommand` validated at enqueue time (`CombatSystem.CanEnqueueAttackGround` in `Simulation.TryEnqueue` before clearing existing orders, rejecting indirect-fire/anti-air/zero-`structural_damage` weapons cleanly with `Queued: false`), respecting side knowledge in fog of war, auto-clearing pure ground-point shots after one round, and distinguishing `StructureDamaged`, `StructureFloorCollapsed`, and `StructureCollapsed` carrying `CombatEventObservation.StructureId` without leaking hidden shooter origins; plus radial splash integration in `ResolveArtilleryImpact` (`BM-21 Grad`), strict per-side FoW filtering via `SideStructureTracker`, and `PlayerKnowledge.Structures`.
  - Deterministic `WorldState.ComputeStateHash()` covering units, destructible structures, smoke clouds, wrecks, and guided missiles. See `docs/urban-destruction-follow-ups.md` for Stage 1 scope boundaries and Stage 2 plans.
- Wire protocol v32 (`MatchSetup.CurrentProtocolVersion = 32`):
  - Adds `AttackGroundKind = 19` (`AttackGroundSize = 30`: version, kind, sequence, client tick, unit id, 3D target point, optional structure id) wired through `IGameSession.AttackGround`, `ClientSession`, `LocalSession`, `NullSession`, and `SimulationHost`.
  - Extends `SnapshotHeaderSize` to 56 bytes (bytes 22..23 encode `ushort StructureCount`, mission payload shifts to offset 24) and appends up to `MaxStructures = 256` compact `StructureObservation` records (`StructureSize = 8`: `int StructureId`, `byte FloorsStanding`, `byte FloorBreachMask`, `ushort Health`, validating `FloorBreachMask` bits against `FloorsStanding` and omitting `CurrentHeight`) replicated into `ClientReplica.Structures` / `ClientReplica.TryGetStructure`.
  - Replicates `CombatEventKind.StructureDamaged` (9), `StructureFloorCollapsed` (10), and `StructureCollapsed` (11) carrying `StructureId` in `CombatEventObservation.StructureId` while rejecting out-of-range kinds, zero structure IDs on structure events, invalid/duplicate structure IDs, and legacy v31 handshakes with `HandshakeReason.ProtocolVersionMismatch`.
- Modular Soviet Series 1-464 panelka asset, client presentation, and Variant A debris physics (`tools/model-authoring/build_panelka_1_464.py`, `Game.Godot`):
  - Procedural modular GLB (`src/Game.Godot/Assets/Buildings/Panelka1464/panelka_1_464.glb`, validated byte-for-byte by `tools/model-authoring/test_panelka_1_464.py`) exporting 11 single-draw-call merged modules (`Section_Intact_LOD0`, `Section_Intact_LOD1`, `Section_Intact_LOD2`, `Floor_Ground_Intact`, `Floor_Mid_Intact`, `Floor_Breached`, `Roof_Cap`, `Rubble_Mound`, `Debris_Slab_A`, `Debris_Slab_B`, `Debris_Chunk_C`) sharing 1 unified vertex-colored architectural PBR material.
  - `BuildingDestructionView` is data-driven from `StaticGeometry.DestructibleBuildings` (no scenario-name checks), batches all sleeping intact sections in LOD0/LOD1/LOD2 GPU `MultiMesh`es (1 draw call for 120 sections) and all collapsed sections in a `RubbleMultiMesh` (1 draw call), borrows pre-allocated modular floor rigs only for actively damaged sections, gates collapse animations strictly on live `StructureFloorCollapsed`/`StructureCollapsed` events (snapping re-observed ruins cleanly), and syncs coalesced `FogOfWarView.UpdateStructureHeight` and `LineOfSightContext` overrides (`OrderPreviewController.TryRaycast` and `Main`).
  - Variant A cosmetic debris (`DebrisPhysicsPool`): 256 pooled slabs/chunks across 3 GPU `MultiMeshInstance3D` batches with `VisibleInstanceCount` + `CustomAabb` culling, outward wall/perimeter scatter, local client-only RNG, analytic `HeightMap` + rubble-floor bounce with damping and auto-sleep, zero `RigidBody3D`/`PhysicsServer3D` nodes, and zero per-frame allocations.
  - Procedural 3D concrete impact/collapse audio (`BuildingDestructionSoundBank`), `ATTACK GROUND [T]` button and floor-targeting cursor tooltip with destructible structure filtering and `CommandResult` feedback in `ContextActionPanel`/`Main`/`ControlsHelpPanel`, playable `urban-destruction-playground` scenario (`--scenario urban-destruction-playground`), 30-building (120-section) client/server benchmarks (`tests/Benchmarks --building-destruction` and `BuildingDestructionRegressionTests`), and documented asset/runtime budgets in `docs/unit-sources.md`.
- Wire protocol v31 (`MatchSetup.CurrentProtocolVersion = 31`): adds `DeployFlaresKind = 18` (`DeployFlaresSize = 15`), `ContactClassification.AntiAir = 9`, `WeaponPresentationKind.SurfaceToAirMissile = 5`, `CombatEventKind.MissileLaunched = 6`, `CombatEventKind.MissileDetonated = 7`, and `CombatEventKind.FlaresDeployed = 8`; extends `SnapshotHeaderSize` to 54 bytes (adding active missile count), extends `OwnUnitObservation` (`UnitSize = 73`) with `FlareCharges`, `FlareCooldownTicks`, and `CountermeasureFlags`, and appends bounded `GuidedMissileObservation` records (`MissileSize = 31`, `MaxMissiles = 64`) for smooth client-side 3D interpolation (`ClientReplica.SampleMissilePose`). Handshake rejects legacy v30 clients with `HandshakeReason.ProtocolVersionMismatch`.
- Client presentation and audio (`Game.Godot`): 3-LOD 9K35 Strela-10SV visual (`strela10` and `contact_anti_air`) with `TurretYaw`, `GunPitch`, and 4 alternating canister launch anchors (`Launch_01` to `Launch_04`), NATO Air Defense role symbol and `AA` badge, pooled live 3D guided SAM meshes with supersonic Mach-diamond flames and dense sunlit white sky contrails, canister backblast particles, high-altitude proximity HE-Frag flak cloud and shrapnel needle airbursts, shared-ballistics staggered CH-47D magnesium flare salvos with curling white smoke ribbons, procedural SAM launch shriek / staggered M130 flare pop / sky airburst / cockpit missile warning audio, `FLARES [G]` and `AUTO: ON/OFF` HUD controls, `SelectionCard` flare and `MISSILE WARNING` indicators, and the playable `air-defense-playground` scenario (`--scenario air-defense-playground`).

## 22.8. Multi-Weapon Attack Helicopters (Mil Mi-24D Hind-D)

- Data-driven multi-weapon combat slots (`UnitDefinition.SecondaryWeapons`, up to 3 total slots: slot 0 primary + slots 1-2 secondary) loaded by `OpsRules` and stored in zero-allocation `WorldState.CombatState` fields (`SecondaryAmmo1`, `SecondaryReload1`, `SecondaryAmmo2`, `SecondaryReload2`, `ActiveWeaponSlot`, `RocketSalvoRemaining`, `RocketSalvoCooldownTicks`, `RocketSalvoTarget`, `RocketSalvoPodToggle`, `SecondaryAmmoInitialized`), all included in `WorldState.ComputeStateHash()`.
- New weapon presentation kinds: `WeaponPresentationKind.AntiTankGuidedMissile = 10` (optical SACLOS ATGM) and `WeaponPresentationKind.UnguidedAirRocket = 11` (diving air-to-ground unguided rocket pods).
- Combat rules for Mil Mi-24D Hind-D (`mi24d`):
  - Slot 0: `atgm_9m17p_falanga` (4x 9M17P Falanga optical SACLOS ATGM, 1600 m range, 250 m min range, 450 mm HEAT penetration, 165 direct damage, 4.5 m splash radius, 120 structural damage, immune to IR flares). Enforces a single SACLOS guidance channel per launcher (does not launch a second optical ATGM while its own missile is still in flight) and flies real guided missiles on both unit attack and `AttackGround` orders (applying aspect armor penetration, structural damage on buildings/bridges, and radial splash on impact).
  - Slot 1: `rocket_57mm_s5m` (64x 57 mm S-5M rockets in UB-32A-24 pods, 950 m range, 120 m min range, staggered 6-rocket diving ripple salvos via `ArtilleryBallistics.ComputeDirectRocketTrajectory` and `ArtillerySystem`). Active salvos target the snapshot ground aim point captured at salvo start (never peeking hidden `LastKnown` positions), abort immediately on `HoldFire`, order cancellation, grounding, out-of-range, or nose turning off-arc.
  - Slot 2: `mg_12_7mm_yakb` (300-round YakB-12.7 rotary chin turret, 800 m range, `CanTargetAir = true`).
- Combat rules for Bell AH-1S Cobra (`ah1s`, US asymmetric counterpart):
  - Dedicated light gunship (135 HP, 10/6/5 mm armor, `0.95` narrow frontal visual signature, 0 passengers, higher agility 88 deg/s yaw, 12 AN/ALE-39 flares).
  - Slot 0: `atgm_bgm71_tow` (8x BGM-71 TOW optical SACLOS ATGM in dual M65 quad pods, 1750 m range, 200 m min range, 550 mm HEAT penetration, 95 direct damage, 4.5 m splash radius, 95 structural damage, single SACLOS guidance channel per launcher, immune to IR flares).
  - Slot 1: `rocket_70mm_hydra` (38x 70 mm Hydra 70 rockets in dual M261 19-tube pods, 1000 m range, 120 m min range, 4-rocket diving salvos, 40 damage, 11.5 m splash, 85 structural damage).
  - Slot 2: `autocannon_20mm_m197` (750-round 20 mm M197 3-barrel rotary chin turret, 950 m range, 36-18 mm penetration, `CanTargetAir = true`).
  - Target-driven auto-selection conserves ATGMs for armor/anti-air/structures and uses rockets/chin gun against infantry/soft/air targets while honoring `min_range` on both unit attacks and `AttackGround`.
  - Grounded attack helicopters cannot fire air-to-ground ordnance while landed; explicit `Attack` and `AttackGround` orders automatically trigger helicopter takeoff (`HelicopterOrderKind.TakeOff` when within range, or `OrderMove` when pursuing) before engaging.
- Wire protocol v36 (`MatchSetup.CurrentProtocolVersion = 36`, `WireProtocol.UnitSize = 89`): appends `ushort SecondaryAmmo1`, `ushort SecondaryAmmo2`, and `byte ActiveWeaponSlot` (validated `<= 2`) to `OwnUnitObservation` only (contacts never expose enemy ammo or entity IDs). Handshake rejects legacy v35 clients with `HandshakeReason.ProtocolVersionMismatch`.
- Client presentation: `UnitView` binds alternating `AtgmLeft/Right`, `RocketPodLeft/Right`, and chin `Muzzle` anchors; `CombatEffects` renders diving rocket trails and ATGM HEAT impacts; `SelectionCard`, `UnitCommandPanel`, `ContextActionPanel`, `RoleBadgeOverlay`, and `Main` evaluate `OwnUnitObservation.TotalAmmunition` across all weapon slots so secondary weapons remain controllable and visible after ATGMs are expended.
- Playable `attack-heli-playground` scenario (`AttackHelicopterPlaygroundScenario`, 1600 m x 1600 m valley with forested masking ridge, 2x Mi-24D Hind-D, BRDM-2, Soviet assault squad vs US M60A1, M113A1, M163 VADS, M48 Chaparral, and US Riflemen) supported on both client (`--scenario attack-heli-playground`) and dedicated server (`Game.Server`).

## 23. Code rules

- No gameplay logic in Godot nodes.
- No `using Godot` outside `Game.Godot`.
- No LINQ, closures with captures, boxing or per-tick collections in hot paths.
- Every bug fixed from review or play testing ships with a regression test.
- Golden tests: a fixed seed and command log for N ticks must produce a known state hash on the same build.
