using System.Numerics;
using DeadGround.Engine;

namespace DeadGround.Rules.Ops;

/// <summary>
/// Dedicated tactical proving ground and regression scenario for Soviet Mil Mi-24D Hind-D
/// attack helicopter multi-weapon combat (9M17P Falanga optical ATGMs, UB-32A-24 57mm S-5M
/// unguided rocket salvos, YakB-12.7 rotary chin turret, NOE terrain/forest pop-up ambush,
/// ASO-2V flare countermeasures, and 8-troop assault compartment).
/// </summary>
public static class AttackHelicopterPlaygroundScenario
{
    public const string ScenarioName = "attack-heli-playground";
    public const int MapResolution = 201;
    public const float MapSpacing = 8.0f; // 200 * 8m = 1600m x 1600m
    public const float MapSize = (MapResolution - 1) * MapSpacing;
    public const float BaseHeight = 4.0f;
    public const float RidgeHeight = 20.0f;

    // Treeline screen in front of the Soviet staging valley (canopy height 12m + ridge for NOE masking)
    public const float ForestMinX = 360.0f;
    public const float ForestMaxX = 500.0f;
    public const float ForestMinZ = 520.0f;
    public const float ForestMaxZ = 880.0f;

    // Side 1 (Soviet) forces
    public static readonly Vector2 HindAlphaPos = new(280.0f, 700.0f);
    public static readonly Vector2 HindBravoPos = new(190.0f, 760.0f);
    public static readonly Vector2 ReconBrdmPos = new(470.0f, 440.0f);
    public static readonly Vector2 AssaultSquadBasePos = new(190.0f, 792.0f);

    // Side 2 (US mechanized column: APCs/infantry at rocket range, M60A1s at standoff ATGM range,
    // VADS/Chaparral guarding the rear-north flank so Hind Alpha can pop up behind the ridge first)
    public static readonly Vector2 UsTank1Pos = new(1290.0f, 670.0f);
    public static readonly Vector2 UsTank2Pos = new(1350.0f, 730.0f);
    public static readonly Vector2 UsApc1Pos = new(1060.0f, 660.0f);
    public static readonly Vector2 UsApc2Pos = new(1080.0f, 745.0f);
    public static readonly Vector2 UsVadsPos = new(1500.0f, 620.0f);
    public static readonly Vector2 UsChaparralPos = new(1540.0f, 440.0f);
    public static readonly Vector2 UsCobraPos = new(1460.0f, 810.0f);
    public static readonly Vector2 UsInfantryBasePos = new(1010.0f, 700.0f);

    public static readonly Vector2 DefaultCameraFocus = new(560.0f, 700.0f);
    public const float DefaultCameraSize = 340.0f;

    public static HeightMap CreateHeightMap()
    {
        ushort[] heights = new ushort[MapResolution * MapResolution];
        for (int r = 0; r < MapResolution; r++)
        {
            float z = r * MapSpacing;
            int rowOffset = r * MapResolution;
            for (int c = 0; c < MapResolution; c++)
            {
                float x = c * MapSpacing;
                float h = BaseHeight;

                // Low masking ridge running north-south near X = 420 m behind the treeline
                float dx = (x - 420.0f) / 110.0f;
                float dz = (z - 700.0f) / 240.0f;
                float r2 = dx * dx + dz * dz;
                if (r2 < 1.0f)
                {
                    float norm = 1.0f - r2;
                    h += RidgeHeight * norm * norm;
                }

                heights[rowOffset + c] = (ushort)Math.Clamp((int)MathF.Round(h * 100f), 0, ushort.MaxValue);
            }
        }
        return new HeightMap(MapResolution, MapResolution, MapSpacing, 0.01f, heights);
    }

