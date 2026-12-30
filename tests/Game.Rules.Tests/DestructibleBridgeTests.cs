using System.Diagnostics;
using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class DestructibleBridgeTests
{
    private static StaticGeometry CreateSingleBridgeRiverGeometry(
        out BridgeStructure bridge,
        int maxHealth = 320,
        int structuralArmor = 15)
    {
        // 320x320 map with a vertical 60m-wide river at X=[130..190], bed Y=0.0, banks Y=4.0, water surface Y=2.0.
        const int res = 65;
        const float spacing = 5.0f;
        ushort[] heights = new ushort[res * res];
        for (int r = 0; r < res; r++)
        {
            for (int c = 0; c < res; c++)
            {
                float x = c * spacing;
                float h = x is >= 135f and <= 185f ? 0.0f : (x is >= 125f and <= 195f ? 1.5f : 4.0f);
                heights[r * res + c] = (ushort)MathF.Round(h * 100f);
            }
        }
        HeightMap map = new(res, res, spacing, 0.01f, heights);

        TerrainObstacle river = new(128f, 0f, 192f, 320f, TraversabilityCapabilities.Water);

        bridge = new BridgeStructure(
            new StructureId(1),
            new Vector2(120f, 160f),
            new Vector2(200f, 160f),
            width: 12f,
            startHeight: 4.1f,
            endHeight: 4.1f,
            thickness: 1.0f,
            maxHealth: maxHealth,
            structuralArmor: structuralArmor,
            isDestructible: true);

        return new StaticGeometry(
            map,
            structures: [],
            bridges: [bridge],
            terrainObstacles: [river],
            vegetationZones: [],
            vegetationClearings: [],
            waterSurfaceLevel: 2.0f);
    }

    [Fact]
    public void AttackGround_TankShells_DamageAndDestroyBridge_AndEmitEvents()
    {
        StaticGeometry geometry = CreateSingleBridgeRiverGeometry(out BridgeStructure bridge, maxHealth: 260, structuralArmor: 10);
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog);
        using Simulation sim = new(world, rules);

        EntityId tank = world.CreateUnit(1, t62Idx, new Vector2(85f, 160f), t62Def.SpeedRoad, t62Def.MaxHealth, catalog.GetAmmoCapacity(t62Def));
        world.SetFireStance(tank, FireStance.HoldFire);
        sim.Step();

        Assert.True(world.TryGetBridgeState(bridge.Id, out BridgeRuntimeState initial));
        Assert.Equal(BridgeDamageState.Intact, initial.State);
        Assert.Equal(260, initial.Health);
        Assert.True(sim.Navigation!.Grid.IsBridgePassable(bridge.Id));
        uint versionBefore = sim.Navigation.Grid.GeometryVersion;

        Vector3 aimPt = new(160f, 4.2f, 160f);
        Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(1u, sim.Tick, tank, aimPt, bridge.Id)));

        bool sawDamagedEvent = false;
        bool sawDestroyedEvent = false;
        for (int t = 0; t < 1600; t++)
        {
            sim.Step();
            ReadOnlySpan<CombatEventObservation> events = sim.Combat!.GetEvents(1);
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].Kind == CombatEventKind.BridgeDamaged && events[e].StructureId == bridge.Id)
                    sawDamagedEvent = true;
                if (events[e].Kind == CombatEventKind.BridgeDestroyed && events[e].StructureId == bridge.Id)
                    sawDestroyedEvent = true;
            }
            if (sawDestroyedEvent) break;
        }

        Assert.True(sawDamagedEvent, "Bridge must emit BridgeDamaged event while taking structural hits.");
        Assert.True(sawDestroyedEvent, "Bridge must emit BridgeDestroyed event on collapse.");
        Assert.True(world.TryGetBridgeState(bridge.Id, out BridgeRuntimeState finalState));
        Assert.Equal(BridgeDamageState.Destroyed, finalState.State);
        Assert.Equal(0, finalState.Health);
        Assert.False(sim.Navigation.Grid.IsBridgePassable(bridge.Id));
        Assert.True(sim.Navigation.Grid.GeometryVersion > versionBefore);

        // Tank should automatically clear its AttackGround order once it observes the bridge destroyed
        sim.Step();
        Assert.True(world.TryGetCombatState(tank, out WorldState.CombatState cs));
        Assert.False(cs.HasAttackGroundOrder, "Attacker observing bridge collapse must stop AttackGround automatically.");
    }

    [Fact]
    public void CollapsingBridge_DestroysTankOverWater_AndDropsAmphibiousBtr70SafelyIntoSwim()
    {
        StaticGeometry geometry = CreateSingleBridgeRiverGeometry(out BridgeStructure bridge, maxHealth: 200, structuralArmor: 10);
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        ushort btrIdx = catalog.RequireDefinitionIndex("btr70");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");
        UnitDefinition btrDef = catalog.RequireDefinition("btr70");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog);
        using Simulation sim = new(world, rules);

        // Place T-62 (non-amphibious) and BTR-70 (amphibious) directly over the river span on bridge deck (surface 1)
        EntityId tank = world.CreateUnit(1, t62Idx, new Vector2(152f, 160f), t62Def.SpeedRoad, t62Def.MaxHealth, catalog.GetAmmoCapacity(t62Def));
        EntityId btr = world.CreateUnit(1, btrIdx, new Vector2(168f, 160f), btrDef.SpeedRoad, btrDef.MaxHealth, catalog.GetAmmoCapacity(btrDef));
        world.UpdateUnitNavigation(tank, new Vector2(152f, 160f), new Vector2(152f, 160f), false, supportSurface: (uint)bridge.Id.Value);
        world.UpdateUnitNavigation(btr, new Vector2(168f, 160f), new Vector2(168f, 160f), false, supportSurface: (uint)bridge.Id.Value);
        world.SetFireStance(tank, FireStance.HoldFire);
        world.SetFireStance(btr, FireStance.HoldFire);
        sim.Step();

        // Collapse bridge with heavy artillery splash
        BridgeSplashResult[] splashResults = new BridgeSplashResult[4];
        int hitCount = sim.BridgeDestruction!.ApplySplashDamage(
            world,
            sim.Tick,
            new Vector3(160f, 4.1f, 160f),
            splashRadius: 15f,
            structuralDamage: 400,
            splashResults);

        Assert.Equal(1, hitCount);
        Assert.True(splashResults[0].Destroyed);
        Assert.Equal(1, sim.BridgeDestruction.TotalBridgesDestroyed);
        Assert.Equal(1, sim.BridgeDestruction.TotalUnitsLostOnCollapse);

        // Non-amphibious tank over water is destroyed; amphibious BTR-70 survives floating on water surface 0
        Assert.False(world.TryGetUnit(tank, out _), "Non-amphibious tank on collapsing river bridge must be destroyed.");
        Assert.True(world.TryGetUnit(btr, out UnitState btrAfter), "Amphibious BTR-70 must survive bridge collapse into water.");
        Assert.Equal(0u, btrAfter.SupportSurface);
        Assert.True(geometry.IsPointInWater(btrAfter.Position, btrAfter.SupportSurface));

        // Surviving amphibious BTR-70 can swim cleanly to the eastern shore
        Assert.True(sim.TryEnqueue(1, new MoveCommand(1u, sim.Tick, btr, new Vector2(225f, 160f))));
        for (int t = 0; t < 800; t++) sim.Step();
        Assert.True(world.TryGetUnit(btr, out UnitState btrShore));
        Assert.True(btrShore.Position.X > 205f, $"Amphibious BTR-70 should swim to east bank, ended at X={btrShore.Position.X:F1}.");
    }

    [Fact]
    public void DestroyedBridge_BlocksTankCrossing_WhileAmphibiousSwimsAcross()
    {
        StaticGeometry geometry = CreateSingleBridgeRiverGeometry(out BridgeStructure bridge, maxHealth: 150, structuralArmor: 0);
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        ushort btrIdx = catalog.RequireDefinitionIndex("btr70");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");
        UnitDefinition btrDef = catalog.RequireDefinition("btr70");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog);
        using Simulation sim = new(world, rules);

        EntityId tank = world.CreateUnit(1, t62Idx, new Vector2(95f, 160f), t62Def.Speed);
        EntityId btr = world.CreateUnit(1, btrIdx, new Vector2(95f, 180f), btrDef.Speed);
        world.SetFireStance(tank, FireStance.HoldFire);
        world.SetFireStance(btr, FireStance.HoldFire);

        // Destroy the only bridge on the map
        Assert.True(sim.BridgeDestruction!.ApplyDirectHit(world, sim.Tick, bridge.Id, new Vector3(160f, 4.1f, 160f), 250, out _, out bool destroyed));
        Assert.True(destroyed);
        Assert.False(sim.Navigation!.Grid.IsPointClear(new Vector2(160f, 160f), 2.0f, TraversabilityCapabilities.DefaultVehicle, (uint)bridge.Id.Value));

        // Order both tank and amphibious BTR-70 to the east bank
        Assert.True(sim.TryEnqueue(1, new MoveCommand(1u, sim.Tick, tank, new Vector2(230f, 160f))));
        Assert.True(sim.TryEnqueue(1, new MoveCommand(2u, sim.Tick, btr, new Vector2(230f, 180f))));

        for (int t = 0; t < 1600; t++) sim.Step();

        Assert.True(world.TryGetUnit(tank, out UnitState tankEnd));
        Assert.True(tankEnd.Position.X < 126f, $"Tank must not cross river after only bridge is destroyed, reached X={tankEnd.Position.X:F1}.");

        Assert.True(world.TryGetUnit(btr, out UnitState btrEnd));
        Assert.True(btrEnd.Position.X > 210f, $"Amphibious BTR-70 must swim across after bridge collapse, reached X={btrEnd.Position.X:F1}.");
    }

    [Fact]
    public void FogOfWar_AndWireProtocolV34_ReplicateBridgeCollapseOnlyWhenObserved_AndZeroTickAllocs()
    {
        Assert.Equal(35, MatchSetup.CurrentProtocolVersion);
        Assert.Equal(35, WireProtocol.Version);

        StaticGeometry geometry = CreateSingleBridgeRiverGeometry(out BridgeStructure bridge, maxHealth: 150, structuralArmor: 0);
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort brdmIdx = catalog.RequireDefinitionIndex("brdm2");
        UnitDefinition brdmDef = catalog.RequireDefinition("brdm2");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog);
        using Simulation sim = new(world, rules);

        // Player 1 scout watches the bridge closely; Player 2 unit is far behind an occluding corner (out of sensor range if placed far, or test via LOS)
        EntityId p1Observer = world.CreateUnit(1, brdmIdx, new Vector2(105f, 160f), brdmDef.Speed);
        world.SetFireStance(p1Observer, FireStance.HoldFire);
        sim.Step();

        // Destroy bridge while Player 1 observes (Player 2 has no units, so Player 2 cannot observe it)
        Assert.True(sim.BridgeDestruction!.ApplyDirectHit(world, sim.Tick, bridge.Id, new Vector3(160f, 4.1f, 160f), 250, out _, out bool destroyed));
        Assert.True(destroyed);
        sim.Step();

        Assert.Single(sim.Detection!.GetKnownBridges(1).ToArray());
        Assert.Empty(sim.Detection.GetKnownBridges(2).ToArray());

        // Verify WireProtocol v34 roundtrip via LocalSession -> ClientReplica
        using LocalSession session = new(sim, player: 1);
        session.Advance(1d / Simulation.TickRate);
        Assert.True(session.Replica.TryGetBridge(bridge.Id, out BridgeObservation replicaBridge));
        Assert.Equal(BridgeDamageState.Destroyed, replicaBridge.State);
        Assert.Equal((byte)0, replicaBridge.IntegrityPercent);

        // Verify stale v33 handshake rejection
        MatchSetup v34 = new(MatchSetup.CurrentProtocolVersion, catalog.ContentHash, MatchSetup.ComputeMapHash(geometry), "BridgeV34");
        MatchSetup v33 = v34 with { ProtocolVersion = 33 };
        Assert.False(v34.Matches(v33));

        // Verify zero per-tick allocations during normal ticks with destroyed bridge state active
        long allocBytes;
        using (new NoGcAllocationWindow())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int t = 0; t < 100; t++) sim.Step();
            allocBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0L, allocBytes);
    }

    [Fact]
    public void UstyeFullMap_BridgeCollapse_RebuildsNavigationFastWithoutFreeze()
    {
        StaticGeometry geometry = UstyeGroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        WorldState world = new(geometry.HeightMap, 32);
        OpsRules rules = new(
            geometry,
            catalog,
            UstyeGroundScenario.CreateNavigationTuning(),
            buildLimits: UstyeGroundScenario.CreateNavigationBuildLimits());
        using Simulation sim = new(world, rules);
        sim.Step();

        // CROSS-C is bridge id 2 on the 5000x5000 Ustye map
        StructureId crossC = new(2);
        Assert.True(world.TryGetBridgeState(crossC, out BridgeRuntimeState before));
        Assert.Equal(BridgeDamageState.Intact, before.State);

        BridgeStructure? bridgeDef = null;
        for (int i = 0; i < geometry.Bridges.Count; i++)
        {
            if (geometry.Bridges[i].Id == crossC)
            {
                bridgeDef = geometry.Bridges[i];
                break;
            }
        }
        Assert.NotNull(bridgeDef);

        Stopwatch sw = Stopwatch.StartNew();
        bool hit = sim.BridgeDestruction!.ApplyDirectHit(
            world,
            sim.Tick,
            crossC,
            new Vector3(bridgeDef!.Center.X, bridgeDef.MidHeight, bridgeDef.Center.Y),
            structuralDamage: 2000,
            out _,
            out bool destroyed);
        sw.Stop();

        Assert.True(hit);
        Assert.True(destroyed);
        Assert.False(sim.Navigation!.Grid.IsBridgePassable(crossC));
        Assert.True(sim.Navigation.Grid.IsBridgePassable(new StructureId(1)));
        Assert.True(sim.Navigation.Grid.IsBridgePassable(new StructureId(3)));
        // Full 5km Ustye nav rebuild takes multi-second stall; localized bridge collapse must stay fast
        // even under shared CI runner CPU contention.
        Assert.True(
            sw.ElapsedMilliseconds < 500,
            $"Full 5km Ustye bridge collapse nav update took {sw.ElapsedMilliseconds} ms (must be < 500 ms to avoid frame freeze).");
    }
}
