using System.IO;
using System.Numerics;
using DeadGround.Engine;

namespace DeadGround.Rules.Ops;

/// <summary>
/// Playable 5000 x 5000 m Ustye ground scenario.
/// Uses authentic Cold War combat vehicles across riverside town,
/// panel blocks, industrial structures, river channel, and three road bridges.
/// Provides 4 switchable starting setups for tactical evaluation:
/// 0. Central bridge crossing (CROSS-C)
/// 1. Southern crossing column (CROSS-S)
/// 2. City maneuvering among panel blocks
/// 3. Reconnaissance and line-of-sight occlusion
/// </summary>
public static class UstyeGroundScenario
{
    public const int WorldCapacity = 64;
    public const float MapExtent = 5000f;
    public const float HeightMapSpacing = 2.5f;
    public const int HeightMapResolution = (int)(MapExtent / HeightMapSpacing) + 1; // 2001 x 2001

    public static NavigationBuildLimits CreateNavigationBuildLimits() => new(
        MaxSectors: 16_384,
        MaxDetailedCells: 16_000_000,
        MaxPortals: 131_072,
        MaxIntraEdges: 1_000_000);

    public static NavigationTuning CreateNavigationTuning() => new(
        MaxWaypointsPerRoute: 256,
        MaxTotalExpansionsPerRequest: 50_000,
        MaxGlobalExpansionsPerTick: 1000,
        MaxLocalExpansionsPerTick: 2000,
        MaxLocalWindowSize: 320.0f,
        GlobalPlanCacheEntries: 32,
        MaxOrderExecutionTicks: 10_000);

    public static HeightMap CreateHeightMap(UstyePlanData? plan = null)
    {
        plan ??= UstyePlanData.Load();
        ushort[] heights = new ushort[HeightMapResolution * HeightMapResolution];

        for (int r = 0; r < HeightMapResolution; r++)
        {
            float wz = r * HeightMapSpacing;
            int rowOffset = r * HeightMapResolution;
            for (int c = 0; c < HeightMapResolution; c++)
            {
                float wx = c * HeightMapSpacing;
                float h = plan.SampleTerrainElevation(wx, wz);
                heights[rowOffset + c] = (ushort)Math.Clamp((int)MathF.Round(MathF.Max(0f, h) * 100f), 0, ushort.MaxValue);
            }
        }

        return new HeightMap(HeightMapResolution, HeightMapResolution, HeightMapSpacing, 0.01f, heights);
    }

    /// <summary>
    /// Deterministic entrance orientation for Ustye urban blocks shared between simulation
    /// (UstyeGroundScenario) and offline map-preview rendering (UstyeMapView).
    /// </summary>
    public static float ComputeTownBlockYaw(Vector2 min, Vector2 size, uint blockOrdinal)
    {
        Vector2 center = min + size * 0.5f;
        bool vertical = size.Y > size.X;
        uint hash = (blockOrdinal * 2654435761u) ^ (uint)MathF.Abs(center.X + center.Y);
        if (!vertical)
        {
            return (center.Y >= 2450f ^ ((hash & 1u) == 1u && MathF.Abs(center.Y - 2450f) > 120f))
                ? MathF.PI
                : 0f;
        }

        bool faceEast = center.X < 2200f || (center.X >= 2650f && center.X < 2960f);
        if ((hash & 3u) == 0u) faceEast = !faceEast;
        return faceEast ? MathF.PI * 0.5f : -MathF.PI * 0.5f;
    }

    public static DestructibleStructureBinding[] GetStructureBindings(StaticGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        IReadOnlyList<DestructibleBuildingSpec> specs = geometry.DestructibleBuildings;
        DestructibleStructureBinding[] bindings = new DestructibleStructureBinding[specs.Count];
        for (int i = 0; i < specs.Count; i++)
        {
            bindings[i] = new DestructibleStructureBinding(specs[i].Id, specs[i].Profile);
        }
        return bindings;
    }

