using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class AirDefenseScenarioTests
{
    [Fact]
    public void ColdWarCatalog_DefinesStrela10SamAndChinookFlares()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        UnitDefinition strela = catalog.RequireDefinition("strela10");
        Assert.Equal("9K35 Strela-10", strela.Name);
        Assert.Equal("soviet", strela.Faction);
        Assert.Equal("anti_air", strela.Classification);
        Assert.Equal("sam_9m37", strela.Weapon);
        Assert.Equal(8, catalog.GetAmmoCapacity(strela));

        OpsPerceptionCatalog perc = new(catalog);
        Assert.True(perc.TryGetProfile(catalog.RequireDefinitionIndex("strela10"), out UnitPerceptionProfile strelaPerc));
        Assert.Equal(ContactClassification.AntiAir, strelaPerc.Classification);

        OpsCombatCatalog combat = new(catalog);
        Assert.True(combat.TryGetProfile(catalog.RequireDefinitionIndex("strela10"), out UnitCombatProfile strelaCombat));
        Assert.NotNull(strelaCombat.Weapon);
        Assert.True(strelaCombat.Weapon!.IsGuidedMissile);
        Assert.True(strelaCombat.Weapon.AirTargetsOnly);
        Assert.Equal(MissileGuidanceKind.Infrared, strelaCombat.Weapon.GuidanceKind);
        Assert.True(WeaponPresentation.IsSurfaceToAirMissile(strelaCombat.Weapon.PresentationId));

        UnitDefinition ch47 = catalog.RequireDefinition("ch47d");
        Assert.NotNull(ch47.Flares);
        Assert.Equal(8, ch47.Flares!.Charges);
        Assert.True(ch47.Flares.DefaultAutoFlares);

        OpsCountermeasureCatalog cm = new(catalog);
        Assert.True(cm.TryGetFlareProfile(catalog.RequireDefinitionIndex("ch47d"), out FlareProfile flareProfile));
        Assert.True(flareProfile.IsValid);
        Assert.Equal((byte)8, flareProfile.Charges);

        UnitDefinition chaparral = catalog.RequireDefinition("m48_chaparral");
        Assert.Equal("M48 Chaparral", chaparral.Name);
        Assert.Equal("us", chaparral.Faction);
        Assert.Equal("anti_air", chaparral.Classification);
        Assert.Equal("sam_mim72c", chaparral.Weapon);
        Assert.Equal(12, catalog.GetAmmoCapacity(chaparral));

        Assert.True(perc.TryGetProfile(catalog.RequireDefinitionIndex("m48_chaparral"), out UnitPerceptionProfile chapPerc));
        Assert.Equal(ContactClassification.AntiAir, chapPerc.Classification);

        Assert.True(combat.TryGetProfile(catalog.RequireDefinitionIndex("m48_chaparral"), out UnitCombatProfile chapCombat));
        Assert.NotNull(chapCombat.Weapon);
        Assert.True(chapCombat.Weapon!.IsGuidedMissile);
        Assert.True(chapCombat.Weapon.AirTargetsOnly);
        Assert.Equal(MissileGuidanceKind.Infrared, chapCombat.Weapon.GuidanceKind);
        Assert.True(WeaponPresentation.IsSurfaceToAirMissile(chapCombat.Weapon.PresentationId));
    }

    [Fact]
    public void M48Chaparral_EngagesHostileAirborneHelicopterWithMim72cMissiles()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        const int size = 201;
        HeightMap map = new(size, size, 10f, 0.01f, new ushort[size * size]);
        StaticGeometry geometry = new(map, []);
        OpsRules rules = new(geometry, catalog, null);
        WorldState world = new(map);
        using Simulation sim = new(world, rules, matchSeed: 2026UL);

        UnitDefinition chapDef = catalog.RequireDefinition("m48_chaparral");
        ushort chapIdx = catalog.RequireDefinitionIndex("m48_chaparral");
        UnitDefinition heliDef = catalog.RequireDefinition("ch47d");
        ushort heliIdx = catalog.RequireDefinitionIndex("ch47d");

        EntityId chapId = world.CreateUnit(
            1,
            chapIdx,
            new Vector2(400f, 1000f),
            chapDef.Speed,
            chapDef.MaxHealth,
            catalog.GetAmmoCapacity(chapDef),
            initialTurretYaw: -MathF.PI / 2f);

        EntityId heliId = world.CreateUnit(
            2,
            heliIdx,
            new Vector2(1200f, 1000f),
            heliDef.Speed,
            heliDef.MaxHealth,
            0,
            passengerCapacity: heliDef.PassengerCapacity);

        world.SetFireStance(heliId, FireStance.HoldFire);
        world.TryGetFlightState(heliId, out WorldState.UnitFlightState fs);
        fs.Initialized = true;
        fs.HasCapability = true;
        fs.Phase = FlightPhase.Airborne;
        fs.Altitude = heliDef.Flight!.HighAltitude;
        fs.DesiredBand = AltitudeBand.High;
        world.SetFlightState(heliId, fs);

        using LocalSession session = new(sim, player: 1);

        int launches = 0;
        uint lastEventId = 0;
        for (int i = 0; i < 200; i++)
        {
            session.Advance(Simulation.TickSeconds);
            ReadOnlySpan<CombatEventObservation> events = session.Replica.Events;
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].EventId <= lastEventId) continue;
                lastEventId = events[e].EventId;
                if (events[e].Kind == CombatEventKind.MissileLaunched) launches++;
            }
        }

        Assert.True(launches >= 1, $"Expected M48 Chaparral to launch MIM-72C missiles at hostile airborne helicopter, got {launches}.");
        Assert.True(session.Replica.TryGetOwnUnit(chapId, out OwnUnitObservation chapObs));
        Assert.True(chapObs.Ammunition < 12, $"Expected Chaparral ammo to decrement from 12 after firing, got {chapObs.Ammunition}.");
    }

    [Fact]
    public void AirDefensePlayground_Strela10EngagesHighChinookWhileLowChinookStaysMaskedByRidge()
    {
        StaticGeometry geometry = AirDefensePlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = AirDefensePlaygroundScenario.CreateSimulation(geometry, matchSeed: 1337UL);
        using LocalSession session = new(sim, player: 1);

        for (int i = 0; i < 20; i++) session.Advance(Simulation.TickSeconds);
        Assert.Equal(8, session.Replica.OwnUnits.Length);

        EntityId alphaId = session.Replica.OwnUnits[0].Id;
        EntityId bravoId = session.Replica.OwnUnits[1].Id;
        EntityId foxtrotId = session.Replica.OwnUnits[5].Id;

        int launches = 0;
        int flares = 0;
        int detonations = 0;
        int maxMissiles = 0;
        uint lastEventId = 0;

        for (int i = 0; i < 340; i++)
        {
            session.Advance(Simulation.TickSeconds);
            if (session.Replica.MissileCount > maxMissiles)
                maxMissiles = session.Replica.MissileCount;

            ReadOnlySpan<CombatEventObservation> events = session.Replica.Events;
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].EventId <= lastEventId) continue;
                lastEventId = events[e].EventId;
                if (events[e].Kind == CombatEventKind.MissileLaunched) launches++;
                else if (events[e].Kind == CombatEventKind.FlaresDeployed) flares++;
                else if (events[e].Kind == CombatEventKind.MissileDetonated) detonations++;
            }
        }

        Assert.True(launches >= 2, $"Expected Strela-10 battery to launch SAMs, got {launches}.");
        Assert.True(flares >= 1, $"Expected Chinook Alpha to deploy flares, got {flares}.");
        Assert.True(detonations >= 1, $"Expected SAM detonations, got {detonations}.");
        Assert.True(maxMissiles >= 1, $"Expected replicated active guided missiles, got max {maxMissiles}.");

        // Low-altitude NOE Chinooks (Bravo and Foxtrot) behind the ridge must remain untouched at full HP
        Assert.True(session.Replica.TryGetOwnUnit(bravoId, out OwnUnitObservation bravoObs));
        Assert.Equal((ushort)160, bravoObs.Health);
        Assert.Equal((byte)8, bravoObs.FlareCharges);
        Assert.True(session.Replica.TryGetOwnUnit(foxtrotId, out OwnUnitObservation foxtrotObs));
        Assert.Equal((ushort)160, foxtrotObs.Health);
        Assert.Equal((byte)8, foxtrotObs.FlareCharges);
        Assert.True(alphaId.Value != bravoId.Value);
    }

    [Fact]
    public void AirDefensePlayground_IsDeterministicAcrossIdenticalSeeds()
    {
        StaticGeometry geometry = AirDefensePlaygroundScenario.CreateStaticGeometry();
        using Simulation simA = AirDefensePlaygroundScenario.CreateSimulation(geometry, matchSeed: 4242UL);
        using Simulation simB = AirDefensePlaygroundScenario.CreateSimulation(geometry, matchSeed: 4242UL);

        for (int i = 0; i < 240; i++)
        {
            simA.Step();
            simB.Step();
        }

        Assert.Equal(simA.Combat!.TotalShotsFired, simB.Combat!.TotalShotsFired);
        Assert.Equal(simA.GuidedMissiles!.TotalFlaresDeployed, simB.GuidedMissiles!.TotalFlaresDeployed);
        Assert.Equal(simA.GuidedMissiles.TotalMissilesSpoofed, simB.GuidedMissiles.TotalMissilesSpoofed);
        Assert.Equal(simA.GuidedMissiles.TotalMissilesHit, simB.GuidedMissiles.TotalMissilesHit);
        Assert.Equal(simA.World.Count, simB.World.Count);
        Assert.Equal(simA.World.GuidedMissileCount, simB.World.GuidedMissileCount);
    }

    [Fact]
    public void M163Vads_ElevatesAndDownsAirborneMi8_ShredsLightArmor_AndBouncesOffFrontalTank()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        UnitDefinition vadsDef = catalog.RequireDefinition("m163_vads");
        ushort vadsIdx = catalog.RequireDefinitionIndex("m163_vads");
        int vadsAmmo = catalog.GetAmmoCapacity(vadsDef);

        UnitDefinition mi8Def = catalog.RequireDefinition("mi8mt");
        ushort mi8Idx = catalog.RequireDefinitionIndex("mi8mt");
        UnitDefinition btrDef = catalog.RequireDefinition("btr70");
        ushort btrIdx = catalog.RequireDefinitionIndex("btr70");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");

        Assert.Equal("us", vadsDef.Faction);
        Assert.Equal("anti_air", vadsDef.Classification);
        Assert.True(vadsDef.CanSlingLoad, "M163 VADS (12.3 t) must be eligible for CH-47D external sling-load.");

        OpsCombatCatalog combatCatalog = new(catalog);
        Assert.True(combatCatalog.TryGetProfile(vadsIdx, out UnitCombatProfile vadsProfile));
        Assert.NotNull(vadsProfile.Weapon);
        Assert.True(WeaponPresentation.IsRotaryAutocannon(vadsProfile.Weapon!.PresentationId));
        Assert.True(vadsProfile.Weapon.CanTargetAir && !vadsProfile.Weapon.AirTargetsOnly);
        Assert.True(vadsProfile.Weapon.GetPenetrationAt(200f) > 20f, "20 mm Vulcan must shred BTR-70/BRDM-2 armor.");
        Assert.True(vadsProfile.Weapon.GetPenetrationAt(0f) < 60f, "20 mm Vulcan must bounce off frontal T-62 armor.");

        // Live deterministic duel: M163 VADS pitches up toward hovering airborne Mi-8MT and downs it with 20 mm bursts
        HeightMap map = AirDefensePlaygroundScenario.CreateHeightMap();
        StaticGeometry geometry = new(map, []);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 4.0f));
        WorldState world = new(map);

        EntityId vadsId = world.CreateUnit(1, vadsIdx, new Vector2(400f, 400f), vadsDef.Speed, vadsDef.MaxHealth, vadsAmmo);
        EntityId mi8Id = world.CreateUnit(2, mi8Idx, new Vector2(400f, 750f), mi8Def.Speed > 0f ? mi8Def.Speed : 18.0f, mi8Def.MaxHealth, 0);
        world.SetFireStance(mi8Id, FireStance.HoldFire);

        EntityId btrId = world.CreateUnit(2, btrIdx, new Vector2(400f, 620f), btrDef.SpeedRoad, btrDef.MaxHealth, 0);
        world.SetFireStance(btrId, FireStance.HoldFire);
        EntityId t62Id = world.CreateUnit(2, t62Idx, new Vector2(520f, 400f), t62Def.SpeedRoad, t62Def.MaxHealth, 0, MathF.PI * 0.5f);
        world.SetFireStance(t62Id, FireStance.HoldFire);

        using Simulation sim = new(world, rules, matchSeed: 16301UL);
        if (world.TryGetFlightState(mi8Id, out WorldState.UnitFlightState mi8Fs))
        {
            world.SetFlightState(mi8Id, mi8Fs with
            {
                Phase = FlightPhase.Airborne,
                DesiredBand = AltitudeBand.High,
                Altitude = 55f
            });
        }
        PlayerKnowledge p1 = new(1);
        sim.Step();
        sim.UpdateKnowledge(p1);

        ContactId mi8Contact = default;
        ContactId btrContact = default;
        foreach (ContactObservation c in p1.Contacts)
        {
            if (c.Classification == ContactClassification.Helicopter) mi8Contact = c.Id;
            else if (c.Classification == ContactClassification.Apc) btrContact = c.Id;
        }
        Assert.NotEqual(default, mi8Contact);
        Assert.NotEqual(default, btrContact);

        // Target airborne Mi-8MT first
        Assert.True(sim.TryEnqueue(1, new AttackCommand(1u, sim.Tick, vadsId, mi8Contact)));
        float maxPitchSeen = 0f;
        bool mi8Downed = false;
        for (int t = 0; t < 260; t++)
        {
            sim.Step();
            if (sim.World.TryGetArtilleryState(vadsId, out WorldState.UnitArtilleryState art))
            {
                maxPitchSeen = MathF.Max(maxPitchSeen, art.GunPitchRad);
            }
            if (!sim.World.TryGetUnit(mi8Id, out _) ||
                (sim.World.TryGetFlightState(mi8Id, out WorldState.UnitFlightState fs) && fs.Phase == FlightPhase.Crashing))
            {
                mi8Downed = true;
                break;
            }
        }
        Assert.True(maxPitchSeen > 0.12f, $"M163 VADS must pitch its Vulcan barrels up toward airborne Mi-8MT, maxPitch={maxPitchSeen:F3}.");
        Assert.True(mi8Downed, "M163 VADS 20 mm Vulcan must shoot down airborne Mi-8MT within 13 seconds.");

        // Next engage light-armored BTR-70 and verify Vulcan kills it cleanly
        Assert.True(sim.TryEnqueue(1, new AttackCommand(2u, sim.Tick, vadsId, btrContact)));
        bool btrDestroyed = false;
        for (int t = 0; t < 220; t++)
        {
            sim.Step();
            if (!sim.World.TryGetUnit(btrId, out _))
            {
                btrDestroyed = true;
                break;
            }
        }
        Assert.True(btrDestroyed, "M163 VADS 20 mm Vulcan must shred light-armored BTR-70.");
    }
}
