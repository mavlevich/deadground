using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;

int port = 7777;
int maxClients = 2;
bool smokeTest = false;
bool battleReport = false;
bool diagnose = false;
bool clash = false;
int battleRuns = 50;
string scenario = "prototype";
ulong? customSeed = null;
bool excludeRecon = false;

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p))
    {
        port = p;
        i++;
    }
    else if (args[i] == "--max-clients" && i + 1 < args.Length && int.TryParse(args[i + 1], out int mc))
    {
        maxClients = mc;
        i++;
    }
    else if (args[i] == "--scenario" && i + 1 < args.Length)
    {
        scenario = args[i + 1].ToLowerInvariant();
        i++;
    }
    else if (args[i] == "--smoke-test")
    {
        smokeTest = true;
    }
    else if (args[i] == "--clash")
    {
        clash = true;
    }
    else if (args[i] == "--battle-report")
    {
        battleReport = true;
    }
    else if (args[i] == "--diagnose")
    {
        diagnose = true;
    }
    else if (args[i] == "--runs" && i + 1 < args.Length && int.TryParse(args[i + 1], out int r))
    {
        battleRuns = r;
        i++;
    }
    else if (args[i] == "--seed" && i + 1 < args.Length && ulong.TryParse(args[i + 1], out ulong s))
    {
        customSeed = s;
        i++;
    }
    else if (args[i] == "--exclude-recon")
    {
        excludeRecon = true;
    }
    else if (args[i] == "--generate-steering-telemetry" && i + 1 < args.Length)
    {
        string outDir = args[i + 1];
        DeadGround.Server.VehicleSteeringTelemetry.GenerateScenarios(outDir);
        return;
    }
}

if (battleReport)
{
    ExecuteBattleReport(battleRuns, excludeRecon);
    return;
}

if (diagnose)
{
    ExecuteDiagnosis(battleRuns, excludeRecon);
    return;
}

string[] validScenarios =
[
    "prototype",
    "visibility",
    "navigation",
    "navigation-large",
    "combat",
    "recon-raid",
    "battle",
    "bridge-crossing",
    "vehicle-traffic",
    "group-move",
    "ustye-ground",
    "ustye-raid",
    "forest-visibility",
    "infantry-playground",
    "infantry-transport",
    "helicopter-playground",
    "attack-heli-playground",
    "artillery-playground",
    "air-defense-playground",
    "sead-playground",
    "urban-destruction-playground",
    "proving-ground"
];

if (!validScenarios.Contains(scenario))
{
    Console.Error.WriteLine($"Unknown scenario '{scenario}'. Valid scenarios: {string.Join(", ", validScenarios)}");
    throw new ArgumentException($"Unknown scenario '{scenario}'. Valid scenarios: {string.Join(", ", validScenarios)}");
}

if (scenario == "recon-raid" || scenario == "ustye-raid")
{
    maxClients = 1;
}

StaticGeometry? scenarioGeometry = scenario switch
{
    "visibility" => VisibilityScenario.CreateStaticGeometry(),
    "navigation" => NavigationScenario.CreateStaticGeometry(),
    "navigation-large" => LargeNavigationScenario.CreateStaticGeometry(),
    "combat" => CombatScenario.CreateStaticGeometry(),
    "recon-raid" => ReconRaidScenario.CreateStaticGeometry(),
    "battle" => BattleScenario.CreateStaticGeometry(),
    "bridge-crossing" => BridgeCrossingScenario.CreateStaticGeometry(),
    "vehicle-traffic" => VehicleTrafficScenario.CreateStaticGeometry(),
    "group-move" => GroupMoveScenario.CreateStaticGeometry(),
    "ustye-ground" => UstyeGroundScenario.CreateStaticGeometry(),
    "ustye-raid" => UstyeRaidScenario.CreateStaticGeometry(),
    "forest-visibility" => ForestVisibilityScenario.CreateStaticGeometry(),
    "infantry-playground" => InfantryPlaygroundScenario.CreateStaticGeometry(),
    "infantry-transport" => InfantryTransportScenario.CreateStaticGeometry(),
    "helicopter-playground" => HelicopterPlaygroundScenario.CreateStaticGeometry(),
    "attack-heli-playground" => AttackHelicopterPlaygroundScenario.CreateStaticGeometry(),
    "artillery-playground" => ArtilleryPlaygroundScenario.CreateStaticGeometry(),
    "air-defense-playground" => AirDefensePlaygroundScenario.CreateStaticGeometry(),
    "sead-playground" => SeadPlaygroundScenario.CreateStaticGeometry(),
    "urban-destruction-playground" => UrbanDestructionPlaygroundScenario.CreateStaticGeometry(),
    "proving-ground" => ProvingGroundScenario.CreateStaticGeometry(),
    "prototype" => null,
    _ => throw new ArgumentException($"Unknown scenario '{scenario}'. Valid scenarios: {string.Join(", ", validScenarios)}")
};

// Scenarios with geometry carry their own map; build it only once.
HeightMap map = scenarioGeometry?.HeightMap ?? HeightMap.CreatePrototype();

MatchSetup setup = scenario switch
{
    "visibility" => VisibilityScenario.CreateMatchSetup(scenarioGeometry!),
    "navigation" => NavigationScenario.CreateMatchSetup(scenarioGeometry!),
    "navigation-large" => LargeNavigationScenario.CreateMatchSetup(scenarioGeometry!),
    "combat" => CombatScenario.CreateMatchSetup(scenarioGeometry!),
    "recon-raid" => ReconRaidScenario.CreateMatchSetup(scenarioGeometry!),
    "battle" => BattleScenario.CreateMatchSetup(scenarioGeometry!),
    "bridge-crossing" => BridgeCrossingScenario.CreateMatchSetup(scenarioGeometry!),
    "vehicle-traffic" => VehicleTrafficScenario.CreateMatchSetup(scenarioGeometry!),
    "group-move" => GroupMoveScenario.CreateMatchSetup(scenarioGeometry!),
    "ustye-ground" => UstyeGroundScenario.CreateMatchSetup(scenarioGeometry!),
    "ustye-raid" => UstyeRaidScenario.CreateMatchSetup(scenarioGeometry!),
    "forest-visibility" => ForestVisibilityScenario.CreateMatchSetup(scenarioGeometry!),
    "infantry-playground" => InfantryPlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "infantry-transport" => InfantryTransportScenario.CreateMatchSetup(scenarioGeometry!),
    "helicopter-playground" => HelicopterPlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "attack-heli-playground" => AttackHelicopterPlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "artillery-playground" => ArtilleryPlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "air-defense-playground" => AirDefensePlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "sead-playground" => SeadPlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "urban-destruction-playground" => UrbanDestructionPlaygroundScenario.CreateMatchSetup(scenarioGeometry!),
    "proving-ground" => ProvingGroundScenario.CreateMatchSetup(scenarioGeometry!),
    "prototype" => PrototypeScenario.CreateMatchSetup(map),
    _ => throw new ArgumentException($"Unknown scenario '{scenario}'. Valid scenarios: {string.Join(", ", validScenarios)}")
};

ulong matchSeed;
if (customSeed.HasValue)
{
    matchSeed = customSeed.Value;
}
else
{
    byte[] seedBytes = new byte[8];
    System.Security.Cryptography.RandomNumberGenerator.Fill(seedBytes);
    matchSeed = BitConverter.ToUInt64(seedBytes);
}

