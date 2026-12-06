using System.Numerics;
using DeadGround.Engine;

namespace DeadGround.Rules.Ops;

/// <summary>
/// Dedicated live SEAD (Suppression of Enemy Air Defenses) scenario featuring a 3840m x 3072m
/// valley split by a 52m east-west central ridge. Ground line of sight is completely blocked across
/// the ridge so zero shots are fired on spawn, while a center-ridge BRDM-2 forward observer spots
/// two separated live FireAtWill OPFOR air-defense pockets from outside 20mm VADS gun range:
/// - West Lane: pure gun SHORAD (3x M163 VADS), completely outside East Chaparral 2400m SAM range.
/// - East Lane: mixed SAM + gun IADS (2x M48 Chaparral + 2x M163 VADS + command compound).
/// Player 1 can test pure 20mm Vulcan fire on the West Lane, mixed SAM/flare/gun defense on the
/// East Lane, or suppress either battery over the ridge with M109A2 howitzers and BM-21 Grads.
/// </summary>
public static class SeadPlaygroundScenario
{
    public const string ScenarioName = "sead-playground";
    public const int MapColumns = 241; // 240 * 16m = 3840m wide
    public const int MapRows = 193;    // 192 * 16m = 3072m deep
    public const float MapSpacing = 16.0f;
    public const float MapWidth = (MapColumns - 1) * MapSpacing;
    public const float MapDepth = (MapRows - 1) * MapSpacing;
    public const float BaseHeight = 4.0f;
    public const float RidgeZ = 2020.0f;
    public const float RidgeHalfWidth = 230.0f;
    public const float RidgePeakHeight = 48.0f;

    // Player 1 (Side 1): Artillery battery + airborne NOE helicopters masked south of the ridge,
    // plus a center-ridge HoldFire BRDM-2 forward observer spotting both flanks from >1650m away.
    public static readonly Vector2 M109AlphaPos = new(1845.0f, 2500.0f);
    public static readonly Vector2 M109BravoPos = new(1890.0f, 2500.0f);
    public static readonly Vector2 GradAlphaPos = new(1950.0f, 2500.0f);
    public static readonly Vector2 GradBravoPos = new(1995.0f, 2500.0f);

    public static readonly Vector2 WestMi8Pos = new(630.0f, 2370.0f);
    public static readonly Vector2 WestChinookPos = new(700.0f, 2370.0f);
    public static readonly Vector2 Mi8AlphaPos = new(1855.0f, 2370.0f);
    public static readonly Vector2 ChinookAlphaPos = new(1985.0f, 2370.0f);
    public static readonly Vector2 EastMi8Pos = new(3160.0f, 2370.0f);
    public static readonly Vector2 EastChinookPos = new(3230.0f, 2370.0f);

    public static readonly Vector2 RidgeObserverPos = new(1920.0f, 2010.0f);

    // Player 2 (Side 2) West Lane: Pure 20mm gun SHORAD (3x M163 VADS, >2500m from East Chaparrals)
    public static readonly Vector2 WestVadsAlphaPos = new(600.0f, 1100.0f);
    public static readonly Vector2 WestVadsBravoPos = new(660.0f, 1100.0f);
    public static readonly Vector2 WestVadsCharliePos = new(630.0f, 1045.0f);
    public static readonly Vector2 WestM113Pos = new(630.0f, 980.0f);

    // Player 2 (Side 2) East Lane: Mixed SAM + gun IADS (2x M163 VADS + 2x M48 Chaparral + compound)
    public static readonly Vector2 EastVadsAlphaPos = new(3180.0f, 1100.0f);
    public static readonly Vector2 EastVadsBravoPos = new(3240.0f, 1100.0f);
    public static readonly Vector2 EastChaparralAlphaPos = new(3180.0f, 840.0f);
    public static readonly Vector2 EastChaparralBravoPos = new(3250.0f, 840.0f);

    public static readonly Vector2 OpforCommandPos = new(3215.0f, 760.0f);
    public static readonly Vector2 OpforM113EastPos = new(3165.0f, 775.0f);
    public static readonly Vector2 OpforTankPos = new(3215.0f, 715.0f);

