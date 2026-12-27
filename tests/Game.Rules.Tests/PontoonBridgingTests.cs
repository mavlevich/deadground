using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class PontoonBridgingTests
{
    private static StaticGeometry CreateRiverGeometry(
        float riverHalfWidth = 30f,
        bool includeStaticBridge = false,
        bool steepWestBank = false,
        float mapSize = 320f,
        float spacing = 4.0f)
    {
        int res = (int)(mapSize / spacing) + 1;
        float midX = mapSize * 0.5f;
        ushort[] heights = new ushort[res * res];
        for (int r = 0; r < res; r++)
        {
            for (int c = 0; c < res; c++)
            {
                float x = c * spacing;
                float distFromCenter = MathF.Abs(x - midX);
                float h;
                if (distFromCenter <= riverHalfWidth - 6f)
                {
                    h = 0.0f;
                }
                else if (distFromCenter <= riverHalfWidth)
                {
                    float t = (distFromCenter - (riverHalfWidth - 6f)) / 6f;
                    h = t * 1.9f;
                }
                else if (steepWestBank && x < midX && distFromCenter <= riverHalfWidth + 14f)
                {
                    float t = (distFromCenter - riverHalfWidth) / 14f;
                    h = 2.5f + t * 18.0f; // > 50 degree cliff on west bank
                }
                else
                {
                    h = 2.6f;
                }
                heights[r * res + c] = (ushort)MathF.Round(h * 100f);
            }
        }

        HeightMap map = new(res, res, spacing, 0.01f, heights);
        TerrainObstacle river = new(
            midX - riverHalfWidth,
            0f,
            midX + riverHalfWidth,
            mapSize,
            TraversabilityCapabilities.Water);

        List<BridgeStructure> bridges = [];
        if (includeStaticBridge)
        {
            bridges.Add(new BridgeStructure(
                new StructureId(1),
                new Vector2(midX - riverHalfWidth - 8f, mapSize * 0.5f),
                new Vector2(midX + riverHalfWidth + 8f, mapSize * 0.5f),
                width: 10f,
                startHeight: 2.8f,
                endHeight: 2.8f,
                thickness: 0.9f,
                maxHealth: 260,
                structuralArmor: 10,
                isDestructible: true));
        }

        return new StaticGeometry(
            map,
            structures: [],
            bridges: bridges.ToArray(),
            terrainObstacles: [river],
            vegetationZones: [],
            vegetationClearings: [],
            waterSurfaceLevel: 2.0f);
    }

    private static UnitCatalog LoadCatalogWithBridgingUnits()
    {
        UnitCatalog baseCatalog = ColdWarContent.LoadCatalog();
        bool hasPmp = false;
        bool hasM812 = false;
        for (int i = 0; i < baseCatalog.Units.Length; i++)
        {
            if (baseCatalog.Units[i].Id == "pmp_kraz255") hasPmp = true;
            if (baseCatalog.Units[i].Id == "m812_ribbon") hasM812 = true;
        }
        if (hasPmp && hasM812)
            return baseCatalog;

        List<UnitDefinition> merged = new(baseCatalog.Units);
        if (!hasPmp)
        {
            merged.Add(new UnitDefinition(
                Id: "pmp_kraz255",
                Speed: 9.2f,
                SensorRange: 1000f,
                EyeHeight: 2.4f,
                TargetPoints: [1.1f, 2.7f],
                Radius: 1.55f,
                MaxHealth: 45,
                Classification: "vehicle",
                Name: "PMP Pontoon (KrAZ-255B)",
                Faction: "soviet",
                SpeedRoad: 19.4f,
                SpeedOffroad: 9.2f,
                ReverseSpeed: 3.2f,
                TurnRate: 30f,
                CanPivot: false,
                MinTurnRadius: 11.5f,
                Acceleration: 2.2f,
                Deceleration: 4.2f,
                CollisionRadius: 4.3f,
                Height: 3.42f,
                BridgeLayer: new BridgeLayerData(
                    Kind: "pontoon_ribbon",
                    MinSpanMeters: 12f,
                    MaxSpanMeters: 145f,
                    DeckWidthMeters: 6.5f,
                    DeployDurationSeconds: 10f,
                    RetrieveDurationSeconds: 6f,
                    BridgeMaxHealth: 280,
                    BridgeStructuralArmor: 8,
                    MaxBankSlopeDegrees: 26f,
                    DeployRangeMeters: 26f)));
        }

        if (!hasM812)
        {
            merged.Add(new UnitDefinition(
                Id: "m812_ribbon",
                Speed: 9.2f,
                SensorRange: 1000f,
                EyeHeight: 2.4f,
                TargetPoints: [1.1f, 2.7f],
                Radius: 1.55f,
                MaxHealth: 45,
                Classification: "vehicle",
                Name: "M812 Ribbon Bridge",
                Faction: "us",
                SpeedRoad: 19.4f,
                SpeedOffroad: 9.2f,
                ReverseSpeed: 3.2f,
                TurnRate: 30f,
                CanPivot: false,
                MinTurnRadius: 11.5f,
                Acceleration: 2.2f,
                Deceleration: 4.2f,
                CollisionRadius: 4.3f,
                Height: 3.42f,
                BridgeLayer: new BridgeLayerData(
                    Kind: "pontoon_ribbon",
                    MinSpanMeters: 12f,
                    MaxSpanMeters: 145f,
                    DeckWidthMeters: 6.7f,
                    DeployDurationSeconds: 10f,
                    RetrieveDurationSeconds: 6f,
                    BridgeMaxHealth: 280,
                    BridgeStructuralArmor: 8,
                    MaxBankSlopeDegrees: 26f,
                    DeployRangeMeters: 26f)));
        }

        return baseCatalog with { Units = merged.ToArray() };
    }

    [Fact]
    public void ColdWarCatalog_IncludesSovietPmpKraz255BridgeLayer()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        OpsBridgeLayerCatalog blCatalog = new(catalog);
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        Assert.Equal("soviet", pmpDef.Faction);
        Assert.True(blCatalog.TryGetBridgeLayerProfile(pmpIdx, out BridgeLayerProfile profile));
        Assert.Equal(BridgeLayerKind.PontoonRibbon, profile.Kind);
        Assert.Equal(145f, profile.MaxSpanMeters);
    }

    [Fact]
    public void ColdWarCatalog_IncludesUsM812RibbonBridgeLayer()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        OpsBridgeLayerCatalog blCatalog = new(catalog);
        ushort m812Idx = catalog.RequireDefinitionIndex("m812_ribbon");
        UnitDefinition m812Def = catalog.RequireDefinition("m812_ribbon");
        Assert.Equal("us", m812Def.Faction);
        Assert.True(blCatalog.TryGetBridgeLayerProfile(m812Idx, out BridgeLayerProfile profile));
        Assert.Equal(BridgeLayerKind.PontoonRibbon, profile.Kind);
        Assert.Equal(145f, profile.MaxSpanMeters);
        Assert.Equal(6.75f, profile.DeckWidthMeters);
    }

    [Fact]
    public void CatalogLoads_JsonBridgeLayerProfiles_ForPontoonRibbonAndScissorSpan()
    {
        const string json = """
        {
          "schema_version": 1,
          "units": [
            {
              "id": "pmp_kraz255",
              "name": "PMP Pontoon (KrAZ-255B)",
              "classification": "vehicle",
              "speed": 9.2,
              "sensor_range": 1000.0,
              "eye_height": 2.4,
              "target_points": [1.1, 2.7],
              "radius": 1.55,
              "max_health": 45,
              "bridge_layer": {
                "kind": "pontoon_ribbon",
                "min_span_meters": 12.0,
                "max_span_meters": 145.0,
                "deck_width_meters": 6.5,
                "deploy_duration_seconds": 10.0,
                "retrieve_duration_seconds": 6.0,
                "bridge_max_health": 280,
                "bridge_structural_armor": 8,
                "max_bank_slope_degrees": 26.0,
                "deploy_range_meters": 26.0
              }
            },
            {
              "id": "mtu20_scissor",
              "name": "MTU-20",
              "classification": "vehicle",
              "speed": 8.0,
              "sensor_range": 900.0,
              "eye_height": 2.3,
              "target_points": [1.0, 2.4],
              "radius": 1.65,
              "max_health": 90,
              "bridge_layer": {
                "kind": "scissor_span",
                "min_span_meters": 6.0,
                "max_span_meters": 22.0,
                "deck_width_meters": 5.5,
                "deploy_duration_seconds": 5.0,
                "retrieve_duration_seconds": 4.0,
                "bridge_max_health": 420,
                "bridge_structural_armor": 20,
                "max_bank_slope_degrees": 24.0,
                "deploy_range_meters": 16.0
              }
            },
            {
              "id": "t62",
              "name": "T-62",
              "classification": "tank",
              "speed": 8.3,
              "sensor_range": 2000.0,
              "eye_height": 2.3,
              "target_points": [0.9, 2.2],
              "radius": 1.65,
              "max_health": 100
            }
          ]
        }
        """;

        UnitCatalog catalog = PrototypeScenario.LoadCatalog(json);
        OpsBridgeLayerCatalog blCatalog = new(catalog);

        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        ushort mtuIdx = catalog.RequireDefinitionIndex("mtu20_scissor");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");

        Assert.True(blCatalog.TryGetBridgeLayerProfile(pmpIdx, out BridgeLayerProfile pmp));
        Assert.Equal(BridgeLayerKind.PontoonRibbon, pmp.Kind);
        Assert.Equal(12f, pmp.MinSpanMeters);
        Assert.Equal(145f, pmp.MaxSpanMeters);
        Assert.True(pmp.DeckWidthMeters >= 6.5f);
        Assert.Equal(200, pmp.DeployDurationTicks);
        Assert.Equal(120, pmp.RetrieveDurationTicks);
        Assert.True(pmp.IsValid);

        Assert.True(blCatalog.TryGetBridgeLayerProfile(mtuIdx, out BridgeLayerProfile mtu));
        Assert.Equal(BridgeLayerKind.ScissorSpan, mtu.Kind);
        Assert.Equal(22f, mtu.MaxSpanMeters);
        Assert.Equal(100, mtu.DeployDurationTicks);
        Assert.True(mtu.IsValid);

        Assert.False(blCatalog.TryGetBridgeLayerProfile(t62Idx, out _));
    }

    [Fact]
    public void EvaluatePlacement_ValidatesBankSlopeSpanOverlapAndDestroyedBridgeSnap()
    {
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        OpsBridgeLayerCatalog blCatalog = new(catalog);
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        Assert.True(blCatalog.TryGetBridgeLayerProfile(pmpIdx, out BridgeLayerProfile pmp));

        // 1. Dry land far from water is rejected.
        StaticGeometry openRiver = CreateRiverGeometry(riverHalfWidth: 30f);
        NavigationGrid openGrid = new(openRiver, cellSize: 2.0f, enableHierarchical: true);
        BridgePlacementEvaluation dryEval = BridgeLayerSystem.EvaluatePlacement(
            openRiver, openGrid, null, in pmp, new Vector2(30f, 160f));
        Assert.False(dryEval.IsValid);
        Assert.Equal(BridgePlacementBlockReason.NotNearWater, dryEval.Reason);

        // 2. Dry bank next to 60m river succeeds with auto-selected crossing.
        BridgePlacementEvaluation bankEval = BridgeLayerSystem.EvaluatePlacement(
            openRiver, openGrid, null, in pmp, new Vector2(124f, 160f));
        Assert.True(bankEval.IsValid, $"Expected valid crossing, got {bankEval.Reason}");
        Assert.InRange(Vector2.Distance(bankEval.Start, bankEval.End), 60f, 75f);
        Assert.False(openRiver.IsPointInWater(bankEval.Start, 0));
        Assert.False(openRiver.IsPointInWater(bankEval.End, 0));
        Assert.False(openRiver.IsPointInWater(bankEval.ApproachPoint, 0));

        // 3. Water wider than MaxSpanMeters is rejected as SpanTooLong.
        BridgeLayerProfile shortScissor = pmp with { Kind = BridgeLayerKind.ScissorSpan, MaxSpanMeters = 22f };
        BridgePlacementEvaluation tooWideEval = BridgeLayerSystem.EvaluatePlacement(
            openRiver, openGrid, null, in shortScissor, new Vector2(124f, 160f));
        Assert.False(tooWideEval.IsValid);
        Assert.Equal(BridgePlacementBlockReason.SpanTooLong, tooWideEval.Reason);

        // 4. Steep cliff bank is rejected as BankSteepOrBlocked.
        StaticGeometry steepRiver = CreateRiverGeometry(riverHalfWidth: 30f, steepWestBank: true);
        NavigationGrid steepGrid = new(steepRiver, cellSize: 2.0f, enableHierarchical: true);
        BridgePlacementEvaluation cliffEval = BridgeLayerSystem.EvaluatePlacement(
            steepRiver, steepGrid, null, in pmp, new Vector2(124f, 160f));
        Assert.False(cliffEval.IsValid);
        Assert.Equal(BridgePlacementBlockReason.BankSteepOrBlocked, cliffEval.Reason);

        // 5. Overlapping an intact static bridge is rejected, but spanning a destroyed static bridge succeeds.
        StaticGeometry bridgedRiver = CreateRiverGeometry(riverHalfWidth: 30f, includeStaticBridge: true);
        WorldState world = new(bridgedRiver.HeightMap, 16);
        OpsRules rules = new(bridgedRiver, catalog, new NavigationTuning(CellSize: 2.0f));
        using Simulation sim = new(world, rules);
        sim.Step();

        BridgePlacementEvaluation intactOverlap = BridgeLayerSystem.EvaluatePlacement(
            bridgedRiver, sim.Navigation!.Grid, world, in pmp, new Vector2(122f, 160f));
        Assert.False(intactOverlap.IsValid);
        Assert.Equal(BridgePlacementBlockReason.OverlapsExistingBridge, intactOverlap.Reason);

        Assert.True(sim.BridgeDestruction!.ApplyDirectHit(
            world, sim.Tick, new StructureId(1), new Vector3(160f, 2.8f, 160f), 1000, out _, out bool destroyed));
        Assert.True(destroyed);

        BridgePlacementEvaluation overRuins = BridgeLayerSystem.EvaluatePlacement(
            bridgedRiver, sim.Navigation.Grid, world, in pmp, new Vector2(122f, 160f));
        Assert.True(overRuins.IsValid, $"Should allow pontoon over destroyed bridge, got {overRuins.Reason}");
        Assert.Equal(new StructureId(1), overRuins.ReplacedDestroyedBridgeId);
    }

    [Fact]
    public void DeployPontoonBridge_AllowsNonAmphibiousTankToCrossUnbridgedRiver()
    {
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        using Simulation sim = new(world, rules);

        EntityId engineer = world.CreateUnit(1, pmpIdx, new Vector2(90f, 160f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        EntityId tank = world.CreateUnit(1, t62Idx, new Vector2(85f, 140f), t62Def.SpeedOffroad, t62Def.MaxHealth, catalog.GetAmmoCapacity(t62Def));
        sim.Step();

        // Issue deploy order from 34m behind the bank so MovingToDeploy -> Deploying -> Deployed are all exercised.
        uint seq = 1;
        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(seq++, sim.Tick, engineer, new Vector2(124f, 160f))));

        bool sawMovingToDeploy = false;
        bool sawDeploying = false;
        bool sawProgressIncrease = false;
        byte lastProgress = 0;
        StructureId dynamicBridgeId = default;

        for (int t = 0; t < 600; t++)
        {
            sim.Step();
            if (world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState bl))
            {
                if (bl.Phase == BridgeLayerPhase.MovingToDeploy) sawMovingToDeploy = true;
                if (bl.Phase == BridgeLayerPhase.Deploying)
                {
                    sawDeploying = true;
                    dynamicBridgeId = bl.BridgeId;
                    Assert.True(world.TryGetBridgeState(dynamicBridgeId, out BridgeRuntimeState deployingState));
                    Assert.Equal(BridgeDamageState.Deploying, deployingState.State);
                    Assert.False(sim.Navigation!.Grid.IsBridgePassable(dynamicBridgeId));
                    if (deployingState.DeployProgressPercent > lastProgress)
                    {
                        sawProgressIncrease = true;
                        lastProgress = deployingState.DeployProgressPercent;
                    }
                }
                if (bl.Phase == BridgeLayerPhase.Deployed)
                {
                    dynamicBridgeId = bl.BridgeId;
                    break;
                }
            }
        }

        Assert.True(sawMovingToDeploy, "Engineer must drive to the river bank first.");
        Assert.True(sawDeploying, "Engineer must enter timed Deploying phase.");
        Assert.True(sawProgressIncrease, "DeployProgressPercent must advance during deployment.");
        Assert.NotEqual(default, dynamicBridgeId);
        Assert.True(dynamicBridgeId.Value >= WorldState.FirstDynamicBridgeId);
        Assert.True(world.TryGetBridgeState(dynamicBridgeId, out BridgeRuntimeState deployedState));
        Assert.Equal(BridgeDamageState.Intact, deployedState.State);
        Assert.Equal(100, deployedState.DeployProgressPercent);
        Assert.True(sim.Navigation!.Grid.IsBridgePassable(dynamicBridgeId));

        // Now order non-amphibious T-62 across the newly laid pontoon bridge to the east bank.
        Vector2 eastBankTarget = new(225f, 160f);
        Assert.True(sim.TryEnqueue(1, new MoveCommand(seq++, sim.Tick, tank, eastBankTarget)));

        bool steppedOnPontoon = false;
        bool reachedEastBank = false;
        for (int t = 0; t < 800; t++)
        {
            sim.Step();
            Assert.True(world.TryGetUnit(tank, out UnitState tState));
            if (tState.SupportSurface == (uint)dynamicBridgeId.Value)
            {
                steppedOnPontoon = true;
            }
            // Tank must never enter water on Layer 0.
            Assert.False(
                tState.SupportSurface == 0 && geometry.IsPointInWater(tState.Position, 0),
                $"Non-amphibious tank entered water at {tState.Position}");

            if (Vector2.Distance(tState.Position, eastBankTarget) < 5.0f && tState.SupportSurface == 0)
            {
                reachedEastBank = true;
                break;
            }
        }

        Assert.True(steppedOnPontoon, "Tank must traverse the dynamic pontoon deck surface.");
        Assert.True(reachedEastBank, "Tank must reach the far east bank via the pontoon bridge.");
    }

    [Fact]
    public void DeployingBridge_AbortsCleanlyWhenEngineerMovesOrIsDestroyed()
    {
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        using Simulation sim = new(world, rules);

        // Engineer 1: cancelled mid-deploy by explicit move order -> returns to Packed and removes incomplete bridge.
        EntityId eng1 = world.CreateUnit(1, pmpIdx, new Vector2(120f, 120f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        // Engineer 2: destroyed mid-deploy -> orphaned dynamic bridge removed.
        EntityId eng2 = world.CreateUnit(1, pmpIdx, new Vector2(120f, 200f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        sim.Step();

        uint seq = 1;
        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(seq++, sim.Tick, eng1, new Vector2(124f, 120f))));
        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(seq++, sim.Tick, eng2, new Vector2(124f, 200f))));
        for (int t = 0; t < 20; t++) sim.Step();

        Assert.True(world.TryGetBridgeLayerState(eng1, out BridgeLayerUnitState bl1));
        Assert.Equal(BridgeLayerPhase.Deploying, bl1.Phase);
        StructureId id1 = bl1.BridgeId;
        Assert.True(world.TryGetBridgeState(id1, out _));

        Assert.True(world.TryGetBridgeLayerState(eng2, out BridgeLayerUnitState bl2));
        Assert.Equal(BridgeLayerPhase.Deploying, bl2.Phase);
        StructureId id2 = bl2.BridgeId;
        Assert.True(world.TryGetBridgeState(id2, out _));

        // Issue manual MoveCommand to eng1 and destroy eng2.
        Assert.True(sim.TryEnqueue(1, new MoveCommand(seq++, sim.Tick, eng1, new Vector2(90f, 120f))));
        world.RemoveUnit(eng2);
        sim.Step();

        Assert.False(world.TryGetBridgeState(id1, out _), "Cancelled deploy must remove incomplete dynamic bridge.");
        Assert.True(world.TryGetBridgeLayerState(eng1, out BridgeLayerUnitState bl1After));
        Assert.Equal(BridgeLayerPhase.Packed, bl1After.Phase);

        Assert.False(world.TryGetBridgeState(id2, out _), "Destroyed engineer must abort orphaned deploying bridge.");
        Assert.Equal(2, sim.BridgeLayer!.TotalDeploysAborted);
    }

    [Fact]
    public void DestroyingDynamicPontoonBridge_DestroysTankOnDeckAndMarksEngineerExpended()
    {
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        using Simulation sim = new(world, rules);

        EntityId engineer = world.CreateUnit(1, pmpIdx, new Vector2(105f, 160f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        sim.Step();

        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(1u, sim.Tick, engineer, new Vector2(124f, 160f))));
        for (int t = 0; t < 240; t++) sim.Step();

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState bl));
        Assert.Equal(BridgeLayerPhase.Deployed, bl.Phase);
        StructureId dynBridgeId = bl.BridgeId;
        Assert.True(world.TryGetBridgeGeometry(dynBridgeId, out BridgeStructure dynGeom));

        // Place a non-amphibious T-62 on the middle of the pontoon deck over water.
        EntityId tank = world.CreateUnit(
            1, t62Idx, dynGeom.Center, t62Def.SpeedOffroad, t62Def.MaxHealth, 20, initialSupportSurface: (uint)dynBridgeId.Value);
        sim.Step();

        Assert.True(sim.BridgeDestruction!.ApplyDirectHit(
            world,
            sim.Tick,
            dynBridgeId,
            new Vector3(dynGeom.Center.X, dynGeom.MidHeight, dynGeom.Center.Y),
            structuralDamage: 600,
            out _,
            out bool destroyed));

        Assert.True(destroyed);
        Assert.False(world.TryGetUnit(tank, out _), "Non-amphibious tank on destroyed pontoon over water must be lost.");
        Assert.False(sim.Navigation!.Grid.IsBridgePassable(dynBridgeId));
        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState blAfter));
        Assert.Equal(BridgeLayerPhase.Expended, blAfter.Phase);

        // Expended engineer cannot lay another bridge.
        Assert.False(sim.TryEnqueue(1, new DeployBridgeCommand(2u, sim.Tick, engineer, new Vector2(124f, 100f))));
    }

    [Fact]
    public void RetrieveBridge_WaitsUntilTrafficClears_ThenPacksAndRedeploysElsewhere()
    {
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        using Simulation sim = new(world, rules);

        EntityId engineer = world.CreateUnit(1, pmpIdx, new Vector2(105f, 160f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        sim.Step();

        uint seq = 1;
        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(seq++, sim.Tick, engineer, new Vector2(124f, 160f))));
        for (int t = 0; t < 240; t++) sim.Step();

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState deployed));
        Assert.Equal(BridgeLayerPhase.Deployed, deployed.Phase);
        StructureId firstBridgeId = deployed.BridgeId;
        Assert.True(world.TryGetBridgeGeometry(firstBridgeId, out BridgeStructure firstGeom));

        // Park a friendly tank on the pontoon deck, then order retrieve.
        EntityId tank = world.CreateUnit(
            1, t62Idx, firstGeom.Center, t62Def.SpeedOffroad, t62Def.MaxHealth, 20, initialSupportSurface: (uint)firstBridgeId.Value);
        sim.Step();

        Assert.True(sim.TryEnqueue(1, new RetrieveBridgeCommand(seq++, sim.Tick, engineer)));
        for (int t = 0; t < 40; t++) sim.Step();

        // Engineer must wait while tank is still on deck, leaving bridge intact and passable.
        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState waiting));
        Assert.Equal(BridgeLayerPhase.MovingToRetrieve, waiting.Phase);
        Assert.True(sim.Navigation!.Grid.IsBridgePassable(firstBridgeId));

        // Remove/evacuate tank from the deck -> retrieve starts immediately and finishes back to Packed.
        world.RemoveUnit(tank);
        bool sawRetrieving = false;
        for (int t = 0; t < 180; t++)
        {
            sim.Step();
            if (world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState cur))
            {
                if (cur.Phase == BridgeLayerPhase.Retrieving)
                {
                    sawRetrieving = true;
                    Assert.False(sim.Navigation.Grid.IsBridgePassable(firstBridgeId));
                }
                if (cur.Phase == BridgeLayerPhase.Packed)
                    break;
            }
        }

        Assert.True(sawRetrieving);
        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState packed));
        Assert.Equal(BridgeLayerPhase.Packed, packed.Phase);
        Assert.Equal(default, packed.BridgeId);
        Assert.False(world.TryGetBridgeState(firstBridgeId, out _));
        Assert.Equal(1, sim.BridgeLayer!.TotalBridgesRetrieved);

        // Redeploy at a second location further north along the river.
        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(seq++, sim.Tick, engineer, new Vector2(124f, 110f))));
        for (int t = 0; t < 450; t++)
        {
            sim.Step();
            if (world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState redeploy) &&
                redeploy.Phase == BridgeLayerPhase.Deployed)
            {
                break;
            }
        }

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState secondDeployed));
        world.TryGetUnit(engineer, out UnitState engFinal);
        Assert.True(
            secondDeployed.Phase == BridgeLayerPhase.Deployed,
            $"Expected Deployed, got {secondDeployed.Phase} at pos={engFinal.Position}, target={secondDeployed.TargetBankPos}, moving={engFinal.Moving}, navStatus={sim.Navigation.GetUnitStatus(engineer)}, deployedCount={sim.BridgeLayer.TotalBridgesDeployed}");
        Assert.NotEqual(firstBridgeId, secondDeployed.BridgeId);
        Assert.True(sim.Navigation.Grid.IsBridgePassable(secondDeployed.BridgeId));
        Assert.Equal(2, sim.BridgeLayer.TotalBridgesDeployed);
    }

    [Fact]
    public void WireProtocolV35_AndFogOfWar_ReplicateDynamicBridgesPrivatelyAndRoundTripCommands()
    {
        Assert.Equal(35, MatchSetup.CurrentProtocolVersion);
        Assert.Equal(35, WireProtocol.Version);
        Assert.Equal(84, WireProtocol.UnitSize);
        Assert.Equal(37, WireProtocol.BridgeSize);

        // 1. Command packet round-trip + invalid packet rejection.
        byte[] cmdBuf = new byte[64];
        DeployBridgeCommand deployCmd = new(42u, 120, new EntityId(7), new Vector2(124.5f, 160.25f), new Vector2(1f, 0f));
        WireProtocol.WriteDeployBridge(cmdBuf, deployCmd);
        Assert.True(WireProtocol.TryReadDeployBridge(cmdBuf.AsSpan(0, WireProtocol.DeployBridgeSize), out DeployBridgeCommand parsedDeploy));
        Assert.Equal(deployCmd, parsedDeploy);

        RetrieveBridgeCommand retrieveCmd = new(43u, 125, new EntityId(7));
        WireProtocol.WriteRetrieveBridge(cmdBuf, retrieveCmd);
        Assert.True(WireProtocol.TryReadRetrieveBridge(cmdBuf.AsSpan(0, WireProtocol.RetrieveBridgeSize), out RetrieveBridgeCommand parsedRetrieve));
        Assert.Equal(retrieveCmd, parsedRetrieve);

        cmdBuf[0] = 34; // stale protocol version
        Assert.False(WireProtocol.TryReadRetrieveBridge(cmdBuf.AsSpan(0, WireProtocol.RetrieveBridgeSize), out _));

        // 2. Full LocalSession + Fog-of-War verification across 2 sides.
        // Place an opaque screening structure between the river and Side 2's initial scout position so LOS is blocked.
        StaticGeometry baseGeo = CreateRiverGeometry(riverHalfWidth: 30f, mapSize: 800f, spacing: 8.0f);
        OpaqueStructure sightBlocker = new(
            new StructureId(9),
            minX: 550f, minY: 0f, minZ: 300f,
            maxX: 570f, maxY: 25f, maxZ: 500f,
            isGrounded: true);
        StaticGeometry geometry = new(
            baseGeo.HeightMap,
            structures: [sightBlocker],
            bridges: [],
            terrainObstacles: baseGeo.TerrainObstacles.ToArray(),
            vegetationZones: [],
            vegetationClearings: [],
            waterSurfaceLevel: baseGeo.WaterSurfaceLevel);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        ushort brdmIdx = catalog.RequireDefinitionIndex("brdm2");
        UnitDefinition brdmDef = catalog.RequireDefinition("brdm2");

        WorldState world = new(geometry.HeightMap, 32);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 4.0f));
        using Simulation sim = new(world, rules);

        // Side 1 engineer deploys at X=366, Z=400. Side 2 scout starts hidden behind the 25m screening wall at X=620, Z=400.
        EntityId engineer = world.CreateUnit(1, pmpIdx, new Vector2(355f, 400f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        EntityId enemyScout = world.CreateUnit(2, brdmIdx, new Vector2(620f, 400f), brdmDef.SpeedOffroad, brdmDef.MaxHealth, 0);
        world.SetFireStance(enemyScout, FireStance.HoldFire);

        using LocalSession side1Session = new(sim, player: 1);
        side1Session.Advance(0.2);

        // Submit DeployBridge via IGameSession wire command.
        Assert.True(side1Session.DeployBridge(engineer, new Vector2(366f, 400f)));

        for (int step = 0; step < 60; step++)
        {
            side1Session.Advance(0.2);
        }

        // Side 1 replica sees its own dynamic bridge and unit bridge-layer state immediately.
        Assert.True(side1Session.Replica.TryGetOwnUnit(engineer, out OwnUnitObservation engObs));
        Assert.Equal(BridgeLayerPhase.Deployed, engObs.BridgeLayerPhase);
        Assert.NotEqual(default, engObs.DeployedBridgeId);
        Assert.True(side1Session.Replica.TryGetBridge(engObs.DeployedBridgeId, out BridgeObservation ownBridgeObs));
        Assert.True(ownBridgeObs.IsDynamic);
        Assert.Equal(BridgeLayerKind.PontoonRibbon, ownBridgeObs.LayerKind);
        Assert.Equal(BridgeDamageState.Intact, ownBridgeObs.State);
        Assert.Equal(1, ownBridgeObs.OwnerSide);
        Assert.Equal(100, ownBridgeObs.DeployProgressPercent);
        Assert.True(ownBridgeObs.Width >= 6.5f);

        // Side 2 is occluded behind the screening wall -> MUST NOT leak dynamic bridge through fog of war!
        PlayerKnowledge side2Knowledge = new(2, 32);
        sim.UpdateKnowledge(side2Knowledge);
        Assert.Equal(0, side2Knowledge.Bridges.Length);

        // Move Side 2 scout into clear line of sight of the pontoon bridge -> Side 2 now observes it.
        world.SetPosition(enemyScout, new Vector2(510f, 400f));
        side1Session.Advance(0.5);
        sim.UpdateKnowledge(side2Knowledge);
        Assert.Equal(1, side2Knowledge.Bridges.Length);
        Assert.Equal(engObs.DeployedBridgeId, side2Knowledge.Bridges[0].Id);
        Assert.True(side2Knowledge.Bridges[0].IsDynamic);

        // Retrieve via IGameSession while Side 2 watches -> both sides see dynamic bridge disappear.
        Assert.True(side1Session.RetrieveBridge(engineer));
        for (int step = 0; step < 45; step++)
        {
            side1Session.Advance(0.2);
        }

        Assert.True(side1Session.Replica.TryGetOwnUnit(engineer, out OwnUnitObservation engPacked));
        Assert.Equal(BridgeLayerPhase.Packed, engPacked.BridgeLayerPhase);
        Assert.Equal(0, side1Session.Replica.BridgeCount);

        sim.UpdateKnowledge(side2Knowledge);
        Assert.Equal(0, side2Knowledge.Bridges.Length);
    }

    [Fact]
    public void UstyeFullMap_PontoonDeployAcrossRiverAndSectorBoundary_FastNavAndZeroSteadyAlloc()
    {
        StaticGeometry geometry = UstyeGroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        WorldState world = new(geometry.HeightMap, 32);
        OpsRules rules = new(
            geometry,
            catalog,
            UstyeGroundScenario.CreateNavigationTuning(),
            buildLimits: UstyeGroundScenario.CreateNavigationBuildLimits());
        using Simulation sim = new(world, rules);
        sim.Step();

        // Find a valid river bank site along Ustye's 100m river away from the 3 static bridges
        // (around Z=1700, near the X=2500 sector boundary).
        OpsBridgeLayerCatalog blCatalog = new(catalog);
        Assert.True(blCatalog.TryGetBridgeLayerProfile(pmpIdx, out BridgeLayerProfile pmpProfile));

        BridgePlacementEvaluation validSite = default;
        Vector2 chosenBank = default;
        for (float z = 1600f; z <= 1900f && !validSite.IsValid; z += 40f)
        {
            for (float x = 2320f; x <= 2580f && !validSite.IsValid; x += 20f)
            {
                Vector2 probe = new(x, z);
                if (geometry.IsPointInWater(probe, 0))
                    continue;
                BridgePlacementEvaluation eval = BridgeLayerSystem.EvaluatePlacement(
                    geometry, sim.Navigation!.Grid, world, in pmpProfile, probe);
                if (eval.IsValid)
                {
                    validSite = eval;
                    chosenBank = probe;
                }
            }
        }

        Assert.True(validSite.IsValid, "PMP pontoon park must find a valid crossing across Ustye's 100m river.");
        float span = Vector2.Distance(validSite.Start, validSite.End);
        Assert.InRange(span, 70f, pmpProfile.MaxSpanMeters);

        // Spawn PMP right at the approach bank and deploy.
        EntityId engineer = world.CreateUnit(1, pmpIdx, validSite.ApproachPoint, pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        sim.Step();

        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(1u, sim.Tick, engineer, chosenBank)));
        sim.Step(); // Starts Deploying immediately

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState deploying));
        Assert.Equal(BridgeLayerPhase.Deploying, deploying.Phase);

        // Advance to 2 ticks before completion (the initial sim.Step() already ticked ProgressTicks to 1).
        for (int t = 0; t < pmpProfile.DeployDurationTicks - 3; t++)
        {
            sim.Step();
        }

        // Steady-state zero-allocation check during active Deploying ticks (ProgressTicks 198 -> 199).
        long steadyAlloc;
        using (new NoGcAllocationWindow())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            sim.Step();
            steadyAlloc = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0L, steadyAlloc);

        // Completion tick: rebuilds hierarchical nav for the new dynamic bridge on the full 5km Ustye map.
        uint geomVersionBefore = sim.Navigation!.Grid.GeometryVersion;
        sim.Step();

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState done));
        Assert.Equal(BridgeLayerPhase.Deployed, done.Phase);
        Assert.True(sim.Navigation.Grid.IsBridgePassable(done.BridgeId));
        Assert.True(sim.Navigation.Grid.GeometryVersion > geomVersionBefore);

        // Move the bridging truck clear of the bridgehead after laying the span, then verify
        // a non-amphibious T-62 routes onto and across the dynamic pontoon on full 5km Ustye.
        Vector2 dir = Vector2.Normalize(validSite.End - validSite.Start);
        Vector2 perp = new(-dir.Y, dir.X);
        world.SetPosition(engineer, validSite.Start - dir * 32f + perp * 22f);
        Vector2 tankStart = validSite.Start - dir * 18f;
        Vector2 tankGoal = validSite.End + dir * 24f;
        EntityId tank = world.CreateUnit(1, t62Idx, tankStart, t62Def.SpeedOffroad, t62Def.MaxHealth, 20);
        sim.Step();

        Assert.True(sim.TryEnqueue(1, new MoveCommand(2u, sim.Tick, tank, tankGoal)));
        bool usedPontoon = false;
        bool arrived = false;
        for (int t = 0; t < 1000; t++)
        {
            sim.Step();
            Assert.True(world.TryGetUnit(tank, out UnitState tState));
            if (tState.SupportSurface == (uint)done.BridgeId.Value)
                usedPontoon = true;
            if (Vector2.Distance(tState.Position, tankGoal) < 6.0f && tState.SupportSurface == 0)
            {
                arrived = true;
                break;
            }
        }

        world.TryGetUnit(tank, out UnitState tFinal);
        Vector2[] wps = new Vector2[8];
        int wpCount = sim.Navigation.CopyRouteWaypoints(tank, wps);
        string wpStr = string.Join(" -> ", wps[..wpCount]);
        Assert.True(
            usedPontoon,
            $"T-62 on Ustye must cross the newly deployed pontoon bridge. start={tankStart}, goal={tankGoal}, final={tFinal.Position}, surf={tFinal.SupportSurface}, status={sim.Navigation.GetUnitStatus(tank)}, wps({wpCount})=[{wpStr}], bridge={validSite.Start}->{validSite.End} (W={validSite.Width})");
        Assert.True(arrived, "T-62 on Ustye must reach the far bank via the pontoon bridge.");
    }

    [Fact]
    public void DestroyedDynamicBridge_ReclaimsSlotAfterRetention_AndEvictsOldestAtCapacity()
    {
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, new NavigationTuning(CellSize: 2.0f));
        using Simulation sim = new(world, rules);

        EntityId engineer = world.CreateUnit(1, pmpIdx, new Vector2(105f, 160f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        sim.Step();

        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(1u, sim.Tick, engineer, new Vector2(124f, 160f))));
        for (int t = 0; t < 240; t++) sim.Step();

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState bl));
        StructureId dynId = bl.BridgeId;
        Assert.True(world.TryGetBridgeGeometry(dynId, out BridgeStructure geom));

        Assert.True(sim.BridgeDestruction!.ApplyDirectHit(
            world, sim.Tick, dynId, new Vector3(geom.Center.X, geom.MidHeight, geom.Center.Y), 600, out _, out bool destroyed));
        Assert.True(destroyed);

        // Immediately after collapse, the destroyed dynamic bridge remains in WorldState for VFX/FoW replication.
        Assert.True(world.TryGetBridgeState(dynId, out BridgeRuntimeState duringRetention));
        Assert.Equal(BridgeDamageState.Destroyed, duringRetention.State);

        // After DynamicDestroyedRetentionTicks, BridgeDestructionSystem reclaims the WorldState slot.
        for (int t = 0; t < BridgeDestructionSystem.DynamicDestroyedRetentionTicks + 2; t++)
        {
            sim.Step();
        }
        Assert.False(world.TryGetBridgeState(dynId, out _), "Destroyed dynamic bridge slot must be reclaimed after retention window.");

        // Also verify immediate eviction when all 64 WorldState bridge slots are filled with destroyed dynamic bridges.
        for (int i = 0; i < WorldState.MaxBridges; i++)
        {
            StructureId id = world.AllocateDynamicBridgeId();
            BridgeStructure b = new(id, new Vector2(126f, 20f + (i % 20) * 10f), new Vector2(194f, 20f + (i % 20) * 10f), 6.5f, 2.5f, 2.5f, maxHealth: 200, structuralArmor: 0);
            Assert.True(world.TryRegisterDynamicBridge(b, BridgeLayerKind.PontoonRibbon, 1, default, BridgeDamageState.Destroyed, 100, out int idx));
            world.GetBridgeStateRef(idx).DestroyedTick = i;
        }
        Assert.Equal(WorldState.MaxBridges, world.BridgeCount);
        Assert.True(world.HasCapacityForDynamicBridge());

        StructureId extraId = world.AllocateDynamicBridgeId();
        BridgeStructure extraBridge = new(extraId, new Vector2(126f, 240f), new Vector2(194f, 240f), 6.5f, 2.5f, 2.5f);
        Assert.True(world.TryRegisterDynamicBridge(extraBridge, BridgeLayerKind.PontoonRibbon, 1, default, BridgeDamageState.Deploying, 0, out _));
        Assert.Equal(WorldState.MaxBridges, world.BridgeCount);
        Assert.True(world.TryGetBridgeState(extraId, out _));
    }

    [Fact]
    public void DynamicBridgeBoundaryPortals_ArePrunedOnRemoval_WithoutUnboundedGrowth()
    {
        // River straddles the X=160 sector boundary when SectorSize=160 on a 320x320 map.
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f, mapSize: 320f, spacing: 4.0f);
        NavigationGrid grid = new(geometry, cellSize: 2.0f, enableHierarchical: true, sectorSize: 160.0f);
        HierarchicalNavGraph graph = grid.GetHierarchicalGraph(MovementClass.Tracked);
        int baselinePortals = graph.PortalCount;

        for (int cycle = 0; cycle < 4; cycle++)
        {
            BridgeStructure dyn = new(
                new StructureId(WorldState.FirstDynamicBridgeId + cycle),
                new Vector2(126f, 120f + cycle * 20f),
                new Vector2(194f, 120f + cycle * 20f),
                width: 6.5f,
                startHeight: 2.5f,
                endHeight: 2.5f);

            Assert.True(grid.AddDynamicBridge(dyn));
            Assert.Equal(baselinePortals + 1, graph.PortalCount);

            Assert.True(grid.RemoveDynamicBridge(dyn.Id));
            Assert.Equal(baselinePortals, graph.PortalCount);
        }
    }

    [Fact]
    public void WireProtocolV35_RejectsMalformedStaticAndDynamicBridgeRecords()
    {
        byte[] buf = new byte[WireProtocol.MaxMessageSize];

        // 1. Static bridge with Deploying state must be rejected.
        BridgeObservation validStatic = new(new StructureId(1), BridgeDamageState.Destroyed, 0);
        int staticLen = WireProtocol.WriteSnapshot(buf, 1u, 10, [], bridges: [validStatic]);
        Assert.True(new ClientReplica(16).TryApply(buf.AsSpan(0, staticLen)));

        int bridgeOffset = WireProtocol.SnapshotHeaderSize;
        buf[bridgeOffset + 4] = (byte)BridgeDamageState.Deploying;
        Assert.False(new ClientReplica(16).TryApply(buf.AsSpan(0, staticLen)));

        // 2. Static bridge with non-zero LayerKind or trailing payload bytes must be rejected.
        buf[bridgeOffset + 4] = (byte)BridgeDamageState.Destroyed;
        buf[bridgeOffset + 6] = (byte)((byte)BridgeLayerKind.PontoonRibbon << 1);
        Assert.False(new ClientReplica(16).TryApply(buf.AsSpan(0, staticLen)));

        buf[bridgeOffset + 6] = 0;
        buf[bridgeOffset + 7] = 1; // non-zero OwnerSide on static bridge
        Assert.False(new ClientReplica(16).TryApply(buf.AsSpan(0, staticLen)));

        // 3. Dynamic bridge with LayerKind.None or degenerate Start == End must be rejected.
        BridgeObservation validDynamic = new(
            new StructureId(100), BridgeDamageState.Intact, 100,
            IsDynamic: true, LayerKind: BridgeLayerKind.PontoonRibbon, OwnerSide: 1,
            DeployProgressPercent: 100, Start: new Vector2(126f, 160f), End: new Vector2(194f, 160f),
            Width: 6.5f, StartHeight: 2.5f, EndHeight: 2.5f);
        int dynLen = WireProtocol.WriteSnapshot(buf, 2u, 11, [], bridges: [validDynamic]);
        Assert.True(new ClientReplica(16).TryApply(buf.AsSpan(0, dynLen)));

        buf[bridgeOffset + 6] = 0x01; // IsDynamic = true, LayerKind = None
        Assert.False(new ClientReplica(16).TryApply(buf.AsSpan(0, dynLen)));

        BridgeObservation zeroLenDynamic = validDynamic with { End = validDynamic.Start };
        int zeroLen = WireProtocol.WriteSnapshot(buf, 3u, 12, [], bridges: [zeroLenDynamic]);
        Assert.False(new ClientReplica(16).TryApply(buf.AsSpan(0, zeroLen)));
    }

    [Fact]
    public void ActiveNavigationSearch_IsInvalidatedAndReplanned_WhenDynamicBridgeFinishesDeploying()
    {
        StaticGeometry geometry = CreateRiverGeometry(riverHalfWidth: 30f);
        UnitCatalog catalog = LoadCatalogWithBridgingUnits();
        ushort pmpIdx = catalog.RequireDefinitionIndex("pmp_kraz255");
        UnitDefinition pmpDef = catalog.RequireDefinition("pmp_kraz255");
        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        // Tight per-tick expansion budget so T-62's path search stays active across ticks when the pontoon completes.
        NavigationTuning slowSearchTuning = new(CellSize: 2.0f, MaxLocalExpansionsPerTick: 12, MaxAreaPrepCellsPerTick: 40);
        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, slowSearchTuning);
        using Simulation sim = new(world, rules);

        EntityId engineer = world.CreateUnit(1, pmpIdx, new Vector2(105f, 160f), pmpDef.SpeedOffroad, pmpDef.MaxHealth, 0);
        EntityId tank = world.CreateUnit(1, t62Idx, new Vector2(85f, 160f), t62Def.SpeedOffroad, t62Def.MaxHealth, 20);
        sim.Step();

        Assert.True(sim.TryEnqueue(1, new DeployBridgeCommand(1u, sim.Tick, engineer, new Vector2(124f, 160f))));
        // Advance until 2 ticks before deploy completion.
        for (int t = 0; t < 198; t++) sim.Step();

        Assert.True(world.TryGetBridgeLayerState(engineer, out BridgeLayerUnitState almostDone));
        Assert.Equal(BridgeLayerPhase.Deploying, almostDone.Phase);

        // Start a cross-river move for T-62 while the bridge is still Deploying so its search is in progress
        // on the exact tick the pontoon completes and calls InvalidateActiveSearchForGeometryChange.
        Vector2 eastTarget = new(225f, 160f);
        Assert.True(sim.TryEnqueue(1, new MoveCommand(2u, sim.Tick, tank, eastTarget)));
        sim.Step();
        Assert.True(sim.Navigation!.PendingRequests > 0);

        // Bridge completes on the next tick, invalidating the stale in-progress search and replanning across the new pontoon.
        bool reachedEast = false;
        for (int t = 0; t < 1500; t++)
        {
            sim.Step();
            Assert.True(world.TryGetUnit(tank, out UnitState ts));
            if (Vector2.Distance(ts.Position, eastTarget) < 6.0f && ts.SupportSurface == 0)
            {
                reachedEast = true;
                break;
            }
        }
        Assert.True(reachedEast, "Tank with an in-progress search when pontoon completed must replan and cross.");
    }
}