Simulation CreateSimulation(ulong seed = 0)
{
    ulong effectiveSeed = seed != 0 ? seed : matchSeed;
    return scenario switch
    {
        "visibility" => VisibilityScenario.CreateSimulation(scenarioGeometry!),
        "navigation" => NavigationScenario.CreateSimulation(scenarioGeometry!),
        "navigation-large" => LargeNavigationScenario.CreateSimulation(scenarioGeometry!),
        "combat" => CombatScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "recon-raid" => ReconRaidScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "battle" => BattleScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed, clash: clash),
        "bridge-crossing" => BridgeCrossingScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "vehicle-traffic" => VehicleTrafficScenario.CreateSimulation(scenarioGeometry!),
        "group-move" => GroupMoveScenario.CreateSimulation(scenarioGeometry!),
        "ustye-ground" => UstyeGroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "ustye-raid" => UstyeRaidScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "forest-visibility" => ForestVisibilityScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "infantry-playground" => InfantryPlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "infantry-transport" => InfantryTransportScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "helicopter-playground" => HelicopterPlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "attack-heli-playground" => AttackHelicopterPlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "artillery-playground" => ArtilleryPlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "air-defense-playground" => AirDefensePlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "sead-playground" => SeadPlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "urban-destruction-playground" => UrbanDestructionPlaygroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "proving-ground" => ProvingGroundScenario.CreateSimulation(scenarioGeometry!, matchSeed: effectiveSeed),
        "prototype" => PrototypeScenario.Create(map),
        _ => throw new ArgumentException($"Unknown scenario '{scenario}'. Valid scenarios: {string.Join(", ", validScenarios)}")
    };
}

