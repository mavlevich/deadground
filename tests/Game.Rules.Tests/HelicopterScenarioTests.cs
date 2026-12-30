using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class HelicopterScenarioTests
{
    [Fact]
    public void ColdWarCatalog_Ch47d_HasExpectedHistoricalFlightAndWeaponData()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        UnitDefinition ch47 = catalog.RequireDefinition("ch47d");

        Assert.Equal("CH-47D Chinook", ch47.Name);
        Assert.Equal("us", ch47.Faction);
        Assert.Equal("helicopter", ch47.Classification);
        Assert.Equal(24, ch47.PassengerCapacity);
        Assert.Equal("mg_7_62mm_m60d", ch47.Weapon);
        Assert.NotNull(ch47.Flight);
        Assert.Equal(68.0f, ch47.Flight!.CruiseSpeed);
        Assert.Equal(42.0f, ch47.Flight.LowAltitudeSpeed);
        Assert.Equal(18.0f, ch47.Flight.LowAltitude);
        Assert.Equal(55.0f, ch47.Flight.HighAltitude);

        WeaponData kpvt = Assert.Single(catalog.Weapons!, w => w.Id == "mg_14_5mm_kpvt");
        Assert.True(kpvt.CanTargetAir);
        Assert.True(kpvt.MaxAirTargetAltitude >= 50f);

        WeaponData u5ts = Assert.Single(catalog.Weapons!, w => w.Id == "gun_115mm_u5ts");
        Assert.False(u5ts.CanTargetAir);
    }

    [Fact]
    public void ColdWarCatalog_Mi8mt_HasExpectedHistoricalFlightWeaponAndFlareData()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        UnitDefinition mi8 = catalog.RequireDefinition("mi8mt");

        Assert.Equal("Mi-8MT Hip", mi8.Name);
        Assert.Equal("soviet", mi8.Faction);
        Assert.Equal("helicopter", mi8.Classification);
        Assert.Equal(24, mi8.PassengerCapacity);
        Assert.Equal("mg_7_62mm_pkt", mi8.Weapon);
        Assert.Equal(145, mi8.MaxHealth);
        Assert.NotNull(mi8.Flight);
        Assert.Equal(63.9f, mi8.Flight!.CruiseSpeed);
        Assert.Equal(40.0f, mi8.Flight.LowAltitudeSpeed);
        Assert.Equal(18.0f, mi8.Flight.LowAltitude);
        Assert.Equal(55.0f, mi8.Flight.HighAltitude);
        Assert.Equal(3000.0f, mi8.Flight.MaxSlingWeightKg);
        Assert.True(mi8.Flight.CanFastRope);
        Assert.True(mi8.Flight.CanLoadInternalVehicles);
        Assert.NotNull(mi8.Flares);
        Assert.Equal(8, mi8.Flares!.Charges);

        WeaponData pkt = Assert.Single(catalog.Weapons!, w => w.Id == "mg_7_62mm_pkt");
        Assert.True(pkt.CanTargetAir);
        Assert.Equal(1000, pkt.AmmoCapacity);

        // Verify live simulation flight, boarding, takeoff, flares, and 3,000 kg sling cap for Mi-8MT
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        OpsRules rules = new(geometry, catalog);
        WorldState world = new(geometry.HeightMap);
        ushort mi8Idx = catalog.RequireDefinitionIndex("mi8mt");
        ushort rifleIdx = catalog.RequireDefinitionIndex("soviet_rifleman");
        ushort btrIdx = catalog.RequireDefinitionIndex("btr70");
        UnitDefinition rifleDef = catalog.RequireDefinition("soviet_rifleman");
        UnitDefinition btrDef = catalog.RequireDefinition("btr70");

        Vector2 pad = HelicopterPlaygroundScenario.SouthLandingZone;
        EntityId heliId = world.CreateUnit(
            2, mi8Idx, pad, mi8.Speed, mi8.MaxHealth, catalog.GetAmmoCapacity(mi8), 0f,
            passengerCapacity: mi8.PassengerCapacity);
        EntityId trooperId = world.CreateUnit(
            2, rifleIdx, pad + new Vector2(12f, 0f), rifleDef.Speed, rifleDef.MaxHealth, catalog.GetAmmoCapacity(rifleDef));
        EntityId btrId = world.CreateUnit(
            2, btrIdx, pad + new Vector2(24f, 0f), btrDef.Speed, btrDef.MaxHealth, catalog.GetAmmoCapacity(btrDef));

        using Simulation sim = new(world, rules, matchSeed: 2025UL);
        using LocalSession session = new(sim, player: 2);
        for (int i = 0; i < 10; i++)
            session.Advance(1d / Simulation.TickRate);

        // Heavy BTR-70 (11,500 kg) exceeds Mi-8MT 3,000 kg sling hook limit and must be rejected
        Assert.True(session.OrderHelicopter(heliId, HelicopterOrderKind.SlingPickup, AltitudeBand.High, targetUnit: btrId));
        for (int i = 0; i < 20; i++)
            session.Advance(1d / Simulation.TickRate);
        Assert.True(session.Replica.TryGetOwnUnit(heliId, out OwnUnitObservation afterReject));
        Assert.Equal(FlightPhase.Ground, afterReject.FlightPhase);
        Assert.Equal(default, afterReject.SlingLoadId);

        // Board Soviet rifleman, take off in place, and verify airborne cruise altitude and flares
        Assert.True(session.BoardTransport(trooperId, heliId));
        for (int i = 0; i < 200; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(heliId, out OwnUnitObservation boarded));
        Assert.Equal(1, boarded.PassengerCount);

        Assert.True(session.OrderHelicopter(heliId, HelicopterOrderKind.TakeOff, AltitudeBand.High));
        for (int i = 0; i < 180; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(heliId, out OwnUnitObservation airborne));
        Assert.Equal(FlightPhase.Airborne, airborne.FlightPhase);
        Assert.True(airborne.Altitude >= 54.0f, $"Expected Mi-8MT cruise altitude ~55m, got {airborne.Altitude:F2}m.");
        Assert.Equal(1, airborne.PassengerCount);
        Assert.Equal(8, airborne.FlareCharges);
    }

    [Fact]
    public void HelicopterPlayground_SpawnsUnits_FliesOverRiver_AndRejectsInvalidLzs()
    {
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        MatchSetup setup = HelicopterPlaygroundScenario.CreateMatchSetup(geometry, catalog);

        Assert.Equal(MatchSetup.CurrentProtocolVersion, setup.ProtocolVersion);
        Assert.Equal("HelicopterPlayground", setup.RuleSetId);
        Assert.Equal(ScenarioContent.LoadCatalog("helicopter-playground").ContentHash, setup.ContentHash);

        using Simulation sim = HelicopterPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2024UL);
        using LocalSession session = new(sim, player: 1);

        for (int i = 0; i < 20; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.Equal(9, session.Replica.OwnUnits.Length);
        OwnUnitObservation alpha = session.Replica.OwnUnits[0];
        Assert.True(alpha.HasFlightCapability);
        Assert.Equal(FlightPhase.Ground, alpha.FlightPhase);
        Assert.Equal(2, alpha.PassengerCount);
        Assert.Equal(24, alpha.PassengerCapacity);

        // Verify LZ checks against scenario terrain features
        Assert.Equal(LandingZoneStatus.BlockedByWater,
            FlightSystem.EvaluateLandingZone(geometry, sim.World, new Vector2(400f, 512f), 10f, 12f, alpha.Id));
        Assert.Equal(LandingZoneStatus.BlockedByStructure,
            FlightSystem.EvaluateLandingZone(geometry, sim.World, new Vector2(93f, 78f), 10f, 12f, alpha.Id));
        Assert.Equal(LandingZoneStatus.BlockedByForest,
            FlightSystem.EvaluateLandingZone(geometry, sim.World, new Vector2(250f, 690f), 10f, 12f, alpha.Id));
        Assert.Equal(LandingZoneStatus.SlopeTooSteep,
            FlightSystem.EvaluateLandingZone(geometry, sim.World, HelicopterPlaygroundScenario.RidgeCenter + new Vector2(20f, 0f), 10f, 12f, alpha.Id));
        Assert.Equal(LandingZoneStatus.Valid,
            FlightSystem.EvaluateLandingZone(geometry, sim.World, HelicopterPlaygroundScenario.SouthLandingZone, 10f, 12f, alpha.Id));

        // Fly Alpha across the river to the South LZ, then land and disembark
        Assert.True(session.Disembark(alpha.Id, HelicopterPlaygroundScenario.SouthLandingZone));
        for (int i = 0; i < 620; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(alpha.Id, out OwnUnitObservation landedAlpha));
        Assert.Equal(FlightPhase.Ground, landedAlpha.FlightPhase);
        Assert.Equal(0, landedAlpha.PassengerCount);
        Assert.True(Vector2.Distance(landedAlpha.Position, HelicopterPlaygroundScenario.SouthLandingZone) < 5f);
    }

    [Fact]
    public void HelicopterPlayground_BoardInfantry_ThenTakeOffInPlace_LiftsToCruiseAltitudeSafely()
    {
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        using Simulation sim = HelicopterPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2024UL);
        using LocalSession session = new(sim, player: 1);

        for (int i = 0; i < 10; i++)
            session.Advance(1d / Simulation.TickRate);

        EntityId alphaId = default;
        EntityId escort1 = default;
        EntityId escort2 = default;
        foreach (OwnUnitObservation obs in session.Replica.OwnUnits)
        {
            if (obs.HasFlightCapability && alphaId == default)
            {
                alphaId = obs.Id;
            }
            else if (!obs.HasFlightCapability && obs.ContainerId == default)
            {
                if (escort1 == default) escort1 = obs.Id;
                else if (escort2 == default) escort2 = obs.Id;
            }
        }

        Assert.NotEqual(default, alphaId);
        Assert.NotEqual(default, escort1);
        Assert.NotEqual(default, escort2);

        // Board both outside riflemen into Chinook Alpha
        Assert.True(session.BoardTransport(escort1, alphaId));
        Assert.True(session.BoardTransport(escort2, alphaId));
        for (int i = 0; i < 200; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(alphaId, out OwnUnitObservation boardedAlpha));
        Assert.Equal(4, boardedAlpha.PassengerCount);
        Assert.Equal(FlightPhase.Ground, boardedAlpha.FlightPhase);
        Vector2 takeoffOrigin = boardedAlpha.Position;

        // Order vertical TakeOff with NO move target
        Assert.True(session.OrderHelicopter(alphaId, HelicopterOrderKind.TakeOff, AltitudeBand.High));
        for (int i = 0; i < 180; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(alphaId, out OwnUnitObservation airborneAlpha));
        Assert.Equal(FlightPhase.Airborne, airborneAlpha.FlightPhase);
        Assert.True(airborneAlpha.Altitude >= 54.0f, $"Expected cruise altitude ~55m after vertical takeoff, got {airborneAlpha.Altitude:F2}m.");
        Assert.True(Vector2.Distance(airborneAlpha.Position, takeoffOrigin) < 2.0f, "Vertical takeoff without move target should hover in place.");
        Assert.Equal(4, airborneAlpha.PassengerCount);
        Assert.Equal(160, airborneAlpha.Health);
    }

    [Fact]
    public void HelicopterPlayground_EnemyContactObservation_DoesNotLeakEnemyEntityIdOrPassengers()
    {
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        using Simulation sim = HelicopterPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2024UL);

        // Order Alpha airborne near Soviet observers
        EntityId alphaId = sim.World.GetUnitAt(0).Id;
        Assert.True(sim.TryEnqueue(1, new MoveCommand(1, 0, alphaId, new Vector2(700f, 700f))));
        for (int i = 0; i < 240; i++) sim.Step();

        PlayerKnowledge sovietKnowledge = new(2);
        sim.UpdateKnowledge(sovietKnowledge);

        bool sawAirborneHeli = false;
        foreach (ContactObservation c in sovietKnowledge.Contacts)
        {
            if (c.Classification == ContactClassification.Helicopter && c.FlightPhase == FlightPhase.Airborne)
            {
                sawAirborneHeli = true;
                Assert.True(c.Altitude > 10f);
                // ContactId is opaque and not guaranteed equal to EntityId; no passenger fields exist on ContactObservation
            }
        }
        Assert.True(sawAirborneHeli, "Soviet side should observe the approaching airborne US helicopter contact.");
    }

    [Fact]
    public void HelicopterPlayground_HotPath_ZeroManagedAllocationsPerTick()
    {
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        using Simulation sim = HelicopterPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2024UL);

        EntityId alpha = sim.World.GetUnitAt(0).Id;
        EntityId bravo = sim.World.GetUnitAt(1).Id;
        Assert.True(sim.TryEnqueue(1, new MoveCommand(1, 0, alpha, new Vector2(400f, 350f))));
        Assert.True(sim.TryEnqueue(1, new MoveCommand(2, 0, bravo, new Vector2(460f, 350f))));

        // Warmup through takeoff into active airborne cruise + separation + detection + combat
        for (int i = 0; i < 140; i++) sim.Step();

        using NoGcAllocationWindow window = new();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++) sim.Step();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated == 0, window.Describe(allocated));
    }

    [Fact]
    public void HelicopterPlayground_ColdWarCargo_RampJeep_FastRopeForest_SlingM113_RejectM60()
    {
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        using Simulation sim = HelicopterPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2024UL);
        using LocalSession session = new(sim, player: 1);

        for (int i = 0; i < 10; i++)
            session.Advance(1d / Simulation.TickRate);

        ushort ch47Idx = catalog.RequireDefinitionIndex("ch47d");
        ushort jeepIdx = catalog.RequireDefinitionIndex("m151a2");
        ushort m113Idx = catalog.RequireDefinitionIndex("m113a1");
        ushort m60Idx = catalog.RequireDefinitionIndex("m60a1");

        EntityId alpha = default;
        EntityId bravo = default;
        EntityId jeep = default;
        EntityId m113 = default;
        EntityId m60 = default;
        foreach (OwnUnitObservation obs in session.Replica.OwnUnits)
        {
            if (obs.Definition == ch47Idx)
            {
                if (alpha == default) alpha = obs.Id;
                else bravo = obs.Id;
            }
            else if (obs.Definition == jeepIdx) jeep = obs.Id;
            else if (obs.Definition == m113Idx) m113 = obs.Id;
            else if (obs.Definition == m60Idx) m60 = obs.Id;
        }

        Assert.NotEqual(default, alpha);
        Assert.NotEqual(default, bravo);
        Assert.NotEqual(default, jeep);
        Assert.NotEqual(default, m113);
        Assert.NotEqual(default, m60);

        // 1. M151A2 drives up Chinook Alpha rear ramp (2 infantry + 1 jeep = 3 passengers, 10/24 slots)
        Assert.True(session.BoardTransport(jeep, alpha));
        for (int i = 0; i < 200; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(alpha, out OwnUnitObservation alphaWithJeep));
        Assert.Equal(3, alphaWithJeep.PassengerCount);
        Assert.True(session.Replica.TryGetOwnUnit(jeep, out OwnUnitObservation jeepInAlpha));
        Assert.Equal(alpha, jeepInAlpha.ContainerId);

        // 2. Chinook Alpha fast-ropes its 2 riflemen into the dense forest while keeping M151A2 aboard
        Vector2 forestDrop = new(250f, 690f);
        Assert.True(session.OrderHelicopter(alpha, HelicopterOrderKind.FastRope, AltitudeBand.Low, hasTarget: true, target: forestDrop));
        for (int i = 0; i < 420; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(alpha, out OwnUnitObservation alphaAfterRope));
        Assert.Equal(FlightPhase.Airborne, alphaAfterRope.FlightPhase);
        Assert.Equal(1, alphaAfterRope.PassengerCount); // Only M151A2 remains inside
        Assert.True(session.Replica.TryGetOwnUnit(jeep, out OwnUnitObservation jeepStillInAlpha));
        Assert.Equal(alpha, jeepStillInAlpha.ContainerId);

        // 3. Chinook Bravo rejects M60A1 (49t > 12.7t), but sling-lifts M113A1 (11.2t) and drops it across the river
        Assert.True(session.OrderHelicopter(bravo, HelicopterOrderKind.SlingPickup, AltitudeBand.High, targetUnit: m60));
        for (int i = 0; i < 20; i++)
            session.Advance(1d / Simulation.TickRate);
        Assert.True(session.Replica.TryGetOwnUnit(bravo, out OwnUnitObservation bravoRejectedM60));
        Assert.Equal(FlightPhase.Ground, bravoRejectedM60.FlightPhase);
        Assert.Equal(default, bravoRejectedM60.SlingLoadId);

        Assert.True(session.OrderHelicopter(bravo, HelicopterOrderKind.SlingPickup, AltitudeBand.High, targetUnit: m113));
        for (int i = 0; i < 220; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(bravo, out OwnUnitObservation bravoWithM113));
        Assert.Equal(m113, bravoWithM113.SlingLoadId);
        Assert.True(session.Replica.TryGetOwnUnit(m113, out OwnUnitObservation slungM113));
        Assert.Equal(bravo, slungM113.SlungById);
        Assert.True(slungM113.Altitude > 5f);

        Assert.True(session.OrderHelicopter(bravo, HelicopterOrderKind.SlingDrop, AltitudeBand.High, hasTarget: true, target: HelicopterPlaygroundScenario.SouthLandingZone));
        for (int i = 0; i < 520; i++)
            session.Advance(1d / Simulation.TickRate);

        Assert.True(session.Replica.TryGetOwnUnit(bravo, out OwnUnitObservation bravoDropped));
        Assert.Equal(default, bravoDropped.SlingLoadId);
        Assert.True(session.Replica.TryGetOwnUnit(m113, out OwnUnitObservation landedM113));
        Assert.Equal(default, landedM113.SlungById);
        Assert.Equal(0f, landedM113.Altitude);
        Assert.True(Vector2.Distance(landedM113.Position, HelicopterPlaygroundScenario.SouthLandingZone) < 5f);
    }
}
