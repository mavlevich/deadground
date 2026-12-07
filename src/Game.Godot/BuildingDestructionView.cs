using DeadGround.Engine;
using DeadGround.Engine.Net;
using Godot;

namespace DeadGround.Client;

/// <summary>
/// Presentation-only modular building destruction view for Godot.
/// Sleeping intact sections render via GPU MultiMesh LOD batches (LOD0/LOD1/LOD2 = 1 draw call for
/// all intact sections on the map), settled impassable battle ruins render via 2 asymmetric Rubble
/// MultiMesh batches, and actively damaged sections borrow a pre-allocated modular floor rig
/// crowned by an asymmetric jagged upper-wall ruin cap (Top_Jagged_Cap).
/// Live collapse transitions use a multi-stage gravity pancake collapse with cascading floor tilt,
/// per-floor impact debris bursts, radial ground-hugging concrete dust surge, and post-collapse
/// smoldering smoke rising from the charred ruin skeleton.
/// Re-observed ruins from fog of war snap directly to settled visuals without replaying collapse FX.
/// Zero gameplay logic, zero steady-state heap allocations.
/// </summary>
internal sealed class BuildingDestructionView : IDisposable
{
    internal const string PanelkaAssetPath = "res://Assets/Buildings/Panelka1464/panelka_1_464.glb";
    private const float ReferenceWidth = 14.4f;
    private const float ReferenceDepth = 11.8f;
    private const float ReferenceFloorHeight = 2.75f;
    private const float ReferenceRubbleHeight = 1.65f;
    private const float CollapsePreBreakSec = 0.16f;
    private const float CollapseFallEndSec = 1.24f;
    private const float CollapseTotalDurationSec = 1.52f;
    private const float CollapseGravity = 16.5f;
    private const float CollapseFloorCascadeDelaySec = 0.065f;
    private const float CollapseCrushDurationSec = 0.14f;
    private const int MaxDustPuffs = 160;
    private const int InitialDamagedRigPoolSize = 24;
    private const float Lod1CameraSize = 180.0f;
    private const float Lod2CameraSize = 420.0f;

    private static readonly Aabb BatchCustomAabb = new(new Vector3(-2500f, -50f, -2500f), new Vector3(5000f, 350f, 5000f));

    private enum VisualMode : byte
    {
        IntactBatched = 0,
        DamagedRig = 1,
        RubbleBatchedA = 2,
        RubbleBatchedB = 3
    }

    private sealed class DamagedSectionRig
    {
        public Node3D Root = null!;
        public MeshInstance3D[] IntactFloors = null!;
        public MeshInstance3D[] BreachedFloors = null!;
        public MeshInstance3D JaggedCapNode = null!;
        public MeshInstance3D RoofNode = null!;
        public MeshInstance3D RubbleNodeA = null!;
        public MeshInstance3D RubbleNodeB = null!;
        public int MaxFloors;
    }

    private sealed class IntactBucket
    {
        public int StoryVariant;
        public MultiMesh[] LodMultiMeshes = new MultiMesh[3];
        public MultiMeshInstance3D[] LodInstances = new MultiMeshInstance3D[3];
        public MultiMesh? Lod0ShadowMultiMesh;
        public MultiMeshInstance3D? Lod0ShadowInstance;
        public int[] SlotToSection = [];
        public int[] SlotToBay = [];
        public int VisibleInstances;
    }

    private sealed class SectionVisual
    {
        public StructureId Id;
        public int GeometryIndex;
        public OpaqueStructure Bounds = null!;
        public StructureDestructionProfile Profile;
        public float YawRad;
        public Vector3 BaseCenter;
        public Vector3 FloorScale;
        public Vector3 RubbleScale;
        public Transform3D IntactWorldTransform;
        public Transform3D RubbleWorldTransform;
        public Transform3D[] IntactBayTransforms = [];
        public int[] IntactSlots = [];
        public int StoryVariant;
        public int IntactBucketIndex;
        public Color FacadeTint;
        public bool UseRubbleVariantB;
        public float CapMirrorSign;

        public VisualMode Mode;
        public int BatchSlot = -1;
        public DamagedSectionRig? ActiveRig;

        public byte ObservedFloorsStanding;
        public byte ObservedBreachMask;
        public ushort ObservedHealth;

        // Cascading gravity pancake collapse state (pre-break shudder -> floor-by-floor fall & crush -> settle)
        public bool AnimatingCollapse;
        public bool CollapseSwapped;
        public float CollapseElapsed;
        public byte CollapseFromFloors;
        public byte CollapseToFloors;
        public uint CollapseFloorImpactMask;
        public float CollapseTiltSign;
        public float SmolderRemainingSec;
        public float SmolderCooldownSec;
    }

    private struct DustPuff
    {
        public bool Active;
        public MeshInstance3D Mesh;
        public ShaderMaterial Material;
        public Vector3 Position;
        public Vector3 Velocity;
        public Color BaseColor;
        public float VerticalAccel;
        public float Seed;
        public float Age;
        public float Lifetime;
        public float StartScale;
        public float EndScale;
        public float PeakAlpha;
        public bool IsFlash;
    }

    private readonly Node3D _root;
    private readonly StaticGeometry _geometry;
    private readonly DebrisPhysicsPool _debrisPool;
    private readonly BuildingDestructionSoundBank _soundBank;
    private readonly FacadeDamageOverlayPool _facadeDamage;
    private readonly Action<StructureId, float>? _onObservedHeightChanged;

    private readonly Mesh _intactLod0Mesh;
    private readonly Mesh _intactLod1Mesh;
    private readonly Mesh _intactLod2Mesh;
    private readonly Mesh _groundFloorMesh;
    private readonly Mesh _midFloorMesh;
    private readonly Mesh _breachedFloorMesh;
    private readonly Mesh _jaggedCapMesh;
    private readonly Mesh _roofMesh;
    private readonly Mesh _rubbleMeshA;
    private readonly Mesh _rubbleMeshB;
    private readonly ShaderMaterial? _panelkaPbrMaterial;
    private FogOfWarView? _fogOverlay;
    private Action<bool>? _fogEnabledHandler;

    private readonly IntactBucket[] _intactBuckets;
    private int _intactBatchedCount;
    private int _activeLodLevel;

    private readonly MultiMesh[] _rubbleMultiMeshes = new MultiMesh[2];
    private readonly MultiMeshInstance3D[] _rubbleInstances = new MultiMeshInstance3D[2];
    private readonly int[][] _rubbleSlotToSection;
    private readonly int[] _rubbleBatchedCounts = new int[2];

    private readonly List<DamagedSectionRig> _freeRigs = new();
    private readonly int _maxFloorsAcrossSections;

    private readonly SectionVisual[] _sections;
    private readonly Dictionary<StructureId, int> _idToSection;
    private readonly bool[] _liveCollapseEventThisFrame;
    private readonly bool[] _liveDamageEventThisFrame;
    private readonly DustPuff[] _dustPuffs = new DustPuff[MaxDustPuffs];
    private readonly float[] _observedMaxYOverrides;
    private int _nextDustPuff;
    private uint _lastProcessedEventId;
    private bool _demoFreezeReplicaSync;
    private bool _disposed;

    internal bool LoadedGlbAsset { get; }
    internal int SectionCount => _sections.Length;
    internal int ActiveLodLevel => _activeLodLevel;
    internal int IntactBatchedCount => _intactBatchedCount;
    internal int RubbleBatchedCount => _rubbleBatchedCounts[0] + _rubbleBatchedCounts[1];
    internal int ActiveDamagedRigCount { get; private set; }
    internal DebrisPhysicsPool DebrisPool => _debrisPool;
    internal BuildingDestructionSoundBank SoundBank => _soundBank;
    internal int ActiveShatteredWindowCount => _facadeDamage.ActiveShatteredWindowCount;
    internal int ActiveBlastScarCount => _facadeDamage.ActiveBlastScarCount;
    internal float[] ObservedMaxYOverrides => _observedMaxYOverrides;

    /// <summary>
    /// Exact count of active opaque draw calls submitted by this view (excluding shadow pass):
    /// active intact MultiMesh buckets (1 on compact 5-story maps, spatial/story chunks on wide cities)
    /// + 1-2 for all settled asymmetric battle ruins + visible 1-mesh modules on currently damaged rigs.
    /// </summary>
    internal int ActiveDrawCallEstimate
    {
        get
        {
            int calls = 0;
            for (int b = 0; b < _intactBuckets.Length; b++)
            {
                if (_intactBuckets[b].VisibleInstances > 0) calls++;
            }
            if (_rubbleBatchedCounts[0] > 0) calls++;
            if (_rubbleBatchedCounts[1] > 0) calls++;
            for (int i = 0; i < _sections.Length; i++)
            {
                DamagedSectionRig? rig = _sections[i].ActiveRig;
                if (rig is null)
                    continue;
                for (int f = 0; f < _sections[i].Profile.FloorsTotal; f++)
                {
                    if (rig.IntactFloors[f].Visible) calls++;
                    if (rig.BreachedFloors[f].Visible) calls++;
                }
                if (rig.JaggedCapNode.Visible) calls++;
                if (rig.RoofNode.Visible) calls++;
                if (rig.RubbleNodeA.Visible) calls++;
                if (rig.RubbleNodeB.Visible) calls++;
            }
            calls += _facadeDamage.ActiveDrawCallCount;
            return calls;
        }
    }

    internal BuildingDestructionView(
        Node3D parent,
        StaticGeometry geometry,
        IReadOnlyList<DestructibleBuildingSpec> specs,
        Action<StructureId, float>? onObservedHeightChanged = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(specs);

        _geometry = geometry;
        _onObservedHeightChanged = onObservedHeightChanged;
        _root = new Node3D { Name = "DestructibleBuildings" };
        parent.AddChild(_root);

        _observedMaxYOverrides = new float[geometry.Structures.Count];
        Array.Fill(_observedMaxYOverrides, float.NaN);

        LoadedGlbAsset = TryExtractMeshes(
            out _intactLod0Mesh,
            out _intactLod1Mesh,
            out _intactLod2Mesh,
            out _groundFloorMesh,
            out _midFloorMesh,
            out _breachedFloorMesh,
            out _jaggedCapMesh,
            out _roofMesh,
            out _rubbleMeshA,
            out _rubbleMeshB,
            out Mesh? slabAMesh,
            out Mesh? slabBMesh,
            out Mesh? chunkCMesh);

        _panelkaPbrMaterial = LoadedGlbAsset ? CreatePanelkaPbrMaterial() : null;
        _debrisPool = new DebrisPhysicsPool(_root, slabAMesh, slabBMesh, chunkCMesh, _panelkaPbrMaterial);
        _soundBank = new BuildingDestructionSoundBank(_root);
        _facadeDamage = new FacadeDamageOverlayPool(_root, _panelkaPbrMaterial);

        // Pre-allocate pooled soft billowy dust/smoke billboards (0 runtime allocs, no hard sphere rims)
        QuadMesh sharedPuffMesh = new() { Size = new Vector2(2.2f, 2.2f) };
        Shader? puffShader = GD.Load<Shader>("res://BuildingDustPuff.gdshader");
        Texture2D? puffNoise = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");
        for (int i = 0; i < MaxDustPuffs; i++)
        {
            ShaderMaterial mat = new() { Shader = puffShader };
            if (puffNoise is not null) mat.SetShaderParameter("noise_tex", puffNoise);
            mat.SetShaderParameter("puff_color", new Color(0.70f, 0.68f, 0.63f, 0.0f));
            mat.SetShaderParameter("puff_seed", (i * 0.6180339f) % 1.0f);
            mat.SetShaderParameter("puff_age", 0.0f);
            mat.SetShaderParameter("puff_is_flash", 0.0f);
            MeshInstance3D mi = new()
            {
                Name = $"DustPuff_{i}",
                Mesh = sharedPuffMesh,
                MaterialOverride = mat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Visible = false
            };
            _root.AddChild(mi);
            _dustPuffs[i] = new DustPuff { Mesh = mi, Material = mat, Seed = (i * 0.6180339f) % 1.0f };
        }

        int validCount = 0;
        int maxFloors = 5;
        float spanMinX = float.MaxValue;
        float spanMaxX = float.MinValue;
        float spanMinY = float.MaxValue;
        float spanMaxY = float.MinValue;
        float spanMinZ = float.MaxValue;
        float spanMaxZ = float.MinValue;
        for (int i = 0; i < specs.Count; i++)
        {
            if (specs[i].Profile.IsValid && geometry.TryGetStructureIndex(specs[i].Id, out int gIdx))
            {
                validCount++;
                if (specs[i].Profile.FloorsTotal > maxFloors)
                    maxFloors = specs[i].Profile.FloorsTotal;
                OpaqueStructure b = geometry.Structures[gIdx];
                if (b.MinX < spanMinX) spanMinX = b.MinX;
                if (b.MaxX > spanMaxX) spanMaxX = b.MaxX;
                if (b.MinY < spanMinY) spanMinY = b.MinY;
                if (b.MaxY > spanMaxY) spanMaxY = b.MaxY;
                if (b.MinZ < spanMinZ) spanMinZ = b.MinZ;
                if (b.MaxZ > spanMaxZ) spanMaxZ = b.MaxZ;
            }
        }

        _maxFloorsAcrossSections = maxFloors;
        _sections = new SectionVisual[validCount];
        _idToSection = new Dictionary<StructureId, int>(validCount);
        _liveCollapseEventThisFrame = new bool[validCount];
        _liveDamageEventThisFrame = new bool[validCount];
        int batchCap = Math.Max(1, validCount);
        _rubbleSlotToSection = [new int[batchCap], new int[batchCap]];

        Aabb worldSpanAabb = validCount > 0
            ? new Aabb(
                new Vector3(spanMinX - 30f, spanMinY - 10f, spanMinZ - 30f),
                new Vector3((spanMaxX - spanMinX) + 60f, MathF.Max(80f, (spanMaxY - spanMinY) + 40f), (spanMaxZ - spanMinZ) + 60f))
            : BatchCustomAabb;
        bool useSpatialChunking = validCount > 160 || (validCount > 0 && ((spanMaxX - spanMinX) > 1000f || (spanMaxZ - spanMinZ) > 1000f));

        // Build story-matched intact LOD mesh sets directly from already-extracted GLB parts (zero extra loads)
        Dictionary<int, PanelkaStoryMeshSet> storyVariants = new()
        {
            [5] = new PanelkaStoryMeshSet(_intactLod0Mesh, _intactLod1Mesh, _intactLod2Mesh, 5f * ReferenceFloorHeight)
        };
        if (LoadedGlbAsset)
        {
            Mesh civicDetail = BuildSovietCivic2StoryMesh(detailed: true);
            Mesh civicFar = BuildSovietCivic2StoryMesh(detailed: false);
            storyVariants[2] = new PanelkaStoryMeshSet(civicDetail, civicDetail, civicFar, 6.30f);

            int[] extraFloors = [3, 9];
            foreach (int fl in extraFloors)
            {
                bool penthouse = fl >= 8;
                Mesh l0 = BuildStackedPanelkaLod0(_groundFloorMesh, _midFloorMesh, _roofMesh, fl, ReferenceFloorHeight, penthouse);
                Mesh l1 = BuildLightweightPanelkaLod(fl, ReferenceFloorHeight, includeBalconies: true, includePenthouse: penthouse);
                Mesh l2 = BuildLightweightPanelkaLod(fl, ReferenceFloorHeight, includeBalconies: false, includePenthouse: penthouse);
                storyVariants[fl] = new PanelkaStoryMeshSet(l0, l1, l2, fl * ReferenceFloorHeight);
            }
        }

        // Settled war-torn battle ruins MultiMesh batches (2 asymmetric variants -> max 2 draw calls)
        Mesh[] rubbleMeshes = [_rubbleMeshA, _rubbleMeshB];
        for (int v = 0; v < 2; v++)
        {
            MultiMesh mm = new()
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                InstanceCount = batchCap,
                VisibleInstanceCount = 0,
                Mesh = rubbleMeshes[v]
            };
            MultiMeshInstance3D mmi = new()
            {
                Name = v == 0 ? "PanelkaRubbleBatchA" : "PanelkaRubbleBatchB",
                Multimesh = mm,
                MaterialOverride = _panelkaPbrMaterial,
                CustomAabb = worldSpanAabb,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                Visible = false
            };
            _root.AddChild(mmi);
            _rubbleMultiMeshes[v] = mm;
            _rubbleInstances[v] = mmi;
        }