if (smokeTest)
{
    using LocalSession session = new(CreateSimulation(1337UL));
    if (scenario == "visibility")
    {
        for (int i = 0; i < 40; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Tick != 40 || session.Replica.OwnUnits.Length != 2)
            throw new InvalidOperationException("Visibility smoke test failed.");
        Console.WriteLine($"VISIBILITY_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} contacts={session.Replica.ContactCount}");
        return;
    }
    if (scenario == "navigation")
    {
        for (int i = 0; i < 40; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Tick != 40 || session.Replica.OwnUnits.Length != 3)
            throw new InvalidOperationException("Navigation smoke test failed.");
        Console.WriteLine($"NAVIGATION_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length}");
        return;
    }
    if (scenario == "navigation-large")
    {
        for (int i = 0; i < 40; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Tick != 40 || session.Replica.OwnUnits.Length != 3)
            throw new InvalidOperationException("Navigation-large smoke test failed.");

        Vector2 startPos = session.Replica.OwnUnits[0].Position;
        EntityId reconId = session.Replica.OwnUnits[0].Id;
        session.Move(reconId, new Vector2(300f, 300f));
        for (int i = 0; i < 30; i++) session.Advance(1d / Simulation.TickRate);

        Vector2 movedPos = session.Replica.OwnUnits[0].Position;
        bool hasMoved = Vector2.Distance(startPos, movedPos) > 1.0f;
        if (!hasMoved)
            throw new InvalidOperationException("Navigation-large unit movement failed.");

        Console.WriteLine($"NAVIGATION_LARGE_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} moved={hasMoved} nav_status={session.Replica.OwnUnits[0].NavStatus}");
        return;
    }

    if (scenario == "combat")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 4 || session.Replica.ContactCount == 0)
            throw new InvalidOperationException("Combat smoke test initial detection failed.");

        EntityId tankId = default;
        for (int i = 0; i < session.Replica.OwnUnits.Length; i++)
        {
            if (session.Replica.OwnUnits[i].Ammunition > 0)
            {
                tankId = session.Replica.OwnUnits[i].Id;
                break;
            }
        }
        ContactId targetContact = session.Replica.Contacts[0].Id;
        bool attacked = session.Attack(tankId, targetContact);
        if (!attacked) throw new InvalidOperationException("Failed to issue attack command.");

        for (int i = 0; i < 100; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Tick != 120)
            throw new InvalidOperationException("Combat smoke test tick mismatch.");

        Console.WriteLine($"COMBAT_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} contacts={session.Replica.ContactCount}");
        return;
    }

    if (scenario == "battle")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != BattleScenario.UnitsPerSide || session.Replica.ContactCount != 0)
            throw new InvalidOperationException("Battle smoke test: the sides must start out of sight.");
        if (session.Mission.Status != MissionStatus.InProgress)
            throw new InvalidOperationException("Battle smoke test: initial mission status mismatch.");

        EntityId mover = session.Replica.OwnUnits[0].Id;
        Vector2 from = session.Replica.OwnUnits[0].Position;
        session.Move(mover, from + new Vector2(0f, -200f));
        for (int i = 0; i < 100; i++) session.Advance(1d / Simulation.TickRate);
        Vector2 to = session.Replica.SamplePosition(mover, session.Replica.LatestTick);
        if (session.Tick != 120 || Vector2.Distance(from, to) < 10f)
            throw new InvalidOperationException("Battle smoke test: the unit did not move.");

        Console.WriteLine($"BATTLE_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} moved={Vector2.Distance(from, to):F1}");
        return;
    }

    if (scenario == "recon-raid")
    {
        for (int i = 0; i < 40; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Tick != 40 || session.Replica.OwnUnits.Length != 3)
            throw new InvalidOperationException("Recon-raid smoke test initial units check failed.");
        if (session.Mission.Status != MissionStatus.InProgress)
            throw new InvalidOperationException("Recon-raid smoke test initial mission status mismatch.");

        Console.WriteLine($"RECON_RAID_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} mission_status={session.Mission.Status}");
        return;
    }

    if (scenario == "ustye-raid")
    {
        for (int i = 0; i < 150; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Tick != 150 || session.Replica.OwnUnits.Length != 3)
            throw new InvalidOperationException("Ustye-raid smoke test initial units check failed.");
        if (session.Mission.Status != MissionStatus.InProgress)
            throw new InvalidOperationException("Ustye-raid smoke test initial mission status mismatch.");

        Console.WriteLine($"USTYE_RAID_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} mission_status={session.Mission.Status}");
        return;
    }

    if (scenario == "forest-visibility")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 5)
            throw new InvalidOperationException("Forest-visibility smoke test: expected 5 own units.");

        Console.WriteLine($"FOREST_VISIBILITY_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length}");
        return;
    }

    if (scenario == "infantry-playground")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 4)
            throw new InvalidOperationException($"Infantry-playground smoke test: expected 4 own units, got {session.Replica.OwnUnits.Length}.");

        EntityId mover = session.Replica.OwnUnits[0].Id;
        Vector2 startPos = session.Replica.OwnUnits[0].Position;
        session.Move(mover, startPos + new Vector2(30f, 0f));
        for (int i = 0; i < 80; i++) session.Advance(1d / Simulation.TickRate);
        Vector2 endPos = session.Replica.SamplePosition(mover, session.Replica.LatestTick);
        if (Vector2.Distance(startPos, endPos) < 2f)
            throw new InvalidOperationException($"Infantry-playground smoke test: unit did not move. start={startPos} end={endPos}");

        Console.WriteLine($"INFANTRY_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} moved={Vector2.Distance(startPos, endPos):F1}");
        return;
    }

    if (scenario == "infantry-transport")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 5)
            throw new InvalidOperationException($"Infantry-transport smoke test: expected 5 own units, got {session.Replica.OwnUnits.Length}.");

        EntityId transportId = session.Replica.OwnUnits[0].Id;
        EntityId riflemanId = session.Replica.OwnUnits[1].Id;
        bool boardQueued = session.BoardTransport(riflemanId, transportId);
        for (int i = 0; i < 80; i++) session.Advance(1d / Simulation.TickRate);

        OwnUnitObservation transObs = session.Replica.OwnUnits[0];
        OwnUnitObservation rifleman = session.Replica.OwnUnits[1];
        if (rifleman.ContainerId != transportId)
            throw new InvalidOperationException($"Infantry-transport smoke test: rifleman failed to board. queued={boardQueued} transCap={transObs.PassengerCapacity} transCount={transObs.PassengerCount} riflemanCont={rifleman.ContainerId} riflePos={rifleman.Position} transPos={transObs.Position} dist={Vector2.Distance(rifleman.Position, transObs.Position)}");

        session.Disembark(transportId, new Vector2(128f, 218f));
        for (int i = 0; i < 200; i++)
        {
            session.Advance(1d / Simulation.TickRate);
            rifleman = session.Replica.OwnUnits[1];
            if (rifleman.ContainerId == default)
                break;
        }

        rifleman = session.Replica.OwnUnits[1];
        if (rifleman.ContainerId != default)
            throw new InvalidOperationException($"Infantry-transport smoke test: rifleman failed to disembark. container={rifleman.ContainerId}");

        Console.WriteLine($"INFANTRY_TRANSPORT_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} board_disembark=true");
        return;
    }

    if (scenario == "helicopter-playground")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 9)
            throw new InvalidOperationException($"Helicopter-playground smoke test: expected 9 own units, got {session.Replica.OwnUnits.Length}.");

        EntityId heliId = session.Replica.OwnUnits[0].Id;
        session.Move(heliId, HelicopterPlaygroundScenario.SouthLandingZone);
        for (int i = 0; i < 200; i++) session.Advance(1d / Simulation.TickRate);
        if (!session.Replica.TryGetOwnUnit(heliId, out OwnUnitObservation heliObs) ||
            heliObs.FlightPhase != FlightPhase.Airborne ||
            heliObs.Altitude < 10f)
        {
            throw new InvalidOperationException($"Helicopter-playground smoke test: Chinook did not take off and fly. phase={heliObs.FlightPhase} alt={heliObs.Altitude:F1}");
        }

        Console.WriteLine($"HELICOPTER_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} alt={heliObs.Altitude:F1}");
        return;
    }

    if (scenario == "artillery-playground")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 4)
            throw new InvalidOperationException($"Artillery-playground smoke test: expected 4 own units, got {session.Replica.OwnUnits.Length}.");

        EntityId gradId = session.Replica.OwnUnits[0].Id;
        int ammoBefore = session.Replica.OwnUnits[0].Ammunition;
        bool ordered = session.FireMission(gradId, ArtilleryPlaygroundScenario.TargetCampCenter);
        if (!ordered)
            throw new InvalidOperationException("Artillery-playground smoke test: failed to issue fire mission.");

        int launchesSeen = 0;
        int impactsSeen = 0;
        uint lastEvId = 0;
        for (int i = 0; i < 500; i++)
        {
            session.Advance(1d / Simulation.TickRate);
            ReadOnlySpan<CombatEventObservation> events = session.Replica.Events;
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].EventId <= lastEvId) continue;
                lastEvId = events[e].EventId;
                if (events[e].Kind == CombatEventKind.RocketLaunched) launchesSeen++;
                else if (events[e].Kind == CombatEventKind.ArtilleryImpact) impactsSeen++;
            }
        }

        if (!session.Replica.TryGetOwnUnit(gradId, out OwnUnitObservation gradObs) ||
            gradObs.Ammunition >= ammoBefore ||
            launchesSeen < 10 ||
            impactsSeen < 10)
        {
            throw new InvalidOperationException(
                $"Artillery-playground smoke test failed: ammo={gradObs.Ammunition}/{ammoBefore} launches={launchesSeen} impacts={impactsSeen}");
        }

        Console.WriteLine($"ARTILLERY_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} launches={launchesSeen} impacts={impactsSeen} ammo_remaining={gradObs.Ammunition}");
        return;
    }

    if (scenario == "air-defense-playground")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 8)
            throw new InvalidOperationException($"Air-defense-playground smoke test: expected 8 own units, got {session.Replica.OwnUnits.Length}.");

        EntityId alphaChinookId = session.Replica.OwnUnits[0].Id;
        int launchesSeen = 0;
        int flaresSeen = 0;
        int detonationsSeen = 0;
        int maxActiveMissiles = 0;
        uint lastEvId = 0;
        for (int i = 0; i < 320; i++)
        {
            session.Advance(1d / Simulation.TickRate);
            if (session.Replica.MissileCount > maxActiveMissiles)
                maxActiveMissiles = session.Replica.MissileCount;

            ReadOnlySpan<CombatEventObservation> events = session.Replica.Events;
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].EventId <= lastEvId) continue;
                lastEvId = events[e].EventId;
                if (events[e].Kind == CombatEventKind.MissileLaunched) launchesSeen++;
                else if (events[e].Kind == CombatEventKind.FlaresDeployed) flaresSeen++;
                else if (events[e].Kind == CombatEventKind.MissileDetonated) detonationsSeen++;
            }
        }

        if (launchesSeen < 1 || flaresSeen < 1 || detonationsSeen < 1 || maxActiveMissiles < 1)
        {
            throw new InvalidOperationException(
                $"Air-defense-playground smoke test failed: launches={launchesSeen} flares={flaresSeen} detonations={detonationsSeen} max_missiles={maxActiveMissiles}");
        }

        Console.WriteLine($"AIR_DEFENSE_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} launches={launchesSeen} flares={flaresSeen} detonations={detonationsSeen} max_missiles={maxActiveMissiles} alpha_id={alphaChinookId.Value}");
        return;
    }

    if (scenario == "urban-destruction-playground")
    {
        for (int i = 0; i < 10; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 13)
            throw new InvalidOperationException($"Urban-destruction-playground smoke test: expected 13 own units, got {session.Replica.OwnUnits.Length}.");

        EntityId t62West = session.Replica.OwnUnits[0].Id;
        EntityId t62East = session.Replica.OwnUnits[1].Id;
        session.AttackGround(t62West, new Vector3(494f, 3.5f, 512f), new StructureId(102));
        session.AttackGround(t62East, new Vector3(506f, 3.5f, 512f), new StructureId(103));

        bool collapsed = false;
        for (int i = 0; i < 1800; i++)
        {
            session.Advance(1d / Simulation.TickRate);
            if (session.Replica.TryGetStructure(new StructureId(102), out StructureObservation s102) && s102.FloorsStanding == 0)
            {
                collapsed = true;
                break;
            }
        }

        if (!collapsed)
            throw new InvalidOperationException("Urban-destruction-playground smoke test failed: panelka section 102 did not collapse.");

        Console.WriteLine($"URBAN_DESTRUCTION_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} structures={session.Replica.StructureCount}");
        return;
    }

    if (scenario == "proving-ground")
    {
        for (int i = 0; i < 20; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length < 30)
            throw new InvalidOperationException($"Proving-ground smoke test: expected >=30 own units, got {session.Replica.OwnUnits.Length}.");
        Console.WriteLine($"PROVING_GROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} contacts={session.Replica.ContactCount}");
        return;
    }

    if (scenario == "sead-playground")
    {
        for (int i = 0; i < 40; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length < 9)
            throw new InvalidOperationException($"Sead-playground smoke test: expected >=9 own units, got {session.Replica.OwnUnits.Length}.");
        if (session.Replica.ContactCount < 6)
            throw new InvalidOperationException($"Sead-playground smoke test: expected >=6 spotted OPFOR AA contacts, got {session.Replica.ContactCount}.");
        Console.WriteLine($"SEAD_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} contacts={session.Replica.ContactCount}");
        return;
    }

    if (scenario == "bridge-crossing")
    {
        for (int i = 0; i < 10; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 3)
            throw new InvalidOperationException("Bridge-crossing smoke test initial units check failed.");

        EntityId tankId = session.Replica.OwnUnits[0].Id;
        Vector2 startPos = session.Replica.OwnUnits[0].Position;
        session.Move(tankId, new Vector2(160f, 100f));

        bool enteredBridge = false;
        bool crossedToEastBank = false;
        float minHeightOnBridge = float.MaxValue;

        for (int i = 0; i < 550; i++)
        {
            session.Advance(1d / Simulation.TickRate);
            Vector2 pos = session.Replica.SamplePosition(tankId, session.Replica.LatestTick);
            uint surface = session.Replica.SampleSupportSurface(tankId);
            float height = scenarioGeometry!.GetSurfaceHeight(pos, surface);

            if (surface == 1u)
            {
                enteredBridge = true;
                if (height < minHeightOnBridge)
                {
                    minHeightOnBridge = height;
                }
            }

            if (pos.X >= 150f && surface == 0u)
            {
                crossedToEastBank = true;
                break;
            }
        }

        if (!enteredBridge)
            throw new InvalidOperationException("Bridge-crossing smoke test failed: tank never entered bridge deck.");
        if (!crossedToEastBank)
            throw new InvalidOperationException("Bridge-crossing smoke test failed: tank did not cross to east bank.");
        if (minHeightOnBridge < 3.8f)
            throw new InvalidOperationException($"Bridge-crossing smoke test failed: tank height dropped to {minHeightOnBridge:F2}m on bridge deck.");

        Console.WriteLine($"BRIDGE_CROSSING_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} start={startPos.X:F0} crossed_to_east_bank=true");
        return;
    }

    if (scenario == "group-move")
    {
        for (int i = 0; i < 10; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length < 10)
            throw new InvalidOperationException("Group-move smoke test: expected at least 10 units.");

        EntityId[] group = new EntityId[10];
        Vector2[] startPositions = new Vector2[10];
        for (int i = 0; i < 10; i++)
        {
            group[i] = session.Replica.OwnUnits[i].Id;
            startPositions[i] = session.Replica.OwnUnits[i].Position;
        }

        Vector2 target = new(40f, 80f);
        bool commanded = session.GroupMove(group, target);
        if (!commanded) throw new InvalidOperationException("Group-move smoke test failed to issue group move.");

        for (int i = 0; i < 120; i++) session.Advance(1d / Simulation.TickRate);
        if (session.LastGroupMoveResult is not { Placed.Length: 10 })
            throw new InvalidOperationException("Group-move smoke test: group move result missing or incomplete.");

        int movedCount = 0;
        for (int i = 0; i < 10; i++)
        {
            Vector2 currentPos = session.Replica.SamplePosition(group[i], session.Replica.LatestTick);
            if (Vector2.Distance(currentPos, startPositions[i]) > 2.0f)
            {
                movedCount++;
            }
        }

        if (movedCount < 10)
            throw new InvalidOperationException($"Group-move smoke test: only {movedCount}/10 units moved.");

        Console.WriteLine($"GROUP_MOVE_SMOKE_OK tick={session.Tick} placed={session.LastGroupMoveResult.Value.Placed.Length} moved={movedCount} own_units={session.Replica.OwnUnits.Length}");
        return;
    }

    if (scenario == "ustye-ground")
    {
        for (int i = 0; i < 10; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 6)
            throw new InvalidOperationException("Ustye-ground smoke test: expected 6 Soviet units.");

        EntityId mover = session.Replica.OwnUnits[0].Id;
        Vector2 startPos = session.Replica.OwnUnits[0].Position;
        session.Move(mover, startPos + new Vector2(40f, 0f));
        for (int i = 0; i < 130; i++) session.Advance(1d / Simulation.TickRate);
        Vector2 endPos = session.Replica.SamplePosition(mover, session.Replica.LatestTick);
        if (Vector2.Distance(startPos, endPos) < 5f)
            throw new InvalidOperationException($"Ustye-ground smoke test: unit did not move. start={startPos} end={endPos}");

        Console.WriteLine($"USTYE_GROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} moved={Vector2.Distance(startPos, endPos):F1}");
        return;
    }

    if (scenario == "attack-heli-playground")
    {
        for (int i = 0; i < 10; i++) session.Advance(1d / Simulation.TickRate);
        if (session.Replica.OwnUnits.Length != 7)
            throw new InvalidOperationException($"Attack-heli-playground smoke test: expected 7 Soviet units, got {session.Replica.OwnUnits.Length}.");

        EntityId hindAlpha = session.Replica.OwnUnits[0].Id;
        session.OrderHelicopter(hindAlpha, HelicopterOrderKind.SetAltitudeBand, AltitudeBand.High);
        for (int i = 0; i < 60; i++) session.Advance(1d / Simulation.TickRate);
        if (!session.Replica.TryGetOwnUnit(hindAlpha, out OwnUnitObservation hindAfter) || hindAfter.Altitude < 25f)
            throw new InvalidOperationException("Attack-heli-playground smoke test: Hind Alpha did not climb to High altitude.");

        Console.WriteLine($"ATTACK_HELI_PLAYGROUND_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} alt={hindAfter.Altitude:F1}");
        return;
    }

    EntityId first = session.Replica.OwnUnits[0].Id;
    Vector2 start = session.Replica.OwnUnits[0].Position;
    for (int i = 0; i < session.Replica.OwnUnits.Length; i++)
    {
        OwnUnitObservation unit = session.Replica.OwnUnits[i];
        session.Move(unit.Id, unit.Position + new Vector2(0, 60));
    }
    for (int i = 0; i < 120; i++) session.Advance(1d / Simulation.TickRate);
    Vector2 end = session.Replica.SamplePosition(first, session.Replica.LatestTick);
    if (session.Tick != 120 || session.Replica.OwnUnits.Length != 12 || end.Y <= start.Y)
        throw new InvalidOperationException("M0 smoke test failed.");
    Console.WriteLine($"M0_SMOKE_OK tick={session.Tick} own_units={session.Replica.OwnUnits.Length} start={start} end={end}");
    return;
}

