using DeadGround.Engine;
using DeadGround.Engine.Net;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace DeadGround.Client;

/// <summary>
/// Client presentation coordinator for building garrisons (Stage 2, PR 2.2 - PR 2.4):
/// - Positions real animated soldier models (UnitView / ContactView) at building window ports,
///   rooftops, and rubble crests with smooth indoor running interpolation (8.5 m/s).
/// - Applies a wall-occluded X-Ray MaterialOverlay to own UnitViews so exposed rooftop/window
///   parts render normally while wall-occluded silhouettes remain readable through concrete.
/// - Projects pre-pooled clickable tactical garrison badges (own count, spotted enemy count,
///   "? / cap" FoW last-known markers, and pulsing "CQB own v enemy" assault indicators).
/// - Strictly Fog-of-War driven from ClientReplica (OwnUnits + Contacts only).
/// - Zero managed heap allocations during steady-state Update frames.
/// </summary>
internal sealed class BuildingGarrisonView : IDisposable
{
    private const int MaxBadges = 64;
    private const int MaxScratchUnitsPerBuilding = 16;
    private const int MaxAdjacentPerBuilding = 8;
    private const int MaxTrackedOwnFigures = 128;
    private const float InteriorRunSpeedMetersPerSec = 8.5f;
    private const float ThreatWatchRangeMeters = 450.0f;

    private struct TrackedOwnFigure
    {
        public EntityId UnitId;
        public Vector3 Position;
        public float YawRad;
        public int LastSeenFrame;
        public byte DoorStage;
        public StructureId AssignedStructure;
        public byte AssignedFloorOffset;
        public sbyte AssignedPortIdx;
        public bool HasPose;
        public bool Active;
    }

    private struct TrackedHostileSlot
    {
        public ContactId ContactId;
        public StructureId AssignedStructure;
        public byte AssignedFloorOffset;
        public sbyte AssignedPortIdx;
        public int LastSeenFrame;
        public bool Active;
    }

    private readonly struct WorldFiringPort
    {
        public readonly float WorldX;
        public readonly float LocalY;
        public readonly float WorldZ;
        public readonly float YawRad;
        public readonly float NormalX;
        public readonly float NormalZ;

        public WorldFiringPort(float worldX, float localY, float worldZ, float yawRad, float normalX, float normalZ)
        {
            WorldX = worldX;
            LocalY = localY;
            WorldZ = worldZ;
            YawRad = yawRad;
            NormalX = normalX;
            NormalZ = normalZ;
        }
    }

    private readonly struct WorldRoofPort
    {
        public readonly float WorldX;
        public readonly float WorldY;
        public readonly float WorldZ;
        public readonly float YawRad;

        public WorldRoofPort(float worldX, float worldY, float worldZ, float yawRad)
        {
            WorldX = worldX;
            WorldY = worldY;
            WorldZ = worldZ;
            YawRad = yawRad;
        }
    }

    private sealed class BuildingVisualEntry
    {
        public StructureId Id;
        public OpaqueStructure Bounds = null!;
        public StructureDestructionProfile DestructionProfile;
        public BuildingGarrisonProfile GarrisonProfile = null!;
        public NumericsVector2 CenterXZ;
        public NumericsVector2 EntranceWorldPos;
        public NumericsVector2 RoofAccessDoorWorldXZ;
        public NumericsVector2 RoofAccessInteriorWorldXZ;
        public NumericsVector2 RoofAccessDoorOutwardXZ;
        public float RoofAccessDoorApproachYaw;
        public float GroundY;
        public float YawRad;
        public float CqbVfxTimer;
        public int CqbVfxStep;
        public WorldFiringPort[] FiringPorts = [];
        public bool[] PortBlockedByNeighbor = [];
        public WorldRoofPort[] RoofPorts = [];
        public readonly StructureId[] AdjacentStructures = new StructureId[MaxAdjacentPerBuilding];
        public int AdjacentCount;

        // Per-frame scratch counts & facing directions (reset each Update without allocating)
        public int OwnInteriorCount;
        public int OwnRoofCount;
        public bool OwnSelected;
        public int HostileCurrentInteriorCount;
        public int HostileCurrentRoofCount;
        public int HostileLastKnownCount;
        public byte ObservedFloorsStanding;
        public readonly EntityId[] OwnInteriorIds = new EntityId[MaxScratchUnitsPerBuilding];
        public readonly float[] OwnInteriorAimYaws = new float[MaxScratchUnitsPerBuilding];
        public readonly bool[] OwnInteriorHasAim = new bool[MaxScratchUnitsPerBuilding];
        public readonly EntityId[] OwnRoofIds = new EntityId[MaxScratchUnitsPerBuilding];
        public readonly float[] OwnRoofAimYaws = new float[MaxScratchUnitsPerBuilding];
        public readonly bool[] OwnRoofHasAim = new bool[MaxScratchUnitsPerBuilding];
        public readonly int[] HostileInteriorContactIndices = new int[MaxScratchUnitsPerBuilding];
        public readonly float[] HostileInteriorAimYaws = new float[MaxScratchUnitsPerBuilding];
        public readonly bool[] HostileInteriorHasAim = new bool[MaxScratchUnitsPerBuilding];
        public readonly int[] HostileRoofContactIndices = new int[MaxScratchUnitsPerBuilding];
        public readonly float[] HostileRoofAimYaws = new float[MaxScratchUnitsPerBuilding];
        public readonly bool[] HostileRoofHasAim = new bool[MaxScratchUnitsPerBuilding];
        public bool HasThreatWatchDir;
        public float ThreatWatchDirX;
        public float ThreatWatchDirZ;
    }

    private sealed class BadgeSlot
    {
        public Button Button = null!;
        public StyleBoxFlat Style = null!;
        public StructureId AssignedStructureId;
        public int CachedOwnTotal = -1;
        public int CachedOwnRoof = -1;
        public int CachedHostileCurrent = -1;
        public int CachedHostileRoof = -1;
        public int CachedHostileLastKnown = -1;
        public bool CachedSelected;
        public bool CachedHovered;
    }

    private static readonly Color BadgeOwnBg = new(0.08f, 0.14f, 0.18f, 0.90f);
    private static readonly Color BadgeOwnSelectedBg = new(0.11f, 0.25f, 0.28f, 0.95f);
    private static readonly Color BadgeOwnBorder = new(0.30f, 0.78f, 0.72f, 0.96f);
    private static readonly Color BadgeOwnSelectedBorder = new(0.46f, 1.00f, 0.86f, 1.0f);
    private static readonly Color BadgeHostileBg = new(0.24f, 0.08f, 0.08f, 0.90f);
    private static readonly Color BadgeHostileBorder = new(0.94f, 0.34f, 0.26f, 0.96f);
    private static readonly Color BadgeCqbBg = new(0.36f, 0.11f, 0.05f, 0.96f);
    private static readonly Color BadgeCqbBorderA = new(1.00f, 0.44f, 0.14f, 1.0f);
    private static readonly Color BadgeCqbBorderB = new(1.00f, 0.86f, 0.24f, 1.0f);
    private static readonly Color BadgeLastKnownBg = new(0.18f, 0.13f, 0.08f, 0.80f);
    private static readonly Color BadgeLastKnownBorder = new(0.80f, 0.62f, 0.30f, 0.85f);

    private readonly Node3D _root;
    private readonly MeshInstance3D _entranceHoverRing;
    private Control? _badgeContainer;
    private BadgeSlot[] _badgePool = [];
    private readonly Action<StructureId>? _onBadgeClicked;

    private const int MaxMaskedPortsPerFloor = 16;
    private const int MaxMaskedFloorRows = 4;

    private readonly Dictionary<StructureId, BuildingVisualEntry> _byId;
    private readonly BuildingVisualEntry[] _entries;
    private readonly bool[] _portUsedMask = new bool[MaxMaskedPortsPerFloor * MaxMaskedFloorRows];
    private readonly TrackedOwnFigure[] _trackedOwnFigures = new TrackedOwnFigure[MaxTrackedOwnFigures];
    private readonly TrackedHostileSlot[] _trackedHostileSlots = new TrackedHostileSlot[MaxTrackedOwnFigures];
    private readonly int _entryCount;
    private int _frameCounter;
    private float _cqbPulseTime;
    private bool _disposed;

    public int RegisteredBuildingCount => _entryCount;
    public int ActiveFigureCount { get; private set; }
    public int ActiveXRayCount { get; private set; }
    public int VisibleBadgeCount { get; private set; }
    public int ContestedBuildingCount { get; private set; }
    public int ActiveMultiMeshDrawCalls => 0;

