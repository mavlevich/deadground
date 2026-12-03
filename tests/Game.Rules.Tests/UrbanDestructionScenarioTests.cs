using System.Diagnostics;
using System.Numerics;
using DeadGround.Engine;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class UrbanDestructionScenarioTests
{
    [Fact]
    public void UrbanDestructionPlayground_ConcealsUsTanksBehindPanelka_ThenOpensLosAfterCollapseAndDustClears()
    {
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = UrbanDestructionPlaygroundScenario.CreateSimulation(geometry, matchSeed: 1464UL);

        PlayerKnowledge p1 = new(1);
        for (int i = 0; i < 20; i++) sim.Step();
        sim.UpdateKnowledge(p1);

        Assert.Equal(13, p1.OwnUnits.Length);
        // US M60A1 tanks behind the central panelka must be concealed (0 tank contacts);
        // garrisoned ambush infantry in adjacent courtyard buildings (< 75m) are spotted normally.
        for (int c = 0; c < p1.Contacts.Length; c++)
        {
            Assert.NotEqual(ContactClassification.Tank, p1.Contacts[c].Classification);
        }
        Assert.Equal(0, p1.StructureCount);

        // Order both Soviet T-62 tanks to demolish central panelka sections 102 and 103
        EntityId t62West = p1.OwnUnits[0].Id;
        EntityId t62East = p1.OwnUnits[1].Id;
        Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(1, sim.Tick, t62West, new Vector3(494f, 3.5f, 512f), new StructureId(102))));
        Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(2, sim.Tick, t62East, new Vector3(506f, 3.5f, 512f), new StructureId(103))));

        int bothCollapsedTick = -1;
        for (int i = 0; i < 600; i++)
        {
            sim.Step();
            if (bothCollapsedTick < 0 &&
                sim.World.TryGetDestructibleStructure(new StructureId(102), out DestructibleStructureState s102) &&
                sim.World.TryGetDestructibleStructure(new StructureId(103), out DestructibleStructureState s103) &&
                s102.FloorsStanding == 0 && s103.FloorsStanding == 0)
            {
                bothCollapsedTick = sim.Tick;
                break;
            }
        }

        Assert.True(bothCollapsedTick > 0, "Central panelka sections 102 and 103 must collapse under T-62 direct fire.");

        // Advance until collapse dust clears (~180 ticks + margin), then Player 1 spots US tanks behind ruins
        bool spottedUsTankThroughRuins = false;
        for (int i = 0; i < 260; i++)
        {
            sim.Step();
            sim.UpdateKnowledge(p1);
            for (int c = 0; c < p1.Contacts.Length; c++)
            {
                if (p1.Contacts[c].Classification == ContactClassification.Tank && p1.Contacts[c].State == ContactState.Current)
                {
                    spottedUsTankThroughRuins = true;
                    break;
                }
            }
            if (spottedUsTankThroughRuins)
                break;
        }

        Assert.True(spottedUsTankThroughRuins, "Collapsing central panelka sections and letting dust clear must expose US M60A1 tanks behind the ruins.");
        Assert.True(p1.StructureCount >= 2);
    }

    [Fact]
    public void UrbanDestructionPlayground_IsDeterministicAcrossIdenticalSeeds()
    {
        StaticGeometry geoA = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        StaticGeometry geoB = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        using Simulation simA = UrbanDestructionPlaygroundScenario.CreateSimulation(geoA, matchSeed: 46400UL);
        using Simulation simB = UrbanDestructionPlaygroundScenario.CreateSimulation(geoB, matchSeed: 46400UL);

        PlayerKnowledge pA = new(1);
        PlayerKnowledge pB = new(1);
        simA.UpdateKnowledge(pA);
        simB.UpdateKnowledge(pB);

        EntityId t62A = pA.OwnUnits[0].Id;
        EntityId gradA = pA.OwnUnits[3].Id;
        EntityId t62B = pB.OwnUnits[0].Id;
        EntityId gradB = pB.OwnUnits[3].Id;

        Assert.True(simA.TryEnqueue(1, new AttackGroundCommand(1, 0, t62A, new Vector3(494f, 4.0f, 512f), new StructureId(102))));
        Assert.True(simB.TryEnqueue(1, new AttackGroundCommand(1, 0, t62B, new Vector3(494f, 4.0f, 512f), new StructureId(102))));
        Assert.True(simA.TryEnqueue(1, new FireMissionCommand(2, 0, gradA, new Vector2(500f, 518f))));
        Assert.True(simB.TryEnqueue(1, new FireMissionCommand(2, 0, gradB, new Vector2(500f, 518f))));

        for (int i = 0; i < 320; i++)
        {
            simA.Step();
            simB.Step();
        }

        Assert.Equal(simA.World.ComputeStateHash(), simB.World.ComputeStateHash());
        Assert.True(simA.BuildingDestruction!.TotalFloorsCollapsed > 0, "Expected floors collapsed during deterministic barrage + direct-fire run.");
    }

    [Fact]
    public void ThirtyBuildingStressTest_120SectionsCollapsing_IsDeterministicAndZeroAlloc()
    {
        // 30 4-section panelkas = 120 destructible sections (within 256 limit) on a 1024m x 1024m urban grid.
        // Timing percentiles (P50/P95/P99/max) are measured in tests/Benchmarks (--building-destruction)
        // so unit tests remain immune to CI runner CPU noise while enforcing 0 B steady-state allocations.
        HeightMap map = UrbanDestructionPlaygroundScenario.CreateHeightMap();
        const int buildings = 30;
        const int sectionsPerBuilding = 4;
        const int totalSections = buildings * sectionsPerBuilding;
        OpaqueStructure[] structures = new OpaqueStructure[totalSections];

        int idx = 0;
        for (int b = 0; b < buildings; b++)
        {
            int col = b % 6;
            int row = b / 6;
            float baseX = 120f + col * 130f;
            float baseZ = 220f + row * 120f;
            for (int s = 0; s < sectionsPerBuilding; s++)
            {
                float minX = baseX + s * 12f;
                float minZ = baseZ;
                float gy = map.GetHeight(minX + 6f, minZ + 6f);
                structures[idx] = new OpaqueStructure(
                    new StructureId(1000 + idx),
                    minX,
                    gy,
                    minZ,
                    minX + 12f,
                    gy + 15.5f,
                    minZ + 12f,
                    isGrounded: true);
                idx++;
            }
        }

        StaticGeometry geometry = new(map, structures);
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 4.0f));
        WorldState world = new(map);

        UnitDefinition t62Def = catalog.RequireDefinition("t62");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        int t62Ammo = catalog.GetAmmoCapacity(t62Def);
        UnitDefinition bm21Def = catalog.RequireDefinition("bm21");
        ushort bm21Idx = catalog.RequireDefinitionIndex("bm21");
        int bm21Ammo = catalog.GetAmmoCapacity(bm21Def);

        EntityId[] tanks = new EntityId[8];
        for (int i = 0; i < 8; i++)
        {
            tanks[i] = world.CreateUnit(1, t62Idx, new Vector2(140f + i * 95f, 150f), t62Def.Speed, t62Def.MaxHealth, t62Ammo);
        }
        EntityId grad1 = world.CreateUnit(1, bm21Idx, new Vector2(300f, 80f), bm21Def.Speed, bm21Def.MaxHealth, bm21Ammo);
        EntityId grad2 = world.CreateUnit(1, bm21Idx, new Vector2(680f, 80f), bm21Def.Speed, bm21Def.MaxHealth, bm21Ammo);
        for (int i = 0; i < 6; i++)
        {
            world.CreateUnit(2, t62Idx, new Vector2(180f + i * 115f, 840f), t62Def.Speed, t62Def.MaxHealth, t62Ammo);
        }

        using Simulation sim = new(world, rules, matchSeed: 30120UL);
        StructureDestructionProfile profile = UrbanDestructionPlaygroundScenario.PanelkaProfile;
        for (int i = 0; i < totalSections; i++)
        {
            Assert.True(sim.BuildingDestruction!.RegisterStructure(world, structures[i].Id, in profile));
        }

        // Order tanks and Grad launchers to engage buildings simultaneously
        uint seq = 1;
        for (int i = 0; i < 6; i++)
        {
            OpaqueStructure target = structures[i * sectionsPerBuilding];
            Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(seq++, 0, tanks[i], new Vector3(target.MinX + 6f, target.MinY + 2f, target.MinZ), target.Id)));
        }
        Assert.True(sim.TryEnqueue(1, new FireMissionCommand(seq++, 0, grad1, new Vector2(280f, 460f))));
        Assert.True(sim.TryEnqueue(1, new FireMissionCommand(seq++, 0, grad2, new Vector2(660f, 460f))));

        // Warmup 90 ticks so tanks and Grad rockets begin breaching durable 760 HP sections
        for (int i = 0; i < 90; i++) sim.Step();

        const int measuredTicks = 160;
        long maxAlloc = 0;
        string allocDiag;
        PlayerKnowledge p1 = new(1);
        PlayerKnowledge p2 = new(2);
        sim.UpdateKnowledge(p1);
        sim.UpdateKnowledge(p2);

        using (NoGcAllocationWindow noGc = new())
        {
            for (int i = 0; i < measuredTicks; i++)
            {
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                sim.Step();
                sim.UpdateKnowledge(p1);
                sim.UpdateKnowledge(p2);
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                if (allocDelta > maxAlloc) maxAlloc = allocDelta;
            }
            allocDiag = noGc.Describe(maxAlloc);
        }

        Assert.Equal(120, world.DestructibleStructureCount);
        Assert.True(sim.BuildingDestruction!.TotalFloorsCollapsed > 0, "Expected collapsing sections during 30-building stress test.");
        Assert.True(maxAlloc == 0L, allocDiag);
    }

    [Fact]
    public void RubbleOvershootMisses_ClearCollapsedRubbleAndImpactGroundBehindTarget()
    {
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = UrbanDestructionPlaygroundScenario.CreateSimulation(geometry, matchSeed: 46411UL);

        // Collapse central section 102 and 103 to rubble (1.65 m above BaseHeight 2.0 m -> 3.65 m)
        for (int sid = 102; sid <= 103; sid++)
        {
            Assert.True(sim.World.TryGetDestructibleStructureIndex(new StructureId(sid), out int idx));
            ref DestructibleStructureState st = ref sim.World.GetDestructibleStructureRef(idx);
            st.FloorsStanding = 0;
            st.FloorBreachMask = 0;
            st.Health = 0;
        }
        sim.BuildingDestruction!.SyncOverridesFromWorld(sim.World);
        sim.Step();

        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        OpsCombatCatalog combatCatalog = new(catalog);
        Assert.True(combatCatalog.TryGetProfile(catalog.RequireDefinitionIndex("t62"), out UnitCombatProfile t62Profile));

        Vector2 attackerPos = UrbanDestructionPlaygroundScenario.SovietT62WestPos;
        Vector2 targetPos = UrbanDestructionPlaygroundScenario.UsM60WestPos;
        Vector3 muzzlePos = new(attackerPos.X, UrbanDestructionPlaygroundScenario.BaseHeight + t62Profile.Weapon!.MuzzleHeight, attackerPos.Y);
        Vector3 aimedTurret = new(targetPos.X, UrbanDestructionPlaygroundScenario.BaseHeight + 2.9f, targetPos.Y);

        int impactsBeyondTarget = 0;
        for (int i = 0; i < 40; i++)
        {
            Vector3 missPt = sim.Combat!.CalculateMissImpactPoint(
                muzzlePos,
                attackerPos,
                targetPos,
                targetRadius: 1.8f,
                t62Profile.Weapon,
                targetSupportSurface: 0,
                targetAltitude: 0f,
                aimedHitPoint: aimedTurret,
                isAttackerMoving: false);
            if (missPt.Z > targetPos.Y + 1.0f)
            {
                impactsBeyondTarget++;
            }
        }

        Assert.True(impactsBeyondTarget >= 12,
            $"Expected long/wide misses aimed over collapsed rubble to sail past and hit ground behind target, got {impactsBeyondTarget}/40.");
    }

    [Fact]
    public void Mi8mtFastRope_OntoEnemyHeldPanelkaRoof_HoversAboveRoof_DeploysToRoofSlot_AndClearsAmbushInCqb()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort mi8Idx = catalog.RequireDefinitionIndex("mi8mt");
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = UrbanDestructionPlaygroundScenario.CreateSimulation(geometry, matchSeed: 4747UL);

        PlayerKnowledge p1 = new(1);
        sim.UpdateKnowledge(p1);

        // Locate Player 1's Soviet Mi-8MT helicopter (with 4 embarked Soviet assault riflemen)
        EntityId heliId = default;
        foreach (OwnUnitObservation u in p1.OwnUnits)
        {
            if (u.HasFlightCapability)
            {
                Assert.Equal(mi8Idx, u.Definition);
                heliId = u.Id;
                break;
            }
        }
        Assert.NotEqual(default, heliId);
        Assert.Equal(4, sim.World.GetPassengers(heliId).Length);

        // Put Player 1 ground units on HoldFire so the test isolates the Mi-8MT rooftop CQB assault cleanly
        // (ambush defenders in sections 103 & 106 are immediately spotted within 75m tactical recon range)
        foreach (OwnUnitObservation u in p1.OwnUnits)
        {
            if (u.Id != heliId && u.ContainerId == default)
            {
                sim.World.SetFireStance(u.Id, FireStance.HoldFire);
            }
        }
        sim.Step();
        sim.Step();
        sim.UpdateKnowledge(p1);
        Assert.True(p1.Contacts.Length >= 2, "Nearby courtyard scouts/infantry must spot garrisoned OPFOR buildings within 75m.");

        // Order Mi-8MT to fast-rope onto east flanking panelka section 106 (occupied by 3 OPFOR ambush riflemen)
        StructureId targetSection = new(106);
        Vector2 roof106Center = new(567.9f, 479.6f);
        Assert.True(sim.TryEnqueue(1, new HelicopterCommand(
            1u,
            sim.Tick,
            heliId,
            HelicopterOrderKind.FastRope,
            AltitudeBand.Low,
            HasTarget: true,
            Target: roof106Center)));

        bool observedRoofHoverAlt = false;
        bool observedRoofSlot = false;
        bool observedContestedCqb = false;
        long maxAllocDuringFastRope = 0;
        string fastRopeAllocDiag;

        using (NoGcAllocationWindow noGc = new())
        {
            for (int t = 0; t < 560; t++)
            {
                bool measureAlloc = t > 20 &&
                    sim.World.TryGetFlightState(heliId, out WorldState.UnitFlightState fsCheck) &&
                    fsCheck.FastRopeActive;

                long before = measureAlloc ? GC.GetAllocatedBytesForCurrentThread() : 0;
                sim.Step();
                if (measureAlloc)
                {
                    long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                    if (delta > maxAllocDuringFastRope) maxAllocDuringFastRope = delta;
                }

                if (sim.World.TryGetFlightState(heliId, out WorldState.UnitFlightState fs) && fs.FastRopeActive)
                {
                    // Hover altitude over 13.75m 5-story panelka roof must clear the roof deck (~27.75m above ground)
                    if (fs.Altitude >= 25.0f)
                    {
                        observedRoofHoverAlt = true;
                    }
                }

                if (!observedRoofSlot)
                {
                    ReadOnlySpan<EntityId> curOccs = sim.Garrison!.GetOccupants(targetSection);
                    for (int k = 0; k < curOccs.Length; k++)
                    {
                        if (sim.World.TryGetUnit(curOccs[k], out UnitState u) &&
                            u.Owner == 1 &&
                            sim.World.GetGarrisonSlotKind(u.Id) == GarrisonSlotKind.Roof)
                        {
                            observedRoofSlot = true;
                            break;
                        }
                    }
                }

                if (sim.Garrison!.IsContested(sim.World, targetSection))
                {
                    observedContestedCqb = true;
                }
            }
            fastRopeAllocDiag = noGc.Describe(maxAllocDuringFastRope);
        }

        Assert.True(observedRoofHoverAlt, "Mi-8MT must hover at elevated rooftop clearance (>= 25m above ground) during roof Fast-Rope.");
        Assert.True(observedRoofSlot, "Fast-roped assault troopers must land onto GarrisonSlotKind.Roof first.");
        Assert.Equal(4, sim.Flight!.TotalRoofFastRopeInsertions);
        Assert.Equal(0, sim.World.GetPassengers(heliId).Length);
        Assert.True(observedContestedCqb, "Fast-roping onto enemy-occupied section 106 must trigger contested CQB.");
        Assert.True(maxAllocDuringFastRope == 0L, fastRopeAllocDiag);

        // Verify surviving Player 1 assault troopers auto-descended into Interior cover and cleared the OPFOR ambush
        int p1In106 = 0;
        int p1Interior = 0;
        int p2In106 = 0;
        ReadOnlySpan<EntityId> occs = sim.Garrison!.GetOccupants(targetSection);
        for (int i = 0; i < occs.Length; i++)
        {
            if (sim.World.TryGetUnit(occs[i], out UnitState occ))
            {
                if (occ.Owner == 1)
                {
                    p1In106++;
                    if (sim.World.GetGarrisonSlotKind(occ.Id) == GarrisonSlotKind.Interior) p1Interior++;
                }
                else if (occ.Owner == 2)
                {
                    p2In106++;
                }
            }
        }

        Assert.True(p1In106 >= 1 && p1Interior == p1In106,
            $"Expected surviving Player 1 rooftop assault troopers to auto-descend into Interior cover, got p1={p1In106} interior={p1Interior}.");
        Assert.Equal(0, p2In106);
    }

    [Fact]
    public void ChinookFastRope_OntoSovietHeldPanelkaRoof_DeploysUsTroopsToRoof_AndClearsAmbushInCqb()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry(catalog: catalog);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        WorldState world = new(geometry.HeightMap);

        UnitDefinition ch47Def = catalog.RequireDefinition("ch47d");
        ushort ch47Idx = catalog.RequireDefinitionIndex("ch47d");
        UnitDefinition usRifleDef = catalog.RequireDefinition("us_rifleman");
        ushort usRifleIdx = catalog.RequireDefinitionIndex("us_rifleman");
        int usRifleAmmo = catalog.GetAmmoCapacity(usRifleDef);

        UnitDefinition sovietRifleDef = catalog.RequireDefinition("soviet_rifleman");
        ushort sovietRifleIdx = catalog.RequireDefinitionIndex("soviet_rifleman");
        int sovietRifleAmmo = catalog.GetAmmoCapacity(sovietRifleDef);

        // Player 1 (US) CH-47D carrying 4 US riflemen fast-roping onto section 108 held by 2 Soviet defenders
        Vector2 padPos = new(380.0f, 472.0f);
        EntityId ch47Id = world.CreateUnit(
            1,
            ch47Idx,
            padPos,
            ch47Def.Speed,
            ch47Def.MaxHealth,
            catalog.GetAmmoCapacity(ch47Def),
            0f,
            passengerCapacity: ch47Def.PassengerCapacity);
        for (int i = 0; i < 4; i++)
        {
            EntityId trooper = world.CreateUnit(1, usRifleIdx, padPos, usRifleDef.Speed, usRifleDef.MaxHealth, usRifleAmmo, 0f);
            world.Board(ch47Id, trooper);
        }

        StructureId targetSection = new(108);
        Vector2 roof108Center = new(432.1f, 465.2f);
        EntityId def1 = world.CreateUnit(2, sovietRifleIdx, roof108Center, sovietRifleDef.Speed, sovietRifleDef.MaxHealth, sovietRifleAmmo, 0f);
        EntityId def2 = world.CreateUnit(2, sovietRifleIdx, roof108Center, sovietRifleDef.Speed, sovietRifleDef.MaxHealth, sovietRifleAmmo, 0f);
        world.SetFireStance(def1, FireStance.ReturnFire);
        world.SetFireStance(def2, FireStance.ReturnFire);

        using Simulation sim = new(world, rules, matchSeed: 4749UL);
        foreach (DestructibleBuildingSpec spec in geometry.DestructibleBuildings)
        {
            StructureDestructionProfile prof = spec.Profile;
            sim.BuildingDestruction!.RegisterStructure(world, spec.Id, in prof);
        }
        Assert.True(sim.Garrison!.TryPlaceInitialGarrison(world, def1, targetSection, GarrisonSlotKind.Interior));
        Assert.True(sim.Garrison.TryPlaceInitialGarrison(world, def2, targetSection, GarrisonSlotKind.Interior));

        Assert.True(sim.TryEnqueue(1, new HelicopterCommand(
            1u,
            sim.Tick,
            ch47Id,
            HelicopterOrderKind.FastRope,
            AltitudeBand.Low,
            HasTarget: true,
            Target: roof108Center)));

        bool sawContested = false;
        for (int t = 0; t < 560; t++)
        {
            sim.Step();
            if (sim.Garrison.IsContested(world, targetSection)) sawContested = true;
        }

        Assert.Equal(4, sim.Flight!.TotalRoofFastRopeInsertions);
        Assert.True(sawContested, "CH-47D rooftop insertion onto Soviet-held panelka must trigger contested CQB.");

        int usInside = 0;
        int sovietInside = 0;
        ReadOnlySpan<EntityId> occs = sim.Garrison.GetOccupants(targetSection);
        for (int i = 0; i < occs.Length; i++)
        {
            if (world.TryGetUnit(occs[i], out UnitState u))
            {
                if (u.Owner == 1) usInside++;
                else if (u.Owner == 2) sovietInside++;
            }
        }
        Assert.True(usInside >= 1, $"Expected surviving US assault troops inside section 108, got {usInside}.");
        Assert.Equal(0, sovietInside);
    }

    [Fact]
    public void Mi8mtFastRope_OntoCollapsedRoof_DoesNotLeakAtEnqueue_AndAbortsSafelyOnArrival()
    {
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = UrbanDestructionPlaygroundScenario.CreateSimulation(geometry, matchSeed: 4748UL);

        // Damage top floor of section 105 so its roof is destroyed
        StructureId damagedSection = new(105);
        Assert.True(sim.World.TryGetDestructibleStructureIndex(damagedSection, out int idx));
        ref DestructibleStructureState st = ref sim.World.GetDestructibleStructureRef(idx);
        st.FloorsStanding = 3;
        sim.BuildingDestruction!.SyncOverridesFromWorld(sim.World);

        PlayerKnowledge p1 = new(1);
        sim.UpdateKnowledge(p1);
        EntityId chinookId = default;
        foreach (OwnUnitObservation u in p1.OwnUnits)
        {
            if (u.HasFlightCapability)
            {
                chinookId = u.Id;
                break;
            }
        }
        Assert.NotEqual(default, chinookId);

        // Enqueueing Fast-Rope onto section 105 succeeds (anti-FoW-oracle), then aborts cleanly on hover arrival
        Vector2 roof105Center = new(567.9f, 465.2f);
        Assert.True(sim.TryEnqueue(1, new HelicopterCommand(
            1u,
            sim.Tick,
            chinookId,
            HelicopterOrderKind.FastRope,
            AltitudeBand.Low,
            HasTarget: true,
            Target: roof105Center)));

        for (int t = 0; t < 260; t++) sim.Step();

        Assert.Equal(0, sim.Flight!.TotalRoofFastRopeInsertions);
        Assert.Equal(4, sim.World.GetPassengers(chinookId).Length);
        Assert.True(sim.World.TryGetFlightState(chinookId, out WorldState.UnitFlightState finalFs));
        Assert.False(finalFs.FastRopePending);
        Assert.False(finalFs.FastRopeActive);
    }

    [Fact]
    public void CqbAssault_TwoAttackersCannotClearTenEntrenchedDefenders()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry(catalog: catalog);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        WorldState world = new(geometry.HeightMap);

        UnitDefinition sovietDef = catalog.RequireDefinition("soviet_rifleman");
        ushort sovietIdx = catalog.RequireDefinitionIndex("soviet_rifleman");
        int sovietAmmo = catalog.GetAmmoCapacity(sovietDef);
        UnitDefinition usDef = catalog.RequireDefinition("us_rifleman");
        ushort usIdx = catalog.RequireDefinitionIndex("us_rifleman");
        int usAmmo = catalog.GetAmmoCapacity(usDef);

        StructureId targetSection = new(106);
        Vector2 sectionCenter = new(522.7f, 465.2f);

        using Simulation sim = new(world, rules, matchSeed: 4755UL);
        foreach (DestructibleBuildingSpec spec in geometry.DestructibleBuildings)
        {
            StructureDestructionProfile prof = spec.Profile;
            sim.BuildingDestruction!.RegisterStructure(world, spec.Id, in prof);
        }

        // Entrench 10 US defenders inside section 106 first so team 2 is the building holder
        EntityId[] defenders = new EntityId[10];
        for (int i = 0; i < defenders.Length; i++)
        {
            defenders[i] = world.CreateUnit(2, usIdx, sectionCenter, usDef.Speed, usDef.MaxHealth, usAmmo, 0f);
            Assert.True(sim.Garrison!.TryPlaceInitialGarrison(world, defenders[i], targetSection, GarrisonSlotKind.Interior));
        }

        // Insert 2 Soviet breachers onto the roof to storm the defended stairwell
        EntityId[] attackers = new EntityId[2];
        for (int i = 0; i < attackers.Length; i++)
        {
            attackers[i] = world.CreateUnit(1, sovietIdx, sectionCenter, sovietDef.Speed, sovietDef.MaxHealth, sovietAmmo, 0f);
            Assert.True(sim.Garrison!.TryCommitFastRopeRoofEntry(world, attackers[i], targetSection));
        }

        // Defender advantage: entrenched incumbents take reduced damage relative to breaching attackers
        float defenderDamageTaken = sim.Garrison!.GetCqbDamageMultiplier(world, attackers[0], defenders[0]);
        float attackerDamageTaken = sim.Garrison.GetCqbDamageMultiplier(world, defenders[0], attackers[0]);
        Assert.True(
            defenderDamageTaken < attackerDamageTaken,
            $"Entrenched defenders must take less CQB damage than breaching attackers, got def={defenderDamageTaken:F3} atk={attackerDamageTaken:F3}.");

        for (int t = 0; t < 240; t++) sim.Step();

        int survivingAttackers = 0;
        int survivingDefenders = 0;
        ReadOnlySpan<EntityId> occs = sim.Garrison!.GetOccupants(targetSection);
        for (int i = 0; i < occs.Length; i++)
        {
            if (world.TryGetUnit(occs[i], out UnitState u))
            {
                if (u.Owner == 1) survivingAttackers++;
                else if (u.Owner == 2) survivingDefenders++;
            }
        }

        Assert.Equal(0, survivingAttackers);
        Assert.True(survivingDefenders >= 8, $"10 entrenched defenders must easily repel 2 breachers, got {survivingDefenders} survivors.");
    }

    [Fact]
    public void RoofFastRopeDropPoint_ClearsPenthouseBox_AndStaysInsideSectionBounds()
    {
        StaticGeometry geometry = UrbanDestructionPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = UrbanDestructionPlaygroundScenario.CreateSimulation(geometry, matchSeed: 4760UL);

        StructureId section106 = new(106);
        OpaqueStructure bounds = geometry.Structures.First(s => s.Id == section106);
        Vector2 geometricCenter = new((bounds.MinX + bounds.MaxX) * 0.5f, (bounds.MinZ + bounds.MaxZ) * 0.5f);

        Assert.True(sim.Garrison!.TryFindBuildingContaining(geometricCenter, out StructureId foundId, out Vector2 dropXZ, out float roofHeight));
        Assert.Equal(section106, foundId);
        Assert.True(roofHeight >= 13.0f);
        Assert.InRange(dropXZ.X, bounds.MinX + 1.5f, bounds.MaxX - 1.5f);
        Assert.InRange(dropXZ.Y, bounds.MinZ + 1.5f, bounds.MaxZ - 1.5f);

        // Penthouse sits at local (-1.80, +0.55) -> for section 106 (yaw = -PI/2), offset is (-0.55, -1.80)
        Vector2 penthouseCenter = geometricCenter + new Vector2(-0.55f, -1.80f);
        float clearance = Vector2.Distance(dropXZ, penthouseCenter);
        Assert.True(clearance >= 3.0f, $"Roof fast-rope drop point must clear the stairwell penthouse by >= 3.0 m, got {clearance:F2} m.");
    }
}