using LiteNetLibServerTransport transport = LiteNetLibTransport.CreateServer(port, maxClients);
int reservedBotPlayer = (scenario == "recon-raid" || scenario == "ustye-raid") ? 2 : 0;
using SimulationHost host = new(CreateSimulation(), transport, setup, reservedBotPlayer);

using CancellationTokenSource cancellation = new();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };

Console.WriteLine($"Dead Ground dedicated server listening on UDP port {transport.Port}.");
Console.WriteLine($"Max players: {maxClients}. 20 Hz simulation, 10 Hz snapshots.");
Console.WriteLine($"Protocol: {setup.ProtocolVersion}, MapHash: {setup.MapHash:X16}, ContentHash: {setup.ContentHash:X16}, RuleSet: {setup.RuleSetId}.");
Console.WriteLine($"MatchSeed: {matchSeed}");
Console.WriteLine("Ctrl+C to stop.");

using PeriodicTimer timer = new(TimeSpan.FromSeconds(1d / Simulation.TickRate));
ElapsedTimeClock clock = new();
int nextReportTick = Simulation.TickRate;

try
{
    while (await timer.WaitForNextTickAsync(cancellation.Token))
    {
        host.Advance(clock.ReadSeconds());
        if (host.Tick >= nextReportTick)
        {
            Console.WriteLine($"tick={host.Tick} players={host.ConnectedPlayerCount} tick_ms={host.LastTickMilliseconds:F3} alloc={host.LastTickAllocatedBytes} backlog_s={host.PendingSeconds:F3} bytes_sent={host.BytesSent}");
            nextReportTick = host.Tick + Simulation.TickRate;
        }
    }
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.WriteLine("Server shutting down.");
}