    public static readonly Vector2 DefaultCameraFocus = new(1920.0f, 2425.0f);
    public const float DefaultCameraSize = 230.0f;

    public static HeightMap CreateHeightMap()
    {
        ushort[] heights = new ushort[MapColumns * MapRows];
        for (int r = 0; r < MapRows; r++)
        {
            float z = r * MapSpacing;
            int rowOffset = r * MapColumns;
            float dz = MathF.Abs(z - RidgeZ);
            float ridgeFactor = dz < RidgeHalfWidth
                ? MathF.Cos((dz / RidgeHalfWidth) * (MathF.PI * 0.5f))
                : 0f;
            float ridgeLift = RidgePeakHeight * ridgeFactor * ridgeFactor;

            for (int c = 0; c < MapColumns; c++)
            {
                float x = c * MapSpacing;
                float gentleRoll = MathF.Sin(x * 0.0038f) * MathF.Cos(z * 0.0034f) * 1.8f;
                float h = BaseHeight + ridgeLift + gentleRoll;
                heights[rowOffset + c] = (ushort)Math.Clamp((int)MathF.Round(h * 100f), 0, ushort.MaxValue);
            }
        }
        return new HeightMap(MapColumns, MapRows, MapSpacing, 0.01f, heights);
    }

    public static StaticGeometry CreateStaticGeometry(HeightMap? map = null)
    {
        map ??= CreateHeightMap();

        // Central valley woodline visually separating the West gun lane from the East SAM+gun lane
        // without intersecting the center-ridge observer sightlines to either AA pocket.
        VegetationZone centerForest = VegetationZone.CreateDenseForest(
            "FOREST_SEAD_CENTER",
            [
                new Vector2(1740f, 720f),
                new Vector2(2100f, 720f),
                new Vector2(2100f, 1140f),
                new Vector2(1740f, 1140f)
            ],
            canopyHeight: 12.0f,
            maxPenetration: 20.0f);

        OpaqueStructure westDepot = new(
            new StructureId(40),
            560f, 0f, 800f,
            576f, 6.0f, 818f,
            isGrounded: true);

        OpaqueStructure eastDepot = new(
            new StructureId(41),
            3270f, 0f, 742f,
            3286f, 6.0f, 760f,
            isGrounded: true);

        return new StaticGeometry(
            map,
            [westDepot, eastDepot],
            [],
            [],
            [centerForest]);
    }