    public static StaticGeometry CreateStaticGeometry(
        UstyePlanData? plan = null,
        HeightMap? map = null,
        bool includeVegetation = true,
        UnitCatalog? catalog = null)
    {
        plan ??= UstyePlanData.Load();
        map ??= CreateHeightMap(plan);
        catalog ??= ColdWarContent.LoadCatalog();
        StructureDestructionProfile basePanelkaProfile = catalog.RequireBuildingProfile(UrbanDestructionPlaygroundScenario.PanelkaProfileId);
        BuildingGarrisonProfile basePanelkaGarrison = catalog.RequireBuildingGarrisonProfile(UrbanDestructionPlaygroundScenario.PanelkaProfileId);

        // 1. Bridges from layout.json
        List<BridgeStructure> bridges = new(3);
        foreach (UstyePlanData.Crossing cr in plan.Crossings)
        {
            float hA = map.GetHeight(cr.EndA.X, cr.EndA.Y) + 0.12f;
            float hB = map.GetHeight(cr.EndB.X, cr.EndB.Y) + 0.12f;
            float thickness = cr.Id == "CROSS-C" ? 1.6f : 1.2f;
            (int bridgeId, int maxHp, int armor) = cr.Id switch
            {
                "CROSS-N" => (1, 500, 15),
                "CROSS-C" => (2, 900, 25),
                "CROSS-S" => (3, 400, 10),
                _ => (bridges.Count + 1, 600, 20)
            };

            bridges.Add(new BridgeStructure(
                new StructureId(bridgeId),
                cr.EndA,
                cr.EndB,
                cr.DeckWidth,
                hA,
                hB,
                thickness,
                maxHp,
                armor,
                isDestructible: true));
        }

        // 2. Opaque structures:
        //    - Multi-story residential panel_blocks (3F/5F/9F) split into contiguous destructible and
        //      garrisonable pod'ezd sections (251 sections) for section-by-section collapse and CQB.
        //    - 2-story civic buildings (5 halls: DK, Univermag, School, Kindergarten, Clinic) register
        //      as destructible and garrisonable halls (total 256 == MaxDestructibleStructures 256).
        //    - Brick houses/shops/boilers/substations, garages, warehouses, log stacks, and water tower
        //      remain static opaque cover.
        List<OpaqueStructure> structures = [];
        List<DestructibleBuildingSpec> destructibleSpecs = [];
        int structId = 101;
        uint blockOrdinal = 0;

        foreach (UstyePlanData.Structure st in plan.Structures)
        {
            if (st.Kind is not ("panel_block" or "brick_house" or "garage" or "warehouse" or "water_tower" or "log_stack"))
                continue;

            if (st.Kind == "panel_block")
            {
                int floors = st.Height <= 8.5f ? 2
                    : st.Height <= 12.5f ? 3
                    : st.Height <= 20.0f ? 5
                    : 9;
                float yaw = ComputeTownBlockYaw(st.Min, st.Size, blockOrdinal++);
                bool vertical = st.Size.Y > st.Size.X;
                float length = vertical ? st.Size.Y : st.Size.X;
                float depth = vertical ? st.Size.X : st.Size.Y;

                if (floors == 2)
                {
                    float minX = st.Min.X;
                    float minZ = st.Min.Y;
                    float maxX = minX + st.Size.X;
                    float maxZ = minZ + st.Size.Y;
                    float groundY = SampleLowestFootprintElevation(map, minX, minZ, maxX, maxZ);
                    StructureDestructionProfile civicProfile = CreateStoryDestructionProfile(2, basePanelkaProfile);
                    BuildingGarrisonProfile civicGarrison = CreateStoryGarrisonProfile(2, civicProfile.FloorHeight, length, depth, basePanelkaGarrison);
                    StructureId sid = new(structId++);
                    structures.Add(new OpaqueStructure(
                        sid,
                        minX, groundY, minZ,
                        maxX, groundY + civicProfile.FloorsTotal * civicProfile.FloorHeight, maxZ,
                        isGrounded: true));
                    destructibleSpecs.Add(new DestructibleBuildingSpec(sid, civicProfile, yaw, civicGarrison));
                }
                else
                {
                    int sectionCount = Math.Max(1, (int)MathF.Round(length / 15.6f));
                    float sectionLength = length / sectionCount;
                    StructureDestructionProfile storyProfile = CreateStoryDestructionProfile(floors, basePanelkaProfile);
                    BuildingGarrisonProfile storyGarrison = CreateStoryGarrisonProfile(floors, storyProfile.FloorHeight, sectionLength, depth, basePanelkaGarrison);

                    for (int s = 0; s < sectionCount; s++)
                    {
                        float minX = vertical ? st.Min.X : st.Min.X + s * sectionLength;
                        float maxX = vertical ? st.Min.X + st.Size.X : st.Min.X + (s + 1) * sectionLength;
                        float minZ = vertical ? st.Min.Y + s * sectionLength : st.Min.Y;
                        float maxZ = vertical ? st.Min.Y + (s + 1) * sectionLength : st.Min.Y + st.Size.Y;
                        float groundY = SampleLowestFootprintElevation(map, minX, minZ, maxX, maxZ);
                        StructureId sid = new(structId++);

                        structures.Add(new OpaqueStructure(
                            sid,
                            minX, groundY, minZ,
                            maxX, groundY + storyProfile.FloorsTotal * storyProfile.FloorHeight, maxZ,
                            isGrounded: true));
                        destructibleSpecs.Add(new DestructibleBuildingSpec(sid, storyProfile, yaw, storyGarrison));
                    }
                }

                continue;
            }

            {
                float minX = st.Min.X;
                float minZ = st.Min.Y;
                float maxX = minX + st.Size.X;
                float maxZ = minZ + st.Size.Y;

                float groundY = map.GetHeight((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f);
                float topY = groundY + st.Height;

                structures.Add(new OpaqueStructure(
                    new StructureId(structId++),
                    minX, 0f, minZ,
                    maxX, topY, maxZ,
                    isGrounded: true));
            }
        }

        // 3. Water obstacles (river slices and bay slices)
        List<TerrainObstacle> waterObstacles = [];
        const float riverSliceZ = 25f;
        int riverSlices = (int)(MapExtent / riverSliceZ);
        float riverHalfWidth = plan.RiverWidth * 0.50f;

        for (int i = 0; i < riverSlices; i++)
        {
            float z0 = i * riverSliceZ;
            float z1 = MathF.Min(MapExtent, (i + 1) * riverSliceZ);

            float minX = float.MaxValue;
            float maxX = float.MinValue;

            // Sample across this Z slice to find river channel bounds
            for (float sZ = z0; sZ <= z1; sZ += 2.5f)
            {
                // Find river center X at this Z from RiverSpline
                float rCenterX = SampleSplineXAtZ(plan.RiverSpline, sZ);
                float left = rCenterX - riverHalfWidth;
                float right = rCenterX + riverHalfWidth;
                if (left < minX) minX = left;
                if (right > maxX) maxX = right;
            }

            if (minX < maxX)
            {
                waterObstacles.Add(new TerrainObstacle(
                    minX, z0, maxX, z1,
                    TraversabilityCapabilities.Water));
            }
        }

        // Bay water slices in southeast corner [3300..5000, 3300..5000]
        const float baySliceZ = 5.0f;
        for (float z0 = 3300f; z0 < MapExtent; z0 += baySliceZ)
        {
            float z1 = MathF.Min(MapExtent, z0 + baySliceZ);
            float zMid = (z0 + z1) * 0.5f;

            float runStart = -1f;
            for (float x = 3250f; x <= MapExtent; x += 2.5f)
            {
                float h = map.GetHeight(x, zMid);
                bool isWater = h < 2.0f;
                if (isWater)
                {
                    if (runStart < 0f) runStart = x;
                }
                else
                {
                    if (runStart >= 0f)
                    {
                        float runEnd = x;
                        if (runEnd > runStart + 0.1f)
                        {
                            waterObstacles.Add(new TerrainObstacle(
                                runStart, z0, runEnd, z1,
                                TraversabilityCapabilities.Water));
                        }
                        runStart = -1f;
                    }
                }
            }
            if (runStart >= 0f)
            {
                float runEnd = MapExtent;
                if (runEnd > runStart + 0.1f)
                {
                    waterObstacles.Add(new TerrainObstacle(
                        runStart, z0, runEnd, z1,
                        TraversabilityCapabilities.Water));
                }
            }
        }

        // 4. Vegetation zones (dense_forest, sparse_forest) from layout.json
        List<VegetationZone> vegetation = [];
        List<VegetationClearing> clearings = [];
        if (includeVegetation)
        {
            foreach (UstyePlanData.Region reg in plan.Regions)
            {
                if (reg.Kind == "dense_forest")
                {
                    vegetation.Add(VegetationZone.CreateDenseForest(reg.Id, reg.Polygon));
                }
                else if (reg.Kind == "sparse_forest")
                {
                    vegetation.Add(VegetationZone.CreateSparseForest(reg.Id, reg.Polygon));
                }
                else
                {
                    // Non-forest regions (TIMBER-AREA, DEPOT-AREA, TOWN-WEST, TOWN-EAST, DG-W)
                    clearings.Add(VegetationClearing.CreatePolygon(reg.Id, reg.Polygon));
                }
            }

            // Structures: 12m clearance around each structure
            foreach (UstyePlanData.Structure st in plan.Structures)
            {
                clearings.Add(VegetationClearing.CreateBox(
                    $"{st.Id}-clearance",
                    st.Min.X - 12f,
                    st.Min.Y - 12f,
                    st.Min.X + st.Size.X + 12f,
                    st.Min.Y + st.Size.Y + 12f));
            }

            // Roads: 14m corridor around road polylines
            foreach (UstyePlanData.Road road in plan.Roads)
            {
                for (int i = 0; i < road.Points.Length - 1; i++)
                {
                    clearings.Add(VegetationClearing.CreateCorridor(
                        $"{road.Id}-{i}",
                        road.Points[i],
                        road.Points[i + 1],
                        14f));
                }
            }

            // Access roads: 14m corridor around access road polylines
            foreach (UstyePlanData.Road access in plan.AccessRoads)
            {
                for (int i = 0; i < access.Points.Length - 1; i++)
                {
                    clearings.Add(VegetationClearing.CreateCorridor(
                        $"{access.Id}-{i}",
                        access.Points[i],
                        access.Points[i + 1],
                        14f));
                }
            }
        }

        return new StaticGeometry(
            map,
            structures.ToArray(),
            bridges.ToArray(),
            waterObstacles.ToArray(),
            vegetation.ToArray(),
            clearings.ToArray(),
            destructibleBuildings: destructibleSpecs.ToArray(),
            waterSurfaceLevel: 2.0f);
    }

    private static float SampleLowestFootprintElevation(HeightMap map, float minX, float minZ, float maxX, float maxZ)
    {
        float midX = (minX + maxX) * 0.5f;
        float midZ = (minZ + maxZ) * 0.5f;
        float lowest = map.GetHeight(midX, midZ);
        lowest = MathF.Min(lowest, map.GetHeight(minX, minZ));
        lowest = MathF.Min(lowest, map.GetHeight(maxX, minZ));
        lowest = MathF.Min(lowest, map.GetHeight(minX, maxZ));
        lowest = MathF.Min(lowest, map.GetHeight(maxX, maxZ));

        int minCol = Math.Clamp((int)MathF.Ceiling(minX / map.CellSize), 0, map.Columns - 1);
        int maxCol = Math.Clamp((int)MathF.Floor(maxX / map.CellSize), 0, map.Columns - 1);
        int minRow = Math.Clamp((int)MathF.Ceiling(minZ / map.CellSize), 0, map.Rows - 1);
        int maxRow = Math.Clamp((int)MathF.Floor(maxZ / map.CellSize), 0, map.Rows - 1);
        for (int c = minCol; c <= maxCol; c++)
        {
            float x = c * map.CellSize;
            if (x > minX && x < maxX)
            {
                lowest = MathF.Min(lowest, map.GetHeight(x, minZ));
                lowest = MathF.Min(lowest, map.GetHeight(x, maxZ));
            }
        }
        for (int r = minRow; r <= maxRow; r++)
        {
            float z = r * map.CellSize;
            if (z > minZ && z < maxZ)
            {
                lowest = MathF.Min(lowest, map.GetHeight(minX, z));
                lowest = MathF.Min(lowest, map.GetHeight(maxX, z));
            }
            for (int c = minCol; c <= maxCol; c++)
            {
                lowest = MathF.Min(lowest, map.GetHeight(c * map.CellSize, r * map.CellSize));
            }
        }
        return lowest;
    }

    private static StructureDestructionProfile CreateStoryDestructionProfile(int floors, in StructureDestructionProfile base5F)
    {
        return floors switch
        {
            2 => new StructureDestructionProfile(
                2, 3.15f, 1.35f, 380,
                base5F.StructuralArmor, 14f, 9f, 160),
            3 => new StructureDestructionProfile(
                3, 2.75f, 1.40f, 420,
                base5F.StructuralArmor, 15f, 11f, 180),
            9 => new StructureDestructionProfile(
                StructureDestructionProfile.MaxSupportedFloors, 3.09375f, 2.25f, 960,
                base5F.StructuralArmor, 22f, 22f, 240),
            _ => base5F
        };
    }

    private static BuildingGarrisonProfile CreateStoryGarrisonProfile(
        int floors,
        float floorH,
        float localW,
        float localD,
        BuildingGarrisonProfile basePanelka)
    {
        float hw = localW * 0.5f;
        float hd = localD * 0.5f;
        float sx = MathF.Max(hw * 0.55f, 2.5f);
        float sz = MathF.Max(hd * 0.50f, 2.0f);

        // Single-floor firing ports (LocalY is relative to floor deck, matching GarrisonSystem and
        // BuildingGarrisonView conventions). Align X/Z coordinates to actual window bays of
        // panelka_1_464.glb (4 front/rear bays at +/-1.8, +/-5.4 and 2 gable bays at +/-2.7 m).
        float wy = floors == 2 ? MathF.Min(1.55f, floorH * 0.50f) : 1.42f;
        List<BuildingFiringPort> ports = new(12);
        if (floors == 2)
        {
            float bxInner = hw * 0.30f;
            float bxOuter = hw * 0.72f;
            float gz = hd * 0.44f;
            ports.Add(new BuildingFiringPort(-bxOuter, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(-bxInner, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(bxInner, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(bxOuter, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(-bxOuter, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(-bxInner, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(bxInner, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(bxOuter, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(-hw, wy, -gz, -1f, 0f));
            ports.Add(new BuildingFiringPort(-hw, wy, gz, -1f, 0f));
            ports.Add(new BuildingFiringPort(hw, wy, -gz, 1f, 0f));
            ports.Add(new BuildingFiringPort(hw, wy, gz, 1f, 0f));
        }
        else
        {
            float scaleX = localW / 14.4f;
            float scaleZ = localD / 11.8f;
            float bxOuter = 5.4f * scaleX;
            float bxInner = 1.8f * scaleX;
            float gz = 2.7f * scaleZ;
            ports.Add(new BuildingFiringPort(-bxOuter, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(-bxInner, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(bxInner, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(bxOuter, wy, hd, 0f, 1f));
            ports.Add(new BuildingFiringPort(-bxOuter, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(-bxInner, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(bxInner, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(bxOuter, wy, -hd, 0f, -1f));
            ports.Add(new BuildingFiringPort(-hw, wy, -gz, -1f, 0f));
            ports.Add(new BuildingFiringPort(-hw, wy, gz, -1f, 0f));
            ports.Add(new BuildingFiringPort(hw, wy, -gz, 1f, 0f));
            ports.Add(new BuildingFiringPort(hw, wy, gz, 1f, 0f));
        }

        BuildingRoofPort[] roofPorts =
        [
            new(-sx, 1.15f, sz),
            new(sx, 1.15f, sz),
            new(-sx, 1.15f, -sz),
            new(sx, 1.15f, -sz),
        ];

        int capacity = floors switch
        {
            2 => 14,
            3 => 10,
            9 => 16,
            _ => basePanelka.Capacity
        };
        Vector3 entrance = floors == 2
            ? new Vector3(0f, 0f, hd + 0.6f)
            : new Vector3(-MathF.Min(1.8f, hw * 0.35f), 0f, hd + 0.5f);

        return new BuildingGarrisonProfile(
            capacity,
            entrance,
            basePanelka.CoverDamageMultiplier,
            basePanelka.RubbleCoverDamageMultiplier,
            basePanelka.RoofCoverDamageMultiplier,
            basePanelka.ConcealmentSpotRange,
            basePanelka.FiringRevealTicks,
            ports.ToArray(),
            roofPorts);
    }

    public static StructureId FindDestructibleStructureNear(StaticGeometry geometry, Vector2 point)
    {
        StructureId bestId = default;
        float bestDistSq = float.MaxValue;
        IReadOnlyList<DestructibleBuildingSpec> specs = geometry.DestructibleBuildings;
        for (int i = 0; i < specs.Count; i++)
        {
            StructureId sid = specs[i].Id;
            if (!geometry.TryGetStructureIndex(sid, out int idx)) continue;
            OpaqueStructure b = geometry.Structures[idx];
            float cx = (b.MinX + b.MaxX) * 0.5f;
            float cz = (b.MinZ + b.MaxZ) * 0.5f;
            float dx = cx - point.X;
            float dz = cz - point.Y;
            float dSq = dx * dx + dz * dz;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestId = sid;
            }
        }
        return bestId;
    }

    private static float SampleSplineXAtZ(IReadOnlyList<Vector2> spline, float z)
    {
        for (int i = 0; i < spline.Count - 1; i++)
        {
            Vector2 p0 = spline[i];
            Vector2 p1 = spline[i + 1];
            float minZ = MathF.Min(p0.Y, p1.Y);
            float maxZ = MathF.Max(p0.Y, p1.Y);
            if (z >= minZ && z <= maxZ && MathF.Abs(p1.Y - p0.Y) > 1e-4f)
            {
                float t = (z - p0.Y) / (p1.Y - p0.Y);
                return p0.X + (p1.X - p0.X) * t;
            }
        }

        float bestDist = float.MaxValue;
        float bestX = 2500f;
        for (int i = 0; i < spline.Count; i++)
        {
            float d = MathF.Abs(spline[i].Y - z);
            if (d < bestDist)
            {
                bestDist = d;
                bestX = spline[i].X;
            }
        }
        return bestX;
    }

    private static float SampleBayCoastXAtZ(IReadOnlyList<Vector2> bayCoast, float z)
    {
        for (int i = 0; i < bayCoast.Count - 1; i++)
        {
            Vector2 p0 = bayCoast[i];
            Vector2 p1 = bayCoast[i + 1];
            float minZ = MathF.Min(p0.Y, p1.Y);
            float maxZ = MathF.Max(p0.Y, p1.Y);
            if (z >= minZ && z <= maxZ && MathF.Abs(p1.Y - p0.Y) > 1e-4f)
            {
                float t = (z - p0.Y) / (p1.Y - p0.Y);
                return p0.X + (p1.X - p0.X) * t;
            }
        }

        return 3300f;
    }

    public static MatchSetup CreateMatchSetup(StaticGeometry geometry, UnitCatalog? catalog = null)
    {
        catalog ??= ColdWarContent.LoadCatalog();
        DestructibleStructureBinding[] bindings = GetStructureBindings(geometry);
        return new MatchSetup(
            MatchSetup.CurrentProtocolVersion,
            catalog.ContentHash,
            MatchSetup.ComputeMapHash(geometry, bindings),
            "UstyeGround",
            PlayerTeams: [1, 2],
            PlayerFactions: ["soviet", "us"]);
    }

    public static Simulation CreateSimulation(
        StaticGeometry? geometry = null,
        UnitCatalog? catalog = null,
        int setupIndex = 0,
        ulong matchSeed = 42UL)
    {
        geometry ??= CreateStaticGeometry();
        catalog ??= ColdWarContent.LoadCatalog();

        NavigationTuning navTuning = CreateNavigationTuning();
        NavigationBuildLimits buildLimits = CreateNavigationBuildLimits();

        OpsRules rules = new(geometry, catalog, navTuning, buildLimits: buildLimits);
        WorldState world = new(geometry.HeightMap, WorldCapacity);

        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        ushort btr70Idx = catalog.RequireDefinitionIndex("btr70");
        ushort brdm2Idx = catalog.RequireDefinitionIndex("brdm2");

        ushort m60Idx = catalog.RequireDefinitionIndex("m60a1");
        ushort m113Idx = catalog.RequireDefinitionIndex("m113a1");
        ushort m151Idx = catalog.RequireDefinitionIndex("m151a2");

        UnitDefinition t62Def = catalog.RequireDefinition("t62");
        UnitDefinition btr70Def = catalog.RequireDefinition("btr70");
        UnitDefinition brdm2Def = catalog.RequireDefinition("brdm2");

        UnitDefinition m60Def = catalog.RequireDefinition("m60a1");
        UnitDefinition m113Def = catalog.RequireDefinition("m113a1");
        UnitDefinition m151Def = catalog.RequireDefinition("m151a2");

        ushort sovietRifleIdx = catalog.RequireDefinitionIndex("soviet_rifleman");
        ushort sovietRpgIdx = catalog.RequireDefinitionIndex("soviet_rpg");
        ushort usRifleIdx = catalog.RequireDefinitionIndex("us_rifleman");
        UnitDefinition sovietRifleDef = catalog.RequireDefinition("soviet_rifleman");
        UnitDefinition sovietRpgDef = catalog.RequireDefinition("soviet_rpg");
        UnitDefinition usRifleDef = catalog.RequireDefinition("us_rifleman");

        List<(EntityId Unit, Vector2 BuildingAnchor)> initialGarrisons = [];

        int mode = Math.Clamp(setupIndex, 0, 3);

        switch (mode)
        {
            case 0: // Setup 0: Group in front of central bridge (CROSS-C) with bridgehead infantry garrisons
                {
                    Vector2 bridgeCenter = new(2650f, 2450f);
                    // Soviet (Side 1): West bank armored vanguard (indices 0..5) approaching CROSS-C
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2460f, 2446f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2460f, 2454f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2440f, 2446f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2440f, 2454f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2420f, 2446f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2420f, 2454f), bridgeCenter);

                    // Soviet (Side 1): Motorized rifle & RPG-7V assault team on the west bridgehead plaza
                    // plus 2 riflemen already garrisoned in the 9-story West Bridgehead Tower (BLOCK-WEST-T1)
                    SpawnUnit(world, catalog, 1, sovietRifleIdx, sovietRifleDef, new Vector2(2474f, 2436f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, sovietRpgIdx, sovietRpgDef, new Vector2(2480f, 2436f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, sovietRifleIdx, sovietRifleDef, new Vector2(2486f, 2436f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, sovietRifleIdx, sovietRifleDef, new Vector2(2478f, 2428f), bridgeCenter);

                    Vector2 westTowerPos = new(2465f, 2394f);
                    EntityId sovGar1 = SpawnUnit(world, catalog, 1, sovietRifleIdx, sovietRifleDef, westTowerPos, bridgeCenter);
                    EntityId sovGar2 = SpawnUnit(world, catalog, 1, sovietRifleIdx, sovietRifleDef, westTowerPos, bridgeCenter);
                    initialGarrisons.Add((sovGar1, westTowerPos));
                    initialGarrisons.Add((sovGar2, westTowerPos));

                    // US (Side 2): East bank armored force defending/facing CROSS-C
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(2840f, 2446f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(2840f, 2454f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(2860f, 2446f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(2860f, 2454f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(2880f, 2446f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(2880f, 2454f), bridgeCenter);

                    // US (Side 2): Bridgehead infantry strongpoints entrenched in East 9-story towers
                    // (BLOCK-EAST-T1 north of CROSS-C and BLOCK-EAST-T2 south of CROSS-C)
                    Vector2 eastTowerNorthPos = new(2738f, 2383f);
                    Vector2 eastTowerSouthPos = new(2753f, 2506f);
                    for (int g = 0; g < 3; g++)
                    {
                        EntityId usN = SpawnUnit(world, catalog, 2, usRifleIdx, usRifleDef, eastTowerNorthPos, new Vector2(2460f, 2450f));
                        world.SetFireStance(usN, FireStance.ReturnFire);
                        initialGarrisons.Add((usN, eastTowerNorthPos));

                        EntityId usS = SpawnUnit(world, catalog, 2, usRifleIdx, usRifleDef, eastTowerSouthPos, new Vector2(2460f, 2450f));
                        world.SetFireStance(usS, FireStance.ReturnFire);
                        initialGarrisons.Add((usS, eastTowerSouthPos));
                    }
                    break;
                }

            case 1: // Setup 1: Column in front of narrow southern crossing (CROSS-S)
                {
                    Vector2 bridgeCenter = new(2860f, 3550f);
                    // Soviet (Side 1): Single-file road column approaching CROSS-S
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2710f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2690f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2670f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2650f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2630f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2610f, 3550f), bridgeCenter);

                    // US (Side 2): Eastern road approach
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(3010f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(3030f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(3050f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(3070f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(3090f, 3550f), bridgeCenter);
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(3110f, 3550f), bridgeCenter);
                    break;
                }

            case 2: // Setup 2: City maneuvering among panel blocks (TOWN-WEST)
                {
                    // Soviet (Side 1): Maneuvering in street corridors between panel blocks
                    Vector2 eastFacing = new(2350f, 2260f);
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2160f, 2220f), eastFacing);
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2190f, 2220f), eastFacing);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2160f, 2260f), eastFacing);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2190f, 2260f), eastFacing);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2160f, 2300f), eastFacing);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2190f, 2300f), eastFacing);

                    // US (Side 2): Across western district
                    Vector2 westFacing = new(2160f, 2260f);
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(2320f, 2220f), westFacing);
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(2350f, 2220f), westFacing);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(2320f, 2260f), westFacing);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(2350f, 2260f), westFacing);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(2320f, 2300f), westFacing);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(2350f, 2300f), westFacing);
                    break;
                }

            case 3: // Setup 3: Reconnaissance and line-of-sight occlusion
                {
                    // Soviet BRDM-2 and US M151 separated by BLOCK-WEST-1-1 (min: [2040, 2160], size: [80, 18], height: 15)
                    Vector2 northFacing = new(2080f, 2100f);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2080f, 2200f), northFacing); // South of block
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2060f, 2220f), northFacing);
                    SpawnUnit(world, catalog, 1, t62Idx, t62Def, new Vector2(2080f, 2220f), northFacing);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2060f, 2250f), northFacing);
                    SpawnUnit(world, catalog, 1, btr70Idx, btr70Def, new Vector2(2080f, 2250f), northFacing);
                    SpawnUnit(world, catalog, 1, brdm2Idx, brdm2Def, new Vector2(2100f, 2250f), northFacing);

                    Vector2 southFacing = new(2080f, 2200f);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(2080f, 2130f), southFacing); // North of block (LOS blocked)
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(2060f, 2100f), southFacing);
                    SpawnUnit(world, catalog, 2, m60Idx, m60Def, new Vector2(2080f, 2100f), southFacing);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(2060f, 2070f), southFacing);
                    SpawnUnit(world, catalog, 2, m113Idx, m113Def, new Vector2(2080f, 2070f), southFacing);
                    SpawnUnit(world, catalog, 2, m151Idx, m151Def, new Vector2(2100f, 2070f), southFacing);
                    break;
                }
        }

        Simulation simulation = new(world, rules, matchSeed);
        if (simulation.BuildingDestruction is not null)
        {
            IReadOnlyList<DestructibleBuildingSpec> specs = geometry.DestructibleBuildings;
            for (int i = 0; i < specs.Count; i++)
            {
                StructureDestructionProfile prof = specs[i].Profile;
                simulation.BuildingDestruction.RegisterStructure(world, specs[i].Id, in prof);
            }
        }
        if (simulation.Garrison is not null)
        {
            for (int i = 0; i < initialGarrisons.Count; i++)
            {
                (EntityId unitId, Vector2 anchor) = initialGarrisons[i];
                StructureId targetId = FindDestructibleStructureNear(geometry, anchor);
                if (targetId != default)
                {
                    simulation.Garrison.TryPlaceInitialGarrison(world, unitId, targetId, GarrisonSlotKind.Interior);
                }
            }
        }

        return simulation;
    }

    private static EntityId SpawnUnit(WorldState world, UnitCatalog catalog, int player, ushort defIdx, UnitDefinition def, Vector2 position, Vector2 enemyFacing)
    {
        Vector2 dir = enemyFacing - position;
        float initialYaw = MathF.Atan2(-dir.X, -dir.Y);
        return world.CreateUnit(player, defIdx, position, def.SpeedRoad, def.MaxHealth, catalog.GetAmmoCapacity(def), initialYaw);
    }
}