static void ExecuteBattleReport(int runs, bool excludeRecon)
{
    string reconNote = excludeRecon ? " (Recon Pair Excluded)" : " (Full Order with Recon Pair)";
    Console.WriteLine($"Running battle report{reconNote}: {runs} runs per placement ({runs * 2} matches total)...");

    BattleBatchStats standard = RunPlacementBatch(runs, swapSides: false, excludeRecon);
    BattleBatchStats swapped = RunPlacementBatch(runs, swapSides: true, excludeRecon);

    PrintReport($"Standard Placement (Soviet SW -> NE, US NE -> SW){reconNote}", standard);
    PrintReport($"Swapped Placement (Soviet NE -> SW, US SW -> NE){reconNote}", swapped);

    float sovOverallWinPct = (float)(standard.SovietWins + swapped.SovietWins) / (runs * 2) * 100f;
    float usOverallWinPct = (float)(standard.UsWins + swapped.UsWins) / (runs * 2) * 100f;
    float drawOverallPct = (float)(standard.Draws + swapped.Draws) / (runs * 2) * 100f;

    Console.WriteLine($"=== COMBINED SUMMARY{reconNote.ToUpperInvariant()} ===");
    Console.WriteLine($"Total Matches: {runs * 2}");
    Console.WriteLine($"Soviet Overall Win Rate: {sovOverallWinPct:F1}%");
    Console.WriteLine($"US Overall Win Rate:     {usOverallWinPct:F1}%");
    Console.WriteLine($"Draw Overall Rate:       {drawOverallPct:F1}%");
}

static BattleBatchStats RunPlacementBatch(int runs, bool swapSides, bool excludeRecon)
{
    BattleBatchStats stats = new() { Runs = runs, ExcludeRecon = excludeRecon };
    StaticGeometry geometry = BattleScenario.CreateStaticGeometry();
    UnitCatalog catalog = ScenarioContent.LoadCatalog("battle");
    OpsCombatCatalog combatCatalog = new(catalog);

    for (int r = 0; r < runs; r++)
    {
        ulong seed = 1000UL + (ulong)r * 1013904223UL;
        using Simulation sim = BattleScenario.CreateSimulation(geometry, catalog, seed, swapSides, excludeRecon);

        OpsRules rules = (OpsRules)sim.Rules;
        CombatSystem combat = rules.FindSystem<CombatSystem>()!;
        DetectionSystem detection = rules.FindSystem<DetectionSystem>()!;
        WorldState world = sim.World;

        Vector2 p1Target = swapSides ? BattleScenario.SovietStart : BattleScenario.UsStart;
        Vector2 p2Target = swapSides ? BattleScenario.UsStart : BattleScenario.SovietStart;

        for (int i = 0; i < world.Count; i++)
        {
            UnitState unit = world.GetUnitAt(i);
            Vector2 dest = unit.Owner == 1 ? p1Target : p2Target;
            sim.TryEnqueue(unit.Owner, new MoveCommand((uint)(i + 1), 0, unit.Id, dest));
        }

        int maxTicks = 20 * 60 * 10; // 10 minutes at 20 Hz
        int firstContactTick = -1;
        int initialP1 = 0;
        int initialP2 = 0;
        for (int i = 0; i < world.Count; i++)
        {
            if (world.GetUnitAt(i).Owner == 1) initialP1++;
            else if (world.GetUnitAt(i).Owner == 2) initialP2++;
        }

        HashSet<uint> seenShotEvents = new();
        int pens = 0;
        int defs = 0;
        int misses = 0;

        int finalP1Remaining = initialP1;
        int finalP2Remaining = initialP2;
        int durationTicks = maxTicks;

        for (int tick = 1; tick <= maxTicks; tick++)
        {
            sim.Step();

            for (int p = 1; p <= 2; p++)
            {
                ReadOnlySpan<CombatEventObservation> events = combat.GetEvents(p);
                for (int e = 0; e < events.Length; e++)
                {
                    if (events[e].Kind == CombatEventKind.ShotFired && seenShotEvents.Add(events[e].EventId))
                    {
                        switch (events[e].Result)
                        {
                            case HitResult.Penetrated: pens++; break;
                            case HitResult.Deflected: defs++; break;
                            case HitResult.Miss: misses++; break;
                        }
                    }
                }
            }

            if (firstContactTick < 0)
            {
                if (detection.GetTracker(1).Contacts.Length > 0 || detection.GetTracker(2).Contacts.Length > 0)
                {
                    firstContactTick = tick;
                }
            }

            if (firstContactTick > 0 && tick >= firstContactTick && (tick % 20 == 0))
            {
                for (int u = 0; u < world.Count; u++)
                {
                    UnitState unit = world.GetUnitAt(u);
                    SideContactTracker tracker = detection.GetTracker(unit.Owner);
                    if (tracker.Contacts.Length > 0)
                    {
                        bool hasTargetInSight = false;
                        if (combatCatalog.TryGetProfile(unit.Definition, out UnitCombatProfile prof) && prof.Weapon is not null &&
                            world.TryGetCombatState(unit.Id, out WorldState.CombatState cs))
                        {
                            hasTargetInSight = combat.HasEligibleAutoFireTarget(unit, prof.Weapon, cs, tracker, world);
                        }

                        if (hasTargetInSight)
                        {
                            if (unit.Moving)
                            {
                                sim.TryEnqueue(unit.Owner, new MoveCommand((uint)(10000 + tick * 50 + u), tick, unit.Id, unit.Position));
                            }
                        }
                        else
                        {
                            if (!unit.Moving)
                            {
                                Vector2 dest = unit.Owner == 1 ? p1Target : p2Target;
                                sim.TryEnqueue(unit.Owner, new MoveCommand((uint)(10000 + tick * 50 + u), tick, unit.Id, dest));
                            }
                        }
                    }
                }
            }

            int p1Remaining = 0;
            int p2Remaining = 0;
            for (int u = 0; u < world.Count; u++)
            {
                UnitState unit = world.GetUnitAt(u);
                if (unit.Owner == 1) p1Remaining++;
                else if (unit.Owner == 2) p2Remaining++;
            }

            if (p1Remaining == 0 || p2Remaining == 0)
            {
                finalP1Remaining = p1Remaining;
                finalP2Remaining = p2Remaining;
                durationTicks = tick;
                break;
            }
        }

        if (finalP1Remaining > finalP2Remaining) stats.SovietWins++;
        else if (finalP2Remaining > finalP1Remaining) stats.UsWins++;
        else stats.Draws++;

        stats.TotalDurationTicks += durationTicks;
        stats.TotalSovietLosses += (initialP1 - finalP1Remaining);
        stats.TotalUsLosses += (initialP2 - finalP2Remaining);
        stats.TotalShotsFired += combat.TotalShotsFired;
        stats.TotalPenetrations += pens;
        stats.TotalDeflections += defs;
        stats.TotalMisses += misses;

        if (combat.FirstShotTick >= 0)
        {
            stats.FirstShotRuns++;
            stats.TotalFirstShotDistance += combat.FirstShotDistance;
        }

        if (combat.KillCount > 0)
        {
            stats.FirstKillRuns++;
            stats.TotalTimeToFirstKillSeconds += combat.Kills[0].Tick * Simulation.TickSeconds;
        }

        for (int k = 0; k < combat.KillCount; k++)
        {
            CombatKillRecord kill = combat.Kills[k];
            string killerType = catalog.Units[kill.KillerDefinition].Id;
            string victimType = catalog.Units[kill.VictimDefinition].Id;
            var key = (killerType, victimType);
            stats.KillsByShooterAndVictim[key] = stats.KillsByShooterAndVictim.GetValueOrDefault(key) + 1;
        }

        for (int u = 0; u < world.Count; u++)
        {
            UnitState unit = world.GetUnitAt(u);
            string type = catalog.Units[unit.Definition].Id;
            stats.TotalSurvivorsByType[type] = stats.TotalSurvivorsByType.GetValueOrDefault(type) + 1;
        }
    }

    return stats;
}