    public static StaticGeometry CreateStaticGeometry(HeightMap? map = null)
    {
        map ??= CreateHeightMap();

        TerrainObstacle forest = new(
            ForestMinX, ForestMinZ, ForestMaxX, ForestMaxZ,
            TraversabilityCapabilities.DenseForest);

        VegetationZone forestVeg = VegetationZone.CreateDenseForest(
            "FOREST_ATTACK_HELI_SCREEN",
            [
                new Vector2(ForestMinX, ForestMinZ),
                new Vector2(ForestMaxX, ForestMinZ),
                new Vector2(ForestMaxX, ForestMaxZ),
                new Vector2(ForestMinX, ForestMaxZ)
            ],
            canopyHeight: 12.0f,
            maxPenetration: 18.0f);

        return new StaticGeometry(
            map,
            [],
            [],
            [forest],
            [forestVeg]);
    }

    public static MatchSetup CreateMatchSetup(
        StaticGeometry? geometry = null,
        UnitCatalog? catalog = null,
        string ruleSetId = "AttackHelicopterPlayground")
    {
        geometry ??= CreateStaticGeometry();
        catalog ??= ColdWarContent.LoadCatalog();
        return new MatchSetup(
            MatchSetup.CurrentProtocolVersion,
            catalog.ContentHash,
            MatchSetup.ComputeMapHash(geometry),
            ruleSetId,
            PlayerFactions: ["soviet", "us"]);
    }