    public static MatchSetup CreateMatchSetup(
        StaticGeometry? geometry = null,
        UnitCatalog? catalog = null,
        string ruleSetId = "SeadPlayground")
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
        ulong matchSeed = 2024UL)
    {
        geometry ??= CreateStaticGeometry();
        catalog ??= ColdWarContent.LoadCatalog();

        NavigationTuning effectiveNavTuning = navTuning ?? new NavigationTuning(CellSize: 4.0f);
        OpsRules rules = new(geometry, catalog, effectiveNavTuning);
        WorldState world = new(geometry.HeightMap);

        EntityId Spawn(byte owner, string unitId, Vector2 pos, float facing, FireStance stance = FireStance.FireAtWill)
        {
            UnitDefinition def = catalog.RequireDefinition(unitId);
            ushort idx = catalog.RequireDefinitionIndex(unitId);
            int ammo = catalog.GetAmmoCapacity(def);
            EntityId id = world.CreateUnit(owner, idx, pos, def.Speed, def.MaxHealth, ammo, facing, passengerCapacity: def.PassengerCapacity);
            world.SetFireStance(id, stance);
            return id;
        }

        const float facingNorth = 0f;
        const float facingSouth = MathF.PI;

        // Player 1 (Side 1): Artillery battery south of the ridge
        Spawn(1, "m109a2", M109AlphaPos, facingNorth);
        Spawn(1, "m109a2", M109BravoPos, facingNorth);
        Spawn(1, "bm21", GradAlphaPos, facingNorth);
        Spawn(1, "bm21", GradBravoPos, facingNorth);

        // Player 1 (Side 1): Masked Low-NOE helicopter flights (West pure-VADS wing, Center reserve, East SAM+VADS wing)
        EntityId westMi8 = Spawn(1, "mi8mt", WestMi8Pos, facingNorth);
        EntityId westChinook = Spawn(1, "ch47d", WestChinookPos, facingNorth);
        EntityId centerMi8 = Spawn(1, "mi8mt", Mi8AlphaPos, facingNorth);
        EntityId centerChinook = Spawn(1, "ch47d", ChinookAlphaPos, facingNorth);
        EntityId eastMi8 = Spawn(1, "mi8mt", EastMi8Pos, facingNorth);
        EntityId eastChinook = Spawn(1, "ch47d", EastChinookPos, facingNorth);
        for (int r = 0; r < 4; r++)
        {
            world.Board(westChinook, Spawn(1, "soviet_rifleman", WestChinookPos, facingNorth));
            world.Board(centerChinook, Spawn(1, "soviet_rifleman", ChinookAlphaPos, facingNorth));
            world.Board(eastChinook, Spawn(1, "soviet_rifleman", EastChinookPos, facingNorth));
        }

        // Player 1 (Side 1): Center-ridge forward observer (HoldFire, >1650m from both VADS pockets)
        Spawn(1, "brdm2", RidgeObserverPos, facingNorth, FireStance.HoldFire);

        // Player 2 (Side 2) West Lane: Pure gun SHORAD (3x M163 VADS in FireAtWill, no SAMs in range)
        Spawn(2, "m163_vads", WestVadsAlphaPos, facingSouth, FireStance.FireAtWill);
        Spawn(2, "m163_vads", WestVadsBravoPos, facingSouth, FireStance.FireAtWill);
        Spawn(2, "m163_vads", WestVadsCharliePos, facingSouth, FireStance.FireAtWill);
        Spawn(2, "m113a1", WestM113Pos, facingSouth, FireStance.ReturnFire);

        // Player 2 (Side 2) East Lane: Mixed SAM + gun IADS (2x M163 VADS + 2x M48 Chaparral in FireAtWill)
        Spawn(2, "m163_vads", EastVadsAlphaPos, facingSouth, FireStance.FireAtWill);
        Spawn(2, "m163_vads", EastVadsBravoPos, facingSouth, FireStance.FireAtWill);
        Spawn(2, "m48_chaparral", EastChaparralAlphaPos, facingSouth, FireStance.FireAtWill);
        Spawn(2, "m48_chaparral", EastChaparralBravoPos, facingSouth, FireStance.FireAtWill);

        // Player 2 (Side 2) East Support Compound in ReturnFire posture
        Spawn(2, "m577", OpforCommandPos, facingSouth, FireStance.ReturnFire);
        Spawn(2, "m113a1", OpforM113EastPos, facingSouth, FireStance.ReturnFire);
        Spawn(2, "m60a1", OpforTankPos, facingSouth, FireStance.ReturnFire);

        UnitDefinition mi8Def = catalog.RequireDefinition("mi8mt");
        if (mi8Def.Flight is not null)
        {
            SetAirborneLow(world, westMi8, mi8Def.Flight.LowAltitude);
            SetAirborneLow(world, centerMi8, mi8Def.Flight.LowAltitude);
            SetAirborneLow(world, eastMi8, mi8Def.Flight.LowAltitude);
        }

        UnitDefinition ch47Def = catalog.RequireDefinition("ch47d");
        if (ch47Def.Flight is not null)
        {
            SetAirborneLow(world, westChinook, ch47Def.Flight.LowAltitude);
            SetAirborneLow(world, centerChinook, ch47Def.Flight.LowAltitude);
            SetAirborneLow(world, eastChinook, ch47Def.Flight.LowAltitude);
        }

        return new Simulation(world, rules, matchSeed);
    }

    private static void SetAirborneLow(WorldState world, EntityId id, float lowAltitude)
    {
        if (world.TryGetFlightState(id, out WorldState.UnitFlightState fs))
        {
            world.SetFlightState(id, fs with
            {
                Phase = FlightPhase.Airborne,
                DesiredBand = AltitudeBand.Low,
                Altitude = lowAltitude
            });
        }
    }
}