static void PrintReport(string placementName, BattleBatchStats stats)
{
    float sovWinPct = (float)stats.SovietWins / stats.Runs * 100f;
    float usWinPct = (float)stats.UsWins / stats.Runs * 100f;
    float drawPct = (float)stats.Draws / stats.Runs * 100f;
    float avgDurationSec = (float)stats.TotalDurationTicks / stats.Runs * Simulation.TickSeconds;
    float avgShots = (float)stats.TotalShotsFired / stats.Runs;
    int unitsPerSide = stats.ExcludeRecon ? 5 : 6;
    float avgSovietLosses = (float)stats.TotalSovietLosses / stats.Runs;
    float avgUsLosses = (float)stats.TotalUsLosses / stats.Runs;
    long totalHits = stats.TotalPenetrations + stats.TotalDeflections + stats.TotalMisses;

    float penPct = totalHits > 0 ? (float)stats.TotalPenetrations / totalHits * 100f : 0f;
    float defPct = totalHits > 0 ? (float)stats.TotalDeflections / totalHits * 100f : 0f;
    float missPct = totalHits > 0 ? (float)stats.TotalMisses / totalHits * 100f : 0f;

    float avgFirstShotDist = stats.FirstShotRuns > 0 ? (float)(stats.TotalFirstShotDistance / stats.FirstShotRuns) : 0f;
    float avgTimeToFirstKill = stats.FirstKillRuns > 0 ? (float)(stats.TotalTimeToFirstKillSeconds / stats.FirstKillRuns) : 0f;

    Console.WriteLine($"--- {placementName} ---");
    Console.WriteLine($"Runs: {stats.Runs}");
    Console.WriteLine($"Soviet Wins: {stats.SovietWins} ({sovWinPct:F1}%)");
    Console.WriteLine($"US Wins:     {stats.UsWins} ({usWinPct:F1}%)");
    Console.WriteLine($"Draws:       {stats.Draws} ({drawPct:F1}%)");
    Console.WriteLine($"Avg Duration: {avgDurationSec:F1}s");
    Console.WriteLine($"First Shot Range: {avgFirstShotDist:F1}m, Time to First Kill: {avgTimeToFirstKill:F1}s");
    Console.WriteLine($"Avg Shots Fired: {avgShots:F1} (Total: {stats.TotalShotsFired})");
    Console.WriteLine($"Hits: Penetrations {stats.TotalPenetrations} ({penPct:F1}%), Deflections {stats.TotalDeflections} ({defPct:F1}%), Misses {stats.TotalMisses} ({missPct:F1}%)");
    Console.WriteLine($"Avg Losses: Soviet {avgSovietLosses:F2} / {unitsPerSide}, US {avgUsLosses:F2} / {unitsPerSide}");

    Console.WriteLine("Survivors by Type (avg per match):");
    string[] sovTypes = stats.ExcludeRecon ? ["t62", "btr70"] : ["t62", "btr70", "brdm2"];
    string[] usTypes = stats.ExcludeRecon ? ["m60a1", "m113a1"] : ["m60a1", "m113a1", "m151a2"];

    Console.Write("  Soviet: ");
    for (int i = 0; i < sovTypes.Length; i++)
    {
        string t = sovTypes[i];
        float avg = stats.TotalSurvivorsByType.TryGetValue(t, out int count) ? (float)count / stats.Runs : 0f;
        Console.Write($"{t}: {avg:F2}  ");
    }
    Console.WriteLine();

    Console.Write("  US:     ");
    for (int i = 0; i < usTypes.Length; i++)
    {
        string t = usTypes[i];
        float avg = stats.TotalSurvivorsByType.TryGetValue(t, out int count) ? (float)count / stats.Runs : 0f;
        Console.Write($"{t}: {avg:F2}  ");
    }
    Console.WriteLine();

    Console.WriteLine("Kills by Shooter -> Victim:");
    foreach (var kvp in stats.KillsByShooterAndVictim.OrderByDescending(k => k.Value))
    {
        float avg = (float)kvp.Value / stats.Runs;
        Console.WriteLine($"  {kvp.Key.Killer,-8} -> {kvp.Key.Victim,-8} : {kvp.Value,4} total ({avg:F2} per match)");
    }
    Console.WriteLine();
}

static void ExecuteDiagnosis(int runs, bool excludeRecon)
{
    string reconNote = excludeRecon ? " (Recon Pair Excluded)" : " (Full Order with Recon Pair)";
    Console.WriteLine($"Running diagnosis{reconNote}: {runs} runs per placement ({runs * 2} matches total)...");

    DiagnosisStats standard = RunDiagnosisBatch(runs, swapSides: false, excludeRecon);
    DiagnosisStats swapped = RunDiagnosisBatch(runs, swapSides: true, excludeRecon);

    PrintDiagnosisReport($"Standard Placement (Soviet SW -> NE, US NE -> SW){reconNote}", standard);
    PrintDiagnosisReport($"Swapped Placement (Soviet NE -> SW, US SW -> NE){reconNote}", swapped);

    DiagnosisStats combined = CombineDiagnosis(standard, swapped);
    PrintDiagnosisReport($"Combined Placement Summary{reconNote}", combined);
}