        // Pre-allocate pooled modular rigs for actively damaged sections
        int initialRigs = Math.Min(validCount, InitialDamagedRigPoolSize);
        for (int r = 0; r < initialRigs; r++)
        {
            _freeRigs.Add(CreateDamagedRig(r));
        }

        // Construct SectionVisual records and partition intact instances into story/spatial buckets
        const float IntactChunkSize = 250f;
        Dictionary<(int StoryVariant, int Cx, int Cz), List<int>> bucketMembers = new();
        int idx = 0;
        for (int i = 0; i < specs.Count; i++)
        {
            DestructibleBuildingSpec spec = specs[i];
            if (!spec.Profile.IsValid || !geometry.TryGetStructureIndex(spec.Id, out int geomIdx))
                continue;

            OpaqueStructure bounds = geometry.Structures[geomIdx];
            float sizeX = bounds.MaxX - bounds.MinX;
            float sizeZ = bounds.MaxZ - bounds.MinZ;
            bool rotated90 = MathF.Abs(MathF.Sin(spec.YawRad)) > 0.707f;
            float localWidthX = rotated90 ? sizeZ : sizeX;
            float localDepthZ = rotated90 ? sizeX : sizeZ;

            int storyVariant = LoadedGlbAsset
                ? (spec.Profile.FloorsTotal <= 2 ? 2
                    : spec.Profile.FloorsTotal <= 3 ? 3
                    : spec.Profile.FloorsTotal <= 6 ? 5
                    : 9)
                : 5;

            Vector3 baseCenter = new((bounds.MinX + bounds.MaxX) * 0.5f, bounds.MinY, (bounds.MinZ + bounds.MaxZ) * 0.5f);
            Vector3 floorScale = new(localWidthX / ReferenceWidth, spec.Profile.FloorHeight / ReferenceFloorHeight, localDepthZ / ReferenceDepth);
            Vector3 rubbleScale = new(localWidthX / ReferenceWidth, Math.Clamp(spec.Profile.RubbleHeight / ReferenceRubbleHeight, 0.75f, 1.35f), localDepthZ / ReferenceDepth);

            Basis rotYaw = new(Vector3.Up, spec.YawRad);
            Transform3D intactTransform = new(rotYaw.Scaled(floorScale), baseCenter);
            Transform3D rubbleTransform = new(rotYaw.Scaled(rubbleScale), baseCenter);

            // Wide 2-story civic halls (e.g. 46 m House of Culture / 48 m School) render intact as 2-3
            // chained balcony-free civic bays so windows never stretch horizontally.
            int bayCount = storyVariant == 2 && localWidthX > 22f
                ? Math.Max(2, (int)MathF.Round(localWidthX / 15.6f))
                : 1;
            Transform3D[] bayTransforms = new Transform3D[bayCount];
            if (bayCount == 1)
            {
                float intactScaleY = storyVariant switch
                {
                    2 => Math.Clamp((spec.Profile.FloorsTotal * spec.Profile.FloorHeight) / 6.30f, 0.90f, 1.12f),
                    9 => Math.Clamp((spec.Profile.FloorsTotal * spec.Profile.FloorHeight) / (9f * ReferenceFloorHeight), 0.92f, 1.08f),
                    _ => floorScale.Y
                };
                bayTransforms[0] = new Transform3D(rotYaw.Scaled(new Vector3(floorScale.X, intactScaleY, floorScale.Z)), baseCenter);
            }
            else
            {
                float bayWidth = localWidthX / bayCount;
                float bayScaleX = bayWidth / ReferenceWidth;
                float bayScaleY = Math.Clamp((spec.Profile.FloorsTotal * spec.Profile.FloorHeight) / 6.30f, 0.90f, 1.12f);
                Basis bayBasis = rotYaw.Scaled(new Vector3(bayScaleX, bayScaleY, floorScale.Z));
                for (int b = 0; b < bayCount; b++)
                {
                    float offsetLocalX = -localWidthX * 0.5f + (b + 0.5f) * bayWidth;
                    Vector3 worldOffset = rotYaw * new Vector3(offsetLocalX, 0f, 0f);
                    Vector3 bayPos = baseCenter + worldOffset;
                    bayPos.Y = geometry.HeightMap.GetHeight(bayPos.X, bayPos.Z);
                    bayTransforms[b] = new Transform3D(bayBasis, bayPos);
                }
            }

            int[] intactSlots = new int[bayCount];
            Array.Fill(intactSlots, -1);

            SectionVisual sec = new()
            {
                Id = spec.Id,
                GeometryIndex = geomIdx,
                Bounds = bounds,
                Profile = spec.Profile,
                YawRad = spec.YawRad,
                BaseCenter = baseCenter,
                FloorScale = floorScale,
                RubbleScale = rubbleScale,
                IntactWorldTransform = intactTransform,
                RubbleWorldTransform = rubbleTransform,
                IntactBayTransforms = bayTransforms,
                IntactSlots = intactSlots,
                StoryVariant = storyVariant,
                FacadeTint = GetSovietFacadeTint((uint)(spec.Id.Value / 4), storyVariant),
                UseRubbleVariantB = (spec.Id.Value & 1) == 1,
                CapMirrorSign = (spec.Id.Value & 1) == 0 ? 1f : -1f,
                CollapseTiltSign = ((spec.Id.Value / 2) & 1) == 0 ? 1f : -1f,
                Mode = VisualMode.IntactBatched,
                BatchSlot = -1,
                ObservedFloorsStanding = spec.Profile.FloorsTotal,
                ObservedBreachMask = 0,
                ObservedHealth = spec.Profile.MaxHealth
            };
            _sections[idx] = sec;
            _idToSection[spec.Id] = idx;
            _observedMaxYOverrides[geomIdx] = bounds.MaxY;

            int cx = useSpatialChunking ? Mathf.FloorToInt(baseCenter.X / IntactChunkSize) : 0;
            int cz = useSpatialChunking ? Mathf.FloorToInt(baseCenter.Z / IntactChunkSize) : 0;
            (int StoryVariant, int Cx, int Cz) bKey = (storyVariant, cx, cz);
            if (!bucketMembers.TryGetValue(bKey, out List<int>? members))
            {
                members = [];
                bucketMembers[bKey] = members;
            }
            members.Add(idx);
            idx++;
        }

        List<((int StoryVariant, int Cx, int Cz) Key, List<int> Members)> orderedBuckets = new(bucketMembers.Count);
        foreach (KeyValuePair<(int StoryVariant, int Cx, int Cz), List<int>> kv in bucketMembers)
        {
            orderedBuckets.Add((kv.Key, kv.Value));
        }
        orderedBuckets.Sort(static (a, b) =>
        {
            int cmp = a.Key.StoryVariant.CompareTo(b.Key.StoryVariant);
            if (cmp != 0) return cmp;
            cmp = a.Key.Cx.CompareTo(b.Key.Cx);
            return cmp != 0 ? cmp : a.Key.Cz.CompareTo(b.Key.Cz);
        });

        _intactBuckets = new IntactBucket[orderedBuckets.Count];
        for (int bIdx = 0; bIdx < orderedBuckets.Count; bIdx++)
        {
            ((int StoryVariant, int Cx, int Cz) bKey, List<int> members) = orderedBuckets[bIdx];
            PanelkaStoryMeshSet meshSet = storyVariants[bKey.StoryVariant];
            int totalBays = 0;
            Vector3 cMin = new(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 cMax = new(float.MinValue, float.MinValue, float.MinValue);
            for (int m = 0; m < members.Count; m++)
            {
                SectionVisual s = _sections[members[m]];
                s.IntactBucketIndex = bIdx;
                totalBays += s.IntactBayTransforms.Length;
                cMin = new Vector3(MathF.Min(cMin.X, s.Bounds.MinX), MathF.Min(cMin.Y, s.Bounds.MinY), MathF.Min(cMin.Z, s.Bounds.MinZ));
                cMax = new Vector3(MathF.Max(cMax.X, s.Bounds.MaxX), MathF.Max(cMax.Y, s.Bounds.MaxY), MathF.Max(cMax.Z, s.Bounds.MaxZ));
            }

            Aabb bucketAabb = new(
                new Vector3(cMin.X - 16f, cMin.Y - 4f, cMin.Z - 16f),
                new Vector3((cMax.X - cMin.X) + 32f, (cMax.Y - cMin.Y) + 18f, (cMax.Z - cMin.Z) + 32f));

            int cap = Math.Max(1, totalBays);
            IntactBucket bucket = new()
            {
                StoryVariant = bKey.StoryVariant,
                SlotToSection = new int[cap],
                SlotToBay = new int[cap],
                VisibleInstances = 0
            };

            // Only riverfront districts can reflect in Ustye's river; exclude distant inland panelka buckets
            // from planar water reflection passes so WaterReflectionViewport skips hundreds of thousands of hidden tris.
            const uint reflectionExcludeLayer = 1u << 2;
            uint bucketVisualLayers = useSpatialChunking && (cMax.X < 2260f || cMin.X > 2980f)
                ? reflectionExcludeLayer
                : 1u;

            Mesh[] lodMeshes = [meshSet.Lod0, meshSet.Lod1, meshSet.Lod2];
            for (int lod = 0; lod < 3; lod++)
            {
                MultiMesh mm = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseCustomData = true,
                    InstanceCount = cap,
                    VisibleInstanceCount = 0,
                    Mesh = lodMeshes[lod]
                };
                GeometryInstance3D.ShadowCastingSetting shadowMode = lod == 2
                    ? GeometryInstance3D.ShadowCastingSetting.Off
                    : (lod == 0 && useSpatialChunking
                        ? GeometryInstance3D.ShadowCastingSetting.Off
                        : GeometryInstance3D.ShadowCastingSetting.On);

                MultiMeshInstance3D mmi = new()
                {
                    Name = orderedBuckets.Count == 1
                        ? $"PanelkaIntactBatch_LOD{lod}"
                        : $"PanelkaIntact_{bKey.StoryVariant}F_{bKey.Cx}_{bKey.Cz}_LOD{lod}",
                    Multimesh = mm,
                    MaterialOverride = _panelkaPbrMaterial,
                    Layers = bucketVisualLayers,
                    CustomAabb = bucketAabb,
                    CastShadow = shadowMode,
                    Visible = lod == 0
                };
                _root.AddChild(mmi);
                bucket.LodMultiMeshes[lod] = mm;
                bucket.LodInstances[lod] = mmi;
            }

            if (useSpatialChunking)
            {
                // Use lightweight Lod2 box+penthouse volume without custom PBR shader for the opaque depth-only shadow pass.
                MultiMesh shadowMm = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseCustomData = false,
                    InstanceCount = cap,
                    VisibleInstanceCount = 0,
                    Mesh = meshSet.Lod2
                };
                MultiMeshInstance3D shadowMmi = new()
                {
                    Name = $"PanelkaIntactShadow_{bKey.StoryVariant}F_{bKey.Cx}_{bKey.Cz}",
                    Multimesh = shadowMm,
                    CustomAabb = bucketAabb,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
                    Visible = true
                };
                _root.AddChild(shadowMmi);
                bucket.Lod0ShadowMultiMesh = shadowMm;
                bucket.Lod0ShadowInstance = shadowMmi;
            }