    public static Simulation CreateSimulation(
        StaticGeometry? geometry = null,
        UnitCatalog? catalog = null,
        NavigationTuning? navTuning = null,
        ulong matchSeed = 2404UL)
    {
        geometry ??= CreateStaticGeometry();
        catalog ??= ColdWarContent.LoadCatalog();

        OpsRules rules = new(geometry, catalog, navTuning);
        WorldState world = new(geometry.HeightMap);

        ushort mi24Idx = catalog.RequireDefinitionIndex("mi24d");
        UnitDefinition mi24Def = catalog.RequireDefinition("mi24d");
        int mi24Ammo = catalog.GetAmmoCapacity(mi24Def);

        ushort brdmIdx = catalog.RequireDefinitionIndex("brdm2");
        UnitDefinition brdmDef = catalog.RequireDefinition("brdm2");

        ushort sovRifleIdx = catalog.RequireDefinitionIndex("soviet_rifleman");
        UnitDefinition sovRifleDef = catalog.RequireDefinition("soviet_rifleman");

        ushort m60Idx = catalog.RequireDefinitionIndex("m60a1");
        UnitDefinition m60Def = catalog.RequireDefinition("m60a1");

        ushort m113Idx = catalog.RequireDefinitionIndex("m113a1");
        UnitDefinition m113Def = catalog.RequireDefinition("m113a1");

        ushort vadsIdx = catalog.RequireDefinitionIndex("m163_vads");
        UnitDefinition vadsDef = catalog.RequireDefinition("m163_vads");

        ushort chapIdx = catalog.RequireDefinitionIndex("m48_chaparral");
        UnitDefinition chapDef = catalog.RequireDefinition("m48_chaparral");

        ushort ah1sIdx = catalog.RequireDefinitionIndex("ah1s");
        UnitDefinition ah1sDef = catalog.RequireDefinition("ah1s");

        ushort usRifleIdx = catalog.RequireDefinitionIndex("us_rifleman");
        UnitDefinition usRifleDef = catalog.RequireDefinition("us_rifleman");

        const float facingEast = -MathF.PI * 0.5f;
        const float facingWest = MathF.PI * 0.5f;

        // Side 1 (Soviet): Hind Alpha (starts airborne ready for combat) + Hind Bravo (parked with assault squad) + BRDM-2 scout
        EntityId hindAlpha = world.CreateUnit(1, mi24Idx, HindAlphaPos, mi24Def.Speed, mi24Def.MaxHealth, mi24Ammo, facingEast, passengerCapacity: mi24Def.PassengerCapacity);
        world.CreateUnit(1, mi24Idx, HindBravoPos, mi24Def.Speed, mi24Def.MaxHealth, mi24Ammo, facingEast, passengerCapacity: mi24Def.PassengerCapacity);
        world.CreateUnit(1, brdmIdx, ReconBrdmPos, brdmDef.Speed, brdmDef.MaxHealth, catalog.GetAmmoCapacity(brdmDef), facingEast);

        for (int i = 0; i < 4; i++)
        {
            world.CreateUnit(1, sovRifleIdx, AssaultSquadBasePos + new Vector2(i * 6.0f, 0f), sovRifleDef.Speed, sovRifleDef.MaxHealth, catalog.GetAmmoCapacity(sovRifleDef), facingEast);
        }

        // Side 2 (US): Armored column with M60A1s, M113A1s, M163 VADS, M48 Chaparral, and infantry
        world.CreateUnit(2, m60Idx, UsTank1Pos, m60Def.Speed, m60Def.MaxHealth, catalog.GetAmmoCapacity(m60Def), facingWest);
        world.CreateUnit(2, m60Idx, UsTank2Pos, m60Def.Speed, m60Def.MaxHealth, catalog.GetAmmoCapacity(m60Def), facingWest);
        world.CreateUnit(2, m113Idx, UsApc1Pos, m113Def.Speed, m113Def.MaxHealth, catalog.GetAmmoCapacity(m113Def), facingWest, passengerCapacity: m113Def.PassengerCapacity);
        world.CreateUnit(2, m113Idx, UsApc2Pos, m113Def.Speed, m113Def.MaxHealth, catalog.GetAmmoCapacity(m113Def), facingWest, passengerCapacity: m113Def.PassengerCapacity);
        world.CreateUnit(2, vadsIdx, UsVadsPos, vadsDef.Speed, vadsDef.MaxHealth, catalog.GetAmmoCapacity(vadsDef), facingWest);
        world.CreateUnit(2, chapIdx, UsChaparralPos, chapDef.Speed, chapDef.MaxHealth, catalog.GetAmmoCapacity(chapDef), facingWest);
        EntityId usCobra = world.CreateUnit(2, ah1sIdx, UsCobraPos, ah1sDef.Speed, ah1sDef.MaxHealth, catalog.GetAmmoCapacity(ah1sDef), facingWest);

        for (int i = 0; i < 3; i++)
        {
            world.CreateUnit(2, usRifleIdx, UsInfantryBasePos + new Vector2(0f, (i - 1) * 14.0f), usRifleDef.Speed, usRifleDef.MaxHealth, catalog.GetAmmoCapacity(usRifleDef), facingWest);
        }

        Simulation sim = new(world, rules, matchSeed);

        // Start Hind Alpha airborne at NOE hover (18 m) facing east toward the US column
        if (sim.World.TryGetFlightState(hindAlpha, out WorldState.UnitFlightState fs))
        {
            fs.Initialized = true;
            fs.HasCapability = true;
            fs.Phase = FlightPhase.Airborne;
            fs.DesiredBand = AltitudeBand.Low;
            fs.Altitude = 18.0f;
            fs.TargetPosition = HindAlphaPos;
            sim.World.SetFlightState(hindAlpha, fs);
        }
        if (sim.World.TryGetCombatState(hindAlpha, out WorldState.CombatState hcs))
        {
            hcs.HullHeading = -MathF.PI * 0.5f; // Facing +X (east)
            hcs.TurretYaw = -MathF.PI * 0.5f;
            sim.World.SetCombatState(hindAlpha, hcs);
        }

        // Start US AH-1S Cobra airborne at NOE hover (18 m) guarding the southern flank of the US column
        if (sim.World.TryGetFlightState(usCobra, out WorldState.UnitFlightState cfs))
        {
            cfs.Initialized = true;
            cfs.HasCapability = true;
            cfs.Phase = FlightPhase.Airborne;
            cfs.DesiredBand = AltitudeBand.Low;
            cfs.Altitude = 18.0f;
            cfs.TargetPosition = UsCobraPos;
            sim.World.SetFlightState(usCobra, cfs);
        }
        if (sim.World.TryGetCombatState(usCobra, out WorldState.CombatState ccs))
        {
            ccs.HullHeading = MathF.PI * 0.5f; // Facing -X (west)
            ccs.TurretYaw = MathF.PI * 0.5f;
            sim.World.SetCombatState(usCobra, ccs);
        }

        return sim;
    }
}