static DiagnosisStats RunDiagnosisBatch(int runs, bool swapSides, bool excludeRecon)
{
    DiagnosisStats stats = new() { Runs = runs, ExcludeRecon = excludeRecon };
    StaticGeometry geometry = BattleScenario.CreateStaticGeometry();
    UnitCatalog catalog = ScenarioContent.LoadCatalog("battle");
    OpsCombatCatalog combatCatalog = new(catalog);

    for (int r = 0; r < runs; r++)
    {
        ulong seed = 1000UL + (ulong)r * 1013904223UL;
        using Simulation sim = BattleScenario.CreateSimulation(geometry, catalog, seed, swapSides, excludeRecon);

        OpsRules rules = (OpsRules)sim.Rules;
        CombatSystem combat = rules.FindSystem<CombatSystem>()!;
        DetectionSystem detection = rules.FindSystem<DetectionSystem>()!;
        WorldState world = sim.World;

        Vector2 p1Target = swapSides ? BattleScenario.SovietStart : BattleScenario.UsStart;
        Vector2 p2Target = swapSides ? BattleScenario.UsStart : BattleScenario.SovietStart;

        for (int i = 0; i < world.Count; i++)
        {
            UnitState unit = world.GetUnitAt(i);
            Vector2 dest = unit.Owner == 1 ? p1Target : p2Target;
            sim.TryEnqueue(unit.Owner, new MoveCommand((uint)(i + 1), 0, unit.Id, dest));
        }

        int maxTicks = 20 * 60 * 10;
        int firstContactTick = -1;
        int firstSovietDetectTick = -1;
        int firstUsDetectTick = -1;

        HashSet<uint> detectedP1 = new();
        HashSet<uint> detectedP2 = new();
        Dictionary<string, (int Tick, float Range)> matchFirstDetection = new();

        detection.OnObservationEstablished = (obsTick, side, observerId, obsPos, targetId, targetPos, classification, targetType) =>
        {
            HashSet<uint> seenSet = side == 1 ? detectedP1 : detectedP2;
            if (seenSet.Add(targetId.Value))
            {
                if (side == 1 && firstSovietDetectTick < 0) firstSovietDetectTick = obsTick;
                if (side == 2 && firstUsDetectTick < 0) firstUsDetectTick = obsTick;

                if (targetType < catalog.Units.Length)
                {
                    UnitDefinition targetDef = catalog.Units[targetType];
                    float distance = Vector2.Distance(obsPos, targetPos);
                    matchFirstDetection.TryAdd(targetDef.Id, (obsTick, distance));
                }
            }
        };

        HashSet<uint> seenShotEvents = new();

        for (int tick = 1; tick <= maxTicks; tick++)
        {
            sim.Step();

            // Track lower priority target retention
            for (int u = 0; u < world.Count; u++)
            {
                UnitState unit = world.GetUnitAt(u);
                if (!world.TryGetCombatState(unit.Id, out WorldState.CombatState cs)) continue;
                if (cs.TargetContactId.Value == 0) continue;

                SideContactTracker tracker = detection.GetTracker(unit.Owner);
                if (!tracker.TryGetContact(cs.TargetContactId, out ContactObservation currentTarget)) continue;

                int curPri = CombatSystem.GetTargetClassPriority(currentTarget.Classification);
                if (curPri > 0)
                {
                    if (catalog.Units[unit.Definition].Weapon is not null &&
                        combatCatalog.TryGetProfile(unit.Definition, out UnitCombatProfile prof) &&
                        prof.Weapon is not null)
                    {
                        ReadOnlySpan<ContactObservation> contacts = tracker.Contacts;
                        bool higherPriorityVisible = false;

                        for (int c = 0; c < contacts.Length; c++)
                        {
                            ContactObservation cand = contacts[c];
                            if (cand.Id == cs.TargetContactId || cand.State != ContactState.Current) continue;

                            int candPri = CombatSystem.GetTargetClassPriority(cand.Classification);
                            if (candPri >= curPri) continue;

                            if (!CombatSystem.CanPenetrateObservedContact(unit.Position, prof.Weapon, cand, combatCatalog)) continue;
                            if (!tracker.TryGetBoundEntity(cand.Id, out EntityId candEid) || !world.TryGetUnit(candEid, out UnitState candUnit)) continue;
                            if (Vector2.Distance(unit.Position, candUnit.Position) > prof.Weapon.Range) continue;
                            if (!combat.HasLineOfSightToTarget(unit, prof.Weapon, candUnit, out _, out _)) continue;
                            if (combat.ComputeVisibleShare(unit, candUnit) <= 0f) continue;

                            higherPriorityVisible = true;
                            break;
                        }

                        if (higherPriorityVisible)
                        {
                            string shooterType = catalog.Units[unit.Definition].Id;
                            stats.TotalLowerPriorityHeldTicks++;
                            stats.LowerPriorityHeldTicksByType[shooterType] = stats.LowerPriorityHeldTicksByType.GetValueOrDefault(shooterType) + 1;
                        }
                    }
                }
            }

            // Commands loop (standard attack command bot behavior)
            if (firstContactTick < 0)
            {
                if (detection.GetTracker(1).Contacts.Length > 0 || detection.GetTracker(2).Contacts.Length > 0)
                {
                    firstContactTick = tick;
                }
            }

            if (firstContactTick > 0 && tick >= firstContactTick && (tick % 20 == 0))
            {
                for (int u = 0; u < world.Count; u++)
                {
                    UnitState unit = world.GetUnitAt(u);
                    SideContactTracker tracker = detection.GetTracker(unit.Owner);
                    if (tracker.Contacts.Length > 0)
                    {
                        bool hasTargetInSight = false;
                        if (combatCatalog.TryGetProfile(unit.Definition, out UnitCombatProfile prof) && prof.Weapon is not null &&
                            world.TryGetCombatState(unit.Id, out WorldState.CombatState cs))
                        {
                            hasTargetInSight = combat.HasEligibleAutoFireTarget(unit, prof.Weapon, cs, tracker, world);
                        }

                        if (hasTargetInSight)
                        {
                            if (unit.Moving)
                            {
                                sim.TryEnqueue(unit.Owner, new MoveCommand((uint)(10000 + tick * 50 + u), tick, unit.Id, unit.Position));
                            }
                        }
                        else
                        {
                            if (!unit.Moving)
                            {
                                Vector2 dest = unit.Owner == 1 ? p1Target : p2Target;
                                sim.TryEnqueue(unit.Owner, new MoveCommand((uint)(10000 + tick * 50 + u), tick, unit.Id, dest));
                            }
                        }
                    }
                }
            }

            // Check if match over
            int p1Remaining = 0;
            int p2Remaining = 0;
            for (int u = 0; u < world.Count; u++)
            {
                UnitState unit = world.GetUnitAt(u);
                if (unit.Owner == 1) p1Remaining++;
                else if (unit.Owner == 2) p2Remaining++;
            }

            if (p1Remaining == 0 || p2Remaining == 0)
            {
                break;
            }
        }

        // Record per match detection metrics
        foreach (var kvp in matchFirstDetection)
        {
            if (!stats.PerTypeDetectionTicks.TryGetValue(kvp.Key, out List<float>? tickList))
            {
                tickList = new List<float>();
                stats.PerTypeDetectionTicks[kvp.Key] = tickList;
                stats.PerTypeDetectionRanges[kvp.Key] = new List<float>();
            }
            tickList.Add(kvp.Value.Tick * (float)Simulation.TickSeconds);
            stats.PerTypeDetectionRanges[kvp.Key].Add(kvp.Value.Range);
        }

        // Side detection winner
        if (firstSovietDetectTick > 0 && firstUsDetectTick > 0)
        {
            if (firstSovietDetectTick < firstUsDetectTick) stats.SovietSawFirstCount++;
            else if (firstUsDetectTick < firstSovietDetectTick) stats.UsSawFirstCount++;
            else stats.SideSimultaneousCount++;
        }
        else if (firstSovietDetectTick > 0) stats.SovietSawFirstCount++;
        else if (firstUsDetectTick > 0) stats.UsSawFirstCount++;

        // Tank detection comparison
        bool hasT62 = matchFirstDetection.TryGetValue("t62", out var t62Det);
        bool hasM60 = matchFirstDetection.TryGetValue("m60a1", out var m60Det);
        if (hasT62 && hasM60)
        {
            if (t62Det.Tick < m60Det.Tick) stats.T62SpottedFirstCount++;
            else if (m60Det.Tick < t62Det.Tick) stats.M60A1SpottedFirstCount++;
            else stats.TanksSimultaneousCount++;
        }

        // Recon detection comparison
        bool hasBrdm = matchFirstDetection.TryGetValue("brdm2", out var brdmDet);
        bool hasM151 = matchFirstDetection.TryGetValue("m151a2", out var m151Det);
        if (hasBrdm && hasM151)
        {
            if (brdmDet.Tick < m151Det.Tick) stats.Brdm2SpottedFirstCount++;
            else if (m151Det.Tick < brdmDet.Tick) stats.M151A2SpottedFirstCount++;
            else stats.ReconSimultaneousCount++;
        }
    }

    return stats;
}