    public BuildingGarrisonView(
        Node3D parent3D,
        StaticGeometry geometry,
        IReadOnlyList<DestructibleBuildingSpec> specs,
        Control? badgeOverlayParent = null,
        Action<StructureId>? onBadgeClicked = null)
    {
        ArgumentNullException.ThrowIfNull(parent3D);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(specs);

        _onBadgeClicked = onBadgeClicked;
        _root = new Node3D { Name = "BuildingGarrisonView" };
        parent3D.AddChild(_root);

        int cap = Math.Min(specs.Count, WorldState.MaxDestructibleStructures);
        _byId = new Dictionary<StructureId, BuildingVisualEntry>(cap);
        _entries = new BuildingVisualEntry[cap];

        int count = 0;
        for (int i = 0; i < specs.Count && count < cap; i++)
        {
            DestructibleBuildingSpec spec = specs[i];
            if (_byId.ContainsKey(spec.Id)) continue;
            if (!geometry.TryGetStructureIndex(spec.Id, out int geomIdx)) continue;

            OpaqueStructure bounds = geometry.Structures[geomIdx];
            float sizeX = bounds.MaxX - bounds.MinX;
            float sizeZ = bounds.MaxZ - bounds.MinZ;
            bool rotated90 = MathF.Abs(MathF.Sin(spec.YawRad)) > 0.707f;
            float localW = rotated90 ? sizeZ : sizeX;
            float localD = rotated90 ? sizeX : sizeZ;
            BuildingGarrisonProfile gProfile = spec.GarrisonProfile ?? BuildingGarrisonProfile.CreateDefault(localW, localD);

            NumericsVector2 centerXZ = new((bounds.MinX + bounds.MaxX) * 0.5f, (bounds.MinZ + bounds.MaxZ) * 0.5f);
            NumericsVector2 entrance = GarrisonMath.ComputeWorldEntrance(bounds, spec.YawRad, gProfile);
            float groundY = geometry.HeightMap.GetHeight(entrance.X, entrance.Y);

            WorldFiringPort[] worldFiringPorts = new WorldFiringPort[gProfile.FiringPorts.Length];
            for (int p = 0; p < gProfile.FiringPorts.Length; p++)
            {
                BuildingFiringPort fp = gProfile.FiringPorts[p];
                // Align balcony bay firing ports cleanly to the actual Series 1-464 window opening centers
                // (-4.92 / +2.28 on front +Z balconies, -1.32 / +5.88 on rear -Z balconies)
                float alignedLocalX = fp.LocalX;
                if (fp.NormalZ > 0.7f)
                {
                    if (MathF.Abs(fp.LocalX + 5.4f) < 0.25f) alignedLocalX = -4.92f;
                    else if (MathF.Abs(fp.LocalX - 1.8f) < 0.25f) alignedLocalX = 2.28f;
                }
                else if (fp.NormalZ < -0.7f)
                {
                    if (MathF.Abs(fp.LocalX + 1.8f) < 0.25f) alignedLocalX = -1.32f;
                    else if (MathF.Abs(fp.LocalX - 5.4f) < 0.25f) alignedLocalX = 5.88f;
                }
                NumericsVector3 wp = GarrisonMath.RotateLocalPoint(
                    new NumericsVector3(centerXZ.X, 0f, centerXZ.Y),
                    spec.YawRad,
                    new NumericsVector3(alignedLocalX, 0f, fp.LocalZ));
                NumericsVector2 normal = GarrisonMath.RotateLocalDirection(spec.YawRad, fp.NormalX, fp.NormalZ);
                // Real soldier GLB models face -Z, so outward yaw is atan2(-nx, -nz)
                float yaw = MathF.Atan2(-normal.X, -normal.Y);
                // Stand recessed inside the room behind the window plane so the full tactical X-Ray
                // silhouette renders cleanly centered inside the window opening
                worldFiringPorts[p] = new WorldFiringPort(
                    wp.X - normal.X * 0.56f,
                    fp.LocalY,
                    wp.Z - normal.Y * 0.56f,
                    yaw,
                    normal.X,
                    normal.Y);
            }

            WorldRoofPort[] worldRoofPorts = new WorldRoofPort[gProfile.RoofPorts.Length];
            for (int p = 0; p < gProfile.RoofPorts.Length; p++)
            {
                BuildingRoofPort rp = gProfile.RoofPorts[p];
                NumericsVector2 offset = GarrisonMath.RotateLocalDirection(spec.YawRad, rp.LocalX, rp.LocalZ);
                float yaw = offset.LengthSquared() > 1e-4f
                    ? MathF.Atan2(-offset.X, -offset.Y)
                    : spec.YawRad;
                worldRoofPorts[p] = new WorldRoofPort(
                    centerXZ.X + offset.X,
                    bounds.MaxY,
                    centerXZ.Y + offset.Y,
                    yaw);
            }

            // Walk-in rooftop stairwell exit penthouse dark doorway sits at Godot local (-1.80, +1.49) facing +Z
            // with its green steel door swung outward along the left edge (x = -2.31, z = 1.50..2.40).
            NumericsVector2 roofDoorOffset = GarrisonMath.RotateLocalDirection(spec.YawRad, -1.74f, 2.22f);
            NumericsVector2 roofInteriorOffset = GarrisonMath.RotateLocalDirection(spec.YawRad, -1.80f, 0.85f);
            NumericsVector2 roofDoorOutward = GarrisonMath.RotateLocalDirection(spec.YawRad, 0f, 1f);
            float roofDoorApproachYaw = MathF.Atan2(roofDoorOutward.X, roofDoorOutward.Y);

            BuildingVisualEntry entry = new()
            {
                Id = spec.Id,
                Bounds = bounds,
                DestructionProfile = spec.Profile,
                GarrisonProfile = gProfile,
                CenterXZ = centerXZ,
                EntranceWorldPos = entrance,
                RoofAccessDoorWorldXZ = centerXZ + roofDoorOffset,
                RoofAccessInteriorWorldXZ = centerXZ + roofInteriorOffset,
                RoofAccessDoorOutwardXZ = roofDoorOutward,
                RoofAccessDoorApproachYaw = roofDoorApproachYaw,
                GroundY = groundY,
                YawRad = spec.YawRad,
                FiringPorts = worldFiringPorts,
                PortBlockedByNeighbor = new bool[worldFiringPorts.Length],
                RoofPorts = worldRoofPorts,
                ObservedFloorsStanding = spec.Profile.FloorsTotal
            };
            _byId[spec.Id] = entry;
            for (int prev = 0; prev < count; prev++)
            {
                BuildingVisualEntry other = _entries[prev];
                if (AreBoundsAdjacent(entry.Bounds, other.Bounds))
                {
                    LinkAdjacent(entry, other.Id);
                    LinkAdjacent(other, entry.Id);
                    MarkPortsBlockedByNeighbor(entry, other);
                    MarkPortsBlockedByNeighbor(other, entry);
                }
            }
            _entries[count++] = entry;
        }
        _entryCount = count;

        // Hover entrance highlight ring (shown when hovering a garrisonable building with infantry selected)
        _entranceHoverRing = new MeshInstance3D
        {
            Name = "GarrisonEntranceHoverRing",
            Mesh = CreateEntranceRingMesh(),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        _entranceHoverRing.MaterialOverride = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.32f, 0.96f, 0.78f, 0.85f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            NoDepthTest = true,
            RenderPriority = 9
        };
        _root.AddChild(_entranceHoverRing);

        if (badgeOverlayParent is not null)
        {
            AttachBadgeOverlay(badgeOverlayParent);
        }
    }