            _intactBuckets[bIdx] = bucket;
        }

        for (int s = 0; s < _sections.Length; s++)
        {
            AddToIntactBatch(s, _sections[s]);
        }
    }

    internal bool ContainsStructure(StructureId id) => _idToSection.ContainsKey(id);

    internal bool TryGetSectionInfo(StructureId id, out OpaqueStructure? bounds, out StructureDestructionProfile profile, out byte observedFloorsStanding)
    {
        if (_idToSection.TryGetValue(id, out int idx))
        {
            SectionVisual sec = _sections[idx];
            bounds = sec.Bounds;
            profile = sec.Profile;
            observedFloorsStanding = sec.ObservedFloorsStanding;
            return true;
        }
        bounds = default;
        profile = default;
        observedFloorsStanding = 0;
        return false;
    }

    internal bool IsSectionAnimatingCollapse(StructureId id)
    {
        return _idToSection.TryGetValue(id, out int idx) && _sections[idx].AnimatingCollapse;
    }

    /// <summary>
    /// Selects LOD0 (close), LOD1 (RTS), or LOD2 (distant) for all sleeping intact panelkas.
    /// Zero heap allocations.
    /// </summary>
    internal void UpdateLod(float cameraSize)
    {
        if (_disposed)
            return;

        int targetLod = cameraSize > Lod2CameraSize ? 2 : (cameraSize > Lod1CameraSize ? 1 : 0);
        if (targetLod == _activeLodLevel)
            return;

        _activeLodLevel = targetLod;
        for (int b = 0; b < _intactBuckets.Length; b++)
        {
            IntactBucket bucket = _intactBuckets[b];
            bool hasVisible = bucket.VisibleInstances > 0;
            for (int lod = 0; lod < 3; lod++)
            {
                bucket.LodInstances[lod].Visible = hasVisible && lod == _activeLodLevel;
            }
            if (bucket.Lod0ShadowInstance is not null)
            {
                bucket.Lod0ShadowInstance.Visible = hasVisible && _activeLodLevel == 0;
            }
        }
    }

    internal void Update(ClientReplica replica, float deltaSeconds)
    {
        if (_disposed)
            return;

        Array.Clear(_liveCollapseEventThisFrame);
        Array.Clear(_liveDamageEventThisFrame);

        // 1. Process incoming combat events FIRST to distinguish live observed breaches/collapses
        //    from stale ruins newly revealed from fog of war.
        ReadOnlySpan<CombatEventObservation> events = replica.Events;
        for (int i = 0; i < events.Length; i++)
        {
            CombatEventObservation ev = events[i];
            if (ev.EventId <= _lastProcessedEventId)
                continue;

            if (ev.Kind is CombatEventKind.StructureDamaged or CombatEventKind.StructureFloorCollapsed or CombatEventKind.StructureCollapsed)
            {
                if (ev.StructureId.Value > 0 && _idToSection.TryGetValue(ev.StructureId, out int evSecIdx))
                {
                    if (ev.Kind is CombatEventKind.StructureFloorCollapsed or CombatEventKind.StructureCollapsed)
                    {
                        _liveCollapseEventThisFrame[evSecIdx] = true;
                    }
                    else
                    {
                        _liveDamageEventThisFrame[evSecIdx] = true;
                    }
                }
                HandleStructureEvent(in ev);
            }
            _lastProcessedEventId = ev.EventId;
        }

        // 2. Synchronize visual modules with authoritative FoW-filtered StructureObservation records
        ReadOnlySpan<StructureObservation> structures = replica.Structures;
        for (int i = 0; !_demoFreezeReplicaSync && i < structures.Length; i++)
        {
            StructureObservation obs = structures[i];
            if (!_idToSection.TryGetValue(obs.Id, out int idx))
                continue;

            SectionVisual sec = _sections[idx];
            bool floorsChanged = obs.FloorsStanding != sec.ObservedFloorsStanding;
            bool breachChanged = obs.FloorBreachMask != sec.ObservedBreachMask;

            if (floorsChanged || breachChanged || obs.Health != sec.ObservedHealth)
            {
                byte prevFloors = sec.ObservedFloorsStanding;
                byte prevMask = sec.ObservedBreachMask;

                sec.ObservedFloorsStanding = obs.FloorsStanding;
                sec.ObservedBreachMask = obs.FloorBreachMask;
                sec.ObservedHealth = obs.Health;

                if (floorsChanged)
                {
                    _facadeDamage.PruneForFloorState(sec.Id, obs.FloorsStanding, obs.FloorBreachMask);
                    float newMaxY = StructureDestructionMath.ComputeCurrentHeight(
                        sec.Bounds.MinY,
                        sec.Bounds.MaxY,
                        in sec.Profile,
                        obs.FloorsStanding);
                    _observedMaxYOverrides[sec.GeometryIndex] = newMaxY;
                    _onObservedHeightChanged?.Invoke(sec.Id, newMaxY);

                    if (obs.FloorsStanding < prevFloors && _liveCollapseEventThisFrame[idx])
                    {
                        BeginDustMaskedCollapse(idx, sec, prevFloors, obs.FloorsStanding);
                    }
                    else
                    {
                        // Re-observed ruins or non-live state jump: snap directly to settled battle-ruin visuals
                        sec.AnimatingCollapse = false;
                        sec.SmolderRemainingSec = 0f;
                        ApplySettledVisualState(idx, sec);
                    }
                }
                else if (breachChanged)
                {
                    _facadeDamage.PruneForFloorState(sec.Id, obs.FloorsStanding, obs.FloorBreachMask);
                    ApplySettledVisualState(idx, sec);
                    byte newlyBreached = (byte)(obs.FloorBreachMask & ~prevMask);
                    if (newlyBreached != 0 && (_liveDamageEventThisFrame[idx] || _liveCollapseEventThisFrame[idx]))
                    {
                        SpawnBreachDust(sec, newlyBreached);
                        sec.SmolderRemainingSec = MathF.Max(sec.SmolderRemainingSec, 9.0f);
                        sec.SmolderCooldownSec = 0.25f;
                    }
                }

                if (obs.FloorsStanding == 0)
                {
                    _facadeDamage.PruneForFloorState(sec.Id, 0, 0);
                }
                else if (obs.Health >= sec.Profile.MaxHealth && obs.FloorBreachMask == 0 && obs.FloorsStanding == sec.Profile.FloorsTotal)
                {
                    _facadeDamage.PruneForFloorState(sec.Id, 0, 0);
                }
                else if (obs.Health < sec.Profile.MaxHealth)
                {
                    _facadeDamage.SyncFromObservedHealth(
                        sec.Id,
                        sec.BaseCenter,
                        sec.YawRad,
                        sec.FloorScale,
                        sec.Profile.FloorHeight,
                        obs.FloorsStanding,
                        obs.FloorBreachMask,
                        obs.Health,
                        sec.Profile.MaxHealth);
                }
            }
        }

        // 3. Advance active cascading pancake collapse transitions and post-collapse smoldering smoke
        for (int i = 0; i < _sections.Length; i++)
        {
            SectionVisual sec = _sections[i];
            if (sec.AnimatingCollapse)
            {
                AdvanceCollapseTransition(i, sec, deltaSeconds);
            }
            else if (sec.SmolderRemainingSec > 0f)
            {
                AdvanceSmolderingSmoke(sec, deltaSeconds);
            }
        }

        // 4. Advance Variant A MultiMesh debris physics and dust clouds
        _debrisPool.Update(deltaSeconds, _geometry.HeightMap);
        UpdateDustPuffs(deltaSeconds);
    }

    private void HandleStructureEvent(in CombatEventObservation ev)
    {
        Vector3 hitPos = new(ev.Target.X, ev.Target.Y, ev.Target.Z);
        Vector3 originPos = new(ev.Origin.X, ev.Origin.Y, ev.Origin.Z);
        Vector3 outward = (originPos - hitPos).LengthSquared() > 0.25f
            ? (originPos - hitPos).Normalized()
            : Vector3.Up;
        float terrainY = _geometry.HeightMap.GetHeight(hitPos.X, hitPos.Z);
        float rubbleHeight = ReferenceRubbleHeight;
        if (ev.StructureId.Value > 0 && _idToSection.TryGetValue(ev.StructureId, out int secIdx))
        {
            rubbleHeight = _sections[secIdx].Profile.RubbleHeight;
        }

        if (ev.Kind == CombatEventKind.StructureDamaged)
        {
            WeaponPresentationKind weaponKind = WeaponPresentation.GetKind(ev.PresentationId);
            bool heavyHit = weaponKind is WeaponPresentationKind.Cannon
                or WeaponPresentationKind.RocketArtillery
                or WeaponPresentationKind.TubeArtillery
                or WeaponPresentationKind.AntiTankRocket
                or WeaponPresentationKind.None;

            if (ev.StructureId.Value > 0 && _idToSection.TryGetValue(ev.StructureId, out int hitSecIdx))
            {
                SectionVisual hitSec = _sections[hitSecIdx];
                _facadeDamage.RecordImpactDamage(
                    hitSec.Id,
                    hitSec.BaseCenter,
                    hitSec.YawRad,
                    hitSec.FloorScale,
                    hitSec.Profile.FloorHeight,
                    hitSec.ObservedFloorsStanding,
                    hitSec.ObservedBreachMask,
                    hitPos,
                    heavyHit);
            }

            _soundBank.PlayConcreteHit(hitPos);
            _debrisPool.SpawnBurst(
                hitPos,
                outward,
                spreadRadius: heavyHit ? 2.1f : 1.5f,
                count: heavyHit ? 22 : 14,
                minSpeed: 5.2f,
                maxSpeed: heavyHit ? 14.8f : 12.8f,
                rubbleFloorY: terrainY,
                includeLargeSlabs: heavyHit);
            if (heavyHit)
            {
                SpawnDustPuff(
                    hitPos + outward * 0.25f,
                    outward * 1.1f + Vector3.Up * 0.6f,
                    startScale: 1.5f,
                    endScale: 3.8f,
                    lifetime: 0.16f,
                    peakAlpha: 0.85f,
                    baseColor: CollapseFlashColor,
                    verticalAccel: 0f,
                    isFlash: true);
                SpawnDustPuff(
                    hitPos + Vector3.Up * 0.6f,
                    outward * 1.8f + Vector3.Up * 2.6f,
                    startScale: 1.3f,
                    endScale: 5.6f,
                    lifetime: 2.4f,
                    peakAlpha: 0.56f,
                    baseColor: DarkFireSmokeColor,
                    verticalAccel: 0.35f);
            }
            SpawnDustPuff(hitPos, outward * 3.1f + Vector3.Up * 1.7f, startScale: 1.5f, endScale: 5.6f, lifetime: 1.8f, peakAlpha: 0.66f);
            SpawnDustPuff(hitPos + Vector3.Up * 0.8f, outward * 1.5f + Vector3.Up * 2.5f, startScale: 1.2f, endScale: 4.8f, lifetime: 1.5f, peakAlpha: 0.58f);
        }
        else if (ev.Kind == CombatEventKind.StructureFloorCollapsed)
        {
            _soundBank.PlayFloorCollapse(hitPos);
            _debrisPool.SpawnBurst(hitPos, Vector3.Up, spreadRadius: 6.2f, count: 28, minSpeed: 4.0f, maxSpeed: 12.5f, rubbleFloorY: terrainY + rubbleHeight * 0.4f, includeLargeSlabs: true);
        }
        else if (ev.Kind == CombatEventKind.StructureCollapsed)
        {
            _soundBank.PlayFullCollapse(hitPos);
            _debrisPool.SpawnBurst(hitPos + Vector3.Up * 2.0f, Vector3.Up, spreadRadius: 6.8f, count: 44, minSpeed: 4.5f, maxSpeed: 14.5f, rubbleFloorY: terrainY + rubbleHeight * 0.65f, includeLargeSlabs: true);
        }
    }

    private static readonly Color ConcreteDustColor = new(0.70f, 0.68f, 0.63f, 1.0f);
    private static readonly Color DarkFireSmokeColor = new(0.16f, 0.15f, 0.14f, 1.0f);
    private static readonly Color CollapseFlashColor = new(1.00f, 0.62f, 0.22f, 1.0f);
    private static readonly StringName PuffColorParam = "puff_color";
    private static readonly StringName PuffAgeParam = "puff_age";
    private static readonly StringName PuffIsFlashParam = "puff_is_flash";

    private void BeginDustMaskedCollapse(int secIdx, SectionVisual sec, byte fromFloors, byte toFloors)
    {
        DamagedSectionRig rig = AcquireDamagedRig(secIdx, sec);
        sec.AnimatingCollapse = true;
        sec.CollapseSwapped = false;
        sec.CollapseElapsed = 0f;
        sec.CollapseFromFloors = fromFloors;
        sec.CollapseToFloors = toFloors;
        sec.CollapseFloorImpactMask = 0u;
        sec.SmolderRemainingSec = toFloors == 0 ? 16.0f : 10.5f;
        sec.SmolderCooldownSec = 0.45f;

        // Show surviving floors + fractured collapsing upper floors before they begin cascading downward
        ConfigureRigFloorsForCollapseStart(rig, sec, fromFloors, toFloors);

        float baseY = sec.BaseCenter.Y + toFloors * sec.Profile.FloorHeight;
        float topY = sec.BaseCenter.Y + fromFloors * sec.Profile.FloorHeight;
        float halfX = (sec.Bounds.MaxX - sec.Bounds.MinX) * 0.46f;
        float halfZ = (sec.Bounds.MaxZ - sec.Bounds.MinZ) * 0.46f;

        // Brief bright blast flash inside the failing lower structural story
        SpawnDustPuff(
            new Vector3(sec.BaseCenter.X, baseY + 1.4f, sec.BaseCenter.Z),
            Vector3.Up * 1.2f,
            startScale: 2.2f,
            endScale: 5.8f,
            lifetime: 0.22f,
            peakAlpha: 0.88f,
            baseColor: CollapseFlashColor,
            verticalAccel: 0.0f,
            isFlash: true);

        // High-velocity lateral dust jets blowing out through windows of the failing stories
        int jetCount = toFloors == 0 ? 10 : 6;
        for (int p = 0; p < jetCount; p++)
        {
            float a = p * (MathF.Tau / jetCount) + (sec.Id.Value * 0.41f);
            float cx = MathF.Cos(a);
            float sz = MathF.Sin(a);
            float frac = (p % 3) * 0.30f + 0.12f;
            Vector3 puffPos = new(
                sec.BaseCenter.X + cx * halfX * 0.92f,
                baseY + frac * MathF.Max(2.5f, topY - baseY),
                sec.BaseCenter.Z + sz * halfZ * 0.92f);
            Vector3 puffVel = new(cx * (5.4f + (p % 3) * 1.4f), 0.9f + (p % 2) * 0.8f, sz * (5.4f + (p % 3) * 1.4f));
            SpawnDustPuff(
                puffPos,
                puffVel,
                startScale: 2.4f,
                endScale: toFloors == 0 ? 9.8f : 7.6f,
                lifetime: toFloors == 0 ? 3.8f : 2.8f,
                peakAlpha: 0.72f,
                baseColor: ConcreteDustColor,
                verticalAccel: -0.25f);
        }

        // Initial concrete slab burst blown outward from the shear zone
        float floorY = sec.BaseCenter.Y + (toFloors == 0 ? sec.Profile.RubbleHeight * 0.55f : toFloors * sec.Profile.FloorHeight * 0.30f);
        _debrisPool.SpawnBurst(
            new Vector3(sec.BaseCenter.X, baseY + 1.5f, sec.BaseCenter.Z),
            Vector3.Up,
            spreadRadius: MathF.Max(halfX, halfZ) * 0.95f,
            count: Math.Clamp((fromFloors - toFloors) * 10, 14, 34),
            minSpeed: 4.5f,
            maxSpeed: 13.0f,
            rubbleFloorY: floorY,
            includeLargeSlabs: true);
    }

    private void ConfigureRigFloorsForCollapseStart(DamagedSectionRig rig, SectionVisual sec, byte fromFloors, byte toFloors)
    {
        int total = sec.Profile.FloorsTotal;
        int standing = Math.Clamp((int)fromFloors, 0, total);
        int target = Math.Clamp((int)toFloors, 0, standing);

        for (int f = 0; f < rig.MaxFloors; f++)
        {
            bool visible = f < standing;
            bool collapsing = visible && f >= target;
            bool breached = visible && (collapsing || ((sec.ObservedBreachMask & (1 << f)) != 0) || (target > 0 && f == target - 1));
            float y = f * sec.Profile.FloorHeight;

            rig.IntactFloors[f].Position = new Vector3(0f, y, 0f);
            rig.IntactFloors[f].Rotation = Vector3.Zero;
            rig.IntactFloors[f].Scale = sec.FloorScale;
            rig.IntactFloors[f].Visible = visible && !breached;

            rig.BreachedFloors[f].Position = new Vector3(0f, y, 0f);
            rig.BreachedFloors[f].Rotation = Vector3.Zero;
            rig.BreachedFloors[f].Scale = sec.FloorScale;
            rig.BreachedFloors[f].Visible = breached;
        }

        bool hadRoof = standing >= total;
        rig.RoofNode.Position = new Vector3(0f, total * sec.Profile.FloorHeight, 0f);
        rig.RoofNode.Rotation = Vector3.Zero;
        rig.RoofNode.Scale = new Vector3(sec.FloorScale.X, 1f, sec.FloorScale.Z);
        rig.RoofNode.Visible = hadRoof;

        // Pre-position the underlying ruin skeleton / jagged cap (revealed as soon as upper stories drop)
        rig.JaggedCapNode.Position = new Vector3(0f, target * sec.Profile.FloorHeight, 0f);
        rig.JaggedCapNode.Rotation = sec.CapMirrorSign < 0f ? new Vector3(0f, MathF.PI, 0f) : Vector3.Zero;
        rig.JaggedCapNode.Scale = sec.FloorScale;
        rig.JaggedCapNode.Visible = false;

        rig.RubbleNodeA.Scale = sec.RubbleScale;
        rig.RubbleNodeB.Scale = sec.RubbleScale;
        rig.RubbleNodeA.Visible = false;
        rig.RubbleNodeB.Visible = false;
    }

    private void AdvanceCollapseTransition(int secIdx, SectionVisual sec, float dt)
    {
        DamagedSectionRig? rig = sec.ActiveRig;
        if (rig is null)
        {
            sec.AnimatingCollapse = false;
            ApplySettledVisualState(secIdx, sec);
            return;
        }

        sec.CollapseElapsed += dt;
        float fh = sec.Profile.FloorHeight;
        int total = sec.Profile.FloorsTotal;
        int fromFloors = Math.Clamp((int)sec.CollapseFromFloors, 0, total);
        int toFloors = Math.Clamp((int)sec.CollapseToFloors, 0, fromFloors);
        float targetBaseY = toFloors == 0 ? sec.Profile.RubbleHeight * 0.35f : toFloors * fh;

        // Phase 1 (0 .. 0.16 s): violent structural fracture & initial downward lurch
        if (sec.CollapseElapsed < CollapsePreBreakSec)
        {
            float t = sec.CollapseElapsed / CollapsePreBreakSec;
            float shakeX = MathF.Sin(sec.CollapseElapsed * 68f) * 0.20f;
            float shakeZ = MathF.Cos(sec.CollapseElapsed * 59f) * 0.16f;
            rig.Root.Position = sec.BaseCenter + new Vector3(shakeX, 0f, shakeZ);

            // Slight lurch on the failing stories right before free-fall begins
            float lurch = 0.28f * t * t;
            for (int f = toFloors; f < fromFloors; f++)
            {
                MeshInstance3D node = rig.BreachedFloors[f];
                node.Position = new Vector3(0f, f * fh - lurch, 0f);
                node.Rotation = new Vector3(0f, 0f, sec.CollapseTiltSign * 0.025f * t);
            }
            if (fromFloors >= total && rig.RoofNode.Visible)
            {
                rig.RoofNode.Position = new Vector3(0f, total * fh - lurch, 0f);
                rig.RoofNode.Rotation = new Vector3(0f, 0f, sec.CollapseTiltSign * 0.028f * t);
            }
            return;
        }

        // Reveal the charred ruin skeleton / jagged top cap underneath the falling stories
        if (!sec.CollapseSwapped)
        {
            sec.CollapseSwapped = true;
            if (toFloors == 0)
            {
                rig.RubbleNodeA.Visible = !sec.UseRubbleVariantB;
                rig.RubbleNodeB.Visible = sec.UseRubbleVariantB;
                rig.JaggedCapNode.Visible = false;
            }
            else
            {
                rig.JaggedCapNode.Visible = true;
                rig.RubbleNodeA.Visible = false;
                rig.RubbleNodeB.Visible = false;
            }
        }

        // Phase 2 (0.16 .. 1.24 s): cascading gravity pancake collapse with floor tilt, crush, and ground dust surge
        float fallElapsed = sec.CollapseElapsed - CollapsePreBreakSec;
        if (sec.CollapseElapsed < CollapseFallEndSec)
        {
            float baseShake = 0.12f * MathF.Max(0f, 1f - fallElapsed / (CollapseFallEndSec - CollapsePreBreakSec));
            rig.Root.Position = sec.BaseCenter + new Vector3(
                MathF.Sin(sec.CollapseElapsed * 48f) * baseShake,
                0f,
                MathF.Cos(sec.CollapseElapsed * 41f) * baseShake * 0.8f);

            bool anyStillFalling = false;
            for (int f = toFloors; f < fromFloors; f++)
            {
                int cascadeIdx = f - toFloors;
                float localT = MathF.Max(0f, fallElapsed - cascadeIdx * CollapseFloorCascadeDelaySec);
                float startY = f * fh - 0.28f;
                float dropDist = MathF.Max(0.5f, startY - targetBaseY);
                float impactTime = MathF.Sqrt(2f * dropDist / CollapseGravity);

                MeshInstance3D node = rig.BreachedFloors[f];
                if (localT < impactTime)
                {
                    anyStillFalling = true;
                    float curY = startY - 0.5f * CollapseGravity * localT * localT;
                    float progress = Math.Clamp(localT / MathF.Max(0.08f, impactTime), 0f, 1f);
                    float tiltZ = sec.CollapseTiltSign * (0.045f + cascadeIdx * 0.024f) * progress;
                    float tiltX = ((f & 1) == 0 ? 1f : -1f) * (0.032f + cascadeIdx * 0.012f) * progress;
                    float driftX = sec.CollapseTiltSign * (0.28f + cascadeIdx * 0.14f) * progress * progress;

                    node.Visible = true;
                    node.Position = new Vector3(driftX, curY, 0f);
                    node.Rotation = new Vector3(tiltX, 0f, tiltZ);
                    node.Scale = sec.FloorScale;
                }
                else
                {
                    // Trigger one-shot per-floor impact dust surge + heavy slab ejection when story hits the pile
                    uint bit = 1u << f;
                    if ((sec.CollapseFloorImpactMask & bit) == 0u)
                    {
                        sec.CollapseFloorImpactMask |= bit;
                        SpawnFloorImpactSurge(sec, f, toFloors, targetBaseY);
                    }

                    float crushT = (localT - impactTime) / CollapseCrushDurationSec;
                    if (crushT < 1f)
                    {
                        anyStillFalling = true;
                        float scaleY = sec.FloorScale.Y * MathF.Max(0.18f, 1f - 0.82f * crushT);
                        float tiltZ = sec.CollapseTiltSign * (0.055f + cascadeIdx * 0.025f);
                        node.Visible = true;
                        node.Position = new Vector3(sec.CollapseTiltSign * (0.28f + cascadeIdx * 0.14f), targetBaseY - 0.25f * crushT, 0f);
                        node.Rotation = new Vector3(0f, 0f, tiltZ);
                        node.Scale = new Vector3(sec.FloorScale.X * (1f + 0.04f * crushT), scaleY, sec.FloorScale.Z * (1f + 0.04f * crushT));
                    }
                    else
                    {
                        node.Visible = false;
                        node.Scale = sec.FloorScale;
                        node.Rotation = Vector3.Zero;
                    }
                }
            }

            // Roof cap pancakes down right on top of the highest falling story
            if (fromFloors >= total)
            {
                int roofCascadeIdx = Math.Max(0, fromFloors - toFloors);
                float localT = MathF.Max(0f, fallElapsed - roofCascadeIdx * CollapseFloorCascadeDelaySec);
                float startY = total * fh - 0.28f;
                float dropDist = MathF.Max(0.5f, startY - (targetBaseY + 0.45f));
                float impactTime = MathF.Sqrt(2f * dropDist / CollapseGravity);

                if (localT < impactTime)
                {
                    anyStillFalling = true;
                    float curY = startY - 0.5f * CollapseGravity * localT * localT;
                    float progress = Math.Clamp(localT / MathF.Max(0.08f, impactTime), 0f, 1f);
                    rig.RoofNode.Visible = true;
                    rig.RoofNode.Position = new Vector3(sec.CollapseTiltSign * 0.55f * progress * progress, curY, 0f);
                    rig.RoofNode.Rotation = new Vector3(-0.04f * progress, 0f, sec.CollapseTiltSign * 0.14f * progress);
                }
                else
                {
                    uint roofBit = 1u << 15;
                    if ((sec.CollapseFloorImpactMask & roofBit) == 0u)
                    {
                        sec.CollapseFloorImpactMask |= roofBit;
                        SpawnFloorImpactSurge(sec, total, toFloors, targetBaseY);
                    }
                    float crushT = (localT - impactTime) / CollapseCrushDurationSec;
                    if (crushT < 1f)
                    {
                        anyStillFalling = true;
                        rig.RoofNode.Visible = true;
                        rig.RoofNode.Position = new Vector3(sec.CollapseTiltSign * 0.55f, targetBaseY + 0.35f * (1f - crushT), 0f);
                        rig.RoofNode.Scale = new Vector3(sec.FloorScale.X, MathF.Max(0.20f, 1f - 0.80f * crushT), sec.FloorScale.Z);
                    }
                    else
                    {
                        rig.RoofNode.Visible = false;
                        rig.RoofNode.Scale = new Vector3(sec.FloorScale.X, 1f, sec.FloorScale.Z);
                        rig.RoofNode.Rotation = Vector3.Zero;
                    }
                }
            }

            if (anyStillFalling)
            {
                return;
            }
            // All stories finished collapsing early (e.g. single-floor drop): fast-forward cleanly to settle phase
            sec.CollapseElapsed = MathF.Max(sec.CollapseElapsed, CollapseFallEndSec);
            ConfigureRigFloors(rig, sec, sec.CollapseToFloors);
        }

        // Phase 3 (1.24 .. 1.52 s): residual settling vibration and dark fire smoke billowing from the fresh ruins
        if (sec.CollapseElapsed < CollapseTotalDurationSec)
        {
            float settleT = (sec.CollapseElapsed - CollapseFallEndSec) / (CollapseTotalDurationSec - CollapseFallEndSec);
            float amp = 0.06f * (1f - settleT);
            rig.Root.Position = sec.BaseCenter + new Vector3(MathF.Sin(sec.CollapseElapsed * 40f) * amp, 0f, 0f);
            return;
        }

        rig.Root.Position = sec.BaseCenter;
        sec.AnimatingCollapse = false;
        ApplySettledVisualState(secIdx, sec);
    }

    private void SpawnFloorImpactSurge(SectionVisual sec, int floorIndex, int toFloors, float localTargetY)
    {
        float halfX = (sec.Bounds.MaxX - sec.Bounds.MinX) * 0.48f;
        float halfZ = (sec.Bounds.MaxZ - sec.Bounds.MinZ) * 0.48f;
        float impactWorldY = sec.BaseCenter.Y + localTargetY;

        // Ground-hugging radial concrete dust base surge expanding outward on each floor pancake impact
        int surgePuffs = toFloors == 0 ? 6 : 4;
        for (int p = 0; p < surgePuffs; p++)
        {
            float a = p * (MathF.Tau / surgePuffs) + floorIndex * 0.73f + sec.Id.Value * 0.29f;
            float cx = MathF.Cos(a);
            float sz = MathF.Sin(a);
            Vector3 pos = new(
                sec.BaseCenter.X + cx * halfX * 0.85f,
                impactWorldY + 0.8f + (p % 2) * 0.6f,
                sec.BaseCenter.Z + sz * halfZ * 0.85f);
            Vector3 vel = new(cx * (5.2f + (p % 3) * 1.4f), 1.0f + (p % 2) * 0.7f, sz * (5.2f + (p % 3) * 1.4f));
            SpawnDustPuff(
                pos,
                vel,
                startScale: 2.8f,
                endScale: 10.6f,
                lifetime: 3.6f,
                peakAlpha: 0.76f,
                baseColor: ConcreteDustColor,
                verticalAccel: -0.22f);
        }

        // Dark charred smoke column rising from the crushed interior
        SpawnDustPuff(
            new Vector3(sec.BaseCenter.X + ((floorIndex & 1) == 0 ? -1.8f : 1.8f), impactWorldY + 1.4f, sec.BaseCenter.Z),
            new Vector3(((floorIndex & 1) == 0 ? -0.6f : 0.6f), 2.4f, 0.5f),
            startScale: 2.2f,
            endScale: 7.4f,
            lifetime: 4.2f,
            peakAlpha: 0.64f,
            baseColor: DarkFireSmokeColor,
            verticalAccel: 0.45f);

        // Eject tumbling precast slabs and rubble chunks at the exact instant the story impacts
        _debrisPool.SpawnBurst(
            new Vector3(sec.BaseCenter.X, impactWorldY + 1.1f, sec.BaseCenter.Z),
            Vector3.Up,
            spreadRadius: MathF.Max(halfX, halfZ) * 0.92f,
            count: toFloors == 0 ? 12 : 8,
            minSpeed: 3.8f,
            maxSpeed: 11.5f,
            rubbleFloorY: sec.BaseCenter.Y + (toFloors == 0 ? sec.Profile.RubbleHeight * 0.6f : localTargetY * 0.35f),
            includeLargeSlabs: true);
    }

    private void AdvanceSmolderingSmoke(SectionVisual sec, float dt)
    {
        sec.SmolderRemainingSec -= dt;
        sec.SmolderCooldownSec -= dt;
        if (sec.SmolderCooldownSec > 0f || sec.SmolderRemainingSec <= 0f)
            return;

        // Deterministic gentle smoldering smoke rising out of burnt-out windows and collapsed ruin skeletons (0 B alloc)
        int tickSeed = (int)(sec.SmolderRemainingSec * 7f) + sec.Id.Value * 13;
        sec.SmolderCooldownSec = 0.65f + (tickSeed & 3) * 0.14f;

        float smokeY = sec.BaseCenter.Y + (sec.ObservedFloorsStanding == 0
            ? sec.Profile.RubbleHeight + 0.6f
            : MathF.Max(1, sec.ObservedFloorsStanding) * sec.Profile.FloorHeight - 0.8f);
        float offX = ((tickSeed % 5) - 2) * 1.9f;
        float offZ = (((tickSeed / 3) % 3) - 1) * 1.8f;
        float strength = Math.Clamp(sec.SmolderRemainingSec / 6.0f, 0.25f, 1.0f);

        SpawnDustPuff(
            new Vector3(sec.BaseCenter.X + offX, smokeY, sec.BaseCenter.Z + offZ),
            new Vector3(0.55f + (tickSeed & 1) * 0.35f, 1.65f, -0.35f),
            startScale: 1.3f,
            endScale: 5.4f,
            lifetime: 3.8f,
            peakAlpha: 0.42f * strength,
            baseColor: DarkFireSmokeColor,
            verticalAccel: 0.38f);
    }

    private void ConfigureRigFloors(DamagedSectionRig rig, SectionVisual sec, byte standingFloors)
    {
        int total = sec.Profile.FloorsTotal;
        int standing = Math.Clamp((int)standingFloors, 0, total);

        if (standing == 0)
        {
            for (int f = 0; f < rig.MaxFloors; f++)
            {
                rig.IntactFloors[f].Visible = false;
                rig.BreachedFloors[f].Visible = false;
            }
            rig.JaggedCapNode.Visible = false;
            rig.RoofNode.Visible = false;
            rig.RubbleNodeA.Scale = sec.RubbleScale;
            rig.RubbleNodeB.Scale = sec.RubbleScale;
            rig.RubbleNodeA.Visible = !sec.UseRubbleVariantB;
            rig.RubbleNodeB.Visible = sec.UseRubbleVariantB;
            return;
        }

        for (int f = 0; f < rig.MaxFloors; f++)
        {
            bool inProfile = f < total;
            bool visible = inProfile && f < standing;
            // Topmost surviving floor of a partially collapsed shell always shows battle damage
            bool breached = visible && (((sec.ObservedBreachMask & (1 << f)) != 0) || (standing < total && f == standing - 1));
            float y = f * sec.Profile.FloorHeight;

            rig.IntactFloors[f].Position = new Vector3(0f, y, 0f);
            rig.IntactFloors[f].Rotation = Vector3.Zero;
            rig.IntactFloors[f].Scale = sec.FloorScale;
            rig.IntactFloors[f].Visible = visible && !breached;

            rig.BreachedFloors[f].Position = new Vector3(0f, y, 0f);
            rig.BreachedFloors[f].Rotation = Vector3.Zero;
            rig.BreachedFloors[f].Scale = sec.FloorScale;
            rig.BreachedFloors[f].Visible = breached;
        }

        // Intact 5-story height keeps Roof_Cap; partially collapsed shells get asymmetric Top_Jagged_Cap!
        bool hasIntactRoof = standing >= total;
        rig.RoofNode.Position = new Vector3(0f, total * sec.Profile.FloorHeight, 0f);
        rig.RoofNode.Rotation = Vector3.Zero;
        rig.RoofNode.Scale = new Vector3(sec.FloorScale.X, 1f, sec.FloorScale.Z);
        rig.RoofNode.Visible = hasIntactRoof;

        rig.JaggedCapNode.Position = new Vector3(0f, standing * sec.Profile.FloorHeight, 0f);
        rig.JaggedCapNode.Rotation = sec.CapMirrorSign < 0f ? new Vector3(0f, MathF.PI, 0f) : Vector3.Zero;
        rig.JaggedCapNode.Scale = new Vector3(sec.FloorScale.X, sec.FloorScale.Y, sec.FloorScale.Z);
        rig.JaggedCapNode.Visible = !hasIntactRoof;

        rig.RubbleNodeA.Visible = false;
        rig.RubbleNodeB.Visible = false;
    }

    private void ApplySettledVisualState(int secIdx, SectionVisual sec)
    {
        if (sec.ObservedFloorsStanding >= sec.Profile.FloorsTotal && sec.ObservedBreachMask == 0)
        {
            ReleaseDamagedRig(sec);
            RemoveFromRubbleBatch(sec);
            AddToIntactBatch(secIdx, sec);
            return;
        }

        if (sec.ObservedFloorsStanding == 0)
        {
            ReleaseDamagedRig(sec);
            RemoveFromIntactBatch(sec);
            AddToRubbleBatch(secIdx, sec);
            return;
        }

        DamagedSectionRig rig = AcquireDamagedRig(secIdx, sec);
        rig.Root.Position = sec.BaseCenter;
        ConfigureRigFloors(rig, sec, sec.ObservedFloorsStanding);
    }

    internal static Color GetSovietFacadeTint(uint seed) => GetSovietFacadeTint(seed, floors: 5);

    internal static Color GetSovietFacadeTint(uint seed, int floors)
    {
        if (floors <= 2)
        {
            // Civic / public Soviet buildings (House of Culture, school, clinic, univermag)
            return (seed % 3u) switch
            {
                0u => new Color(1.06f, 1.02f, 0.94f, 1.0f), // whitewashed lime-cream stucco
                1u => new Color(1.05f, 0.94f, 0.77f, 1.0f), // warm yellow-ochre civic plaster
                _ => new Color(0.95f, 0.96f, 0.92f, 1.0f),  // pale weathered stone-grey
            };
        }

        if (floors == 3)
        {
            // Older postwar 3-story brick and stucco residential blocks
            return (seed % 4u) switch
            {
                0u => new Color(1.04f, 0.79f, 0.68f, 1.0f), // faded Soviet terracotta brick
                1u => new Color(1.05f, 0.93f, 0.75f, 1.0f), // warm ochre plaster
                2u => new Color(1.01f, 0.88f, 0.78f, 1.0f), // dusty rose-sand stucco
                _ => new Color(0.96f, 0.94f, 0.86f, 1.0f),  // aged cream limestone
            };
        }

        if (floors >= 8)
        {
            // Late-Soviet 9-story Brezhnevka towers and embankment slabs
            return (seed % 5u) switch
            {
                0u => new Color(1.04f, 1.03f, 1.00f, 1.0f), // bright pale precast white-grey
                1u => new Color(0.86f, 0.92f, 0.97f, 1.0f), // cool blue-grey ceramic tile panel
                2u => new Color(1.03f, 0.78f, 0.68f, 1.0f), // red-brick 9-story point tower
                3u => new Color(1.04f, 0.97f, 0.87f, 1.0f), // warm sandy-cream high-rise
                _ => new Color(0.84f, 0.95f, 0.90f, 1.0f),  // pale Soviet mint-turquoise tile
            };
        }

        // Classic 5-story Series 1-464 panel apartments
        return (seed % 6u) switch
        {
            0u => new Color(1.00f, 0.98f, 0.94f, 1.0f), // weathered neutral grey-cream
            1u => new Color(0.88f, 0.91f, 0.95f, 1.0f), // cool precast concrete slate
            2u => new Color(1.04f, 0.96f, 0.84f, 1.0f), // warm sandy-ochre panelka
            3u => new Color(0.85f, 0.95f, 0.90f, 1.0f), // dusty pale mint-turquoise tile
            4u => new Color(0.92f, 0.92f, 0.86f, 1.0f), // aged olive-grey concrete
            _ => new Color(1.01f, 0.91f, 0.82f, 1.0f),  // faded warm beige-brick
        };
    }

    private void AddToIntactBatch(int secIdx, SectionVisual sec)
    {
        if (sec.Mode == VisualMode.IntactBatched && sec.IntactSlots.Length > 0 && sec.IntactSlots[0] >= 0)
            return;

        IntactBucket bucket = _intactBuckets[sec.IntactBucketIndex];
        sec.Mode = VisualMode.IntactBatched;
        sec.BatchSlot = 0;
        _intactBatchedCount++;

        for (int b = 0; b < sec.IntactBayTransforms.Length; b++)
        {
            int slot = bucket.VisibleInstances++;
            bucket.SlotToSection[slot] = secIdx;
            bucket.SlotToBay[slot] = b;
            sec.IntactSlots[b] = slot;

            Transform3D tr = sec.IntactBayTransforms[b];
            for (int lod = 0; lod < 3; lod++)
            {
                bucket.LodMultiMeshes[lod].SetInstanceTransform(slot, tr);
                bucket.LodMultiMeshes[lod].SetInstanceCustomData(slot, sec.FacadeTint);
            }
            if (bucket.Lod0ShadowMultiMesh is not null)
            {
                bucket.Lod0ShadowMultiMesh.SetInstanceTransform(slot, tr);
            }
        }

        for (int lod = 0; lod < 3; lod++)
        {
            bucket.LodMultiMeshes[lod].VisibleInstanceCount = bucket.VisibleInstances;
            bucket.LodInstances[lod].Visible = bucket.VisibleInstances > 0 && lod == _activeLodLevel;
        }
        if (bucket.Lod0ShadowMultiMesh is not null && bucket.Lod0ShadowInstance is not null)
        {
            bucket.Lod0ShadowMultiMesh.VisibleInstanceCount = bucket.VisibleInstances;
            bucket.Lod0ShadowInstance.Visible = bucket.VisibleInstances > 0 && _activeLodLevel == 0;
        }
    }

    private void RemoveFromIntactBatch(SectionVisual sec)
    {
        if (sec.Mode != VisualMode.IntactBatched || sec.IntactSlots.Length == 0 || sec.IntactSlots[0] < 0)
            return;

        IntactBucket bucket = _intactBuckets[sec.IntactBucketIndex];
        _intactBatchedCount--;

        for (int b = 0; b < sec.IntactSlots.Length; b++)
        {
            int slot = sec.IntactSlots[b];
            if (slot < 0) continue;

            int lastSlot = --bucket.VisibleInstances;
            if (slot != lastSlot)
            {
                int movedSecIdx = bucket.SlotToSection[lastSlot];
                int movedBay = bucket.SlotToBay[lastSlot];
                SectionVisual movedSec = _sections[movedSecIdx];
                bucket.SlotToSection[slot] = movedSecIdx;
                bucket.SlotToBay[slot] = movedBay;
                movedSec.IntactSlots[movedBay] = slot;

                Transform3D movedTr = movedSec.IntactBayTransforms[movedBay];
                for (int lod = 0; lod < 3; lod++)
                {
                    bucket.LodMultiMeshes[lod].SetInstanceTransform(slot, movedTr);
                    bucket.LodMultiMeshes[lod].SetInstanceCustomData(slot, movedSec.FacadeTint);
                }
                if (bucket.Lod0ShadowMultiMesh is not null)
                {
                    bucket.Lod0ShadowMultiMesh.SetInstanceTransform(slot, movedTr);
                }
            }

            sec.IntactSlots[b] = -1;
        }

        sec.BatchSlot = -1;
        bool anyVisible = bucket.VisibleInstances > 0;
        for (int lod = 0; lod < 3; lod++)
        {
            bucket.LodMultiMeshes[lod].VisibleInstanceCount = bucket.VisibleInstances;
            bucket.LodInstances[lod].Visible = anyVisible && lod == _activeLodLevel;
        }
        if (bucket.Lod0ShadowMultiMesh is not null && bucket.Lod0ShadowInstance is not null)
        {
            bucket.Lod0ShadowMultiMesh.VisibleInstanceCount = bucket.VisibleInstances;
            bucket.Lod0ShadowInstance.Visible = anyVisible && _activeLodLevel == 0;
        }
    }

    private void AddToRubbleBatch(int secIdx, SectionVisual sec)
    {
        int variant = sec.UseRubbleVariantB ? 1 : 0;
        VisualMode targetMode = variant == 0 ? VisualMode.RubbleBatchedA : VisualMode.RubbleBatchedB;
        if (sec.Mode == targetMode && sec.BatchSlot >= 0)
            return;

        int slot = _rubbleBatchedCounts[variant]++;
        _rubbleSlotToSection[variant][slot] = secIdx;
        sec.Mode = targetMode;
        sec.BatchSlot = slot;

        _rubbleMultiMeshes[variant].SetInstanceTransform(slot, sec.RubbleWorldTransform);
        _rubbleMultiMeshes[variant].VisibleInstanceCount = _rubbleBatchedCounts[variant];
        _rubbleInstances[variant].Visible = true;
    }

    private void RemoveFromRubbleBatch(SectionVisual sec)
    {
        if (sec.Mode is not (VisualMode.RubbleBatchedA or VisualMode.RubbleBatchedB) || sec.BatchSlot < 0)
            return;

        int variant = sec.Mode == VisualMode.RubbleBatchedA ? 0 : 1;
        int slot = sec.BatchSlot;
        int lastSlot = --_rubbleBatchedCounts[variant];
        if (slot != lastSlot)
        {
            int movedSecIdx = _rubbleSlotToSection[variant][lastSlot];
            SectionVisual movedSec = _sections[movedSecIdx];
            _rubbleSlotToSection[variant][slot] = movedSecIdx;
            movedSec.BatchSlot = slot;
            _rubbleMultiMeshes[variant].SetInstanceTransform(slot, movedSec.RubbleWorldTransform);
        }

        sec.BatchSlot = -1;
        _rubbleMultiMeshes[variant].VisibleInstanceCount = _rubbleBatchedCounts[variant];
        _rubbleInstances[variant].Visible = _rubbleBatchedCounts[variant] > 0;
    }

    private DamagedSectionRig AcquireDamagedRig(int secIdx, SectionVisual sec)
    {
        if (sec.ActiveRig is not null)
            return sec.ActiveRig;

        RemoveFromIntactBatch(sec);
        RemoveFromRubbleBatch(sec);

        DamagedSectionRig rig;
        if (_freeRigs.Count > 0)
        {
            int last = _freeRigs.Count - 1;
            rig = _freeRigs[last];
            _freeRigs.RemoveAt(last);
        }
        else
        {
            rig = CreateDamagedRig(secIdx);
        }

        rig.Root.Position = sec.BaseCenter;
        rig.Root.Rotation = new Vector3(0f, sec.YawRad, 0f);
        for (int f = 0; f < rig.MaxFloors; f++)
        {
            rig.IntactFloors[f].Scale = sec.FloorScale;
            rig.BreachedFloors[f].Scale = sec.FloorScale;
            rig.IntactFloors[f].Visible = false;
            rig.BreachedFloors[f].Visible = false;
        }
        rig.JaggedCapNode.Scale = sec.FloorScale;
        rig.JaggedCapNode.Visible = false;
        rig.RoofNode.Scale = new Vector3(sec.FloorScale.X, 1f, sec.FloorScale.Z);
        rig.RoofNode.Visible = false;
        rig.RubbleNodeA.Scale = sec.RubbleScale;
        rig.RubbleNodeA.Visible = false;
        rig.RubbleNodeB.Scale = sec.RubbleScale;
        rig.RubbleNodeB.Visible = false;
        rig.Root.Visible = true;

        sec.Mode = VisualMode.DamagedRig;
        sec.ActiveRig = rig;
        ActiveDamagedRigCount++;
        return rig;
    }

    private void ReleaseDamagedRig(SectionVisual sec)
    {
        if (sec.ActiveRig is null)
            return;

        DamagedSectionRig rig = sec.ActiveRig;
        rig.Root.Visible = false;
        sec.ActiveRig = null;
        ActiveDamagedRigCount--;
        _freeRigs.Add(rig);
    }

    private DamagedSectionRig CreateDamagedRig(int index)
    {
        Node3D rigRoot = new()
        {
            Name = $"DamagedSectionRig_{index}",
            Visible = false
        };
        _root.AddChild(rigRoot);

        int maxFloors = _maxFloorsAcrossSections;
        MeshInstance3D[] intactFloors = new MeshInstance3D[maxFloors];
        MeshInstance3D[] breachedFloors = new MeshInstance3D[maxFloors];

        for (int f = 0; f < maxFloors; f++)
        {
            MeshInstance3D intactMi = new()
            {
                Name = $"FloorIntact_{f}",
                Mesh = f == 0 ? _groundFloorMesh : _midFloorMesh,
                MaterialOverride = _panelkaPbrMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                Visible = false
            };
            rigRoot.AddChild(intactMi);
            intactFloors[f] = intactMi;

            MeshInstance3D breachedMi = new()
            {
                Name = $"FloorBreached_{f}",
                Mesh = _breachedFloorMesh,
                MaterialOverride = _panelkaPbrMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                Visible = false
            };
            rigRoot.AddChild(breachedMi);
            breachedFloors[f] = breachedMi;
        }

        MeshInstance3D jaggedCapMi = new()
        {
            Name = "TopJaggedCap",
            Mesh = _jaggedCapMesh,
            MaterialOverride = _panelkaPbrMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            Visible = false
        };
        rigRoot.AddChild(jaggedCapMi);

        MeshInstance3D roofMi = new()
        {
            Name = "RoofCap",
            Mesh = _roofMesh,
            MaterialOverride = _panelkaPbrMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            Visible = false
        };
        rigRoot.AddChild(roofMi);

        MeshInstance3D rubbleMiA = new()
        {
            Name = "RubbleMoundA",
            Mesh = _rubbleMeshA,
            MaterialOverride = _panelkaPbrMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            Visible = false
        };
        rigRoot.AddChild(rubbleMiA);

        MeshInstance3D rubbleMiB = new()
        {
            Name = "RubbleMoundB",
            Mesh = _rubbleMeshB,
            MaterialOverride = _panelkaPbrMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            Visible = false
        };
        rigRoot.AddChild(rubbleMiB);

        return new DamagedSectionRig
        {
            Root = rigRoot,
            IntactFloors = intactFloors,
            BreachedFloors = breachedFloors,
            JaggedCapNode = jaggedCapMi,
            RoofNode = roofMi,
            RubbleNodeA = rubbleMiA,
            RubbleNodeB = rubbleMiB,
            MaxFloors = maxFloors
        };
    }

    private void SpawnBreachDust(SectionVisual sec, byte newlyBreachedMask)
    {
        for (int f = 0; f < sec.Profile.FloorsTotal; f++)
        {
            if ((newlyBreachedMask & (1 << f)) == 0)
                continue;
            float y = sec.BaseCenter.Y + (f + 0.5f) * sec.Profile.FloorHeight;
            Vector3 center = new(sec.BaseCenter.X, y, sec.BaseCenter.Z);
            SpawnDustPuff(center, Vector3.Up * 1.8f, startScale: 2.2f, endScale: 7.2f, lifetime: 2.1f, peakAlpha: 0.68f);
        }
    }

    private void SpawnDustPuff(
        Vector3 position,
        Vector3 velocity,
        float startScale,
        float endScale,
        float lifetime,
        float peakAlpha = 0.62f,
        Color? baseColor = null,
        float verticalAccel = 0f,
        bool isFlash = false)
    {
        ref DustPuff puff = ref _dustPuffs[_nextDustPuff];
        _nextDustPuff = (_nextDustPuff + 1) % MaxDustPuffs;

        Color col = baseColor ?? ConcreteDustColor;
        puff.Active = true;
        puff.Position = position;
        puff.Velocity = velocity;
        puff.BaseColor = col;
        puff.VerticalAccel = verticalAccel;
        puff.IsFlash = isFlash;
        puff.Age = 0f;
        puff.Lifetime = lifetime;
        puff.StartScale = startScale;
        puff.EndScale = endScale;
        puff.PeakAlpha = peakAlpha;
        puff.Mesh.Position = position;
        puff.Mesh.Scale = new Vector3(startScale, startScale, startScale);
        puff.Mesh.Visible = true;
        puff.Material.SetShaderParameter(PuffIsFlashParam, isFlash ? 1.0f : 0.0f);
        puff.Material.SetShaderParameter(PuffAgeParam, 0.0f);
        puff.Material.SetShaderParameter(PuffColorParam, new Color(col.R, col.G, col.B, peakAlpha));
    }

    private void UpdateDustPuffs(float dt)
    {
        for (int i = 0; i < MaxDustPuffs; i++)
        {
            ref DustPuff puff = ref _dustPuffs[i];
            if (!puff.Active)
                continue;

            puff.Age += dt;
            if (puff.Age >= puff.Lifetime)
            {
                puff.Active = false;
                puff.Mesh.Visible = false;
                continue;
            }

            float t = puff.Age / puff.Lifetime;
            puff.Velocity.Y += puff.VerticalAccel * dt;
            puff.Position += puff.Velocity * dt;
            puff.Velocity *= MathF.Max(0f, 1f - dt * 1.18f);
            float scale = puff.StartScale + (puff.EndScale - puff.StartScale) * MathF.Pow(t, 0.45f);
            float fade = puff.IsFlash
                ? MathF.Max(0f, 1f - t)
                : (t < 0.16f ? 1f : (1f - (t - 0.16f) / 0.84f));
            float alpha = puff.PeakAlpha * fade * fade;

            puff.Mesh.Position = puff.Position;
            puff.Mesh.Scale = new Vector3(scale, scale * (puff.VerticalAccel > 0f ? 0.96f : 0.84f), scale);
            puff.Material.SetShaderParameter(PuffAgeParam, puff.Age);
            puff.Material.SetShaderParameter(PuffColorParam, new Color(puff.BaseColor.R, puff.BaseColor.G, puff.BaseColor.B, alpha));
        }
    }

    internal static ShaderMaterial CreatePanelkaPbrMaterial()
    {
        Shader? shader = GD.Load<Shader>("res://PanelkaPbr.gdshader");
        Texture2D? concAlb = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_albedo.png");
        Texture2D? concNrm = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_normal.png");
        Texture2D? roofAlb = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/roof_tar_albedo.png");
        Texture2D? roofNrm = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/roof_tar_normal.png");
        Texture2D? macro = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");

        ShaderMaterial mat = new() { Shader = shader };
        if (concAlb is not null) mat.SetShaderParameter("concrete_albedo", concAlb);
        if (concNrm is not null) mat.SetShaderParameter("concrete_normal", concNrm);
        if (roofAlb is not null) mat.SetShaderParameter("roof_albedo", roofAlb);
        if (roofNrm is not null) mat.SetShaderParameter("roof_normal", roofNrm);
        if (macro is not null) mat.SetShaderParameter("macro_tex", macro);
        mat.SetShaderParameter("wetness", 0f);
        mat.SetShaderParameter("fog_enabled", false);
        return mat;
    }

    internal readonly record struct PanelkaStoryMeshSet(
        Mesh Lod0,
        Mesh Lod1,
        Mesh Lod2,
        float ReferenceHeight);

    internal static bool TryLoadPanelkaStoryVariants(out Dictionary<int, PanelkaStoryMeshSet> variants)
    {
        variants = [];
        PackedScene? packed = ResourceLoader.Exists(PanelkaAssetPath)
            ? ResourceLoader.Load<PackedScene>(PanelkaAssetPath)
            : null;
        if (packed is null) return false;
        Node3D? sceneRoot = packed.Instantiate<Node3D>();
        if (sceneRoot is null) return false;
        try
        {
            Mesh? lod0Five = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD0");
            Mesh? lod1Five = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD1");
            Mesh? lod2Five = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD2");
            Mesh? ground = ExtractSingleMesh(sceneRoot, "Floor_Ground_Intact");
            Mesh? mid = ExtractSingleMesh(sceneRoot, "Floor_Mid_Intact");
            Mesh? roof = ExtractSingleMesh(sceneRoot, "Roof_Cap");
            if (lod0Five is null || lod1Five is null || lod2Five is null ||
                ground is null || mid is null || roof is null)
            {
                return false;
            }

            const float floorH = 2.75f;
            variants[5] = new PanelkaStoryMeshSet(lod0Five, lod1Five, lod2Five, 5f * floorH);

            // 2-story Soviet civic buildings (school, kindergarten, House of Culture, univermag, clinic):
            // authentic wide ribbon windows, cornice, and entrance portico with ZERO residential balconies.
            Mesh civicLod0 = BuildSovietCivic2StoryMesh(detailed: true);
            Mesh civicLod1 = BuildSovietCivic2StoryMesh(detailed: true);
            Mesh civicLod2 = BuildSovietCivic2StoryMesh(detailed: false);
            variants[2] = new PanelkaStoryMeshSet(civicLod0, civicLod1, civicLod2, 6.30f);

            int[] extraFloors = [3, 9];
            foreach (int floors in extraFloors)
            {
                bool penthouse = floors >= 8;
                Mesh lod0 = BuildStackedPanelkaLod0(ground, mid, roof, floors, floorH, penthouse);
                Mesh lod1 = BuildLightweightPanelkaLod(floors, floorH, includeBalconies: true, includePenthouse: penthouse);
                Mesh lod2 = BuildLightweightPanelkaLod(floors, floorH, includeBalconies: false, includePenthouse: penthouse);
                variants[floors] = new PanelkaStoryMeshSet(lod0, lod1, lod2, floors * floorH);
            }

            return true;
        }
        finally
        {
            sceneRoot.Free();
        }
    }

    internal static Mesh BuildGarageBayMesh()
    {
        // Single Soviet precast concrete garage bay (4.0m wide x 3.2m tall x 6.4m deep)
        // encoded with PanelkaPbr.gdshader vertex color classification (concrete walls, dark metal gates, ruberoid roof).
        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Color> cols = [];
        List<int> idxs = [];

        Color wallCol = new(0.26f, 0.27f, 0.25f, 1.0f);
        Color trimCol = new(0.21f, 0.21f, 0.19f, 1.0f);
        Color roofCol = new(0.05f, 0.05f, 0.05f, 1.0f);
        Color doorCol = new(0.05f, 0.08f, 0.06f, 1.0f); // triggers is_metal painted Soviet steel gate

        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 1.50f, 0f), new Vector3(4.0f, 3.00f, 6.4f), wallCol);
        // Parapet curb + recessed bitumen roof slab
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 3.12f, -3.05f), new Vector3(4.04f, 0.24f, 0.30f), trimCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 3.12f, 3.05f), new Vector3(4.04f, 0.24f, 0.30f), trimCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.87f, 3.12f, 0f), new Vector3(0.30f, 0.24f, 5.80f), trimCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(1.87f, 3.12f, 0f), new Vector3(0.30f, 0.24f, 5.80f), trimCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 3.04f, 0f), new Vector3(3.46f, 0.08f, 5.82f), roofCol);
        // Double steel garage gate on +Z front face
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 1.18f, 3.21f), new Vector3(2.90f, 2.26f, 0.08f), doorCol);
        // Concrete lintel above gate
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 2.44f, 3.23f), new Vector3(3.26f, 0.22f, 0.12f), trimCol);

        return CreateColoredArrayMesh(verts, norms, cols, idxs);
    }

    internal static Mesh BuildSovietBrickHouseMesh(bool hasChimney, bool isSubstation)
    {
        // Authentic Cold War Soviet low-rise brick urban infill (2-story shops/houses, boiler houses
        // with tall brick smokestacks, or 1-story courtyard transformer substations) calibrated to
        // PanelkaPbr.gdshader vertex colors. Includes a -1.4m foundation skirt for sloped ground.
        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Color> cols = [];
        List<int> idxs = [];

        Color wallCol = new(0.32f, 0.24f, 0.19f, 1.0f);
        Color trimCol = new(0.34f, 0.34f, 0.31f, 1.0f);
        Color socleCol = new(0.18f, 0.19f, 0.18f, 1.0f);
        Color glassCol = new(0.016f, 0.030f, 0.044f, 1.0f);
        Color roofCol = new(0.05f, 0.05f, 0.05f, 1.0f);
        Color doorCol = new(0.05f, 0.08f, 0.06f, 1.0f);

        if (isSubstation)
        {
            const float sw = 12.0f;
            const float sd = 10.0f;
            const float sh = 4.5f;
            // Foundation plinth extending -1.2m underground
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, -0.35f, 0f), new Vector3(sw + 0.18f, 1.70f, sd + 0.18f), socleCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, sh * 0.5f, 0f), new Vector3(sw, sh, sd), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, sh + 0.14f, 0f), new Vector3(sw + 0.45f, 0.28f, sd + 0.45f), trimCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, sh + 0.32f, 0f), new Vector3(sw - 0.50f, 0.14f, sd - 0.50f), roofCol);
            // Heavy steel transformer bay doors + louvered vents
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-2.4f, 1.45f, sd * 0.5f + 0.05f), new Vector3(2.4f, 2.5f, 0.10f), doorCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(2.4f, 1.45f, sd * 0.5f + 0.05f), new Vector3(2.4f, 2.5f, 0.10f), doorCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 3.45f, sd * 0.5f + 0.05f), new Vector3(7.6f, 0.55f, 0.10f), doorCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 3.45f, -sd * 0.5f - 0.05f), new Vector3(7.6f, 0.55f, 0.10f), doorCol);
            return CreateColoredArrayMesh(verts, norms, cols, idxs);
        }

        const float w = 24.0f;
        const float d = 13.0f;
        const float h = 7.2f;
        // Grounded plinth skirt (-1.4m to +0.60m)
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, -0.40f, 0f), new Vector3(w + 0.22f, 2.00f, d + 0.22f), socleCol);
        // Main 2-story brick mass
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h * 0.5f, 0f), new Vector3(w, h, d), wallCol);
        // Classic white-plaster Soviet floor belt & overhanging eaves cornice
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 3.55f, 0f), new Vector3(w + 0.24f, 0.24f, d + 0.24f), trimCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 0.12f, 0f), new Vector3(w + 0.56f, 0.28f, d + 0.56f), trimCol);
        // Stepped hipped slate/tar roof profile
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 0.56f, 0f), new Vector3(w - 0.4f, 0.62f, d - 0.4f), roofCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 1.12f, 0f), new Vector3(w - 2.6f, 0.56f, d - 2.4f), roofCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 1.56f, 0f), new Vector3(w - 5.4f, 0.36f, d - 5.0f), roofCol);

        // Front entrance canopy & steel door
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 1.35f, d * 0.5f + 0.05f), new Vector3(2.2f, 2.3f, 0.12f), doorCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 2.68f, d * 0.5f + 0.65f), new Vector3(3.2f, 0.22f, 1.3f), trimCol);

        // Two rows of crisp windows with white sills/lintels on front & rear facades + gable ends
        float[] winXs = [-8.6f, -4.6f, 4.6f, 8.6f];
        for (int f = 0; f < 2; f++)
        {
            float wy = f == 0 ? 1.85f : 5.25f;
            foreach (float wx in winXs)
            {
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(wx, wy, d * 0.5f + 0.04f), new Vector3(2.15f, 1.48f, 0.08f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(wx, wy - 0.80f, d * 0.5f + 0.08f), new Vector3(2.40f, 0.14f, 0.18f), trimCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(wx, wy, -d * 0.5f - 0.04f), new Vector3(2.15f, 1.48f, 0.08f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(wx, wy - 0.80f, -d * 0.5f - 0.08f), new Vector3(2.40f, 0.14f, 0.18f), trimCol);
            }
            if (f == 1)
            {
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, wy, d * 0.5f + 0.04f), new Vector3(2.4f, 1.48f, 0.08f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, wy, -d * 0.5f - 0.04f), new Vector3(2.4f, 1.48f, 0.08f), glassCol);
            }
            foreach (float wz in new[] { -2.8f, 2.8f })
            {
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f - 0.04f, wy, wz), new Vector3(0.08f, 1.42f, 1.65f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f + 0.04f, wy, wz), new Vector3(0.08f, 1.42f, 1.65f), glassCol);
            }
        }

        if (hasChimney)
        {
            // Iconic tapered brick district boiler-house smokestack (+12m above roof)
            float cx = w * 0.30f;
            float cz = -d * 0.20f;
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(cx, h + 3.2f, cz), new Vector3(2.4f, 6.4f, 2.4f), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(cx, h + 8.6f, cz), new Vector3(1.85f, 5.2f, 1.85f), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(cx, h + 13.0f, cz), new Vector3(1.45f, 4.2f, 1.45f), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(cx, h + 11.4f, cz), new Vector3(1.95f, 0.35f, 1.95f), trimCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(cx, h + 15.1f, cz), new Vector3(1.65f, 0.32f, 1.65f), roofCol);
        }

        return CreateColoredArrayMesh(verts, norms, cols, idxs);
    }

    private static ArrayMesh BuildSovietCivic2StoryMesh(bool detailed)
    {
        // Authentic 2-story Soviet civic facade (school, kindergarten, DK, univermag, clinic):
        // taller 3.15 m civic floors, wide classroom/hall windows, concrete cornice & belt course,
        // and wide projecting entrance canopy with zero residential balconies.
        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Color> cols = [];
        List<int> idxs = [];

        const float w = 14.4f;
        const float d = 11.8f;
        const float floorH = 3.15f;
        const float h = 2f * floorH; // 6.30 m walls + parapet

        Color wallCol = new(0.29f, 0.30f, 0.27f, 1.0f);
        Color trimCol = new(0.24f, 0.25f, 0.23f, 1.0f);
        Color socleCol = new(0.20f, 0.21f, 0.19f, 1.0f);
        Color glassCol = new(0.016f, 0.030f, 0.044f, 1.0f);
        Color roofCol = new(0.05f, 0.05f, 0.05f, 1.0f);
        Color doorCol = new(0.05f, 0.08f, 0.06f, 1.0f);

        // Main volume + stone plinth socle
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h * 0.5f, 0f), new Vector3(w, h, d), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 0.28f, 0f), new Vector3(w + 0.16f, 0.56f, d + 0.16f), socleCol);

        // Horizontal concrete belt course between floors + projecting roof cornice + parapet + tar roof
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, floorH, 0f), new Vector3(w + 0.18f, 0.22f, d + 0.18f), trimCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 0.10f, 0f), new Vector3(w + 0.42f, 0.24f, d + 0.42f), trimCol);

        float pH = 0.58f;
        float pY = h + 0.22f + pH * 0.5f;
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, pY, -d * 0.5f + 0.22f), new Vector3(w + 0.12f, pH, 0.44f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, pY, d * 0.5f - 0.22f), new Vector3(w + 0.12f, pH, 0.44f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f + 0.22f, pY, 0f), new Vector3(0.44f, pH, d - 0.88f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f - 0.22f, pY, 0f), new Vector3(0.44f, pH, d - 0.88f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 0.24f, 0f), new Vector3(w - 0.86f, 0.22f, d - 0.86f), roofCol);

        // Wide civic entrance portico on +Z front facade
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 1.25f, d * 0.5f + 0.05f), new Vector3(2.80f, 2.35f, 0.12f), doorCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, 2.66f, d * 0.5f + 0.85f), new Vector3(4.20f, 0.26f, 1.70f), trimCol);
        if (detailed)
        {
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.85f, 1.32f, d * 0.5f + 1.50f), new Vector3(0.28f, 2.64f, 0.28f), trimCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(1.85f, 1.32f, d * 0.5f + 1.50f), new Vector3(0.28f, 2.64f, 0.28f), trimCol);
            // Low civic roof skylight / ventilation block
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 0.72f, -0.4f), new Vector3(4.2f, 0.85f, 2.8f), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 1.18f, -0.4f), new Vector3(4.36f, 0.12f, 2.96f), roofCol);
        }

        // Wide, evenly spaced Soviet school / civic windows on both floors (front +Z and rear -Z)
        float[] bayXs = [-5.1f, -1.7f, 1.7f, 5.1f];
        for (int f = 0; f < 2; f++)
        {
            float wy = f * floorH + 1.68f;
            foreach (float bx in bayXs)
            {
                // Keep ground-floor center clear for the entrance portico on +Z
                bool isFrontEntryBay = f == 0 && MathF.Abs(bx) < 2.2f;
                if (!isFrontEntryBay)
                {
                    AppendColoredBox(verts, norms, cols, idxs, new Vector3(bx, wy, d * 0.5f + 0.03f), new Vector3(2.45f, 1.62f, 0.08f), glassCol);
                    if (detailed)
                    {
                        AppendColoredBox(verts, norms, cols, idxs, new Vector3(bx, wy - 0.88f, d * 0.5f + 0.07f), new Vector3(2.62f, 0.14f, 0.16f), trimCol);
                    }
                }

                // Rear (-Z) facade gets full 4-bay classroom / hall windows on both floors
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(bx, wy, -d * 0.5f - 0.03f), new Vector3(2.45f, 1.62f, 0.08f), glassCol);
                if (detailed)
                {
                    AppendColoredBox(verts, norms, cols, idxs, new Vector3(bx, wy - 0.88f, -d * 0.5f - 0.07f), new Vector3(2.62f, 0.14f, 0.16f), trimCol);
                }
            }

            // Side gable windows (+X and -X)
            if (detailed)
            {
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f + 0.03f, wy, -2.4f), new Vector3(0.08f, 1.62f, 2.6f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f + 0.03f, wy, 2.4f), new Vector3(0.08f, 1.62f, 2.6f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f - 0.03f, wy, -2.4f), new Vector3(0.08f, 1.62f, 2.6f), glassCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f - 0.03f, wy, 2.4f), new Vector3(0.08f, 1.62f, 2.6f), glassCol);
            }
        }

        return CreateColoredArrayMesh(verts, norms, cols, idxs);
    }

    private static ArrayMesh BuildStackedPanelkaLod0(
        Mesh ground,
        Mesh mid,
        Mesh roof,
        int floors,
        float floorH,
        bool includeElevatorPenthouse)
    {
        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Color> cols = [];
        List<int> idxs = [];

        AppendMeshWithYOffset(verts, norms, cols, idxs, ground, 0f);
        for (int f = 1; f < floors; f++)
        {
            AppendMeshWithYOffset(verts, norms, cols, idxs, mid, f * floorH);
        }
        AppendMeshWithYOffset(verts, norms, cols, idxs, roof, floors * floorH);

        if (includeElevatorPenthouse)
        {
            // Authentic Soviet 9-story roof elevator machine room ("liftovaya nadstroyka")
            float deckY = floors * floorH + 0.45f;
            Color conc = new(0.28f, 0.29f, 0.26f, 1.0f);
            Color tar = new(0.05f, 0.05f, 0.05f, 1.0f);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.4f, deckY + 1.25f, -0.4f), new Vector3(4.0f, 2.5f, 4.4f), conc);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.4f, deckY + 2.56f, -0.4f), new Vector3(4.15f, 0.14f, 4.55f), tar);
        }

        return CreateColoredArrayMesh(verts, norms, cols, idxs);
    }

    private static ArrayMesh BuildLightweightPanelkaLod(
        int floors,
        float floorH,
        bool includeBalconies,
        bool includePenthouse)
    {
        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Color> cols = [];
        List<int> idxs = [];

        const float w = 14.4f;
        const float d = 11.8f;
        float h = floors * floorH;

        // Linear vertex colors calibrated directly to panelka_1_464.glb Section_Intact_LOD1
        // so LOD0 -> LOD1 -> LOD2 transitions have zero brightness pop across 2/3/5/9-story blocks.
        Color wallCol = new(0.28f, 0.29f, 0.26f, 1.0f);
        Color balconyCol = new(0.32f, 0.31f, 0.27f, 1.0f);
        Color glassCol = new(0.016f, 0.030f, 0.044f, 1.0f); // triggers is_glass in PanelkaPbr.gdshader
        Color roofCol = new(0.05f, 0.05f, 0.05f, 1.0f);     // triggers is_roof in PanelkaPbr.gdshader
        Color doorCol = new(0.05f, 0.08f, 0.06f, 1.0f);     // triggers is_metal

        // Main slab volume
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h * 0.5f, 0f), new Vector3(w, h, d), wallCol);

        // Roof parapet rim and dark ruberoid deck
        float pH = 0.72f;
        float pY = h + pH * 0.5f;
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, pY, -d * 0.5f + 0.22f), new Vector3(w + 0.12f, pH, 0.44f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, pY, d * 0.5f - 0.22f), new Vector3(w + 0.12f, pH, 0.44f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f + 0.22f, pY, 0f), new Vector3(0.44f, pH, d - 0.88f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f - 0.22f, pY, 0f), new Vector3(0.44f, pH, d - 0.88f), wallCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, h + 0.14f, 0f), new Vector3(w - 0.86f, 0.28f, d - 0.86f), roofCol);

        // Ground-floor entrance canopy and steel door (+Z courtyard facade)
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.8f, 1.05f, d * 0.5f + 0.05f), new Vector3(1.5f, 2.1f, 0.12f), doorCol);
        AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.8f, 2.38f, d * 0.5f + 0.65f), new Vector3(2.4f, 0.22f, 1.3f), balconyCol);

        // Window bands and balconies per floor
        for (int f = 0; f < floors; f++)
        {
            float wy = f * floorH + 1.55f;
            // Front (+Z) and rear (-Z) recessed window strips
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(2.3f, wy, d * 0.5f + 0.03f), new Vector3(8.4f, 1.28f, 0.08f), glassCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-5.1f, wy, d * 0.5f + 0.03f), new Vector3(2.8f, 1.28f, 0.08f), glassCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(0f, wy, -d * 0.5f - 0.03f), new Vector3(12.2f, 1.28f, 0.08f), glassCol);

            // Gable end-wall windows on -X / +X at z = +/-2.7 m matching LOD0
            float endWy = f * floorH + 1.44f;
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f - 0.03f, endWy, -2.7f), new Vector3(0.06f, 1.16f, 0.84f), glassCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-w * 0.5f - 0.03f, endWy, 2.7f), new Vector3(0.06f, 1.16f, 0.84f), glassCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f + 0.03f, endWy, -2.7f), new Vector3(0.06f, 1.16f, 0.84f), glassCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(w * 0.5f + 0.03f, endWy, 2.7f), new Vector3(0.06f, 1.16f, 0.84f), glassCol);

            if (f > 0)
            {
                // Stairwell window above entrance
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.8f, wy - 0.25f, d * 0.5f + 0.04f), new Vector3(1.5f, 1.55f, 0.08f), glassCol);
            }

            if (includeBalconies && f > 0)
            {
                float by = f * floorH + 0.58f;
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(3.6f, by, d * 0.5f + 0.45f), new Vector3(3.1f, 1.05f, 0.90f), balconyCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(-4.2f, by, -d * 0.5f - 0.45f), new Vector3(3.1f, 1.05f, 0.90f), balconyCol);
                AppendColoredBox(verts, norms, cols, idxs, new Vector3(3.4f, by, -d * 0.5f - 0.45f), new Vector3(3.1f, 1.05f, 0.90f), balconyCol);
            }
        }

        if (includePenthouse)
        {
            float deckY = h + 0.28f;
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.4f, deckY + 1.25f, -0.4f), new Vector3(4.0f, 2.5f, 4.4f), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-1.4f, deckY + 2.56f, -0.4f), new Vector3(4.15f, 0.14f, 4.55f), roofCol);
        }
        else if (includeBalconies)
        {
            // Roof vent stacks
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(2.2f, h + 0.85f, -1.2f), new Vector3(1.2f, 1.15f, 1.6f), wallCol);
            AppendColoredBox(verts, norms, cols, idxs, new Vector3(-3.4f, h + 0.85f, 1.4f), new Vector3(1.1f, 1.15f, 1.4f), wallCol);
        }

        return CreateColoredArrayMesh(verts, norms, cols, idxs);
    }

    private static void AppendMeshWithYOffset(
        List<Vector3> dstVerts,
        List<Vector3> dstNorms,
        List<Color> dstCols,
        List<int> dstIdxs,
        Mesh src,
        float yOffset)
    {
        if (src.GetSurfaceCount() == 0) return;
        using Godot.Collections.Array arrays = src.SurfaceGetArrays(0);
        Vector3[] srcVerts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Vector3[] srcNorms = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        Color[] srcCols = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
        int[] srcIdxs = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();

        int baseVertex = dstVerts.Count;
        bool hasCols = srcCols.Length == srcVerts.Length;
        for (int i = 0; i < srcVerts.Length; i++)
        {
            Vector3 v = srcVerts[i];
            dstVerts.Add(new Vector3(v.X, v.Y + yOffset, v.Z));
            dstNorms.Add(i < srcNorms.Length ? srcNorms[i] : Vector3.Up);
            dstCols.Add(hasCols ? srcCols[i] : Colors.White);
        }

        if (srcIdxs.Length > 0)
        {
            for (int i = 0; i < srcIdxs.Length; i++)
            {
                dstIdxs.Add(baseVertex + srcIdxs[i]);
            }
        }
        else
        {
            for (int i = 0; i < srcVerts.Length; i++)
            {
                dstIdxs.Add(baseVertex + i);
            }
        }
    }

    private static void AppendColoredBox(
        List<Vector3> verts,
        List<Vector3> norms,
        List<Color> cols,
        List<int> idxs,
        Vector3 center,
        Vector3 size,
        Color color)
    {
        float hx = size.X * 0.5f;
        float hy = size.Y * 0.5f;
        float hz = size.Z * 0.5f;

        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            int v0 = verts.Count;
            verts.Add(center + a);
            verts.Add(center + b);
            verts.Add(center + c);
            verts.Add(center + d);
            norms.Add(n);
            norms.Add(n);
            norms.Add(n);
            norms.Add(n);
            cols.Add(color);
            cols.Add(color);
            cols.Add(color);
            cols.Add(color);
            idxs.Add(v0); idxs.Add(v0 + 1); idxs.Add(v0 + 2);
            idxs.Add(v0); idxs.Add(v0 + 2); idxs.Add(v0 + 3);
        }

        // Front (+Z), Back (-Z), Right (+X), Left (-X), Top (+Y), Bottom (-Y) with CW front-face winding (Godot)
        AddQuad(new(-hx, -hy, hz), new(-hx, hy, hz), new(hx, hy, hz), new(hx, -hy, hz), Vector3.Back);
        AddQuad(new(hx, -hy, -hz), new(hx, hy, -hz), new(-hx, hy, -hz), new(-hx, -hy, -hz), Vector3.Forward);
        AddQuad(new(hx, -hy, hz), new(hx, hy, hz), new(hx, hy, -hz), new(hx, -hy, -hz), Vector3.Right);
        AddQuad(new(-hx, -hy, -hz), new(-hx, hy, -hz), new(-hx, hy, hz), new(-hx, -hy, hz), Vector3.Left);
        AddQuad(new(-hx, hy, hz), new(-hx, hy, -hz), new(hx, hy, -hz), new(hx, hy, hz), Vector3.Up);
        AddQuad(new(-hx, -hy, -hz), new(-hx, -hy, hz), new(hx, -hy, hz), new(hx, -hy, -hz), Vector3.Down);
    }

    private static ArrayMesh CreateColoredArrayMesh(
        List<Vector3> verts,
        List<Vector3> norms,
        List<Color> cols,
        List<int> idxs)
    {
        ArrayMesh mesh = new();
        using Godot.Collections.Array surfaceArrays = new();
        surfaceArrays.Resize((int)Mesh.ArrayType.Max);
        surfaceArrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        surfaceArrays[(int)Mesh.ArrayType.Normal] = norms.ToArray();
        surfaceArrays[(int)Mesh.ArrayType.Color] = cols.ToArray();
        surfaceArrays[(int)Mesh.ArrayType.Index] = idxs.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, surfaceArrays);
        return mesh;
    }

    internal static bool TryLoadPanelkaIntactLods(out Mesh? lod0, out Mesh? lod1, out Mesh? lod2)
    {
        lod0 = null;
        lod1 = null;
        lod2 = null;
        PackedScene? packed = ResourceLoader.Exists(PanelkaAssetPath)
            ? ResourceLoader.Load<PackedScene>(PanelkaAssetPath)
            : null;
        if (packed is null) return false;
        Node3D? sceneRoot = packed.Instantiate<Node3D>();
        if (sceneRoot is null) return false;
        try
        {
            lod0 = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD0");
            lod1 = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD1");
            lod2 = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD2");
            return lod0 is not null && lod1 is not null && lod2 is not null;
        }
        finally
        {
            sceneRoot.Free();
        }
    }

    internal void SetWetness(float wetness)
    {
        _panelkaPbrMaterial?.SetShaderParameter("wetness", Math.Clamp(wetness, 0f, 1f));
    }

    internal void TriggerDemoCollapseShowcase(bool midCollapse)
    {
        if (_sections.Length < 4)
            return;

        _demoFreezeReplicaSync = true;

        // Section 0: 3-story war-torn jagged shell with breached mid floor and smoldering smoke
        _sections[0].ObservedFloorsStanding = 3;
        _sections[0].ObservedBreachMask = 0b00110;
        _sections[0].SmolderRemainingSec = 15.0f;
        _sections[0].SmolderCooldownSec = 0.1f;
        ApplySettledVisualState(0, _sections[0]);

        // Section 1: either active cascading mid-collapse or settled charred ruin skeleton A
        _sections[1].UseRubbleVariantB = false;
        _sections[1].ObservedFloorsStanding = 0;
        if (midCollapse)
        {
            BeginDustMaskedCollapse(1, _sections[1], 5, 0);
            for (int step = 0; step < 10; step++)
            {
                AdvanceCollapseTransition(1, _sections[1], 0.055f);
                _debrisPool.Update(0.055f, _geometry.HeightMap);
                UpdateDustPuffs(0.055f);
            }
        }
        else
        {
            _sections[1].SmolderRemainingSec = 16.0f;
            _sections[1].SmolderCooldownSec = 0.05f;
            ApplySettledVisualState(1, _sections[1]);
        }

        // Section 2: settled charred ruin skeleton B with smoldering smoke
        _sections[2].UseRubbleVariantB = true;
        _sections[2].ObservedFloorsStanding = 0;
        _sections[2].SmolderRemainingSec = 16.0f;
        _sections[2].SmolderCooldownSec = 0.12f;
        ApplySettledVisualState(2, _sections[2]);

        // Section 3: 2-story shattered shell with asymmetric Top_Jagged_Cap
        _sections[3].ObservedFloorsStanding = 2;
        _sections[3].ObservedBreachMask = 0b00010;
        _sections[3].SmolderRemainingSec = 12.0f;
        _sections[3].SmolderCooldownSec = 0.18f;
        ApplySettledVisualState(3, _sections[3]);

        if (!midCollapse)
        {
            for (int step = 0; step < 18; step++)
            {
                for (int s = 0; s < 4; s++) AdvanceSmolderingSmoke(_sections[s], 0.08f);
                UpdateDustPuffs(0.08f);
            }
        }
    }

    internal void AttachFogOfWar(FogOfWarView? fog, Vector2 mapSize)
    {
        if (_fogOverlay is not null && _fogEnabledHandler is not null)
        {
            _fogOverlay.EnabledChanged -= _fogEnabledHandler;
        }
        _fogOverlay = fog;
        _fogEnabledHandler = null;

        if (fog is null)
        {
            SyncFogParameters(null, mapSize, false);
            return;
        }

        SyncFogParameters(fog.Texture, mapSize, fog.IsEnabled);
        _fogEnabledHandler = SetFogEnabled;
        fog.EnabledChanged += _fogEnabledHandler;
    }

    internal void SyncFogParameters(ImageTexture? fogTex, Vector2 mapSize, bool fogEnabled)
    {
        if (_panelkaPbrMaterial is null) return;
        _panelkaPbrMaterial.SetShaderParameter("map_size", mapSize);
        if (fogTex is not null)
        {
            _panelkaPbrMaterial.SetShaderParameter("fog_texture", fogTex);
            _panelkaPbrMaterial.SetShaderParameter("fog_enabled", fogEnabled);
        }
        else
        {
            _panelkaPbrMaterial.SetShaderParameter("fog_enabled", false);
        }
    }

    internal void SetFogEnabled(bool enabled)
    {
        _panelkaPbrMaterial?.SetShaderParameter("fog_enabled", enabled);
    }

    private static bool TryExtractMeshes(
        out Mesh intactLod0,
        out Mesh intactLod1,
        out Mesh intactLod2,
        out Mesh ground,
        out Mesh mid,
        out Mesh breached,
        out Mesh jaggedCap,
        out Mesh roof,
        out Mesh rubbleA,
        out Mesh rubbleB,
        out Mesh? slabA,
        out Mesh? slabB,
        out Mesh? chunkC)
    {
        slabA = null;
        slabB = null;
        chunkC = null;

        PackedScene? packed = ResourceLoader.Exists(PanelkaAssetPath)
            ? ResourceLoader.Load<PackedScene>(PanelkaAssetPath)
            : null;
        if (packed is not null)
        {
            Node3D? sceneRoot = packed.Instantiate<Node3D>();
            if (sceneRoot is not null)
            {
                try
                {
                    Mesh? l0 = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD0");
                    Mesh? l1 = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD1");
                    Mesh? l2 = ExtractSingleMesh(sceneRoot, "Section_Intact_LOD2");
                    Mesh? g = ExtractSingleMesh(sceneRoot, "Floor_Ground_Intact");
                    Mesh? m = ExtractSingleMesh(sceneRoot, "Floor_Mid_Intact");
                    Mesh? b = ExtractSingleMesh(sceneRoot, "Floor_Breached");
                    Mesh? jc = ExtractSingleMesh(sceneRoot, "Top_Jagged_Cap");
                    Mesh? rf = ExtractSingleMesh(sceneRoot, "Roof_Cap");
                    Mesh? rbA = ExtractSingleMesh(sceneRoot, "Rubble_Mound");
                    Mesh? rbB = ExtractSingleMesh(sceneRoot, "Rubble_Mound_B");
                    slabA = ExtractSingleMesh(sceneRoot, "Debris_Slab_A");
                    slabB = ExtractSingleMesh(sceneRoot, "Debris_Slab_B");
                    chunkC = ExtractSingleMesh(sceneRoot, "Debris_Chunk_C");

                    if (l0 is not null && l1 is not null && l2 is not null &&
                        g is not null && m is not null && b is not null && jc is not null &&
                        rf is not null && rbA is not null && rbB is not null)
                    {
                        intactLod0 = l0;
                        intactLod1 = l1;
                        intactLod2 = l2;
                        ground = g;
                        mid = m;
                        breached = b;
                        jaggedCap = jc;
                        roof = rf;
                        rubbleA = rbA;
                        rubbleB = rbB;
                        return true;
                    }
                }
                finally
                {
                    sceneRoot.QueueFree();
                }
            }
        }

        Mesh fullFallback = CreateFallbackMesh(new Vector3(ReferenceWidth, ReferenceFloorHeight * 5f, ReferenceDepth), new Color("b3afa4"));
        intactLod0 = fullFallback;
        intactLod1 = fullFallback;
        intactLod2 = fullFallback;
        ground = CreateFallbackMesh(new Vector3(ReferenceWidth, ReferenceFloorHeight, ReferenceDepth), new Color("9f9b90"));
        mid = CreateFallbackMesh(new Vector3(ReferenceWidth, ReferenceFloorHeight, ReferenceDepth), new Color("b3afa4"));
        breached = CreateFallbackMesh(new Vector3(ReferenceWidth * 0.96f, ReferenceFloorHeight * 0.96f, ReferenceDepth * 0.96f), new Color("746f68"));
        jaggedCap = CreateFallbackMesh(new Vector3(ReferenceWidth * 0.92f, 1.4f, ReferenceDepth * 0.92f), new Color("6e6961"));
        roof = CreateFallbackMesh(new Vector3(ReferenceWidth, 0.4f, ReferenceDepth), new Color("47484a"));
        rubbleA = CreateFallbackMesh(new Vector3(ReferenceWidth * 0.96f, ReferenceRubbleHeight, ReferenceDepth * 0.96f), new Color("7d7870"));
        rubbleB = rubbleA;
        return false;
    }

    private static Mesh? ExtractSingleMesh(Node3D root, string moduleName)
    {
        Node? moduleNode = root.FindChild(moduleName, recursive: true, owned: false);
        return moduleNode is not null ? FindFirstMesh(moduleNode) : null;
    }

    private static Mesh? FindFirstMesh(Node node)
    {
        if (node is MeshInstance3D selfMi && selfMi.Mesh is not null)
            return selfMi.Mesh;
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            Mesh? found = FindFirstMesh(node.GetChild(i));
            if (found is not null)
                return found;
        }
        return null;
    }

    private static Mesh CreateFallbackMesh(Vector3 size, Color color)
    {
        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);
        BoxMesh box = new() { Size = size };
        st.AppendFrom(box, 0, new Transform3D(Basis.Identity, new Vector3(0f, size.Y * 0.5f, 0f)));
        ArrayMesh mesh = st.Commit();
        mesh.SurfaceSetMaterial(0, new StandardMaterial3D { AlbedoColor = color, Roughness = 0.90f });
        return mesh;
    }

    internal bool RecordOccupiedWindow(StructureId structureId, Vector3 windowWorldPos)
    {
        if (_disposed || !_idToSection.TryGetValue(structureId, out int idx))
            return false;

        SectionVisual sec = _sections[idx];
        if (sec.ObservedFloorsStanding == 0)
            return false;

        return _facadeDamage.RecordCqbWindowShatter(
            sec.Id,
            sec.BaseCenter,
            sec.YawRad,
            sec.FloorScale,
            sec.Profile.FloorHeight,
            sec.ObservedFloorsStanding,
            sec.ObservedBreachMask,
            windowWorldPos);
    }

    internal bool RecordCqbWindowBurst(StructureId structureId, Vector3 windowWorldPos, Vector3 outNormal, bool isGrenadeFlash)
    {
        if (_disposed || !_idToSection.TryGetValue(structureId, out int idx))
            return false;

        SectionVisual sec = _sections[idx];
        if (sec.ObservedFloorsStanding == 0)
            return false;

        bool shattered = _facadeDamage.RecordCqbWindowShatter(
            sec.Id,
            sec.BaseCenter,
            sec.YawRad,
            sec.FloorScale,
            sec.Profile.FloorHeight,
            sec.ObservedFloorsStanding,
            sec.ObservedBreachMask,
            windowWorldPos);

        if (shattered || isGrenadeFlash)
        {
            _debrisPool.SpawnBurst(
                windowWorldPos,
                outNormal,
                spreadRadius: 0.55f,
                count: isGrenadeFlash ? 8 : 4,
                minSpeed: 2.6f,
                maxSpeed: isGrenadeFlash ? 7.6f : 5.2f,
                rubbleFloorY: sec.BaseCenter.Y,
                includeLargeSlabs: false,
                scaleMultiplier: isGrenadeFlash ? 0.36f : 0.26f);
        }
        return shattered;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_fogOverlay is not null && _fogEnabledHandler is not null)
        {
            _fogOverlay.EnabledChanged -= _fogEnabledHandler;
        }
        _fogOverlay = null;
        _fogEnabledHandler = null;
        _facadeDamage.Dispose();
        _debrisPool.Dispose();
        _soundBank.Dispose();
        if (GodotObject.IsInstanceValid(_root))
        {
            _root.QueueFree();
        }
    }
}