static void PrintDiagnosisReport(string title, DiagnosisStats stats)
{
    Console.WriteLine($"--- {title} ---");
    Console.WriteLine($"Runs: {stats.Runs}");

    Console.WriteLine("Per Type First Detection (Average Time and Distance when spotted by enemy):");
    foreach (var kvp in stats.PerTypeDetectionTicks.OrderBy(k => k.Key))
    {
        float avgSec = kvp.Value.Count > 0 ? kvp.Value.Average() : 0f;
        float avgRange = stats.PerTypeDetectionRanges.TryGetValue(kvp.Key, out var ranges) && ranges.Count > 0 ? ranges.Average() : 0f;
        Console.WriteLine($"  {kvp.Key,-8} : First seen at {avgSec,5:F1}s, range {avgRange,6:F1}m ({kvp.Value.Count} matches)");
    }
    Console.WriteLine();

    Console.WriteLine("Who Sees Whom First:");
    Console.WriteLine($"  Overall First Contact: Soviet first: {stats.SovietSawFirstCount,2}, US first: {stats.UsSawFirstCount,2}, Simultaneous: {stats.SideSimultaneousCount,2}");
    Console.WriteLine($"  Tanks (T-62 vs M60A1): T-62 spotted first: {stats.T62SpottedFirstCount,2}, M60A1 spotted first: {stats.M60A1SpottedFirstCount,2}, Simultaneous: {stats.TanksSimultaneousCount,2}");
    if (!stats.ExcludeRecon)
    {
        Console.WriteLine($"  Recon (BRDM-2 vs M151A2): BRDM-2 spotted first: {stats.Brdm2SpottedFirstCount,2}, M151A2 spotted first: {stats.M151A2SpottedFirstCount,2}, Simultaneous: {stats.ReconSimultaneousCount,2}");
    }
    Console.WriteLine();

    Console.WriteLine("Lower Priority Target Retention (Ticks holding APC or Recon while higher priority penetrable target in sight):");
    float avgHeldTicks = (float)stats.TotalLowerPriorityHeldTicks / stats.Runs;
    Console.WriteLine($"  Total Unit-Ticks Held: {stats.TotalLowerPriorityHeldTicks} ({avgHeldTicks:F1} ticks / match)");
    foreach (var kvp in stats.LowerPriorityHeldTicksByType.OrderByDescending(k => k.Value))
    {
        float perMatch = (float)kvp.Value / stats.Runs;
        Console.WriteLine($"    {kvp.Key,-8} : {kvp.Value,5} ticks ({perMatch,5:F1} per match)");
    }
    Console.WriteLine();
}

static DiagnosisStats CombineDiagnosis(DiagnosisStats a, DiagnosisStats b)
{
    DiagnosisStats combined = new()
    {
        Runs = a.Runs + b.Runs,
        ExcludeRecon = a.ExcludeRecon,
        SovietSawFirstCount = a.SovietSawFirstCount + b.SovietSawFirstCount,
        UsSawFirstCount = a.UsSawFirstCount + b.UsSawFirstCount,
        SideSimultaneousCount = a.SideSimultaneousCount + b.SideSimultaneousCount,
        T62SpottedFirstCount = a.T62SpottedFirstCount + b.T62SpottedFirstCount,
        M60A1SpottedFirstCount = a.M60A1SpottedFirstCount + b.M60A1SpottedFirstCount,
        TanksSimultaneousCount = a.TanksSimultaneousCount + b.TanksSimultaneousCount,
        Brdm2SpottedFirstCount = a.Brdm2SpottedFirstCount + b.Brdm2SpottedFirstCount,
        M151A2SpottedFirstCount = a.M151A2SpottedFirstCount + b.M151A2SpottedFirstCount,
        ReconSimultaneousCount = a.ReconSimultaneousCount + b.ReconSimultaneousCount,
        TotalLowerPriorityHeldTicks = a.TotalLowerPriorityHeldTicks + b.TotalLowerPriorityHeldTicks
    };

    foreach (var kvp in a.PerTypeDetectionTicks)
    {
        if (!combined.PerTypeDetectionTicks.TryGetValue(kvp.Key, out List<float>? list))
        {
            list = new List<float>();
            combined.PerTypeDetectionTicks[kvp.Key] = list;
        }
        list.AddRange(kvp.Value);
    }
    foreach (var kvp in b.PerTypeDetectionTicks)
    {
        if (!combined.PerTypeDetectionTicks.TryGetValue(kvp.Key, out List<float>? list))
        {
            list = new List<float>();
            combined.PerTypeDetectionTicks[kvp.Key] = list;
        }
        list.AddRange(kvp.Value);
    }

    foreach (var kvp in a.PerTypeDetectionRanges)
    {
        if (!combined.PerTypeDetectionRanges.TryGetValue(kvp.Key, out List<float>? list))
        {
            list = new List<float>();
            combined.PerTypeDetectionRanges[kvp.Key] = list;
        }
        list.AddRange(kvp.Value);
    }
    foreach (var kvp in b.PerTypeDetectionRanges)
    {
        if (!combined.PerTypeDetectionRanges.TryGetValue(kvp.Key, out List<float>? list))
        {
            list = new List<float>();
            combined.PerTypeDetectionRanges[kvp.Key] = list;
        }
        list.AddRange(kvp.Value);
    }

    foreach (var kvp in a.LowerPriorityHeldTicksByType)
    {
        combined.LowerPriorityHeldTicksByType[kvp.Key] = combined.LowerPriorityHeldTicksByType.GetValueOrDefault(kvp.Key) + kvp.Value;
    }
    foreach (var kvp in b.LowerPriorityHeldTicksByType)
    {
        combined.LowerPriorityHeldTicksByType[kvp.Key] = combined.LowerPriorityHeldTicksByType.GetValueOrDefault(kvp.Key) + kvp.Value;
    }

    return combined;
}

sealed class DiagnosisStats
{
    public int Runs;
    public bool ExcludeRecon;

    public int SovietSawFirstCount;
    public int UsSawFirstCount;
    public int SideSimultaneousCount;

    public int T62SpottedFirstCount;
    public int M60A1SpottedFirstCount;
    public int TanksSimultaneousCount;

    public int Brdm2SpottedFirstCount;
    public int M151A2SpottedFirstCount;
    public int ReconSimultaneousCount;

    public long TotalLowerPriorityHeldTicks;
    public readonly Dictionary<string, long> LowerPriorityHeldTicksByType = new();

    public readonly Dictionary<string, List<float>> PerTypeDetectionTicks = new();
    public readonly Dictionary<string, List<float>> PerTypeDetectionRanges = new();
}

sealed class BattleBatchStats
{
    public int Runs;
    public bool ExcludeRecon;
    public int SovietWins;
    public int UsWins;
    public int Draws;
    public long TotalDurationTicks;
    public long TotalSovietLosses;
    public long TotalUsLosses;
    public long TotalShotsFired;
    public long TotalPenetrations;
    public long TotalDeflections;
    public long TotalMisses;

    public int FirstShotRuns;
    public double TotalFirstShotDistance;
    public int FirstKillRuns;
    public double TotalTimeToFirstKillSeconds;

    public readonly Dictionary<(string Killer, string Victim), int> KillsByShooterAndVictim = new();
    public readonly Dictionary<string, int> TotalSurvivorsByType = new();
}