    public void AttachBadgeOverlay(Control badgeOverlayParent)
    {
        ArgumentNullException.ThrowIfNull(badgeOverlayParent);
        if (_disposed || _badgeContainer is not null) return;

        _badgeContainer = new Control
        {
            Name = "GarrisonBadgeLayer",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _badgeContainer.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        badgeOverlayParent.AddChild(_badgeContainer);

        _badgePool = new BadgeSlot[MaxBadges];
        for (int i = 0; i < MaxBadges; i++)
        {
            StyleBoxFlat style = new()
            {
                BgColor = BadgeOwnBg,
                BorderColor = BadgeOwnBorder,
                BorderWidthLeft = 2,
                BorderWidthRight = 2,
                BorderWidthTop = 2,
                BorderWidthBottom = 2,
                CornerRadiusTopLeft = 4,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = 4,
                CornerRadiusBottomRight = 4,
                ContentMarginLeft = 7,
                ContentMarginRight = 7,
                ContentMarginTop = 3,
                ContentMarginBottom = 3
            };
            Button btn = new()
            {
                Visible = false,
                FocusMode = Control.FocusModeEnum.None,
                MouseFilter = Control.MouseFilterEnum.Stop,
                CustomMinimumSize = new Vector2(56, 22)
            };
            btn.AddThemeStyleboxOverride("normal", style);
            btn.AddThemeStyleboxOverride("hover", style);
            btn.AddThemeStyleboxOverride("pressed", style);
            btn.AddThemeFontSizeOverride("font_size", 12);
            btn.AddThemeColorOverride("font_color", new Color(0.95f, 0.99f, 0.97f));
            BadgeSlot slot = new() { Button = btn, Style = style };
            btn.Pressed += () =>
            {
                if (slot.AssignedStructureId != default)
                {
                    _onBadgeClicked?.Invoke(slot.AssignedStructureId);
                }
            };
            _badgeContainer.AddChild(btn);
            _badgePool[i] = slot;
        }
    }

    public bool IsGarrisonable(StructureId structureId) => _byId.ContainsKey(structureId);

    public bool AreSectionsAdjacent(StructureId a, StructureId b)
    {
        if (a == b || !_byId.TryGetValue(a, out BuildingVisualEntry? entry))
            return false;
        for (int i = 0; i < entry.AdjacentCount; i++)
        {
            if (entry.AdjacentStructures[i] == b)
                return true;
        }
        return false;
    }

    private static bool AreBoundsAdjacent(OpaqueStructure a, OpaqueStructure b)
    {
        float gapX = MathF.Max(0f, MathF.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
        float gapZ = MathF.Max(0f, MathF.Max(a.MinZ - b.MaxZ, b.MinZ - a.MaxZ));
        float overlapX = MathF.Min(a.MaxX, b.MaxX) - MathF.Max(a.MinX, b.MinX);
        float overlapZ = MathF.Min(a.MaxZ, b.MaxZ) - MathF.Max(a.MinZ, b.MinZ);
        return (gapX <= GarrisonSystem.AdjacencyMaxGapMeters && overlapZ >= GarrisonSystem.AdjacencyMinOverlapMeters) ||
            (gapZ <= GarrisonSystem.AdjacencyMaxGapMeters && overlapX >= GarrisonSystem.AdjacencyMinOverlapMeters);
    }

    private static void LinkAdjacent(BuildingVisualEntry entry, StructureId neighborId)
    {
        for (int i = 0; i < entry.AdjacentCount; i++)
        {
            if (entry.AdjacentStructures[i] == neighborId)
                return;
        }
        if (entry.AdjacentCount < entry.AdjacentStructures.Length)
        {
            entry.AdjacentStructures[entry.AdjacentCount++] = neighborId;
        }
    }

    public bool TryGetBuildingInfo(StructureId structureId, out NumericsVector2 entranceWorldPos, out int capacity, out byte floorsTotal)
    {
        if (_byId.TryGetValue(structureId, out BuildingVisualEntry? entry))
        {
            entranceWorldPos = entry.EntranceWorldPos;
            capacity = entry.GarrisonProfile.Capacity;
            floorsTotal = entry.DestructionProfile.FloorsTotal;
            return true;
        }
        entranceWorldPos = default;
        capacity = 0;
        floorsTotal = 0;
        return false;
    }

    public bool TryGetRoofFastRopeInfo(
        StructureId structureId,
        out NumericsVector2 centerXZ,
        out float roofHeightAboveGround,
        out byte floorsTotal,
        out int capacity)
    {
        if (_byId.TryGetValue(structureId, out BuildingVisualEntry? entry))
        {
            centerXZ = entry.CenterXZ;
            roofHeightAboveGround = MathF.Max(0f, entry.Bounds.MaxY - entry.Bounds.MinY);
            floorsTotal = entry.DestructionProfile.FloorsTotal;
            capacity = entry.GarrisonProfile.Capacity;
            return true;
        }
        centerXZ = default;
        roofHeightAboveGround = 0f;
        floorsTotal = 0;
        capacity = 0;
        return false;
    }

    public bool TryGetRoofAccessDoorWorldPos(
        StructureId structureId,
        int stackIndex,
        out Vector3 doorPos,
        out float approachYaw)
    {
        if (_byId.TryGetValue(structureId, out BuildingVisualEntry? entry))
        {
            // Compact stack centered on the dark open doorway, nudged slightly right of the swung left door leaf
            float lateral = ((stackIndex % 3) - 1) * 0.30f + 0.08f;
            float depth = (stackIndex / 3) * 0.62f;
            float nx = entry.RoofAccessDoorOutwardXZ.X;
            float nz = entry.RoofAccessDoorOutwardXZ.Y;
            float tx = -nz;
            float tz = nx;
            doorPos = new Vector3(
                entry.RoofAccessDoorWorldXZ.X + tx * lateral + nx * depth,
                entry.Bounds.MaxY + 0.06f,
                entry.RoofAccessDoorWorldXZ.Y + tz * lateral + nz * depth);
            approachYaw = entry.RoofAccessDoorApproachYaw;
            return true;
        }
        doorPos = default;
        approachYaw = 0f;
        return false;
    }

    public bool TryGetBadgeAtScreenPoint(Vector2 screenPoint, out StructureId structureId)
    {
        for (int i = 0; i < VisibleBadgeCount && i < _badgePool.Length; i++)
        {
            BadgeSlot slot = _badgePool[i];
            if (slot.Button.Visible && slot.Button.GetGlobalRect().HasPoint(screenPoint))
            {
                structureId = slot.AssignedStructureId;
                return true;
            }
        }
        structureId = default;
        return false;
    }

    internal string GetBadgeTextForTesting(int index) =>
        (uint)index < (uint)_badgePool.Length ? _badgePool[index].Button.Text : string.Empty;

    internal int GetUnblockedFiringPortCount(StructureId structureId)
    {
        if (!_byId.TryGetValue(structureId, out BuildingVisualEntry? entry))
        {
            return 0;
        }
        int openCount = 0;
        for (int i = 0; i < entry.FiringPorts.Length; i++)
        {
            if (i >= entry.PortBlockedByNeighbor.Length || !entry.PortBlockedByNeighbor[i])
            {
                openCount++;
            }
        }
        return openCount;
    }

    public void Update(
        ClientReplica replica,
        HashSet<EntityId>? selectedUnits,
        StructureId hoveredStructure,
        bool showEntranceHint,
        Camera3D? camera,
        float deltaSeconds = 0.016f,
        UnitViewSet? unitViews = null,
        ContactViewSet? contactViews = null,
        CombatEffects? combatEffects = null,
        BuildingDestructionView? destructionView = null)
    {
        if (_disposed) return;

        _frameCounter++;
        float dt = Math.Clamp(deltaSeconds, 0f, 0.25f);
        _cqbPulseTime += dt;
        float cqbPulse = 0.5f + 0.5f * MathF.Sin(_cqbPulseTime * 7.5f);

        // 1. Reset per-building frame counters (0 allocations)
        for (int i = 0; i < _entryCount; i++)
        {
            BuildingVisualEntry e = _entries[i];
            e.OwnInteriorCount = 0;
            e.OwnRoofCount = 0;
            e.OwnSelected = false;
            e.HostileCurrentInteriorCount = 0;
            e.HostileCurrentRoofCount = 0;
            e.HostileLastKnownCount = 0;
            e.HasThreatWatchDir = false;
            e.ThreatWatchDirX = 0f;
            e.ThreatWatchDirZ = 0f;
            e.ObservedFloorsStanding = replica.TryGetStructure(e.Id, out StructureObservation obs)
                ? obs.FloorsStanding
                : e.DestructionProfile.FloorsTotal;
        }

        // 2. Tally own garrisoned units from ClientReplica.OwnUnits
        ReadOnlySpan<OwnUnitObservation> ownUnits = replica.OwnUnits;
        for (int i = 0; i < ownUnits.Length; i++)
        {
            ref readonly OwnUnitObservation u = ref ownUnits[i];
            if (u.GarrisonStructureId == default || u.GarrisonSlotKind == GarrisonSlotKind.None)
                continue;
            if (!_byId.TryGetValue(u.GarrisonStructureId, out BuildingVisualEntry? entry))
                continue;

            bool hasAim = u.AttackStatus != AttackExecutionStatus.None;
            if (u.GarrisonSlotKind == GarrisonSlotKind.Roof)
            {
                int slotIdx = entry.OwnRoofCount;
                if (slotIdx < MaxScratchUnitsPerBuilding)
                {
                    entry.OwnRoofIds[slotIdx] = u.Id;
                    entry.OwnRoofAimYaws[slotIdx] = u.TurretYaw;
                    entry.OwnRoofHasAim[slotIdx] = hasAim;
                }
                entry.OwnRoofCount++;
            }
            else
            {
                int slotIdx = entry.OwnInteriorCount;
                if (slotIdx < MaxScratchUnitsPerBuilding)
                {
                    entry.OwnInteriorIds[slotIdx] = u.Id;
                    entry.OwnInteriorAimYaws[slotIdx] = u.TurretYaw;
                    entry.OwnInteriorHasAim[slotIdx] = hasAim;
                }
                entry.OwnInteriorCount++;
            }

            if (selectedUnits is not null && selectedUnits.Contains(u.Id))
                entry.OwnSelected = true;
        }

        // 3. Tally spotted hostile garrison contacts strictly from ClientReplica.Contacts (FoW safe)
        ReadOnlySpan<ContactObservation> contacts = replica.Contacts;
        for (int i = 0; i < contacts.Length; i++)
        {
            ref readonly ContactObservation c = ref contacts[i];
            if (c.GarrisonStructureId == default || c.GarrisonSlotKind == GarrisonSlotKind.None)
                continue;
            if (!_byId.TryGetValue(c.GarrisonStructureId, out BuildingVisualEntry? entry))
                continue;

            if (c.State == ContactState.Current)
            {
                if (c.GarrisonSlotKind == GarrisonSlotKind.Roof)
                {
                    int slotIdx = entry.HostileCurrentRoofCount;
                    if (slotIdx < MaxScratchUnitsPerBuilding)
                    {
                        entry.HostileRoofContactIndices[slotIdx] = i;
                        entry.HostileRoofAimYaws[slotIdx] = c.TurretYaw;
                        entry.HostileRoofHasAim[slotIdx] = true;
                    }
                    entry.HostileCurrentRoofCount++;
                }
                else
                {
                    int slotIdx = entry.HostileCurrentInteriorCount;
                    if (slotIdx < MaxScratchUnitsPerBuilding)
                    {
                        entry.HostileInteriorContactIndices[slotIdx] = i;
                        entry.HostileInteriorAimYaws[slotIdx] = c.TurretYaw;
                        entry.HostileInteriorHasAim[slotIdx] = true;
                    }
                    entry.HostileCurrentInteriorCount++;
                }
            }
            else if (c.State == ContactState.LastKnown)
            {
                entry.HostileLastKnownCount++;
            }
        }

        // 3b. Compute nearest spotted external enemy threat direction for occupied friendly buildings
        // so garrisoned infantry watch windows facing spotted tanks/infantry even before opening fire.
        float watchRangeSq = ThreatWatchRangeMeters * ThreatWatchRangeMeters;
        for (int i = 0; i < _entryCount; i++)
        {
            BuildingVisualEntry e = _entries[i];
            if (e.OwnInteriorCount == 0 && e.OwnRoofCount == 0) continue;

            float bestDistSq = watchRangeSq;
            float dirX = 0f;
            float dirZ = 0f;
            bool foundThreat = false;
            for (int c = 0; c < contacts.Length; c++)
            {
                ref readonly ContactObservation obs = ref contacts[c];
                if (obs.State != ContactState.Current) continue;
                if (obs.GarrisonStructureId == e.Id) continue;

                float dx = obs.Position.X - e.CenterXZ.X;
                float dz = obs.Position.Y - e.CenterXZ.Y;
                float dSq = dx * dx + dz * dz;
                if (dSq > 1e-2f && dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    float invLen = 1f / MathF.Sqrt(dSq);
                    dirX = dx * invLen;
                    dirZ = dz * invLen;
                    foundThreat = true;
                }
            }
            if (foundThreat)
            {
                e.HasThreatWatchDir = true;
                e.ThreatWatchDirX = dirX;
                e.ThreatWatchDirZ = dirZ;
            }
        }

        // 4. Position real animated UnitViews & ContactViews and project tactical badges
        int figCount = 0;
        int xrayCount = 0;
        int badgeCount = 0;
        int contestedCount = 0;

        for (int i = 0; i < _entryCount; i++)
        {
            BuildingVisualEntry e = _entries[i];
            int ownTotal = e.OwnInteriorCount + e.OwnRoofCount;
            int hostileCurrentTotal = e.HostileCurrentInteriorCount + e.HostileCurrentRoofCount;
            if (ownTotal == 0 && hostileCurrentTotal == 0 && e.HostileLastKnownCount == 0)
                continue;

            bool isContested = ownTotal > 0 && hostileCurrentTotal > 0;
            if (isContested) contestedCount++;

            bool isHovered = hoveredStructure == e.Id;
            bool isSelected = e.OwnSelected;
            GarrisonXRayMode ownXRayMode = isContested
                ? GarrisonXRayMode.Cqb
                : ((isSelected || isHovered) ? GarrisonXRayMode.Selected : GarrisonXRayMode.Idle);

            // Clear per-building (floor, window) mask once, then pre-reserve all valid sticky slots so
            // existing soldiers never jump floors or windows when teammates/enemies enter or die.
            for (int m = 0; m < _portUsedMask.Length; m++) _portUsedMask[m] = false;
            if (e.ObservedFloorsStanding > 0 && e.FiringPorts.Length > 0)
            {
                ReserveStickyInteriorSlots(e, contacts, isContested);
            }

            bool hasCamDir = false;
            float camDirX = 0f;
            float camDirZ = 0f;
            if (camera is not null)
            {
                Vector3 camPos = camera.GlobalPosition;
                float cdx = camPos.X - e.CenterXZ.X;
                float cdz = camPos.Z - e.CenterXZ.Y;
                float cLen = MathF.Sqrt(cdx * cdx + cdz * cdz);
                if (cLen > 1e-3f)
                {
                    camDirX = cdx / cLen;
                    camDirZ = cdz / cLen;
                    hasCamDir = true;
                }
            }

            // Own interior / rubble real soldier models + wall-occluded X-Ray silhouette
            if (e.OwnInteriorCount > 0)
            {
                ApplyOwnInteriorPoses(
                    e,
                    selectedUnits,
                    isContested,
                    ownXRayMode,
                    dt,
                    hasCamDir,
                    camDirX,
                    camDirZ,
                    unitViews,
                    destructionView,
                    ref figCount,
                    ref xrayCount);
            }

            // Own rooftop real soldier models (exposed on open rooftop: never apply X-Ray tint)
            if (e.OwnRoofCount > 0)
            {
                ApplyOwnRoofPoses(
                    e,
                    selectedUnits,
                    isContested,
                    dt,
                    unitViews,
                    ref figCount);
            }

            // Cinematic indoor CQB window flashes, plaster dust, and muffled grenade bursts
            if (isContested && combatEffects is not null && e.ObservedFloorsStanding > 0 && e.FiringPorts.Length > 0)
            {
                e.CqbVfxTimer -= dt;
                if (e.CqbVfxTimer <= 0f)
                {
                    e.CqbVfxStep++;
                    e.CqbVfxTimer = 0.14f + ((e.CqbVfxStep * 37) % 9) * 0.01f;
                    int portIdx = PickUnblockedCqbPort(e, e.CqbVfxStep * 5 + (e.Id.Value & 7), hasCamDir, camDirX, camDirZ);
                    WorldFiringPort wp = e.FiringPorts[portIdx];
                    int maxSpan = Math.Min(3, (int)e.ObservedFloorsStanding);
                    int floorOffset = 1 + (e.CqbVfxStep % maxSpan);
                    float floorY = ComputeVisualFloorBaseY(e, floorOffset);
                    Vector3 winPos = new(wp.WorldX + wp.NormalX * 0.60f, floorY + wp.LocalY, wp.WorldZ + wp.NormalZ * 0.60f);
                    Vector3 outNorm = new(wp.NormalX, 0.12f, wp.NormalZ);
                    bool isGrenade = (e.CqbVfxStep % 4) == 0;
                    bool isSovietBurst = (e.CqbVfxStep & 1) == 0;
                    combatEffects.EmitCqbWindowBurst(winPos, outNorm, isGrenade, isSovietBurst);
                    if (destructionView is not null && (isGrenade || (e.CqbVfxStep % 3) == 0))
                    {
                        destructionView.RecordCqbWindowBurst(e.Id, winPos, outNorm, isGrenade);
                    }

                    // Return-fire burst from an adjacent visible window on alternating steps for unmistakable two-way CQB
                    if (!isGrenade && e.FiringPorts.Length > 2 && (e.CqbVfxStep & 1) == 1)
                    {
                        int replyIdx = PickUnblockedCqbPort(e, portIdx + 1, hasCamDir, camDirX, camDirZ);
                        WorldFiringPort rp = e.FiringPorts[replyIdx];
                        Vector3 replyPos = new(rp.WorldX + rp.NormalX * 0.60f, floorY + rp.LocalY, rp.WorldZ + rp.NormalZ * 0.60f);
                        Vector3 replyNorm = new(rp.NormalX, 0.12f, rp.NormalZ);
                        combatEffects.EmitCqbWindowBurst(replyPos, replyNorm, isGrenadeFlash: false, isSovietBurst: !isSovietBurst);
                    }
                }
            }
            else if (!isContested)
            {
                e.CqbVfxTimer = 0f;
            }

            // Spotted hostile CURRENT interior real soldier models (red wall-occluded X-Ray ONLY during active CQB)
            if (e.HostileCurrentInteriorCount > 0)
            {
                ApplyHostileInteriorPoses(
                    e,
                    contacts,
                    isContested,
                    dt,
                    hasCamDir,
                    camDirX,
                    camDirZ,
                    contactViews,
                    destructionView,
                    ref figCount);
            }

            // Spotted hostile CURRENT rooftop real soldier models (NEVER X-Ray)
            if (e.HostileCurrentRoofCount > 0)
            {
                ApplyHostileRoofPoses(
                    e,
                    contacts,
                    dt,
                    contactViews,
                    ref figCount);
            }

            // Project clickable tactical badge if overlay & camera available
            if (badgeCount < _badgePool.Length && camera is not null)
            {
                float currentMaxY = StructureDestructionMath.ComputeCurrentHeight(
                    e.Bounds.MinY,
                    e.Bounds.MaxY,
                    in e.DestructionProfile,
                    e.ObservedFloorsStanding);
                Vector3 anchor3D = new(e.CenterXZ.X, currentMaxY + 2.4f, e.CenterXZ.Y);
                if (!camera.IsPositionBehind(anchor3D))
                {
                    Vector2 screenPos = camera.UnprojectPosition(anchor3D);
                    BadgeSlot slot = _badgePool[badgeCount++];
                    UpdateBadgeSlot(
                        slot,
                        e,
                        ownTotal,
                        e.OwnRoofCount,
                        hostileCurrentTotal,
                        e.HostileCurrentRoofCount,
                        e.HostileLastKnownCount,
                        isSelected,
                        isHovered,
                        cqbPulse,
                        screenPos);
                }
            }
        }

        // Prune stale tracked own figures and hostile window slots that exited buildings or died
        for (int t = 0; t < MaxTrackedOwnFigures; t++)
        {
            if (_trackedOwnFigures[t].Active && _trackedOwnFigures[t].LastSeenFrame != _frameCounter)
            {
                _trackedOwnFigures[t].Active = false;
                _trackedOwnFigures[t].HasPose = false;
                _trackedOwnFigures[t].UnitId = default;
                _trackedOwnFigures[t].AssignedStructure = default;
                _trackedOwnFigures[t].AssignedFloorOffset = 0;
                _trackedOwnFigures[t].AssignedPortIdx = -1;
            }
            if (_trackedHostileSlots[t].Active && _trackedHostileSlots[t].LastSeenFrame != _frameCounter)
            {
                _trackedHostileSlots[t].Active = false;
                _trackedHostileSlots[t].ContactId = default;
                _trackedHostileSlots[t].AssignedStructure = default;
                _trackedHostileSlots[t].AssignedFloorOffset = 0;
                _trackedHostileSlots[t].AssignedPortIdx = -1;
            }
        }

        // Hide unused pooled badges
        for (int b = badgeCount; b < _badgePool.Length; b++)
        {
            if (_badgePool[b].Button.Visible)
            {
                _badgePool[b].Button.Visible = false;
                _badgePool[b].AssignedStructureId = default;
            }
        }

        ActiveFigureCount = figCount;
        ActiveXRayCount = xrayCount;
        VisibleBadgeCount = badgeCount;
        ContestedBuildingCount = contestedCount;

        // 5. Entrance hover indicator when infantry is selected and hovering a garrisonable building
        if (showEntranceHint && hoveredStructure != default && _byId.TryGetValue(hoveredStructure, out BuildingVisualEntry? hoveredEntry))
        {
            _entranceHoverRing.GlobalPosition = new Vector3(
                hoveredEntry.EntranceWorldPos.X,
                hoveredEntry.GroundY + 0.12f,
                hoveredEntry.EntranceWorldPos.Y);
            _entranceHoverRing.Rotation = new Vector3(0f, hoveredEntry.YawRad, 0f);
            _entranceHoverRing.Visible = true;
        }
        else if (_entranceHoverRing.Visible)
        {
            _entranceHoverRing.Visible = false;
        }
    }

    private void ApplyOwnInteriorPoses(
        BuildingVisualEntry e,
        HashSet<EntityId>? selectedUnits,
        bool isContested,
        GarrisonXRayMode xrayMode,
        float dt,
        bool hasCamDir,
        float camDirX,
        float camDirZ,
        UnitViewSet? unitViews,
        BuildingDestructionView? destructionView,
        ref int figCount,
        ref int xrayCount)
    {
        int count = Math.Min(e.OwnInteriorCount, MaxScratchUnitsPerBuilding);
        if (e.ObservedFloorsStanding == 0)
        {
            float rubbleY = e.Bounds.MinY + e.DestructionProfile.RubbleHeight;
            for (int k = 0; k < count; k++)
            {
                EntityId unitId = e.OwnInteriorIds[k];
                float angle = (MathF.Tau * k) / Math.Max(1, count) + e.YawRad;
                float rx = e.CenterXZ.X + MathF.Cos(angle) * 2.6f;
                float rz = e.CenterXZ.Y + MathF.Sin(angle) * 2.6f;
                Vector3 targetPos = new(rx, rubbleY, rz);
                float targetYaw = e.OwnInteriorHasAim[k]
                    ? e.OwnInteriorAimYaws[k]
                    : MathF.Atan2(-MathF.Cos(angle), -MathF.Sin(angle));

                ClearStickyOwnSlot(unitId);
                ResolveSmoothedOwnPose(unitId, targetPos, targetYaw, dt, out Vector3 posePos, out float poseYaw, out bool isRunning);
                bool unitSelected = selectedUnits is not null && selectedUnits.Contains(unitId);
                if (unitViews is not null && unitViews.Views.TryGetValue(unitId, out UnitView? view))
                {
                    view.ApplyGarrisonPresentation(posePos, poseYaw, isRunning, e.OwnInteriorHasAim[k] || e.HasThreatWatchDir, isRoof: false, unitSelected, xrayMode);
                }
                figCount++;
                xrayCount++;
            }
            return;
        }

        int portCount = e.FiringPorts.Length;
        if (portCount == 0) return;

        int floorSpan = Math.Min(3, (int)e.ObservedFloorsStanding);
        int maskLimit = Math.Min(portCount, MaxMaskedPortsPerFloor);

        for (int k = 0; k < count; k++)
        {
            EntityId unitId = e.OwnInteriorIds[k];
            bool hasExteriorAim = !isContested && e.OwnInteriorHasAim[k];
            float exteriorAimYaw = e.OwnInteriorAimYaws[k];

            int floorOffset;
            int chosenIdx;
            if (TryGetValidStickyOwnSlot(e, unitId, floorSpan, hasExteriorAim, exteriorAimYaw, out floorOffset, out chosenIdx))
            {
                // Keep soldier anchored in their assigned room/window with zero floor-hopping
            }
            else
            {
                int stableSeed = (int)((uint)unitId.Value * 2654435761u >> 16);
                SelectStickyWindowAndFloor(
                    e,
                    stableSeed,
                    floorSpan,
                    maskLimit,
                    hasExteriorAim,
                    exteriorAimYaw,
                    useThreatWatchFallback: !isContested,
                    hasCamDir,
                    camDirX,
                    camDirZ,
                    out floorOffset,
                    out chosenIdx);
                SaveStickyOwnSlot(unitId, e.Id, (byte)floorOffset, (sbyte)chosenIdx);
            }

            WorldFiringPort wp = e.FiringPorts[chosenIdx];
            float floorY = ComputeVisualFloorBaseY(e, floorOffset);
            Vector3 targetPos = new(wp.WorldX, floorY + 0.08f, wp.WorldZ);
            float targetYaw = e.OwnInteriorHasAim[k] ? e.OwnInteriorAimYaws[k] : wp.YawRad;
            if (destructionView is not null)
            {
                Vector3 winWorldPos = new(wp.WorldX + wp.NormalX * 0.60f, floorY + wp.LocalY, wp.WorldZ + wp.NormalZ * 0.60f);
                destructionView.RecordOccupiedWindow(e.Id, winWorldPos);
            }

            ResolveSmoothedOwnInteriorPose(
                e,
                unitId,
                targetPos,
                targetYaw,
                dt,
                out Vector3 posePos,
                out float poseYaw,
                out bool isRunning,
                out bool stillApproachingRoofDoor);
            bool unitSelected = selectedUnits is not null && selectedUnits.Contains(unitId);
            if (isContested && !isRunning && !stillApproachingRoofDoor)
            {
                ComputeCqbWindowPeekOffset(unitId.Value, _cqbPulseTime, wp, out Vector3 peekOffset, out float peekYawDelta);
                posePos += peekOffset;
                poseYaw += peekYawDelta;
            }
            if (unitViews is not null && unitViews.Views.TryGetValue(unitId, out UnitView? view))
            {
                view.ApplyGarrisonPresentation(
                    posePos,
                    poseYaw,
                    isRunning,
                    isAiming: !stillApproachingRoofDoor && (e.OwnInteriorHasAim[k] || e.HasThreatWatchDir || isContested),
                    isRoof: stillApproachingRoofDoor,
                    unitSelected,
                    stillApproachingRoofDoor ? GarrisonXRayMode.None : xrayMode);
            }
            figCount++;
            if (!stillApproachingRoofDoor) xrayCount++;
        }
    }

    private void ApplyOwnRoofPoses(
        BuildingVisualEntry e,
        HashSet<EntityId>? selectedUnits,
        bool isContested,
        float dt,
        UnitViewSet? unitViews,
        ref int figCount)
    {
        int portCount = e.RoofPorts.Length;
        if (portCount == 0) return;

        int count = Math.Min(e.OwnRoofCount, MaxScratchUnitsPerBuilding);
        for (int k = 0; k < count; k++)
        {
            EntityId unitId = e.OwnRoofIds[k];
            Vector3 targetPos;
            float targetYaw;
            if (isContested && TryGetRoofAccessDoorWorldPos(e.Id, k, out Vector3 doorSpot, out float doorYaw))
            {
                // During rooftop CQB breach, stage troopers directly outside and facing the dark open stairwell doorway
                targetPos = doorSpot;
                targetYaw = doorYaw;
            }
            else
            {
                WorldRoofPort rp = e.RoofPorts[k % portCount];
                float lateralJitter = k >= portCount ? 1.15f : 0f;
                float rx = rp.WorldX + MathF.Cos(rp.YawRad) * lateralJitter;
                float rz = rp.WorldZ - MathF.Sin(rp.YawRad) * lateralJitter;
                targetPos = new Vector3(rx, rp.WorldY, rz);
                targetYaw = e.OwnRoofHasAim[k]
                    ? e.OwnRoofAimYaws[k]
                    : (e.HasThreatWatchDir ? MathF.Atan2(-e.ThreatWatchDirX, -e.ThreatWatchDirZ) : rp.YawRad);
            }

            ClearStickyOwnSlot(unitId);
            ResolveSmoothedOwnPose(unitId, targetPos, targetYaw, dt, out Vector3 posePos, out float poseYaw, out bool isRunning);
            bool unitSelected = selectedUnits is not null && selectedUnits.Contains(unitId);
            if (unitViews is not null && unitViews.Views.TryGetValue(unitId, out UnitView? view))
            {
                view.ApplyGarrisonPresentation(
                    posePos,
                    poseYaw,
                    isRunning,
                    isAiming: e.OwnRoofHasAim[k] || e.HasThreatWatchDir || isContested,
                    isRoof: true,
                    unitSelected,
                    GarrisonXRayMode.None);
            }
            figCount++;
        }
    }

    private void ApplyHostileInteriorPoses(
        BuildingVisualEntry e,
        ReadOnlySpan<ContactObservation> contacts,
        bool isContested,
        float dt,
        bool hasCamDir,
        float camDirX,
        float camDirZ,
        ContactViewSet? contactViews,
        BuildingDestructionView? destructionView,
        ref int figCount)
    {
        int count = Math.Min(e.HostileCurrentInteriorCount, MaxScratchUnitsPerBuilding);
        if (e.ObservedFloorsStanding == 0)
        {
            float rubbleY = e.Bounds.MinY + e.DestructionProfile.RubbleHeight;
            for (int k = 0; k < count; k++)
            {
                int contactIdx = e.HostileInteriorContactIndices[k];
                ref readonly ContactObservation c = ref contacts[contactIdx];
                float angle = (MathF.Tau * k) / Math.Max(1, count) + e.YawRad + MathF.PI * 0.5f;
                Vector3 pos = new(e.CenterXZ.X + MathF.Cos(angle) * 2.6f, rubbleY, e.CenterXZ.Y + MathF.Sin(angle) * 2.6f);
                float yaw = e.HostileInteriorHasAim[k] ? e.HostileInteriorAimYaws[k] : MathF.Atan2(-MathF.Cos(angle), -MathF.Sin(angle));
                if (contactViews is not null && contactViews.Views.TryGetValue(c.Id, out ContactView? view))
                {
                    view.ApplyGarrisonPresentation(c, pos, yaw, isAiming: true, isSelected: false, dt, isCqbContested: isContested);
                }
                figCount++;
            }
            return;
        }

        int portCount = e.FiringPorts.Length;
        if (portCount == 0) return;

        int floorSpan = Math.Min(3, (int)e.ObservedFloorsStanding);
        int maskLimit = Math.Min(portCount, MaxMaskedPortsPerFloor);

        for (int k = 0; k < count; k++)
        {
            int contactIdx = e.HostileInteriorContactIndices[k];
            ref readonly ContactObservation c = ref contacts[contactIdx];
            bool hasExteriorAim = !isContested && e.HostileInteriorHasAim[k];
            float exteriorAimYaw = e.HostileInteriorAimYaws[k];

            int floorOffset;
            int chosenIdx;
            if (TryGetValidStickyHostileSlot(e, c.Id, floorSpan, hasExteriorAim, exteriorAimYaw, out floorOffset, out chosenIdx))
            {
                // Keep spotted defender anchored in their assigned window without floor teleporting
            }
            else
            {
                int stableSeed = (int)((uint)c.Id.Value * 2246822519u >> 16) + 1;
                SelectStickyWindowAndFloor(
                    e,
                    stableSeed,
                    floorSpan,
                    maskLimit,
                    hasExteriorAim,
                    exteriorAimYaw,
                    useThreatWatchFallback: false,
                    hasCamDir,
                    camDirX,
                    camDirZ,
                    out floorOffset,
                    out chosenIdx);
                SaveStickyHostileSlot(c.Id, e.Id, (byte)floorOffset, (sbyte)chosenIdx);
            }

            WorldFiringPort wp = e.FiringPorts[chosenIdx];
            float floorY = ComputeVisualFloorBaseY(e, floorOffset);
            Vector3 pos = new(wp.WorldX, floorY + 0.08f, wp.WorldZ);
            float yaw = wp.YawRad;
            if (destructionView is not null)
            {
                Vector3 winWorldPos = new(wp.WorldX + wp.NormalX * 0.60f, floorY + wp.LocalY, wp.WorldZ + wp.NormalZ * 0.60f);
                destructionView.RecordOccupiedWindow(e.Id, winWorldPos);
            }
            if (isContested)
            {
                ComputeCqbWindowPeekOffset(c.Id.Value, _cqbPulseTime, wp, out Vector3 peekOffset, out float peekYawDelta);
                pos += peekOffset;
                yaw += peekYawDelta;
            }
            if (contactViews is not null && contactViews.Views.TryGetValue(c.Id, out ContactView? view))
            {
                view.ApplyGarrisonPresentation(c, pos, yaw, isAiming: true, isSelected: false, dt, isCqbContested: isContested);
            }
            figCount++;
        }
    }

    private void ApplyHostileRoofPoses(
        BuildingVisualEntry e,
        ReadOnlySpan<ContactObservation> contacts,
        float dt,
        ContactViewSet? contactViews,
        ref int figCount)
    {
        int portCount = e.RoofPorts.Length;
        if (portCount == 0) return;

        int count = Math.Min(e.HostileCurrentRoofCount, MaxScratchUnitsPerBuilding);
        for (int k = 0; k < count; k++)
        {
            int contactIdx = e.HostileRoofContactIndices[k];
            ref readonly ContactObservation c = ref contacts[contactIdx];
            WorldRoofPort rp = e.RoofPorts[k % portCount];
            float lateralJitter = k >= portCount ? 1.15f : 0f;
            float rx = rp.WorldX + MathF.Cos(rp.YawRad) * lateralJitter;
            float rz = rp.WorldZ - MathF.Sin(rp.YawRad) * lateralJitter;
            Vector3 pos = new(rx, rp.WorldY, rz);
            float yaw = e.HostileRoofHasAim[k] ? e.HostileRoofAimYaws[k] : rp.YawRad;
            if (contactViews is not null && contactViews.Views.TryGetValue(c.Id, out ContactView? view))
            {
                view.ApplyGarrisonPresentation(c, pos, yaw, isAiming: true, isSelected: false, dt);
            }
            figCount++;
        }
    }

    private static float ComputeVisualFloorBaseY(BuildingVisualEntry e, int floorOffset)
    {
        // 9-story towers map 9 visual 2.75 m stories (24.75 m) onto MaxSupportedFloors (8) logical collapse tiers
        // (3.09375 m each). When intact, snap interior soldiers and CQB flashes to actual 2.75 m visual slabs
        // so figures never straddle precast horizontal joints between floors.
        if (e.DestructionProfile.FloorsTotal == StructureDestructionProfile.MaxSupportedFloors &&
            e.ObservedFloorsStanding == e.DestructionProfile.FloorsTotal &&
            e.DestructionProfile.FloorHeight > 2.95f)
        {
            float visualFloorH = (e.DestructionProfile.FloorsTotal * e.DestructionProfile.FloorHeight) / 9f;
            int visualFloorIndex = Math.Max(0, 9 - floorOffset);
            return e.Bounds.MinY + visualFloorIndex * visualFloorH;
        }

        int floorIndex = Math.Max(0, e.ObservedFloorsStanding - floorOffset);
        return e.Bounds.MinY + floorIndex * e.DestructionProfile.FloorHeight;
    }

    private static void MarkPortsBlockedByNeighbor(BuildingVisualEntry entry, BuildingVisualEntry neighbor)
    {
        float dx = neighbor.CenterXZ.X - entry.CenterXZ.X;
        float dz = neighbor.CenterXZ.Y - entry.CenterXZ.Y;
        float len = MathF.Sqrt(dx * dx + dz * dz);
        if (len < 1e-3f) return;
        float dirX = dx / len;
        float dirZ = dz / len;
        for (int p = 0; p < entry.FiringPorts.Length; p++)
        {
            WorldFiringPort fp = entry.FiringPorts[p];
            if (fp.NormalX * dirX + fp.NormalZ * dirZ > 0.65f)
            {
                entry.PortBlockedByNeighbor[p] = true;
            }
        }
    }

    private static int PickUnblockedCqbPort(
        BuildingVisualEntry e,
        int seedIndex,
        bool hasCamDir,
        float camDirX,
        float camDirZ)
    {
        int portCount = e.FiringPorts.Length;
        int start = ((seedIndex % portCount) + portCount) % portCount;
        // Prefer unblocked windows on the camera-facing facade so CQB flashes read clearly on screen
        if (hasCamDir)
        {
            for (int step = 0; step < portCount; step++)
            {
                int idx = (start + step) % portCount;
                if (e.PortBlockedByNeighbor[idx]) continue;
                WorldFiringPort wp = e.FiringPorts[idx];
                if (wp.NormalX * camDirX + wp.NormalZ * camDirZ > 0.30f) return idx;
            }
        }
        for (int step = 0; step < portCount; step++)
        {
            int idx = (start + step) % portCount;
            if (!e.PortBlockedByNeighbor[idx]) return idx;
        }
        return start;
    }

    private static void ComputeCqbWindowPeekOffset(
        uint entitySeed,
        float pulseTime,
        WorldFiringPort wp,
        out Vector3 offset,
        out float yawDelta)
    {
        // Subtle per-soldier cover peek/crouch cycle strictly within the assigned window (~3.4-4.3s period)
        float period = 3.4f + (entitySeed % 5u) * 0.22f;
        float phase = (pulseTime / period) * MathF.Tau + entitySeed * 1.37f;
        float lean = MathF.Sin(phase) * 0.14f;
        float crouchRaw = MathF.Max(0f, MathF.Sin(phase * 0.85f + 1.1f) - 0.35f) / 0.65f;
        float crouch = crouchRaw * crouchRaw;
        float tx = -wp.NormalZ;
        float tz = wp.NormalX;
        float recess = crouch * 0.12f;
        offset = new Vector3(
            tx * lean - wp.NormalX * recess,
            -crouch * 0.18f,
            tz * lean - wp.NormalZ * recess);
        yawDelta = MathF.Sin(phase * 1.3f + 0.5f) * 0.26f;
    }

    private void ReserveStickyInteriorSlots(
        BuildingVisualEntry e,
        ReadOnlySpan<ContactObservation> contacts,
        bool isContested)
    {
        int floorSpan = Math.Min(3, (int)e.ObservedFloorsStanding);
        int maskLimit = Math.Min(e.FiringPorts.Length, MaxMaskedPortsPerFloor);

        int ownCount = Math.Min(e.OwnInteriorCount, MaxScratchUnitsPerBuilding);
        for (int k = 0; k < ownCount; k++)
        {
            EntityId unitId = e.OwnInteriorIds[k];
            bool hasExteriorAim = !isContested && e.OwnInteriorHasAim[k];
            if (TryGetValidStickyOwnSlot(e, unitId, floorSpan, hasExteriorAim, e.OwnInteriorAimYaws[k], out int floorOffset, out int portIdx) &&
                portIdx < maskLimit)
            {
                int floorSlot = Math.Clamp(floorOffset - 1, 0, MaxMaskedFloorRows - 1);
                _portUsedMask[floorSlot * MaxMaskedPortsPerFloor + portIdx] = true;
            }
        }

        int hostileCount = Math.Min(e.HostileCurrentInteriorCount, MaxScratchUnitsPerBuilding);
        for (int k = 0; k < hostileCount; k++)
        {
            int contactIdx = e.HostileInteriorContactIndices[k];
            ref readonly ContactObservation c = ref contacts[contactIdx];
            bool hasExteriorAim = !isContested && e.HostileInteriorHasAim[k];
            if (TryGetValidStickyHostileSlot(e, c.Id, floorSpan, hasExteriorAim, e.HostileInteriorAimYaws[k], out int floorOffset, out int portIdx) &&
                portIdx < maskLimit)
            {
                int floorSlot = Math.Clamp(floorOffset - 1, 0, MaxMaskedFloorRows - 1);
                _portUsedMask[floorSlot * MaxMaskedPortsPerFloor + portIdx] = true;
            }
        }
    }

    private bool TryGetValidStickyOwnSlot(
        BuildingVisualEntry e,
        EntityId unitId,
        int floorSpan,
        bool hasExteriorAim,
        float exteriorAimYaw,
        out int floorOffset,
        out int portIdx)
    {
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            ref TrackedOwnFigure tr = ref _trackedOwnFigures[i];
            if (!tr.Active || tr.UnitId != unitId) continue;
            if (IsStickySlotValid(e, tr.AssignedStructure, tr.AssignedFloorOffset, tr.AssignedPortIdx, floorSpan, hasExteriorAim, exteriorAimYaw))
            {
                tr.LastSeenFrame = _frameCounter;
                floorOffset = tr.AssignedFloorOffset;
                portIdx = tr.AssignedPortIdx;
                return true;
            }
            break;
        }
        floorOffset = 1;
        portIdx = -1;
        return false;
    }

    private bool TryGetValidStickyHostileSlot(
        BuildingVisualEntry e,
        ContactId contactId,
        int floorSpan,
        bool hasExteriorAim,
        float exteriorAimYaw,
        out int floorOffset,
        out int portIdx)
    {
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            ref TrackedHostileSlot tr = ref _trackedHostileSlots[i];
            if (!tr.Active || tr.ContactId != contactId) continue;
            if (IsStickySlotValid(e, tr.AssignedStructure, tr.AssignedFloorOffset, tr.AssignedPortIdx, floorSpan, hasExteriorAim, exteriorAimYaw))
            {
                tr.LastSeenFrame = _frameCounter;
                floorOffset = tr.AssignedFloorOffset;
                portIdx = tr.AssignedPortIdx;
                return true;
            }
            break;
        }
        floorOffset = 1;
        portIdx = -1;
        return false;
    }

    private static bool IsStickySlotValid(
        BuildingVisualEntry e,
        StructureId assignedStructure,
        byte assignedFloorOffset,
        sbyte assignedPortIdx,
        int floorSpan,
        bool hasExteriorAim,
        float exteriorAimYaw)
    {
        if (assignedStructure != e.Id || assignedFloorOffset < 1 || assignedFloorOffset > floorSpan)
            return false;
        if (assignedPortIdx < 0 || assignedPortIdx >= e.FiringPorts.Length)
            return false;
        if (e.PortBlockedByNeighbor[assignedPortIdx])
            return false;
        if (hasExteriorAim)
        {
            float aimX = -MathF.Sin(exteriorAimYaw);
            float aimZ = -MathF.Cos(exteriorAimYaw);
            WorldFiringPort wp = e.FiringPorts[assignedPortIdx];
            if (wp.NormalX * aimX + wp.NormalZ * aimZ < 0.25f)
                return false;
        }
        return true;
    }

    private void SaveStickyOwnSlot(EntityId unitId, StructureId structId, byte floorOffset, sbyte portIdx)
    {
        int freeIdx = -1;
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            if (_trackedOwnFigures[i].Active && _trackedOwnFigures[i].UnitId == unitId)
            {
                _trackedOwnFigures[i].AssignedStructure = structId;
                _trackedOwnFigures[i].AssignedFloorOffset = floorOffset;
                _trackedOwnFigures[i].AssignedPortIdx = portIdx;
                _trackedOwnFigures[i].LastSeenFrame = _frameCounter;
                return;
            }
            if (freeIdx < 0 && !_trackedOwnFigures[i].Active)
            {
                freeIdx = i;
            }
        }
        if (freeIdx >= 0)
        {
            _trackedOwnFigures[freeIdx] = new TrackedOwnFigure
            {
                UnitId = unitId,
                AssignedStructure = structId,
                AssignedFloorOffset = floorOffset,
                AssignedPortIdx = portIdx,
                LastSeenFrame = _frameCounter,
                HasPose = false,
                Active = true
            };
        }
    }

    private void ClearStickyOwnSlot(EntityId unitId)
    {
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            if (_trackedOwnFigures[i].Active && _trackedOwnFigures[i].UnitId == unitId)
            {
                _trackedOwnFigures[i].AssignedStructure = default;
                _trackedOwnFigures[i].AssignedFloorOffset = 0;
                _trackedOwnFigures[i].AssignedPortIdx = -1;
                return;
            }
        }
    }

    private void SaveStickyHostileSlot(ContactId contactId, StructureId structId, byte floorOffset, sbyte portIdx)
    {
        int freeIdx = -1;
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            if (_trackedHostileSlots[i].Active && _trackedHostileSlots[i].ContactId == contactId)
            {
                _trackedHostileSlots[i].AssignedStructure = structId;
                _trackedHostileSlots[i].AssignedFloorOffset = floorOffset;
                _trackedHostileSlots[i].AssignedPortIdx = portIdx;
                _trackedHostileSlots[i].LastSeenFrame = _frameCounter;
                return;
            }
            if (freeIdx < 0 && !_trackedHostileSlots[i].Active)
            {
                freeIdx = i;
            }
        }
        if (freeIdx >= 0)
        {
            _trackedHostileSlots[freeIdx] = new TrackedHostileSlot
            {
                ContactId = contactId,
                AssignedStructure = structId,
                AssignedFloorOffset = floorOffset,
                AssignedPortIdx = portIdx,
                LastSeenFrame = _frameCounter,
                Active = true
            };
        }
    }

    private void SelectStickyWindowAndFloor(
        BuildingVisualEntry e,
        int stableSeed,
        int floorSpan,
        int maskLimit,
        bool hasAim,
        float aimYaw,
        bool useThreatWatchFallback,
        bool hasCamDir,
        float camDirX,
        float camDirZ,
        out int floorOffset,
        out int chosenPortIdx)
    {
        int portCount = e.FiringPorts.Length;
        int startFloorIdx = ((stableSeed % floorSpan) + floorSpan) % floorSpan;
        int startPortIdx = (((stableSeed / Math.Max(1, floorSpan)) % portCount) + portCount) % portCount;

        bool hasDesiredDir = false;
        float aimX = 0f;
        float aimZ = 0f;
        if (hasAim)
        {
            aimX = -MathF.Sin(aimYaw);
            aimZ = -MathF.Cos(aimYaw);
            hasDesiredDir = true;
        }
        else if (useThreatWatchFallback && e.HasThreatWatchDir)
        {
            aimX = e.ThreatWatchDirX;
            aimZ = e.ThreatWatchDirZ;
            hasDesiredDir = true;
        }

        // Pass 1: Look across all floors for an unblocked, unoccupied port matching desired exterior aim
        if (hasDesiredDir)
        {
            int bestFloor = -1;
            int bestPort = -1;
            float bestDot = float.NegativeInfinity;
            for (int fStep = 0; fStep < floorSpan; fStep++)
            {
                int floorSlot = (startFloorIdx + fStep) % floorSpan;
                int rowOffset = floorSlot * MaxMaskedPortsPerFloor;
                for (int pStep = 0; pStep < portCount; pStep++)
                {
                    int p = (startPortIdx + pStep) % portCount;
                    if (e.PortBlockedByNeighbor[p]) continue;
                    if (p < maskLimit && _portUsedMask[rowOffset + p]) continue;
                    WorldFiringPort cand = e.FiringPorts[p];
                    float dot = cand.NormalX * aimX + cand.NormalZ * aimZ;
                    if (dot > bestDot + 1e-4f)
                    {
                        bestDot = dot;
                        bestFloor = floorSlot;
                        bestPort = p;
                    }
                }
            }
            if (bestPort >= 0)
            {
                if (bestPort < maskLimit) _portUsedMask[bestFloor * MaxMaskedPortsPerFloor + bestPort] = true;
                floorOffset = bestFloor + 1;
                chosenPortIdx = bestPort;
                return;
            }
        }

        // Pass 2: Prefer an unblocked, unoccupied camera-facing window on any floor in floorSpan so
        // silhouettes sit inside visible facade windows instead of projecting over the roof from the far wall.
        if (hasCamDir)
        {
            for (int fStep = 0; fStep < floorSpan; fStep++)
            {
                int floorSlot = (startFloorIdx + fStep) % floorSpan;
                int rowOffset = floorSlot * MaxMaskedPortsPerFloor;
                for (int pStep = 0; pStep < portCount; pStep++)
                {
                    int p = (startPortIdx + pStep) % portCount;
                    if (e.PortBlockedByNeighbor[p]) continue;
                    if (p < maskLimit && _portUsedMask[rowOffset + p]) continue;
                    WorldFiringPort cand = e.FiringPorts[p];
                    if (cand.NormalX * camDirX + cand.NormalZ * camDirZ > 0.30f)
                    {
                        if (p < maskLimit) _portUsedMask[rowOffset + p] = true;
                        floorOffset = floorSlot + 1;
                        chosenPortIdx = p;
                        return;
                    }
                }
            }
        }

        // Pass 3: Any unblocked, unoccupied window across all floors
        for (int fStep = 0; fStep < floorSpan; fStep++)
        {
            int floorSlot = (startFloorIdx + fStep) % floorSpan;
            int rowOffset = floorSlot * MaxMaskedPortsPerFloor;
            for (int pStep = 0; pStep < portCount; pStep++)
            {
                int p = (startPortIdx + pStep) % portCount;
                if (e.PortBlockedByNeighbor[p]) continue;
                if (p < maskLimit && _portUsedMask[rowOffset + p]) continue;
                if (p < maskLimit) _portUsedMask[rowOffset + p] = true;
                floorOffset = floorSlot + 1;
                chosenPortIdx = p;
                return;
            }
        }

        // Fallback if building is packed past capacity
        floorOffset = startFloorIdx + 1;
        chosenPortIdx = startPortIdx;
        if (chosenPortIdx < maskLimit) _portUsedMask[startFloorIdx * MaxMaskedPortsPerFloor + chosenPortIdx] = true;
    }

    /// <summary>
    /// Routes soldiers transitioning from the rooftop into the interior strictly through the
    /// rooftop stairwell penthouse doorway (never clipping straight through the flat roof slab).
    /// While running across the roof into the green steel door, the soldier stays a real
    /// exposed model; once inside the enclosed stairwell shaft they drop cleanly to the floor
    /// below and run to their firing window as a clean full-body X-Ray silhouette.
    /// </summary>
    private void ResolveSmoothedOwnInteriorPose(
        BuildingVisualEntry e,
        EntityId unitId,
        Vector3 targetPos,
        float targetYaw,
        float dt,
        out Vector3 outPos,
        out float outYaw,
        out bool isRunningInside,
        out bool stillApproachingRoofDoor)
    {
        stillApproachingRoofDoor = false;
        int foundIdx = -1;
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            if (_trackedOwnFigures[i].Active && _trackedOwnFigures[i].HasPose && _trackedOwnFigures[i].UnitId == unitId)
            {
                foundIdx = i;
                break;
            }
        }

        if (foundIdx >= 0)
        {
            ref TrackedOwnFigure tr = ref _trackedOwnFigures[foundIdx];
            float roofY = e.Bounds.MaxY;
            if (tr.Position.Y >= roofY - 0.35f && targetPos.Y < roofY - 0.65f)
            {
                float step = InteriorRunSpeedMetersPerSec * MathF.Max(dt, 0f);

                // Stage 1: Move across the open roof deck to the threshold strictly in front of the green door
                // so soldiers never cut through the side or back walls of the stairwell penthouse.
                if (tr.DoorStage == 0)
                {
                    float toThreshX = e.RoofAccessDoorWorldXZ.X - tr.Position.X;
                    float toThreshZ = e.RoofAccessDoorWorldXZ.Y - tr.Position.Z;
                    tr.DoorStage = (toThreshX * toThreshX + toThreshZ * toThreshZ) > 0.60f * 0.60f ? (byte)1 : (byte)2;
                }

                if (tr.DoorStage == 1)
                {
                    float dx = e.RoofAccessDoorWorldXZ.X - tr.Position.X;
                    float dz = e.RoofAccessDoorWorldXZ.Y - tr.Position.Z;
                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                    if (dist > MathF.Max(0.45f, step))
                    {
                        tr.LastSeenFrame = _frameCounter;
                        tr.Position = new Vector3(
                            tr.Position.X + (dx / dist) * step,
                            roofY + 0.04f,
                            tr.Position.Z + (dz / dist) * step);
                        tr.YawRad = MathF.Atan2(-dx, -dz);
                        outPos = tr.Position;
                        outYaw = tr.YawRad;
                        isRunningInside = true;
                        stillApproachingRoofDoor = true;
                        return;
                    }
                    tr.Position = new Vector3(e.RoofAccessDoorWorldXZ.X, roofY + 0.04f, e.RoofAccessDoorWorldXZ.Y);
                    tr.DoorStage = 2;
                }

                // Stage 2: Step straight through the green steel doorway into the enclosed stairwell shaft
                {
                    float dx = e.RoofAccessInteriorWorldXZ.X - tr.Position.X;
                    float dz = e.RoofAccessInteriorWorldXZ.Y - tr.Position.Z;
                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                    if (dist > MathF.Max(0.35f, step))
                    {
                        tr.LastSeenFrame = _frameCounter;
                        tr.Position = new Vector3(
                            tr.Position.X + (dx / dist) * step,
                            roofY + 0.04f,
                            tr.Position.Z + (dz / dist) * step);
                        tr.YawRad = MathF.Atan2(-dx, -dz);
                        outPos = tr.Position;
                        outYaw = tr.YawRad;
                        isRunningInside = true;
                        stillApproachingRoofDoor = true;
                        return;
                    }
                }

                // Entered stairwell shaft -> descend vertically inside the shaft onto the interior floor
                tr.DoorStage = 0;
                tr.Position = new Vector3(e.RoofAccessInteriorWorldXZ.X, targetPos.Y, e.RoofAccessInteriorWorldXZ.Y);
            }
            else if (MathF.Abs(tr.Position.Y - targetPos.Y) > 0.35f)
            {
                tr.DoorStage = 0;
                // Snap interior floor-to-floor stairwell transitions cleanly so silhouettes never float between slabs
                tr.Position = new Vector3(tr.Position.X, targetPos.Y, tr.Position.Z);
            }
        }

        ResolveSmoothedOwnPose(unitId, targetPos, targetYaw, dt, out outPos, out outYaw, out isRunningInside);
    }

    private void ResolveSmoothedOwnPose(
        EntityId unitId,
        Vector3 targetPos,
        float targetYaw,
        float dt,
        out Vector3 outPos,
        out float outYaw,
        out bool isRunningInside)
    {
        int foundIdx = -1;
        int freeIdx = -1;
        for (int i = 0; i < MaxTrackedOwnFigures; i++)
        {
            if (_trackedOwnFigures[i].Active && _trackedOwnFigures[i].UnitId == unitId)
            {
                foundIdx = i;
                break;
            }
            if (freeIdx < 0 && !_trackedOwnFigures[i].Active)
            {
                freeIdx = i;
            }
        }

        if (foundIdx < 0)
        {
            if (freeIdx >= 0)
            {
                _trackedOwnFigures[freeIdx] = new TrackedOwnFigure
                {
                    UnitId = unitId,
                    Position = targetPos,
                    YawRad = targetYaw,
                    LastSeenFrame = _frameCounter,
                    AssignedPortIdx = -1,
                    HasPose = true,
                    Active = true
                };
            }
            outPos = targetPos;
            outYaw = targetYaw;
            isRunningInside = false;
            return;
        }

        ref TrackedOwnFigure tr = ref _trackedOwnFigures[foundIdx];
        tr.LastSeenFrame = _frameCounter;
        if (!tr.HasPose)
        {
            tr.Position = targetPos;
            tr.YawRad = targetYaw;
            tr.HasPose = true;
            outPos = targetPos;
            outYaw = targetYaw;
            isRunningInside = false;
            return;
        }
        Vector3 delta = targetPos - tr.Position;
        float dist = delta.Length();

        if (dist > 32f || dt <= 0f)
        {
            tr.Position = targetPos;
            tr.YawRad = targetYaw;
            outPos = targetPos;
            outYaw = targetYaw;
            isRunningInside = false;
            return;
        }

        float maxStep = InteriorRunSpeedMetersPerSec * dt;
        if (dist <= maxStep || dist <= 0.08f)
        {
            tr.Position = targetPos;
            tr.YawRad = targetYaw;
            outPos = targetPos;
            outYaw = targetYaw;
            isRunningInside = false;
            return;
        }

        Vector3 dir = delta / dist;
        tr.Position += dir * maxStep;
        float runYaw = (delta.X * delta.X + delta.Z * delta.Z) > 0.001f
            ? MathF.Atan2(-delta.X, -delta.Z)
            : targetYaw;
        tr.YawRad = runYaw;

        outPos = tr.Position;
        outYaw = runYaw;
        isRunningInside = dist > 0.35f;
    }

    private static void UpdateBadgeSlot(
        BadgeSlot slot,
        BuildingVisualEntry e,
        int ownTotal,
        int ownRoof,
        int hostileCurrent,
        int hostileRoof,
        int hostileLastKnown,
        bool isSelected,
        bool isHovered,
        float cqbPulse,
        Vector2 screenPos)
    {
        slot.AssignedStructureId = e.Id;
        bool isContested = ownTotal > 0 && hostileCurrent > 0;
        bool stateChanged =
            slot.CachedOwnTotal != ownTotal ||
            slot.CachedOwnRoof != ownRoof ||
            slot.CachedHostileCurrent != hostileCurrent ||
            slot.CachedHostileRoof != hostileRoof ||
            slot.CachedHostileLastKnown != hostileLastKnown ||
            slot.CachedSelected != isSelected ||
            slot.CachedHovered != isHovered;

        if (stateChanged)
        {
            slot.CachedOwnTotal = ownTotal;
            slot.CachedOwnRoof = ownRoof;
            slot.CachedHostileCurrent = hostileCurrent;
            slot.CachedHostileRoof = hostileRoof;
            slot.CachedHostileLastKnown = hostileLastKnown;
            slot.CachedSelected = isSelected;
            slot.CachedHovered = isHovered;

            int cap = e.GarrisonProfile.Capacity;
            if (isContested)
            {
                slot.Style.BgColor = BadgeCqbBg;
                slot.Style.BorderColor = BadgeCqbBorderA.Lerp(BadgeCqbBorderB, cqbPulse);
                slot.Button.Text = $"CQB {ownTotal} v {hostileCurrent}";
            }
            else if (ownTotal > 0)
            {
                slot.Style.BgColor = (isSelected || isHovered) ? BadgeOwnSelectedBg : BadgeOwnBg;
                slot.Style.BorderColor = (isSelected || isHovered) ? BadgeOwnSelectedBorder : BadgeOwnBorder;
                slot.Button.Text = ownRoof > 0
                    ? $"{ownTotal} / {cap} ROOF"
                    : $"{ownTotal} / {cap}";
            }
            else if (hostileCurrent > 0)
            {
                slot.Style.BgColor = BadgeHostileBg;
                slot.Style.BorderColor = BadgeHostileBorder;
                slot.Button.Text = hostileRoof > 0
                    ? $"! {hostileCurrent} / {cap} ROOF"
                    : $"! {hostileCurrent} / {cap}";
            }
            else
            {
                slot.Style.BgColor = BadgeLastKnownBg;
                slot.Style.BorderColor = BadgeLastKnownBorder;
                slot.Button.Text = $"? / {cap}";
            }
        }
        else if (isContested)
        {
            slot.Style.BorderColor = BadgeCqbBorderA.Lerp(BadgeCqbBorderB, cqbPulse);
        }

        Vector2 size = slot.Button.Size;
        if (size.X < 10f) size = slot.Button.CustomMinimumSize;
        slot.Button.Position = new Vector2(screenPos.X - size.X * 0.5f, screenPos.Y - size.Y * 0.5f);
        if (!slot.Button.Visible)
        {
            slot.Button.Visible = true;
        }
    }

    private static ArrayMesh CreateEntranceRingMesh()
    {
        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);

        const int segs = 24;
        const float innerR = 1.05f;
        const float outerR = 1.35f;
        Color ringCol = Colors.White;
        for (int i = 0; i < segs; i++)
        {
            float a0 = (MathF.Tau * i) / segs;
            float a1 = (MathF.Tau * (i + 1)) / segs;
            Vector3 in0 = new(MathF.Cos(a0) * innerR, 0f, MathF.Sin(a0) * innerR);
            Vector3 out0 = new(MathF.Cos(a0) * outerR, 0f, MathF.Sin(a0) * outerR);
            Vector3 in1 = new(MathF.Cos(a1) * innerR, 0f, MathF.Sin(a1) * innerR);
            Vector3 out1 = new(MathF.Cos(a1) * outerR, 0f, MathF.Sin(a1) * outerR);

            st.SetColor(ringCol); st.AddVertex(in0);
            st.SetColor(ringCol); st.AddVertex(out0);
            st.SetColor(ringCol); st.AddVertex(out1);

            st.SetColor(ringCol); st.AddVertex(in0);
            st.SetColor(ringCol); st.AddVertex(out1);
            st.SetColor(ringCol); st.AddVertex(in1);
        }

        Vector3 tip = new(0f, 0f, -1.75f);
        Vector3 left = new(-0.45f, 0f, -1.15f);
        Vector3 right = new(0.45f, 0f, -1.15f);
        st.SetColor(ringCol); st.AddVertex(left);
        st.SetColor(ringCol); st.AddVertex(tip);
        st.SetColor(ringCol); st.AddVertex(right);

        st.GenerateNormals();
        return st.Commit();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (GodotObject.IsInstanceValid(_root))
        {
            _root.GetParent()?.RemoveChild(_root);
            _root.QueueFree();
        }
        if (_badgeContainer is not null && GodotObject.IsInstanceValid(_badgeContainer))
        {
            _badgeContainer.GetParent()?.RemoveChild(_badgeContainer);
            _badgeContainer.QueueFree();
        }
    }
}
