using System.IO;
using DeadGround.Engine;
using DeadGround.Rules.Ops;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;
using ScaleVehicle = DeadGround.Client.UstyeMapPreview.ScaleVehicle;

namespace DeadGround.Client;

/// <summary>
/// Reusable 3D map presentation for the 5000 x 5000 m Ustye map.
/// Shared between standalone map preview and playable game modes.
/// Generates terrain chunks, water surfaces, roads, bridges, structures, landmarks, and vegetation.
/// </summary>
public partial class UstyeMapView : Node3D, IMapShadowLayers
{
    private readonly UstyePlanData _plan;
    private readonly bool _includeScaleVehicles;
    private readonly bool _skipDestructiblePanelBlocks;
    private readonly float _initialVehicleCameraSize;
    private FogOfWarView? _fogOverlay;

    private Node3D _terrainRoot = null!;
    private Node3D _terrainShadowRoot = null!;
    private Node3D _waterRoot = null!;
    private Node3D _roadsRoot = null!;
    private Node3D _structuresRoot = null!;
    private Node3D _landmarksRoot = null!;
    private Node3D _vegetationRoot = null!;
    private Node3D? _vehiclesRoot;
    private Node3D _contextRoot = null!;

    private Mesh _coniferTreeMesh = null!;
    private Mesh _deciduousTreeMesh = null!;
    private Mesh _coniferLod1Mesh = null!;
    private Mesh _deciduousLod1Mesh = null!;
    private readonly List<MultiMeshInstance3D> _coniferMultiMeshes = [];
    private readonly List<MultiMeshInstance3D> _deciduousMultiMeshes = [];
    private readonly List<MultiMeshInstance3D> _shorelineTreeMultiMeshes = [];
    private readonly List<Vector2> _coniferChunkCenters = [];
    private readonly List<Vector2> _deciduousChunkCenters = [];
    private readonly List<Vector2> _shorelineTreeChunkCenters = [];
    private bool[] _coniferChunkLod1 = [];
    private bool[] _deciduousChunkLod1 = [];
    private bool[] _shorelineTreeChunkLod1 = [];
    private readonly List<GeometryInstance3D> _minorStructureShadowCasters = [];
    private readonly List<MeshInstance3D> _terrainChunks = [];
    private readonly List<MeshInstance3D> _coarseTerrainShadowCasters = [];
    private readonly List<MeshInstance3D> _terrainShadowProxies = [];
    private readonly List<ScaleVehicle> _scaleVehicles = [];

    private ShaderMaterial? _waterMaterial;
    private SubViewport? _reflectionViewport;
    private Camera3D? _reflectionCamera;
    private Godot.Environment? _reflectionEnv;
    private Godot.Environment? _lastSyncedSourceEnv;
    private bool _reflectionEnvDirty = true;
    private Vector3 _lastReflCamPos = new(float.NaN, float.NaN, float.NaN);
    private Vector3 _lastReflCamFwd;
    private int _reflectionIdleFrameCounter;
    private float _lastPlanarStrength = -1f;
    private ShaderMaterial? _asphaltMaterial;
    private ShaderMaterial? _highway4LaneMaterial;
    private ShaderMaterial? _bridgeDeck4LaneMaterial;
    private ShaderMaterial? _bridgeDeck2LaneMaterial;
    private ShaderMaterial? _gravelMaterial;
    private ShaderMaterial? _dirtPathMaterial;
    private ShaderMaterial? _coniferMat;
    private ShaderMaterial? _deciduousMat;
    private ShaderMaterial? _panelkaMaterial;
    private readonly Node3D?[] _panelkaLodRoots = new Node3D?[3];
    private int _panelkaLodLevel;
    private int _panelkaSectionCount;
    private sealed class BridgeVisualState
    {
        internal StructureId Id;
        internal Node3D BridgeRoot = null!;
        internal Vector3 PA;
        internal Vector3 PB;
        internal Vector3 AxisX;
        internal Vector3 AxisY;
        internal Vector3 AxisZ;
        internal Basis DeckBasis;
        internal float Length;
        internal float DeckWidth;
        internal float RoadwayWidth;
        internal float SlabThickness;
        internal float GirderHeight;
        internal float ArchHalfSpan;
        internal bool IsMainHighway;
        internal StandardMaterial3D ConcreteMat = null!;
        internal StandardMaterial3D WetConcreteMat = null!;
        internal StandardMaterial3D SteelMat = null!;
        internal StandardMaterial3D CharredSteelMat = null!;
        internal StandardMaterial3D DarkSteelMat = null!;
        internal ShaderMaterial? RoadMat;
        internal readonly List<Node3D> IntactSpanNodes = [];
        internal readonly List<Node3D> CollapsingArchNodes = [];
        internal readonly Node3D?[] ArchSections = new Node3D?[4];
        internal readonly Vector3[] ArchSectionPivots = new Vector3[4];
        internal Vector3 ArchHingeWest;
        internal Vector3 ArchHingeEast;
        internal BridgeDamageState AppliedState = BridgeDamageState.Intact;
        internal Node3D? DamagedRoot;
        internal Node3D? DestroyedRoot;
        internal Node3D? HingePivotA;
        internal Node3D? HingePivotB;
        internal Node3D? MidWreckNode;
        internal Node3D? WaterFoamRoot;
        internal Basis HingeStartBasisA;
        internal Basis HingeEndBasisA;
        internal Basis HingeStartBasisB;
        internal Basis HingeEndBasisB;
        internal Vector3 MidWreckStartPos;
        internal Vector3 MidWreckEndPos;
        internal Vector3 SplashPosA;
        internal Vector3 SplashPosB;
        internal Vector3 ArchSplashWest;
        internal Vector3 ArchSplashEast;
        internal float CollapseAnimTime = -1f;
        internal bool SecondarySplashFired;
        internal bool ArchSplashWestFired;
        internal bool ArchSplashEastFired;
    }

    private readonly Dictionary<StructureId, BridgeVisualState> _bridgeVisuals = new(8);
    private StandardMaterial3D[]? _bridgeCraterMaterials;
    private ShaderMaterial? _bridgeRuinsFoamMat;
    private int _activeBridgeCollapseCount;
    internal Action<Vector3, Vector3, Vector3, Vector3, int>? OnBridgeCollapseWaterSplash { get; set; }
    private ForestDestructionController? _forestDestruction;
    private Material? _terrainMaterial;
    private Action<bool>? _fogEnabledHandler;
    private bool _vegetationShadowsEnabled = true;
    private bool _terrainShadowsEnabled = true;

    public UstyePlanData Plan => _plan;
    public Node3D TerrainRoot => _terrainRoot;
    public Node3D TerrainShadowRoot => _terrainShadowRoot;
    public Node3D WaterRoot => _waterRoot;
    public Node3D RoadsRoot => _roadsRoot;
    public Node3D StructuresRoot => _structuresRoot;
    public Node3D ContextRoot => _contextRoot;
    public Node3D LandmarksRoot => _landmarksRoot;
    public Node3D VegetationRoot => _vegetationRoot;
    public Node3D? VehiclesRoot => _vehiclesRoot;

    public Mesh ConiferTreeMesh => _coniferTreeMesh;
    public Mesh DeciduousTreeMesh => _deciduousTreeMesh;
    public IReadOnlyList<MultiMeshInstance3D> ConiferMultiMeshes => _coniferMultiMeshes;
    public IReadOnlyList<MultiMeshInstance3D> DeciduousMultiMeshes => _deciduousMultiMeshes;
    public int TotalConiferCount => _coniferMultiMeshes.Sum(m => m.Multimesh?.InstanceCount ?? 0);
    public int TotalDeciduousCount => _deciduousMultiMeshes.Sum(m => m.Multimesh?.InstanceCount ?? 0);
    public IReadOnlyList<ScaleVehicle> ScaleVehicles => _scaleVehicles;
    public int PanelkaSectionCount => _panelkaSectionCount;
    internal ShaderMaterial? PanelkaMaterial => _panelkaMaterial;
    internal ForestDestructionController? ForestDestruction => _forestDestruction;

    public void ProcessForestCombatEvents(ReadOnlySpan<DeadGround.Engine.CombatEventObservation> events, UnitCatalog? catalog = null) =>
        _forestDestruction?.ProcessCombatEvents(events, catalog);

    public void ProcessForestVehicleContacts(ReadOnlySpan<DeadGround.Engine.OwnUnitObservation> ownUnits, UnitCatalog? catalog = null) =>
        _forestDestruction?.ProcessVehicleContacts(ownUnits, catalog);

    public int ApplyForestExplosion(Vector3 worldPos, float radius, float intensity) =>
        _forestDestruction?.ApplyExplosion(worldPos, radius, intensity) ?? 0;

    public void UpdateForest(double delta) => _forestDestruction?.Update(delta);

    public void ResetForestDestruction() => _forestDestruction?.ResetAll();

    public UstyeMapView(UstyePlanData? plan = null, bool includeScaleVehicles = false, float initialVehicleCameraSize = 4500f)
        : this(plan, includeScaleVehicles, null, initialVehicleCameraSize, skipDestructiblePanelBlocks: false)
    {
    }

    internal UstyeMapView(
        UstyePlanData? plan,
        bool includeScaleVehicles,
        FogOfWarView? fogOverlay,
        float initialVehicleCameraSize = 4500f,
        bool skipDestructiblePanelBlocks = false)
    {
        _plan = plan ?? UstyePlanData.Load();
        _includeScaleVehicles = includeScaleVehicles;
        _fogOverlay = fogOverlay;
        _initialVehicleCameraSize = initialVehicleCameraSize;
        _skipDestructiblePanelBlocks = skipDestructiblePanelBlocks;
    }

    private const float UstyeWaterLevel = 2.0f;

    internal void AttachFogOfWar(FogOfWarView fog)
    {
        UnsubscribeFogEvents();
        _fogOverlay = fog;
        SyncFogOverlayAndRoads();
        if (_terrainRoot is not null)
        {
            foreach (Node child in _terrainRoot.GetChildren())
            {
                if (child is MeshInstance3D mesh)
                {
                    mesh.MaterialOverride = fog.Material;
                }
            }
        }
    }

    private void SyncFogOverlayAndRoads()
    {
        if (_fogOverlay is not null)
        {
            _fogOverlay.SetWaterLevel(UstyeWaterLevel);
            _fogOverlay.SetDetailStrength(1.0f);
            SubscribeFogEvents();
        }
        SyncRoadFogParameters();
    }

    private void SubscribeFogEvents()
    {
        UnsubscribeFogEvents();
        if (_fogOverlay is null) return;
        _fogEnabledHandler = enabled =>
        {
            _asphaltMaterial?.SetShaderParameter("fog_enabled", enabled);
            _highway4LaneMaterial?.SetShaderParameter("fog_enabled", enabled);
            _bridgeDeck4LaneMaterial?.SetShaderParameter("fog_enabled", enabled);
            _bridgeDeck2LaneMaterial?.SetShaderParameter("fog_enabled", enabled);
            _gravelMaterial?.SetShaderParameter("fog_enabled", enabled);
            _dirtPathMaterial?.SetShaderParameter("fog_enabled", enabled);
            _coniferMat?.SetShaderParameter("fog_enabled", enabled);
            _deciduousMat?.SetShaderParameter("fog_enabled", enabled);
            _panelkaMaterial?.SetShaderParameter("fog_enabled", enabled);
            _forestDestruction?.SetFogEnabled(enabled);
        };
        _fogOverlay.EnabledChanged += _fogEnabledHandler;
    }

    private void UnsubscribeFogEvents()
    {
        if (_fogOverlay is not null && _fogEnabledHandler is not null)
        {
            _fogOverlay.EnabledChanged -= _fogEnabledHandler;
        }
        _fogEnabledHandler = null;
    }

    private void SyncRoadFogParameters()
    {
        Vector2 mapSize = new(_plan.ExtentX, _plan.ExtentZ);
        bool fogEnabled = _fogOverlay?.IsEnabled ?? false;
        ImageTexture? fogTex = _fogOverlay?.Texture;

        ApplyRoadFog(_asphaltMaterial, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_highway4LaneMaterial, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_bridgeDeck4LaneMaterial, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_bridgeDeck2LaneMaterial, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_gravelMaterial, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_dirtPathMaterial, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_coniferMat, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_deciduousMat, fogTex, mapSize, fogEnabled);
        ApplyRoadFog(_panelkaMaterial, fogTex, mapSize, fogEnabled);
        _forestDestruction?.SyncFogParameters(fogTex, mapSize, fogEnabled);
    }

    private static void ApplyRoadFog(ShaderMaterial? mat, ImageTexture? fogTex, Vector2 mapSize, bool fogEnabled)
    {
        if (mat is null) return;
        mat.SetShaderParameter("map_size", mapSize);
        if (fogTex is not null)
        {
            mat.SetShaderParameter("fog_texture", fogTex);
            mat.SetShaderParameter("fog_enabled", fogEnabled);
        }
        else
        {
            mat.SetShaderParameter("fog_enabled", false);
        }
    }

    public override void _ExitTree()
    {
        UnsubscribeFogEvents();
        if (_reflectionCamera is not null && GodotObject.IsInstanceValid(_reflectionCamera))
        {
            _reflectionCamera.Environment = null;
        }
        _reflectionEnv = null;
        _lastSyncedSourceEnv = null;
        base._ExitTree();
    }

    public void ApplyEnvironmentTints(MaterialTintsSettings tints, float wetness = 0f, string? skyHorizonHex = null)
    {
        _reflectionEnvDirty = true;
        float w = Math.Clamp(wetness, 0f, 1f);
        if (_waterMaterial is not null)
        {
            if (EnvironmentProfile.TryParseHexColor(tints.WaterShallowsHex, out Color shallows))
                _waterMaterial.SetShaderParameter("shallows_color", shallows);
            if (EnvironmentProfile.TryParseHexColor(tints.WaterDeepHex, out Color deep))
                _waterMaterial.SetShaderParameter("deep_color", deep);
            float reflectStrength = Math.Clamp(tints.WaterHorizonReflect, 0f, 1f);
            if (reflectStrength > 0.001f && !string.IsNullOrWhiteSpace(skyHorizonHex) && EnvironmentProfile.TryParseHexColor(skyHorizonHex, out Color skyHorizon))
            {
                _waterMaterial.SetShaderParameter("horizon_reflect_color", skyHorizon);
                _waterMaterial.SetShaderParameter("horizon_reflect_strength", reflectStrength);
            }
            else
            {
                _waterMaterial.SetShaderParameter("horizon_reflect_strength", 0.0f);
            }
            _waterMaterial.SetShaderParameter("rain_ripple", w);
        }
        if (_coniferMat is not null)
        {
            if (EnvironmentProfile.TryParseHexColor(tints.ForestConiferHex, out Color conifer))
            {
                Color lifted = conifer.Lerp(new Color("426d3b"), 0.48f);
                _coniferMat.SetShaderParameter("foliage_tint", lifted);
                _coniferMat.SetShaderParameter("foliage_alt_tint", lifted.Lerp(new Color("567d42"), 0.44f));
                _coniferMat.SetShaderParameter("foliage_autumn_tint", lifted.Lerp(new Color("5e6834"), 0.55f));
            }
            _coniferMat.SetShaderParameter("wetness", w);
        }
        if (_deciduousMat is not null)
        {
            if (EnvironmentProfile.TryParseHexColor(tints.ForestDeciduousHex, out Color deciduous))
            {
                _deciduousMat.SetShaderParameter("foliage_tint", deciduous);
                _deciduousMat.SetShaderParameter("foliage_alt_tint", deciduous.Lerp(new Color("686c30"), 0.44f));
                _deciduousMat.SetShaderParameter("foliage_autumn_tint", deciduous.Lerp(new Color("8f722e"), 0.62f));
            }
            _deciduousMat.SetShaderParameter("wetness", w);
        }
        _forestDestruction?.SetWetness(w);
        _panelkaMaterial?.SetShaderParameter("wetness", w);

        // Procedural road shader applies wet albedo darkening, glistening tire ruts, and feathered shoulders.
        Color gravelColor = EnvironmentProfile.TryParseHexColor(tints.RoadsGravelHex, out Color parsedGravel)
            ? parsedGravel
            : new Color("585246");

        static void ApplyAsphaltTint(ShaderMaterial? mat, Color? asphaltColor, Color gravelCol, float wet)
        {
            if (mat is null) return;
            if (asphaltColor.HasValue)
            {
                mat.SetShaderParameter("base_color", asphaltColor.Value);
            }
            mat.SetShaderParameter("shoulder_color", gravelCol);
            mat.SetShaderParameter("wetness", wet);
        }

        Color? parsedAsphalt = EnvironmentProfile.TryParseHexColor(tints.RoadsAsphaltHex, out Color asphaltHex)
            ? asphaltHex
            : null;
        ApplyAsphaltTint(_asphaltMaterial, parsedAsphalt, gravelColor, w);
        ApplyAsphaltTint(_highway4LaneMaterial, parsedAsphalt, gravelColor, w);
        ApplyAsphaltTint(_bridgeDeck4LaneMaterial, parsedAsphalt, gravelColor, w);
        ApplyAsphaltTint(_bridgeDeck2LaneMaterial, parsedAsphalt, gravelColor, w);
        if (_gravelMaterial is not null)
        {
            _gravelMaterial.SetShaderParameter("base_color", gravelColor);
            _gravelMaterial.SetShaderParameter("shoulder_color", gravelColor * 0.88f);
            _gravelMaterial.SetShaderParameter("wetness", w);
        }
        if (_dirtPathMaterial is not null)
        {
            if (EnvironmentProfile.TryParseHexColor(tints.RoadsDirtHex, out Color dirt))
            {
                _dirtPathMaterial.SetShaderParameter("base_color", dirt);
                _dirtPathMaterial.SetShaderParameter("shoulder_color", dirt * 0.85f);
            }
            _dirtPathMaterial.SetShaderParameter("wetness", w);
        }
        if (EnvironmentProfile.TryParseHexColor(tints.TerrainHex, out Color terrainTint))
        {
            if (_terrainMaterial is StandardMaterial3D stdTerrain)
            {
                stdTerrain.AlbedoColor = terrainTint;
            }
            else if (_terrainMaterial is ShaderMaterial shaderTerrain)
            {
                shaderTerrain.SetShaderParameter("terrain_tint", new Vector3(terrainTint.R, terrainTint.G, terrainTint.B));
                shaderTerrain.SetShaderParameter("terrain_wetness", w);
            }
            if (_fogOverlay is not null)
            {
                _fogOverlay.SetTerrainTint(terrainTint);
                _fogOverlay.SetTerrainWetness(w);
            }
        }
    }

    public override void _Ready()
    {
        if (_terrainRoot is null)
        {
            SetupTerrain();
        }
        SetupWater();
        SetupRoads();
        SetupCrossings();
        SetupStructures();
        SetupLocalContext();
        SetupLandmarkSites();
        SetupVegetation();
        SetupShorelineDetails();
        if (_includeScaleVehicles)
        {
            SetupScaleVehicles();
        }
        SetProcess(_reflectionViewport is not null || DisplayServer.GetName() != "headless");
    }

    public override void _Process(double delta)
    {
        UpdatePlanarWaterReflectionAndVegetationLod();
    }

    private const uint WaterVisualLayer = 1u << 1;
    private const uint ReflectionExcludeLayer = 1u << 2;

    private void SetupPlanarWaterReflection()
    {
        if (_waterMaterial is null || DisplayServer.GetName() == "headless")
        {
            return;
        }

        _reflectionViewport = new SubViewport
        {
            Name = "WaterReflectionViewport",
            Size = new Vector2I(360, 202),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            TransparentBg = false,
            Msaa3D = Viewport.Msaa.Disabled,
            ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled,
            PositionalShadowAtlasSize = 0,
            MeshLodThreshold = 5.0f,
            UseOcclusionCulling = false,
            HandleInputLocally = false
        };
        _reflectionEnv = new Godot.Environment
        {
            SsaoEnabled = false,
            GlowEnabled = false,
            FogEnabled = false,
            VolumetricFogEnabled = false,
            SdfgiEnabled = false
        };
        _reflectionCamera = new Camera3D
        {
            Name = "WaterReflectionCamera",
            Current = true,
            Environment = _reflectionEnv
        };
        _reflectionViewport.AddChild(_reflectionCamera);
        _waterRoot.AddChild(_reflectionViewport);

        _waterMaterial.SetShaderParameter("reflection_texture", _reflectionViewport.GetTexture());
        _waterMaterial.SetShaderParameter("has_planar_reflection", true);
        _waterMaterial.SetShaderParameter("planar_reflection_strength", 0.0f);
        _lastPlanarStrength = 0.0f;
        _reflectionEnvDirty = true;
    }

    private void SyncReflectionEnvironment(Godot.Environment? sourceEnv)
    {
        if (_reflectionEnv is null || sourceEnv is null)
        {
            return;
        }
        if (!_reflectionEnvDirty && ReferenceEquals(sourceEnv, _lastSyncedSourceEnv))
        {
            return;
        }

        _lastSyncedSourceEnv = sourceEnv;
        _reflectionEnvDirty = false;
        _reflectionEnv.BackgroundMode = sourceEnv.BackgroundMode;
        _reflectionEnv.BackgroundColor = sourceEnv.BackgroundColor;
        _reflectionEnv.BackgroundEnergyMultiplier = sourceEnv.BackgroundEnergyMultiplier;
        _reflectionEnv.Sky = sourceEnv.Sky;
        _reflectionEnv.AmbientLightSource = sourceEnv.AmbientLightSource;
        _reflectionEnv.AmbientLightColor = sourceEnv.AmbientLightColor;
        _reflectionEnv.AmbientLightEnergy = sourceEnv.AmbientLightEnergy;
        _reflectionEnv.AmbientLightSkyContribution = sourceEnv.AmbientLightSkyContribution;
        _reflectionEnv.TonemapMode = sourceEnv.TonemapMode;
        _reflectionEnv.TonemapExposure = sourceEnv.TonemapExposure;
        _reflectionEnv.TonemapWhite = sourceEnv.TonemapWhite;
        // Keep reflection pass strictly free of SSAO, Glow, Fog, and Volumetrics for high FPS on Apple M1
        _reflectionEnv.SsaoEnabled = false;
        _reflectionEnv.GlowEnabled = false;
        _reflectionEnv.FogEnabled = false;
        _reflectionEnv.VolumetricFogEnabled = false;
        _reflectionEnv.SdfgiEnabled = false;
    }

    private bool IsWaterNearPoint(float wx, float wz, float maxDistance)
    {
        float maxDistSq = maxDistance * maxDistance;
        NumericsVector2 pt = new(wx, wz);

        NumericsVector2[] river = _plan.RiverSpline;
        for (int i = 0; i < river.Length - 1; i++)
        {
            float d = DistancePointToSegment2D(pt, river[i], river[i + 1]);
            if (d <= maxDistance) return true;
        }

        NumericsVector2[] bay = _plan.BayCoastSpline;
        for (int i = 0; i < bay.Length; i++)
        {
            if (NumericsVector2.DistanceSquared(pt, bay[i]) <= maxDistSq) return true;
        }
        return false;
    }

    private void UpdateVegetationChunkLod(
        List<MultiMeshInstance3D> chunks,
        List<Vector2> centers,
        bool[] lod1State,
        Mesh lod0Mesh,
        Mesh lod1Mesh,
        float focusX,
        float focusZ,
        bool forceLod1,
        bool allowLod0)
    {
        const float EnterLod1DistSq = 500f * 500f;
        const float ExitLod1DistSq = 440f * 440f;
        int count = Math.Min(chunks.Count, Math.Min(centers.Count, lod1State.Length));
        for (int i = 0; i < count; i++)
        {
            MultiMeshInstance3D mmi = chunks[i];
            if (!GodotObject.IsInstanceValid(mmi) || mmi.Multimesh is null) continue;
            bool isLod1 = lod1State[i];
            bool wantLod1;
            if (forceLod1)
            {
                wantLod1 = true;
            }
            else
            {
                float dx = centers[i].X - focusX;
                float dz = centers[i].Y - focusZ;
                float distSq = dx * dx + dz * dz;
                wantLod1 = isLod1
                    ? (!allowLod0 || distSq > ExitLod1DistSq)
                    : (distSq > EnterLod1DistSq);
            }

            if (wantLod1 != isLod1)
            {
                lod1State[i] = wantLod1;
                mmi.Multimesh.Mesh = wantLod1 ? lod1Mesh : lod0Mesh;
            }
        }
    }

    private void UpdatePlanarWaterReflectionAndVegetationLod()
    {
        Viewport? mainVp = GetViewport();
        Camera3D? mainCam = mainVp?.GetCamera3D();
        if (mainVp is null || mainCam is null)
        {
            return;
        }

        Transform3D camT = mainCam.GlobalTransform;
        Vector3 pos = camT.Origin;
        Vector3 fwd = -camT.Basis.Z;

        // Effective altitude above water (accounts for both Perspective height and Orthogonal camera size)
        float effectiveHeight = pos.Y - UstyeWaterLevel;
        if (mainCam.Projection == Camera3D.ProjectionType.Orthogonal)
        {
            effectiveHeight = MathF.Max(effectiveHeight, mainCam.Size * 0.72f);
        }

        // Project camera view ray onto the water plane for distance-based LOD and water-proximity culling
        float lookX = pos.X;
        float lookZ = pos.Z;
        if (fwd.Y < -0.05f)
        {
            float hitT = Math.Clamp((UstyeWaterLevel - pos.Y) / fwd.Y, 0f, 1200f);
            lookX = pos.X + fwd.X * hitT;
            lookZ = pos.Z + fwd.Z * hitT;
        }

        // Zero-allocation distance-based Tree LOD1 (cuts distant forest & wide-zoom triangles ~5x without touching ForestDestructionController)
        bool forceTreeLod1 = effectiveHeight > 205f;
        bool allowTreeLod0 = effectiveHeight < 180f;
        UpdateVegetationChunkLod(_coniferMultiMeshes, _coniferChunkCenters, _coniferChunkLod1, _coniferTreeMesh, _coniferLod1Mesh, lookX, lookZ, forceTreeLod1, allowTreeLod0);
        UpdateVegetationChunkLod(_deciduousMultiMeshes, _deciduousChunkCenters, _deciduousChunkLod1, _deciduousTreeMesh, _deciduousLod1Mesh, lookX, lookZ, forceTreeLod1, allowTreeLod0);
        UpdateVegetationChunkLod(_shorelineTreeMultiMeshes, _shorelineTreeChunkCenters, _shorelineTreeChunkLod1, _deciduousTreeMesh, _deciduousLod1Mesh, lookX, lookZ, forceTreeLod1, allowTreeLod0);

        if (_reflectionViewport is null || _reflectionCamera is null || _waterMaterial is null || !GodotObject.IsInstanceValid(_reflectionViewport))
        {
            return;
        }

        float viewExtent = mainCam.Projection == Camera3D.ProjectionType.Orthogonal
            ? mainCam.Size * 0.85f
            : MathF.Max(140f, effectiveHeight * 1.45f);
        bool nearWater = effectiveHeight < 340f && IsWaterNearPoint(lookX, lookZ, viewExtent + 180f);

        if (!nearWater)
        {
            if (_lastPlanarStrength > 0.001f)
            {
                _waterMaterial.SetShaderParameter("planar_reflection_strength", 0.0f);
                _lastPlanarStrength = 0.0f;
            }
            if (_reflectionViewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
            {
                _reflectionViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }
            return;
        }

        // Smooth fade-out between 200m and 340m height so strategic zoom-out has zero reflection pop
        float targetStrength = Mathf.Clamp((340f - effectiveHeight) / 140f, 0f, 1f);
        if (MathF.Abs(targetStrength - _lastPlanarStrength) > 0.005f)
        {
            _waterMaterial.SetShaderParameter("planar_reflection_strength", targetStrength);
            _lastPlanarStrength = targetStrength;
        }

        if (_reflectionViewport.World3D != mainVp.World3D)
        {
            _reflectionViewport.World3D = mainVp.World3D;
        }

        SyncReflectionEnvironment(mainVp.World3D?.Environment);

        // Adaptive update cadence: immediate on first frame, half-rate during camera pan (FFT wave distortion masks 30Hz seamlessly),
        // and every 4th frame when stationary to cut Apple M1 reflection pass GPU cost by 50-75%.
        bool firstReflFrame = float.IsNaN(_lastReflCamPos.X);
        bool cameraMoved = firstReflFrame ||
            pos.DistanceSquaredTo(_lastReflCamPos) > 0.04f ||
            fwd.Dot(_lastReflCamFwd) < 0.99995f;
        _reflectionIdleFrameCounter++;
        if (!firstReflFrame)
        {
            int interval = _activeBridgeCollapseCount > 0 ? 1 : (cameraMoved ? 2 : 4);
            if ((_reflectionIdleFrameCounter % interval) != 0)
            {
                _reflectionViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                return;
            }
        }

        _lastReflCamPos = pos;
        _lastReflCamFwd = fwd;

        Vector2 vpSize = mainVp.GetVisibleRect().Size;
        if (vpSize.X > 64f && vpSize.Y > 64f)
        {
            // Cap to 360px wide (~0.26x); FFT normal distortion masks quarter-res seamlessly while cutting reflection fill-rate >4x
            float scale = MathF.Min(0.26f, 360f / vpSize.X);
            int targetW = Math.Clamp((int)MathF.Round(vpSize.X * scale), 160, 360);
            int targetH = Math.Clamp((int)MathF.Round(vpSize.Y * scale), 90, 224);
            if (_reflectionViewport.Size.X != targetW || _reflectionViewport.Size.Y != targetH)
            {
                _reflectionViewport.Size = new Vector2I(targetW, targetH);
            }
        }

        // Mirror camera across the flat Ustye water plane (Y = 2.0m) with a right-handed basis (zero inverted winding)
        Vector3 reflPos = new(pos.X, 2f * UstyeWaterLevel - pos.Y, pos.Z);
        Vector3 reflFwd = new Vector3(fwd.X, -fwd.Y, fwd.Z).Normalized();
        Vector3 right = camT.Basis.X;
        Vector3 reflRight = new Vector3(right.X, -right.Y, right.Z).Normalized();
        Vector3 reflZ = -reflFwd;
        Vector3 reflY = reflZ.Cross(reflRight).Normalized();
        reflRight = reflY.Cross(reflZ).Normalized();

        _reflectionCamera.GlobalTransform = new Transform3D(new Basis(reflRight, reflY, reflZ), reflPos);
        _reflectionCamera.Projection = mainCam.Projection;
        _reflectionCamera.Fov = mainCam.Fov;
        _reflectionCamera.Size = mainCam.Size;
        _reflectionCamera.Near = mainCam.Near;
        _reflectionCamera.Far = MathF.Min(mainCam.Far, 650f);
        // Hide water (bit 1) and small ground/shoreline detail clutter (bit 2) from reflection pass
        _reflectionCamera.CullMask = mainCam.CullMask & ~(WaterVisualLayer | ReflectionExcludeLayer);
        _reflectionViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    internal bool IsRiparianChunk(int cx, int cz)
    {
        float minX = cx * 500f;
        float maxX = (cx + 1) * 500f;
        float minZ = cz * 500f;
        float maxZ = (cz + 1) * 500f;

        const float riverPad = 90f;
        foreach (NumericsVector2 p in _plan.RiverSpline)
        {
            if (p.X >= minX - riverPad && p.X <= maxX + riverPad &&
                p.Y >= minZ - riverPad && p.Y <= maxZ + riverPad)
            {
                return true;
            }
        }

        const float bayPad = 90f;
        foreach (NumericsVector2 p in _plan.BayCoastSpline)
        {
            if (p.X >= minX - bayPad && p.X <= maxX + bayPad &&
                p.Y >= minZ - bayPad && p.Y <= maxZ + bayPad)
            {
                return true;
            }
        }

        return false;
    }

    private static float SmoothNoise2D(float x, float z, float frequency)
    {
        float nx = x * frequency;
        float nz = z * frequency;
        float s1 = MathF.Sin(nx * 1.0f + nz * 0.7f);
        float s2 = MathF.Sin(nx * -0.6f + nz * 1.3f + 1.2f);
        float s3 = MathF.Sin(nx * 1.8f - nz * 1.1f + 2.7f);
        return 0.5f + 0.5f * (0.50f * s1 + 0.35f * s2 + 0.15f * s3);
    }

    private float SampleForestFloorAlpha(float wx, float wz)
    {
        // Encodes woodland floor humus/needle-duff mask in terrain vertex alpha (1.0 = open field, <1.0 = forest floor)
        float alpha = 1.0f;
        NumericsVector2 pt = new(wx, wz);
        foreach (UstyePlanData.Region reg in _plan.Regions)
        {
            if (reg.Kind == "dense_forest")
            {
                if (UstyePlanData.PointInPolygon(pt, reg.Polygon))
                {
                    float n = SmoothNoise2D(wx + 73f, wz - 41f, 0.018f);
                    alpha = MathF.Min(alpha, 0.14f + 0.18f * n);
                }
            }
            else if (reg.Kind == "sparse_forest")
            {
                if (UstyePlanData.PointInPolygon(pt, reg.Polygon))
                {
                    float n = SmoothNoise2D(wx - 29f, wz + 67f, 0.016f);
                    alpha = MathF.Min(alpha, 0.46f + 0.24f * n);
                }
            }
        }
        return alpha;
    }

    private Color EvaluateTerrainColor(float wx, float wy, float wz, Vector3 norm, Vector3 lightDir)
    {
        float macro = SmoothNoise2D(wx, wz, 1f / 350f);

        Color coolMeadow = new("3a4a28");
        Color dryRye = new("465031");
        Color richPasture = new("314124");

        Color meadowBase = macro < 0.50f
            ? coolMeadow.Lerp(dryRye, macro / 0.50f)
            : dryRye.Lerp(richPasture, (macro - 0.50f) / 0.50f);

        if (wy > 14f)
        {
            float ridgeFactor = Math.Clamp((wy - 14f) / 26f, 0f, 1f);
            meadowBase = meadowBase.Lerp(new Color("5a5c43"), ridgeFactor);
        }

        // Subtle urban district ground blend (desaturated mowed courtyard turf & compacted verge earth)
        // and industrial gravel yard inside DEPOT-AREA, keeping the riverfront embankment lush green.
        if (wy > 2.6f && wx >= 1740f && wx <= 3740f && wz >= 1890f && wz <= 2950f)
        {
            NumericsVector2 pt = new(wx, wz);
            foreach (UstyePlanData.Region reg in _plan.Regions)
            {
                if (reg.Kind == "urban" && UstyePlanData.PointInPolygon(pt, reg.Polygon))
                {
                    float rDist = UstyePlanData.DistanceToPolyline(pt, _plan.RiverSpline) - _plan.RiverWidth * 0.5f;
                    float inlandBlend = Math.Clamp((rDist - 28f) / 24f, 0f, 1f);
                    float urbanPatch = SmoothNoise2D(wx + 19f, wz - 37f, 0.014f);
                    Color urbanTurf = new Color("474c3b").Lerp(new Color("565445"), urbanPatch);
                    meadowBase = meadowBase.Lerp(urbanTurf, 0.52f * inlandBlend);
                    break;
                }
                if (reg.Id == "DEPOT-AREA" && UstyePlanData.PointInPolygon(pt, reg.Polygon))
                {
                    float yardNoise = SmoothNoise2D(wx - 43f, wz + 23f, 0.022f);
                    Color gravelYard = new Color("5a584c").Lerp(new Color("686457"), yardNoise);
                    meadowBase = meadowBase.Lerp(gravelYard, 0.68f);
                    break;
                }
            }
        }

        float shade = Mathf.Clamp(0.55f + 0.45f * norm.Dot(lightDir), 0.35f, 1.0f);
        float forestAlpha = wy > 2.4f ? SampleForestFloorAlpha(wx, wz) : 1.0f;
        return new Color(meadowBase.R * shade, meadowBase.G * shade, meadowBase.B * shade, forestAlpha);
    }

    private void SetupTerrain()
    {
        _terrainRoot = new Node3D { Name = "TerrainRoot" };
        AddChild(_terrainRoot);
        _terrainShadowRoot = new Node3D { Name = "TerrainShadowRoot" };
        AddChild(_terrainShadowRoot);

        const float chunkSize = 500f;
        int chunkCols = (int)(_plan.ExtentX / chunkSize);
        int chunkRows = (int)(_plan.ExtentZ / chunkSize);

        if (_fogOverlay is not null)
        {
            SyncFogOverlayAndRoads();
            _terrainMaterial = _fogOverlay.Material;
        }
        else
        {
            (_, ShaderMaterial standaloneMat) = FogOfWarView.CreateTerrainShader(
                new Vector2(_plan.ExtentX, _plan.ExtentZ),
                useLambertDiffuse: true,
                fogEnabled: false);
            standaloneMat.SetShaderParameter("water_level", UstyeWaterLevel);
            _terrainMaterial = standaloneMat;
        }

        Vector3 lightDir = new Vector3(-0.55f, 0.75f, -0.35f).Normalized();

        const int proxyStride = 4;
        const int proxyGridSize = 21; // 500m / 25m + 1
        Vector3[]?[] proxyVertsByChunk = new Vector3[]?[chunkCols * chunkRows];
        float[]?[] proxyDropsByChunk = new float[]?[chunkCols * chunkRows];

        for (int cz = 0; cz < chunkRows; cz++)
        {
            for (int cx = 0; cx < chunkCols; cx++)
            {
                bool isFine = IsRiparianChunk(cx, cz);
                float step = isFine ? 6.25f : 25.0f;
                int cellsPerChunk = (int)(chunkSize / step);

                float originX = cx * chunkSize;
                float originZ = cz * chunkSize;

                int vCols = cellsPerChunk + 1;
                int vRows = cellsPerChunk + 1;
                Vector3[] vertices = new Vector3[vCols * vRows];
                Vector3[] normals = new Vector3[vertices.Length];
                Color[] colors = new Color[vertices.Length];
                int[] indices = new int[cellsPerChunk * cellsPerChunk * 6];

                bool coarseWest = isFine && cx > 0 && !IsRiparianChunk(cx - 1, cz);
                bool coarseEast = isFine && cx < chunkCols - 1 && !IsRiparianChunk(cx + 1, cz);
                bool coarseSouth = isFine && cz > 0 && !IsRiparianChunk(cx, cz - 1);
                bool coarseNorth = isFine && cz < chunkRows - 1 && !IsRiparianChunk(cx, cz + 1);

                float[,] heights = new float[vCols, vRows];
                for (int lz = 0; lz <= cellsPerChunk; lz++)
                {
                    float wz = originZ + lz * step;
                    for (int lx = 0; lx <= cellsPerChunk; lx++)
                    {
                        float wx = originX + lx * step;
                        heights[lx, lz] = _plan.SampleTerrainElevation(wx, wz);
                    }
                }

                if (coarseWest)
                {
                    for (int lz = 0; lz <= cellsPerChunk; lz++)
                    {
                        int k = lz / 4;
                        int rem = lz % 4;
                        float y0 = _plan.SampleTerrainElevation(originX, originZ + k * 25f);
                        float y1 = _plan.SampleTerrainElevation(originX, originZ + (k + 1) * 25f);
                        heights[0, lz] = Mathf.Lerp(y0, y1, rem / 4f);
                    }
                }
                if (coarseEast)
                {
                    for (int lz = 0; lz <= cellsPerChunk; lz++)
                    {
                        int k = lz / 4;
                        int rem = lz % 4;
                        float y0 = _plan.SampleTerrainElevation(originX + chunkSize, originZ + k * 25f);
                        float y1 = _plan.SampleTerrainElevation(originX + chunkSize, originZ + (k + 1) * 25f);
                        heights[cellsPerChunk, lz] = Mathf.Lerp(y0, y1, rem / 4f);
                    }
                }
                if (coarseSouth)
                {
                    for (int lx = 0; lx <= cellsPerChunk; lx++)
                    {
                        int k = lx / 4;
                        int rem = lx % 4;
                        float y0 = _plan.SampleTerrainElevation(originX + k * 25f, originZ);
                        float y1 = _plan.SampleTerrainElevation(originX + (k + 1) * 25f, originZ);
                        heights[lx, 0] = Mathf.Lerp(y0, y1, rem / 4f);
                    }
                }
                if (coarseNorth)
                {
                    for (int lx = 0; lx <= cellsPerChunk; lx++)
                    {
                        int k = lx / 4;
                        int rem = lx % 4;
                        float y0 = _plan.SampleTerrainElevation(originX + k * 25f, originZ + chunkSize);
                        float y1 = _plan.SampleTerrainElevation(originX + (k + 1) * 25f, originZ + chunkSize);
                        heights[lx, cellsPerChunk] = Mathf.Lerp(y0, y1, rem / 4f);
                    }
                }

                for (int lz = 0; lz <= cellsPerChunk; lz++)
                {
                    float wz = originZ + lz * step;
                    for (int lx = 0; lx <= cellsPerChunk; lx++)
                    {
                        float wx = originX + lx * step;
                        float wy = heights[lx, lz];
                        int vIdx = lz * vCols + lx;
                        vertices[vIdx] = new Vector3(wx, wy, wz);

                        float hL = lx > 0 ? heights[lx - 1, lz] : _plan.SampleTerrainElevation(wx - step, wz);
                        float hR = lx < cellsPerChunk ? heights[lx + 1, lz] : _plan.SampleTerrainElevation(wx + step, wz);
                        float hD = lz > 0 ? heights[lx, lz - 1] : _plan.SampleTerrainElevation(wx, wz - step);
                        float hU = lz < cellsPerChunk ? heights[lx, lz + 1] : _plan.SampleTerrainElevation(wx, wz + step);
                        Vector3 norm = new Vector3(hL - hR, 2f * step, hD - hU).Normalized();
                        normals[vIdx] = norm;

                        colors[vIdx] = EvaluateTerrainColor(wx, wy, wz, norm, lightDir);
                    }
                }

                int iOffset = 0;
                for (int lz = 0; lz < cellsPerChunk; lz++)
                {
                    for (int lx = 0; lx < cellsPerChunk; lx++)
                    {
                        int a = lz * vCols + lx;
                        int b = a + 1;
                        int c = (lz + 1) * vCols + lx;
                        int d = c + 1;

                        // Contour-aligned diagonal split prevents 6.25m sawtooth stair-stepping on NW-SE riverbanks (0 extra tris)
                        float diffAD = MathF.Abs(heights[lx, lz] - heights[lx + 1, lz + 1]);
                        float diffBC = MathF.Abs(heights[lx + 1, lz] - heights[lx, lz + 1]);
                        if (diffAD < diffBC)
                        {
                            indices[iOffset++] = a;
                            indices[iOffset++] = b;
                            indices[iOffset++] = d;

                            indices[iOffset++] = a;
                            indices[iOffset++] = d;
                            indices[iOffset++] = c;
                        }
                        else
                        {
                            indices[iOffset++] = a;
                            indices[iOffset++] = b;
                            indices[iOffset++] = c;

                            indices[iOffset++] = b;
                            indices[iOffset++] = d;
                            indices[iOffset++] = c;
                        }
                    }
                }

                using Godot.Collections.Array arrays = new();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = vertices;
                arrays[(int)Mesh.ArrayType.Normal] = normals;
                arrays[(int)Mesh.ArrayType.Color] = colors;
                arrays[(int)Mesh.ArrayType.Index] = indices;

                ArrayMesh chunkMesh = new();
                chunkMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);

                MeshInstance3D chunkInstance = new()
                {
                    Name = $"TerrainChunk_{cx}_{cz}",
                    Mesh = chunkMesh,
                    MaterialOverride = _terrainMaterial,
                    CastShadow = isFine
                        ? GeometryInstance3D.ShadowCastingSetting.Off
                        : (_terrainShadowsEnabled
                            ? GeometryInstance3D.ShadowCastingSetting.On
                            : GeometryInstance3D.ShadowCastingSetting.Off)
                };
                _terrainRoot.AddChild(chunkInstance);
                _terrainChunks.Add(chunkInstance);

                if (isFine)
                {
                    int idx = cz * chunkCols + cx;
                    Vector3[] proxyVerts = new Vector3[proxyGridSize * proxyGridSize];
                    for (int pz = 0; pz < proxyGridSize; pz++)
                    {
                        int fz = pz * proxyStride;
                        for (int px = 0; px < proxyGridSize; px++)
                        {
                            int fx = px * proxyStride;
                            proxyVerts[pz * proxyGridSize + px] = vertices[fz * vCols + fx];
                        }
                    }
                    proxyVertsByChunk[idx] = proxyVerts;
                    proxyDropsByChunk[idx] = TerrainView.ComputeConservativeShadowProxyDrops(vertices, vCols, vRows, proxyStride);
                }
                else
                {
                    _coarseTerrainShadowCasters.Add(chunkInstance);
                }
            }
        }

        // Synchronize drop compensations across shared edges between adjacent riparian shadow proxies
        for (int cz = 0; cz < chunkRows; cz++)
        {
            for (int cx = 0; cx < chunkCols - 1; cx++)
            {
                float[]? left = proxyDropsByChunk[cz * chunkCols + cx];
                float[]? right = proxyDropsByChunk[cz * chunkCols + (cx + 1)];
                if (left is null || right is null) continue;
                TerrainView.ReconcileHorizontalEdgeShadowDrops(left, proxyGridSize, proxyGridSize, right, proxyGridSize, proxyGridSize);
            }
        }
        for (int cz = 0; cz < chunkRows - 1; cz++)
        {
            for (int cx = 0; cx < chunkCols; cx++)
            {
                float[]? top = proxyDropsByChunk[cz * chunkCols + cx];
                float[]? bottom = proxyDropsByChunk[(cz + 1) * chunkCols + cx];
                if (top is null || bottom is null) continue;
                TerrainView.ReconcileVerticalEdgeShadowDrops(top, proxyGridSize, proxyGridSize, bottom, proxyGridSize);
            }
        }

        int[] proxyIndices = BuildQuadIndices(proxyGridSize, proxyGridSize);
        Vector3[] proxyNormals = new Vector3[proxyGridSize * proxyGridSize];
        Array.Fill(proxyNormals, Vector3.Up);
        using Godot.Collections.Array proxyArrays = new();
        proxyArrays.Resize((int)Mesh.ArrayType.Max);

        for (int cz = 0; cz < chunkRows; cz++)
        {
            for (int cx = 0; cx < chunkCols; cx++)
            {
                int idx = cz * chunkCols + cx;
                Vector3[]? pVerts = proxyVertsByChunk[idx];
                float[]? pDrops = proxyDropsByChunk[idx];
                if (pVerts is null || pDrops is null) continue;

                for (int i = 0; i < pVerts.Length; i++)
                {
                    if (pDrops[i] > 0f)
                    {
                        pVerts[i] = new Vector3(pVerts[i].X, pVerts[i].Y - pDrops[i], pVerts[i].Z);
                    }
                }

                proxyArrays[(int)Mesh.ArrayType.Vertex] = pVerts;
                proxyArrays[(int)Mesh.ArrayType.Normal] = proxyNormals;
                proxyArrays[(int)Mesh.ArrayType.Index] = proxyIndices;

                ArrayMesh proxyMesh = new();
                proxyMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, proxyArrays);
                MeshInstance3D proxy = new()
                {
                    Name = $"TerrainShadowProxy_{cx}_{cz}",
                    Mesh = proxyMesh,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
                    Visible = _terrainShadowsEnabled
                };
                _terrainShadowRoot.AddChild(proxy);
                _terrainShadowProxies.Add(proxy);
            }
        }
    }

    private void SetupWater()
    {
        _waterRoot = new Node3D { Name = "WaterRoot" };
        AddChild(_waterRoot);

        Shader waterShader = GD.Load<Shader>("res://UstyeWater.gdshader");
        _waterMaterial = new ShaderMaterial
        {
            Shader = waterShader,
            RenderPriority = -65
        };
        if (GD.Load<Texture2D>("res://Assets/Terrain/water_normal.png") is Texture2D waterNorm)
            _waterMaterial.SetShaderParameter("water_normal", waterNorm);
        if (GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png") is Texture2D waterMacro)
            _waterMaterial.SetShaderParameter("macro_tex", waterMacro);

        // Subdivide river spline smoothly (~16m steps) with 2 gentle smoothing passes so bends curve with zero kinks or UV shear
        List<NumericsVector2> denseSpline = [];
        NumericsVector2[] rawSpline = _plan.RiverSpline;
        for (int i = 0; i < rawSpline.Length; i++)
        {
            if (i == 0)
            {
                denseSpline.Add(rawSpline[0]);
                continue;
            }
            NumericsVector2 p0 = rawSpline[i - 1];
            NumericsVector2 p1 = rawSpline[i];
            float segDist = NumericsVector2.Distance(p0, p1);
            int subSteps = Math.Max(1, (int)MathF.Ceiling(segDist / 16f));
            for (int s = 1; s <= subSteps; s++)
            {
                denseSpline.Add(NumericsVector2.Lerp(p0, p1, (float)s / subSteps));
            }
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 1; i < denseSpline.Count - 1; i++)
            {
                denseSpline[i] = (denseSpline[i - 1] + denseSpline[i] * 2f + denseSpline[i + 1]) * 0.25f;
            }
        }

        // Encode signed vertical depth (UstyeWaterLevel - terrainY) into [0..1] for [-0.5m..+1.5m].
        // Using signed depth ensures linear interpolation crosses 0.0m at the exact geometric waterline (zero seam or step).
        static float EncodeSignedWaterDepth(float terrainY) =>
            Math.Clamp(((UstyeWaterLevel - terrainY) + 0.5f) / 2.0f, 0f, 1f);

        // 21 cross-river columns densely concentrated along the shelving shallows and waterline (0.30..0.58 * RiverWidth)
        float[] crossFractions =
        [
            -0.58f, -0.54f, -0.51f, -0.48f, -0.45f, -0.42f, -0.39f, -0.35f, -0.30f, -0.22f,
            0.00f,
            0.22f, 0.30f, 0.35f, 0.39f, 0.42f, 0.45f, 0.48f, 0.51f, 0.54f, 0.58f
        ];
        int cols = crossFractions.Length;
        int splineCount = denseSpline.Count;
        Vector3[] riverVerts = new Vector3[splineCount * cols];
        Vector3[] riverNorms = new Vector3[riverVerts.Length];
        Vector2[] riverUvs = new Vector2[riverVerts.Length];
        Color[] riverColors = new Color[riverVerts.Length];
        int[] riverIndices = new int[(splineCount - 1) * (cols - 1) * 6];

        float cumulativeLength = 0f;

        for (int i = 0; i < splineCount; i++)
        {
            NumericsVector2 curr = denseSpline[i];
            if (i > 0) cumulativeLength += NumericsVector2.Distance(curr, denseSpline[i - 1]);

            NumericsVector2 tangent;
            if (i > 0 && i < splineCount - 1)
            {
                tangent = NumericsVector2.Normalize(denseSpline[i + 1] - denseSpline[i - 1]);
            }
            else if (i < splineCount - 1)
            {
                tangent = NumericsVector2.Normalize(denseSpline[i + 1] - curr);
            }
            else
            {
                tangent = NumericsVector2.Normalize(curr - denseSpline[i - 1]);
            }
            NumericsVector2 normal = new(-tangent.Y, tangent.X);
            float encDirX = tangent.X * 0.5f + 0.5f;
            float encDirY = tangent.Y * 0.5f + 0.5f;

            for (int c = 0; c < cols; c++)
            {
                float offset = crossFractions[c] * _plan.RiverWidth;
                NumericsVector2 pt = curr + normal * offset;
                float terrainY = _plan.SampleTerrainElevation(pt.X, pt.Y);
                float encodedDepth = EncodeSignedWaterDepth(terrainY);

                int vi = i * cols + c;
                riverVerts[vi] = new Vector3(pt.X, UstyeWaterLevel, pt.Y);
                riverNorms[vi] = Vector3.Up;
                // Exact metric spline-aligned coordinates (meters across river, meters downstream along spline -> zero bend shear)
                riverUvs[vi] = new Vector2(offset, cumulativeLength);
                // rg = flow dir, b = 1 for river, a = encoded signed vertical water depth
                riverColors[vi] = new Color(encDirX, encDirY, 1.0f, encodedDepth);
            }
        }

        int rOffset = 0;
        for (int i = 0; i < splineCount - 1; i++)
        {
            for (int c = 0; c < cols - 1; c++)
            {
                int a = i * cols + c;
                int b = a + 1;
                int d = (i + 1) * cols + c;
                int e = d + 1;

                riverIndices[rOffset++] = a;
                riverIndices[rOffset++] = b;
                riverIndices[rOffset++] = d;

                riverIndices[rOffset++] = b;
                riverIndices[rOffset++] = e;
                riverIndices[rOffset++] = d;
            }
        }

        using Godot.Collections.Array riverArrays = new();
        riverArrays.Resize((int)Mesh.ArrayType.Max);
        riverArrays[(int)Mesh.ArrayType.Vertex] = riverVerts;
        riverArrays[(int)Mesh.ArrayType.Normal] = riverNorms;
        riverArrays[(int)Mesh.ArrayType.TexUV] = riverUvs;
        riverArrays[(int)Mesh.ArrayType.Color] = riverColors;
        riverArrays[(int)Mesh.ArrayType.Index] = riverIndices;

        ArrayMesh riverMesh = new();
        riverMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, riverArrays);

        MeshInstance3D riverInstance = new()
        {
            Name = "RiverWater",
            Mesh = riverMesh,
            MaterialOverride = _waterMaterial,
            Layers = WaterVisualLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _waterRoot.AddChild(riverInstance);

        // Subdivided 20m bay grid across the southeast basin with per-vertex signed water depth
        // so the coastal shoreline has the same smooth Beer-Lambert shallows and meniscus as the river.
        const float bayMin = 3220f;
        const float bayMax = 5000f;
        const float bayStep = 20f;
        int bayCells = (int)MathF.Ceiling((bayMax - bayMin) / bayStep);
        int bayGridW = bayCells + 1;
        float[] bayTerrainY = new float[bayGridW * bayGridW];
        int[] bayVertIndex = new int[bayGridW * bayGridW];
        Array.Fill(bayVertIndex, -1);

        for (int gz = 0; gz < bayGridW; gz++)
        {
            float wz = MathF.Min(bayMax, bayMin + gz * bayStep);
            for (int gx = 0; gx < bayGridW; gx++)
            {
                float wx = MathF.Min(bayMax, bayMin + gx * bayStep);
                bayTerrainY[gz * bayGridW + gx] = _plan.SampleTerrainElevation(wx, wz);
            }
        }

        List<Vector3> bayVerts = [];
        List<Vector3> bayNorms = [];
        List<Vector2> bayUvs = [];
        List<Color> bayColors = [];
        List<int> bayIndices = [];

        int GetOrAddBayVertex(int gx, int gz)
        {
            int flat = gz * bayGridW + gx;
            int existing = bayVertIndex[flat];
            if (existing >= 0) return existing;

            float wx = MathF.Min(bayMax, bayMin + gx * bayStep);
            float wz = MathF.Min(bayMax, bayMin + gz * bayStep);
            float encodedDepth = EncodeSignedWaterDepth(bayTerrainY[flat]);
            int idx = bayVerts.Count;
            bayVertIndex[flat] = idx;
            bayVerts.Add(new Vector3(wx, UstyeWaterLevel, wz));
            bayNorms.Add(Vector3.Up);
            bayUvs.Add(new Vector2(wx, wz));
            bayColors.Add(new Color(0.82f, 0.82f, 0.0f, encodedDepth));
            return idx;
        }

        for (int gz = 0; gz < bayCells; gz++)
        {
            for (int gx = 0; gx < bayCells; gx++)
            {
                int i00 = gz * bayGridW + gx;
                int i10 = i00 + 1;
                int i01 = i00 + bayGridW;
                int i11 = i01 + 1;
                if (bayTerrainY[i00] >= 2.55f && bayTerrainY[i10] >= 2.55f &&
                    bayTerrainY[i01] >= 2.55f && bayTerrainY[i11] >= 2.55f)
                {
                    continue;
                }

                int v00 = GetOrAddBayVertex(gx, gz);
                int v10 = GetOrAddBayVertex(gx + 1, gz);
                int v01 = GetOrAddBayVertex(gx, gz + 1);
                int v11 = GetOrAddBayVertex(gx + 1, gz + 1);

                bayIndices.Add(v00);
                bayIndices.Add(v10);
                bayIndices.Add(v01);

                bayIndices.Add(v10);
                bayIndices.Add(v11);
                bayIndices.Add(v01);
            }
        }

        using Godot.Collections.Array bayArrays = new();
        bayArrays.Resize((int)Mesh.ArrayType.Max);
        bayArrays[(int)Mesh.ArrayType.Vertex] = bayVerts.ToArray();
        bayArrays[(int)Mesh.ArrayType.Normal] = bayNorms.ToArray();
        bayArrays[(int)Mesh.ArrayType.TexUV] = bayUvs.ToArray();
        bayArrays[(int)Mesh.ArrayType.Color] = bayColors.ToArray();
        bayArrays[(int)Mesh.ArrayType.Index] = bayIndices.ToArray();

        ArrayMesh bayMesh = new();
        bayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, bayArrays);

        MeshInstance3D bayInstance = new()
        {
            Name = "BayWater",
            Mesh = bayMesh,
            MaterialOverride = _waterMaterial,
            Layers = WaterVisualLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _waterRoot.AddChild(bayInstance);

        SetupPlanarWaterReflection();
    }

    private void SetupRoads()
    {
        _roadsRoot = new Node3D { Name = "RoadsRoot" };
        AddChild(_roadsRoot);

        Shader roadShader = GD.Load<Shader>("res://UstyeRoad.gdshader");
        Texture2D? asphAlbedo = GD.Load<Texture2D>("res://Assets/Terrain/asphalt_albedo.png");
        Texture2D? asphNormal = GD.Load<Texture2D>("res://Assets/Terrain/asphalt_normal.png");
        Texture2D? gravAlbedo = GD.Load<Texture2D>("res://Assets/Terrain/gravel_albedo.png");
        Texture2D? gravNormal = GD.Load<Texture2D>("res://Assets/Terrain/gravel_normal.png");
        Texture2D? roadMacro = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");

        static void BindRoadTextures(ShaderMaterial mat, Texture2D? aa, Texture2D? an, Texture2D? ga, Texture2D? gn, Texture2D? mc)
        {
            if (aa is not null) mat.SetShaderParameter("asphalt_albedo", aa);
            if (an is not null) mat.SetShaderParameter("asphalt_normal", an);
            if (ga is not null) mat.SetShaderParameter("gravel_albedo", ga);
            if (gn is not null) mat.SetShaderParameter("gravel_normal", gn);
            if (mc is not null) mat.SetShaderParameter("macro_tex", mc);
        }

        _asphaltMaterial = new ShaderMaterial { Shader = roadShader, RenderPriority = -58 };
        BindRoadTextures(_asphaltMaterial, asphAlbedo, asphNormal, gravAlbedo, gravNormal, roadMacro);
        _asphaltMaterial.SetShaderParameter("road_type", 0);
        _asphaltMaterial.SetShaderParameter("base_color", new Color("353638"));
        _asphaltMaterial.SetShaderParameter("shoulder_color", new Color("585246"));
        _asphaltMaterial.SetShaderParameter("wetness", 0f);

        // 4-lane Soviet arterial highway for the primary central avenue (renders cleanly over intersecting 2-lane side streets)
        _highway4LaneMaterial = new ShaderMaterial { Shader = roadShader, RenderPriority = -57 };
        BindRoadTextures(_highway4LaneMaterial, asphAlbedo, asphNormal, gravAlbedo, gravNormal, roadMacro);
        _highway4LaneMaterial.SetShaderParameter("road_type", 3);
        _highway4LaneMaterial.SetShaderParameter("base_color", new Color("353638"));
        _highway4LaneMaterial.SetShaderParameter("shoulder_color", new Color("585246"));
        _highway4LaneMaterial.SetShaderParameter("wetness", 0f);

        // Bridge deck asphalt shares the exact UstyeRoad.gdshader tarmac, weathered paint, wetness, and Fog of War
        _bridgeDeck4LaneMaterial = new ShaderMaterial { Shader = roadShader, RenderPriority = -55 };
        BindRoadTextures(_bridgeDeck4LaneMaterial, asphAlbedo, asphNormal, gravAlbedo, gravNormal, roadMacro);
        _bridgeDeck4LaneMaterial.SetShaderParameter("road_type", 4);
        _bridgeDeck4LaneMaterial.SetShaderParameter("base_color", new Color("353638"));
        _bridgeDeck4LaneMaterial.SetShaderParameter("shoulder_color", new Color("585246"));
        _bridgeDeck4LaneMaterial.SetShaderParameter("wetness", 0f);

        _bridgeDeck2LaneMaterial = new ShaderMaterial { Shader = roadShader, RenderPriority = -55 };
        BindRoadTextures(_bridgeDeck2LaneMaterial, asphAlbedo, asphNormal, gravAlbedo, gravNormal, roadMacro);
        _bridgeDeck2LaneMaterial.SetShaderParameter("road_type", 5);
        _bridgeDeck2LaneMaterial.SetShaderParameter("base_color", new Color("353638"));
        _bridgeDeck2LaneMaterial.SetShaderParameter("shoulder_color", new Color("585246"));
        _bridgeDeck2LaneMaterial.SetShaderParameter("wetness", 0f);

        _gravelMaterial = new ShaderMaterial { Shader = roadShader, RenderPriority = -59 };
        BindRoadTextures(_gravelMaterial, asphAlbedo, asphNormal, gravAlbedo, gravNormal, roadMacro);
        _gravelMaterial.SetShaderParameter("road_type", 1);
        _gravelMaterial.SetShaderParameter("base_color", new Color("585246"));
        _gravelMaterial.SetShaderParameter("shoulder_color", new Color("4d473c"));
        _gravelMaterial.SetShaderParameter("wetness", 0f);

        _dirtPathMaterial = new ShaderMaterial { Shader = roadShader, RenderPriority = -60 };
        BindRoadTextures(_dirtPathMaterial, asphAlbedo, asphNormal, gravAlbedo, gravNormal, roadMacro);
        _dirtPathMaterial.SetShaderParameter("road_type", 2);
        _dirtPathMaterial.SetShaderParameter("base_color", new Color("655b4b"));
        _dirtPathMaterial.SetShaderParameter("shoulder_color", new Color("544c3e"));
        _dirtPathMaterial.SetShaderParameter("wetness", 0f);

        SyncRoadFogParameters();

        foreach (UstyePlanData.Road road in _plan.Roads)
        {
            Material mat = road.Id switch
            {
                "central" => _highway4LaneMaterial,
                "north" or "south" => _asphaltMaterial,
                "foot" => _dirtPathMaterial,
                _ => _gravelMaterial
            };

            UstyePlanData.Crossing? crossing = _plan.Crossings.FirstOrDefault(c => c.RoadId == road.Id);
            BuildRoadRibbon(road.Points, road.Width, mat, $"Road_{road.Id}", crossing);
        }

        foreach (UstyePlanData.Road access in _plan.AccessRoads)
        {
            BuildRoadRibbon(access.Points, access.Width, _gravelMaterial, $"Road_{access.Id}", null);
        }

        // Batch all 29 town streets into one draw call sharing _asphaltMaterial (saves 28 transparent passes/frame)
        List<Vector3> streetVerts = [];
        List<Vector3> streetNorms = [];
        List<Vector2> streetUvs = [];
        List<Vector2> streetUv2s = [];
        List<int> streetIndices = [];
        for (int i = 0; i < TownStreets.Length; i++)
        {
            (_, float width, NumericsVector2[] points) = TownStreets[i];
            AppendRoadRibbonGeometry(points, width, null, streetVerts, streetNorms, streetUvs, streetUv2s, streetIndices);
        }
        if (streetIndices.Count > 0)
        {
            using Godot.Collections.Array streetArrays = new();
            streetArrays.Resize((int)Mesh.ArrayType.Max);
            streetArrays[(int)Mesh.ArrayType.Vertex] = streetVerts.ToArray();
            streetArrays[(int)Mesh.ArrayType.Normal] = streetNorms.ToArray();
            streetArrays[(int)Mesh.ArrayType.TexUV] = streetUvs.ToArray();
            streetArrays[(int)Mesh.ArrayType.TexUV2] = streetUv2s.ToArray();
            streetArrays[(int)Mesh.ArrayType.Index] = streetIndices.ToArray();

            ArrayMesh streetMesh = new();
            streetMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, streetArrays);
            _roadsRoot.AddChild(new MeshInstance3D
            {
                Name = "TownStreets_Merged",
                Mesh = streetMesh,
                MaterialOverride = _asphaltMaterial,
                Layers = ReflectionExcludeLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    internal static readonly (string Id, float Width, NumericsVector2[] Points)[] TownStreets =
    [
        // West bank: complete connected avenue grid, dry-land riverfront embankment, and flush T-junctions on central highway
        ("W_Embankment", 9.5f, [new(2136f, 2002f), new(2336f, 2002f), new(2336f, 2088f), new(2392f, 2116f), new(2392f, 2170f), new(2428f, 2216f), new(2434f, 2358f), new(2422f, 2450f), new(2422f, 2634f), new(2412f, 2700f), new(2412f, 2834f)]),
        ("W_NorthOuter", 8.5f, [new(1814f, 2002f), new(2136f, 2002f)]),
        ("W_NorthAve", 9.5f, [new(1814f, 2112f), new(2068f, 2112f), new(2136f, 2088f), new(2336f, 2088f)]),
        ("W_SquareNorth", 9.5f, [new(1814f, 2204f), new(2136f, 2204f), new(2368f, 2204f)]),
        ("W_SquareSouth", 9.5f, [new(1814f, 2304f), new(2136f, 2304f), new(2324f, 2304f), new(2324f, 2358f), new(2434f, 2358f)]),
        ("W_WestOuter", 8.5f, [new(1814f, 2002f), new(1814f, 2394f), new(1916f, 2394f), new(1916f, 2466f), new(2050f, 2600f)]),
        ("W_WestMid", 8.5f, [new(1904f, 2112f), new(1904f, 2394f)]),
        ("W_SquareWest", 9.5f, [new(2136f, 2002f), new(2136f, 2368f), new(2114f, 2386f), new(2114f, 2573f)]),
        ("W_SquareEast", 9.0f, [new(2324f, 2088f), new(2324f, 2483f)]),
        ("W_SouthSpine", 9.5f, [new(2274f, 2504f), new(2274f, 2648f), new(2294f, 2766f), new(2412f, 2766f)]),
        ("W_SouthCross", 9.0f, [new(2114f, 2573f), new(2136f, 2573f), new(2274f, 2634f), new(2422f, 2634f)]),
        ("W_SouthWestLoop", 8.5f, [new(2000f, 2636f), new(2000f, 2662f), new(2058f, 2662f), new(2058f, 2762f)]),
        ("W_GarageLane", 8.5f, [new(1976f, 2804f), new(2058f, 2804f), new(2058f, 2762f), new(2294f, 2762f)]),
        ("W_SouthRing", 8.0f, [new(2058f, 2834f), new(2412f, 2834f)]),
        // East bank: dry-land promenade boulevard at X=2794 (zero building intersections) and connected microdistrict loops
        ("E_NorthOuter", 8.5f, [new(2602f, 1972f), new(2794f, 1972f), new(3196f, 1972f), new(3196f, 2088f)]),
        ("E_NorthRing", 10.0f, [new(2602f, 2046f), new(2794f, 2046f), new(2946f, 2046f), new(3064f, 2088f), new(3196f, 2088f)]),
        ("E_RiverWalkN", 8.5f, [new(2602f, 1972f), new(2602f, 2172f), new(2668f, 2172f), new(2668f, 2262f), new(2704f, 2338f), new(2794f, 2354f)]),
        ("E_Boulevard", 10.0f, [new(2794f, 1972f), new(2794f, 2354f), new(2794f, 2450f), new(2794f, 2646f), new(2794f, 2882f)]),
        ("E_SchoolLoopS", 9.0f, [new(2794f, 2288f), new(3064f, 2288f)]),
        ("E_EastRing", 9.5f, [new(3064f, 2088f), new(3064f, 2334f), new(3074f, 2494f), new(3058f, 2642f), new(3058f, 2826f)]),
        ("E_EastOuter", 8.5f, [new(3196f, 2088f), new(3196f, 2334f), new(3180f, 2520f)]),
        ("E_CentralN", 9.5f, [new(2794f, 2354f), new(2938f, 2354f), new(2968f, 2334f), new(3196f, 2334f)]),
        ("E_SouthMid", 9.0f, [new(2794f, 2550f), new(3185f, 2550f)]),
        ("E_SouthInner", 8.5f, [new(2932f, 2550f), new(2932f, 2658f), new(2794f, 2646f)]),
        ("E_SouthEdge", 8.5f, [new(2794f, 2722f), new(3058f, 2722f), new(3058f, 2826f), new(3185f, 2826f)]),
        ("E_SouthOuter", 8.0f, [new(2716f, 2882f), new(3058f, 2882f), new(3058f, 2826f)]),
        ("E_RiverLoopS", 8.0f, [new(2716f, 2634f), new(2716f, 2882f)]),
        ("E_RiverTieS", 8.0f, [new(2716f, 2634f), new(2794f, 2634f)]),
        ("E_GarageSpur", 8.0f, [new(3058f, 2688f), new(3185f, 2688f)])
    ];

    private static List<Vector2> SubdividePoints(Vector2[] points, float maxStep = 6.0f)
    {
        List<Vector2> result = [];
        if (points.Length == 0) return result;
        result.Add(points[0]);
        for (int i = 0; i < points.Length - 1; i++)
        {
            Vector2 a = points[i];
            Vector2 b = points[i + 1];
            float dist = a.DistanceTo(b);
            int steps = Math.Max(1, (int)MathF.Ceiling(dist / maxStep));
            for (int s = 1; s <= steps; s++)
            {
                result.Add(a.Lerp(b, (float)s / steps));
            }
        }
        return result;
    }

    private static List<List<Vector2>> SplitRoadAtCrossing(Vector2[] points, UstyePlanData.Crossing? crossing)
    {
        if (crossing is null || points.Length < 2)
        {
            return [points.ToList()];
        }

        Vector2 pA = new(crossing.EndA.X, crossing.EndA.Y);
        Vector2 pB = new(crossing.EndB.X, crossing.EndB.Y);

        Vector2 pStart = points[0].DistanceTo(pB) < points[0].DistanceTo(pA) ? pB : pA;
        Vector2 pEnd = pStart == pA ? pB : pA;

        Vector2 span = pEnd - pStart;
        float spanLen = span.Length();
        Vector2 spanDir = span / spanLen;

        List<Vector2> appA = [];
        List<Vector2> appB = [];

        foreach (Vector2 p in points)
        {
            float proj = (p - pStart).Dot(spanDir);
            if (proj <= 0.01f)
            {
                if (p.DistanceTo(pStart) > 2.0f)
                {
                    appA.Add(p);
                }
            }
            else if (proj >= spanLen - 0.01f)
            {
                if (p.DistanceTo(pEnd) > 2.0f)
                {
                    appB.Add(p);
                }
            }
        }

        // Tuck road approaches 0.35m under the entrance expansion joints so there is zero hairline crack
        appA.Add(pStart + spanDir * 0.35f);
        appB.Insert(0, pEnd - spanDir * 0.35f);

        return [appA, appB];
    }

    private void BuildRoadRibbon(NumericsVector2[] numericsPoints, float width, Material material, string name, UstyePlanData.Crossing? crossing)
    {
        if (numericsPoints.Length < 2) return;

        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Vector2> uvs = [];
        List<Vector2> uv2s = [];
        List<int> indices = [];

        AppendRoadRibbonGeometry(numericsPoints, width, crossing, verts, norms, uvs, uv2s, indices);
        if (indices.Count == 0) return;

        using Godot.Collections.Array arrays = new();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = norms.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV2] = uv2s.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();

        ArrayMesh mesh = new();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);

        MeshInstance3D inst = new()
        {
            Name = name,
            Mesh = mesh,
            MaterialOverride = material,
            Layers = ReflectionExcludeLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _roadsRoot.AddChild(inst);
    }

    private void AppendRoadRibbonGeometry(
        NumericsVector2[] numericsPoints,
        float width,
        UstyePlanData.Crossing? crossing,
        List<Vector3> verts,
        List<Vector3> norms,
        List<Vector2> uvs,
        List<Vector2> uv2s,
        List<int> indices)
    {
        if (numericsPoints.Length < 2) return;

        Vector2[] points = new Vector2[numericsPoints.Length];
        for (int i = 0; i < numericsPoints.Length; i++)
            points[i] = new Vector2(numericsPoints[i].X, numericsPoints[i].Y);

        List<List<Vector2>> strips = SplitRoadAtCrossing(points, crossing);
        float halfWidth = width * 0.5f;

        foreach (List<Vector2> strip in strips)
        {
            if (strip.Count < 2) continue;
            List<Vector2> densePoints = SubdividePoints(strip.ToArray(), 6.0f);
            int stripBaseVertex = verts.Count;
            float cumulativeDistance = 0f;

            for (int i = 0; i < densePoints.Count; i++)
            {
                Vector2 curr = densePoints[i];
                if (i > 0)
                {
                    cumulativeDistance += curr.DistanceTo(densePoints[i - 1]);
                }

                Vector2 tangent = (i == 0)
                    ? (densePoints[1] - densePoints[0]).Normalized()
                    : (i == densePoints.Count - 1)
                        ? (densePoints[^1] - densePoints[^2]).Normalized()
                        : (densePoints[i + 1] - densePoints[i - 1]).Normalized();
                Vector2 normal = new(-tangent.Y, tangent.X);

                Vector2 left = curr - normal * halfWidth;
                Vector2 right = curr + normal * halfWidth;

                float yLeft = _plan.SampleTerrainElevation(left.X, left.Y) + 0.12f;
                float yRight = _plan.SampleTerrainElevation(right.X, right.Y) + 0.12f;

                int baseIdx = verts.Count;
                verts.Add(new Vector3(left.X, yLeft, left.Y));
                verts.Add(new Vector3(right.X, yRight, right.Y));
                norms.Add(Vector3.Up);
                norms.Add(Vector3.Up);
                uvs.Add(new Vector2(0f, cumulativeDistance));
                uvs.Add(new Vector2(1f, cumulativeDistance));
                // Store road +UV.x cross-axis in world XZ so asphalt normal maps transform accurately
                uv2s.Add(normal);
                uv2s.Add(normal);

                if (baseIdx >= stripBaseVertex + 2)
                {
                    int a = baseIdx - 2;
                    int b = baseIdx - 1;
                    int c = baseIdx;
                    int d = baseIdx + 1;

                    indices.Add(a);
                    indices.Add(c);
                    indices.Add(b);

                    indices.Add(b);
                    indices.Add(c);
                    indices.Add(d);
                }
            }
        }
    }

    private void SetupCrossings()
    {
        Texture2D? concreteAlb = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_albedo.png");
        Texture2D? concreteNrm = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_normal.png");
        Texture2D? tarAlb = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/roof_tar_albedo.png");
        Texture2D? tarNrm = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/roof_tar_normal.png");
        Texture2D? gravelAlb = GD.Load<Texture2D>("res://Assets/Terrain/gravel_albedo.png");
        Texture2D? gravelNrm = GD.Load<Texture2D>("res://Assets/Terrain/gravel_normal.png");

        StandardMaterial3D concreteMat = new()
        {
            AlbedoColor = new Color("969891"),
            AlbedoTexture = concreteAlb,
            NormalEnabled = concreteNrm is not null,
            NormalTexture = concreteNrm,
            NormalScale = 0.72f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.18f, 0.18f, 0.18f),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.88f
        };

        StandardMaterial3D wetConcreteMat = new()
        {
            AlbedoColor = new Color("444b41"),
            AlbedoTexture = concreteAlb,
            NormalEnabled = concreteNrm is not null,
            NormalTexture = concreteNrm,
            NormalScale = 0.62f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.22f, 0.22f, 0.22f),
            Roughness = 0.40f,
            Metallic = 0.04f
        };

        // Weathered Soviet painted bridge steel (subtle industrial grain & wear instead of flat untextured plastic)
        StandardMaterial3D archSteelMat = new()
        {
            AlbedoColor = new Color("7d949c"),
            AlbedoTexture = concreteAlb,
            NormalEnabled = concreteNrm is not null,
            NormalTexture = concreteNrm,
            NormalScale = 0.34f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.24f, 0.24f, 0.24f),
            Roughness = 0.52f,
            Metallic = 0.36f
        };

        StandardMaterial3D bridgeSteelMat = new()
        {
            AlbedoColor = new Color("748880"),
            AlbedoTexture = tarAlb ?? concreteAlb,
            NormalEnabled = (tarNrm ?? concreteNrm) is not null,
            NormalTexture = tarNrm ?? concreteNrm,
            NormalScale = 0.42f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.28f, 0.28f, 0.28f),
            Roughness = 0.58f,
            Metallic = 0.34f
        };

        StandardMaterial3D darkSteelMat = new()
        {
            AlbedoColor = new Color("565e62"),
            AlbedoTexture = tarAlb ?? concreteAlb,
            NormalEnabled = (tarNrm ?? concreteNrm) is not null,
            NormalTexture = tarNrm ?? concreteNrm,
            NormalScale = 0.40f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.32f, 0.32f, 0.32f),
            Roughness = 0.54f,
            Metallic = 0.42f
        };

        StandardMaterial3D hazardWhiteMat = new()
        {
            AlbedoColor = new Color("d6d3c7"),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.80f
        };

        StandardMaterial3D hazardBlackMat = new()
        {
            AlbedoColor = new Color("222528"),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.82f
        };

        StandardMaterial3D jointSteelMat = new()
        {
            AlbedoColor = new Color("686e70"),
            Roughness = 0.56f,
            Metallic = 0.40f
        };

        StandardMaterial3D riprapMat = new()
        {
            AlbedoColor = new Color("6d675c"),
            AlbedoTexture = gravelAlb,
            NormalEnabled = gravelNrm is not null,
            NormalTexture = gravelNrm,
            NormalScale = 0.85f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.26f, 0.26f, 0.26f),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.92f
        };

        StandardMaterial3D charredSteelMat = new()
        {
            AlbedoColor = new Color("4d575b"),
            AlbedoTexture = tarAlb ?? concreteAlb,
            NormalEnabled = (tarNrm ?? concreteNrm) is not null,
            NormalTexture = tarNrm ?? concreteNrm,
            NormalScale = 0.52f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.28f, 0.28f, 0.28f),
            Roughness = 0.76f,
            Metallic = 0.24f
        };

        // Pre-cache bridge blast crater materials and river-eddy foam shader once at load (zero collapse-frame allocs)
        ParticleEffects.CraterDecalTextures[] craterVariants = ParticleEffects.CraterDecalVariants;
        _bridgeCraterMaterials = new StandardMaterial3D[craterVariants.Length];
        for (int ci = 0; ci < craterVariants.Length; ci++)
        {
            _bridgeCraterMaterials[ci] = CreateBridgeCraterMaterial(ci);
        }
        _bridgeRuinsFoamMat = CreateBridgeRuinsFoamMaterial();

        foreach (UstyePlanData.Crossing crossing in _plan.Crossings)
        {
            Node3D bridgeRoot = new() { Name = $"Bridge_{crossing.Id}" };
            _roadsRoot.AddChild(bridgeRoot);

            NumericsVector2 a = crossing.EndA;
            NumericsVector2 b = crossing.EndB;

            float hA = _plan.SampleTerrainElevation(a.X, a.Y) + 0.12f;
            float hB = _plan.SampleTerrainElevation(b.X, b.Y) + 0.12f;

            Vector3 pA = new(a.X, hA, a.Y);
            Vector3 pB = new(b.X, hB, b.Y);
            Vector3 spanVec = pB - pA;
            float length = spanVec.Length();
            float deckWidth = crossing.DeckWidth;
            bool isMainHighway = crossing.Id == "CROSS-C";
            bool isThroughTruss = crossing.Id == "CROSS-N";
            float curbWidth = isMainHighway ? 1.30f : 0.65f;
            float roadwayWidth = MathF.Max(3.6f, deckWidth - curbWidth * 2f);

            // Slim tied-arch / truss deck profile leaves crisp daylight clearance over the water so piers & icebreakers read clearly
            float slabThickness = isMainHighway ? 0.42f : 0.38f;
            float girderHeight = isMainHighway ? 0.46f : 0.44f;
            float structuralDepth = slabThickness + girderHeight;

            Vector3 axisX = spanVec.Normalized();
            Vector2 dir2D = new Vector2(b.X - a.X, b.Y - a.Y).Normalized();
            Vector3 axisZ = new Vector3(-dir2D.Y, 0f, dir2D.X).Normalized();
            Vector3 axisY = axisZ.Cross(axisX).Normalized();
            Basis deckBasis = new(axisX, axisY, axisZ);
            float yaw2D = -MathF.Atan2(dir2D.Y, dir2D.X);

            Vector3 topCenter = (pA + pB) * 0.5f;
            // Structural concrete slab sits cleanly below the asphalt wearing surface (keep exact "Deck" node name)
            Vector3 slabCenter = topCenter - axisY * (slabThickness * 0.5f);

            MeshInstance3D deckMesh = new()
            {
                Name = "Deck",
                Mesh = new BoxMesh { Size = new Vector3(length + 0.8f, slabThickness, deckWidth) },
                MaterialOverride = concreteMat,
                Transform = new Transform3D(deckBasis, slabCenter)
            };
            bridgeRoot.AddChild(deckMesh);

            // Unified asphalt wearing surface using UstyeRoad.gdshader (100% matching approaching highway tone, paint, wetness & FoW)
            ShaderMaterial? deckRoadMat = isMainHighway ? _bridgeDeck4LaneMaterial : _bridgeDeck2LaneMaterial;
            ArrayMesh roadwayRibbon = BuildBridgeRoadwayMesh(pA, pB, axisX, axisY, axisZ, length, roadwayWidth, 0.028f);
            MeshInstance3D roadwayMesh = new()
            {
                Name = "Roadway",
                Mesh = roadwayRibbon,
                MaterialOverride = deckRoadMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            bridgeRoot.AddChild(roadwayMesh);

            // Collect static bridge architectural details into lean combined SurfaceTool meshes
            SurfaceTool concreteSt = new();
            concreteSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool wetConcreteSt = new();
            wetConcreteSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool steelSt = new();
            steelSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool[] archSectionSt = new SurfaceTool[4];
            for (int asi = 0; asi < 4; asi++)
            {
                archSectionSt[asi] = new SurfaceTool();
                archSectionSt[asi].Begin(Mesh.PrimitiveType.Triangles);
            }
            SurfaceTool darkSteelSt = new();
            darkSteelSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool jointSteelSt = new();
            jointSteelSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool riprapSt = new();
            riprapSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool hazardWhiteSt = new();
            hazardWhiteSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool hazardBlackSt = new();
            hazardBlackSt.Begin(Mesh.PrimitiveType.Triangles);

            // 1. Raised concrete pedestrian curbs / wheel guards + beveled fascia cornice along both deck sides
            float curbHeight = isMainHighway ? 0.24f : 0.26f;
            for (int side = -1; side <= 1; side += 2)
            {
                float zCurb = side * (deckWidth * 0.5f - curbWidth * 0.5f);
                AppendBridgeBox(concreteSt, deckBasis,
                    topCenter + axisY * (curbHeight * 0.5f) + axisZ * zCurb,
                    new Vector3(length + 1.0f, curbHeight, curbWidth));

                // Side fascia overhang lip below deck edge
                AppendBridgeBox(concreteSt, deckBasis,
                    topCenter - axisY * (slabThickness + 0.12f) + axisZ * (side * (deckWidth * 0.5f - 0.18f)),
                    new Vector3(length + 0.6f, 0.24f, 0.36f));
            }

            // 2. Subtle flush brushed-steel expansion joints right at EndA and EndB (no dark raised bar)
            for (int endSign = -1; endSign <= 1; endSign += 2)
            {
                AppendBridgeBox(jointSteelSt, deckBasis,
                    topCenter + axisX * (endSign * (length * 0.5f)) + axisY * 0.032f,
                    new Vector3(0.22f, 0.012f, roadwayWidth + 0.08f));
            }

            // 3. Longitudinal under-deck girders (concrete box girders on CROSS-C, steel I-beams on CROSS-N/S)
            int girderCount = isMainHighway ? 5 : (deckWidth >= 7.5f ? 4 : 3);
            float girderSpanZ = deckWidth - 1.4f;
            for (int g = 0; g < girderCount; g++)
            {
                float gt = girderCount > 1 ? (float)g / (girderCount - 1) - 0.5f : 0f;
                float zG = gt * girderSpanZ;
                SurfaceTool targetGirderSt = isMainHighway ? concreteSt : darkSteelSt;
                AppendBridgeBox(targetGirderSt, deckBasis,
                    topCenter - axisY * (slabThickness + girderHeight * 0.5f) + axisZ * zG,
                    new Vector3(length - 0.4f, girderHeight, isMainHighway ? 0.48f : 0.32f));
                if (!isMainHighway)
                {
                    AppendBridgeBox(darkSteelSt, deckBasis,
                        topCenter - axisY * (slabThickness + girderHeight - 0.05f) + axisZ * zG,
                        new Vector3(length - 0.4f, 0.10f, 0.52f));
                }
            }

            // 4. Open steel bridge railings, W-beam crash guardrails, and architectural superstructure
            float postSpacing = 3.6f;
            int postCount = Math.Max(4, (int)MathF.Round(length / postSpacing));
            float railHeight = 1.10f;
            // 90m tied-arch span places both monumental arch piers directly inside the deep flowing river channel
            float archHalfSpan = isMainHighway ? MathF.Min(45f, length * 0.22f) : 0f;

            for (int side = -1; side <= 1; side += 2)
            {
                float zOuter = side * (deckWidth * 0.5f - 0.16f);
                float zGuard = side * (roadwayWidth * 0.5f + 0.16f);

                // Top and mid horizontal tubular steel handrails
                AppendBridgeBox(steelSt, deckBasis,
                    topCenter + axisY * (curbHeight + railHeight) + axisZ * zOuter,
                    new Vector3(length + 0.2f, 0.09f, 0.10f));
                AppendBridgeBox(steelSt, deckBasis,
                    topCenter + axisY * (curbHeight + railHeight * 0.52f) + axisZ * zOuter,
                    new Vector3(length + 0.2f, 0.07f, 0.08f));

                // Inner W-beam vehicle crash guardrail along roadway edge
                AppendBridgeBox(darkSteelSt, deckBasis,
                    topCenter + axisY * (curbHeight + 0.40f) + axisZ * zGuard,
                    new Vector3(length + 1.8f, 0.22f, 0.09f));

                // Vertical railing & guardrail stanchions
                for (int pi = 0; pi <= postCount; pi++)
                {
                    float xPos = -length * 0.5f + (length * pi / postCount);
                    AppendBridgeBox(steelSt, deckBasis,
                        topCenter + axisX * xPos + axisY * (curbHeight + railHeight * 0.5f) + axisZ * zOuter,
                        new Vector3(0.11f, railHeight, 0.11f));
                    if (pi % 2 == 0)
                    {
                        AppendBridgeBox(darkSteelSt, deckBasis,
                            topCenter + axisX * xPos + axisY * (curbHeight + 0.25f) + axisZ * zGuard,
                            new Vector3(0.10f, 0.50f, 0.10f));
                    }
                }

                // Concrete entrance abutment pedestals aligned directly with railings / truss end-rakers
                float zPedestal = isMainHighway ? zOuter : side * (deckWidth * 0.5f - 0.26f);
                for (int endSign = -1; endSign <= 1; endSign += 2)
                {
                    AppendBridgeBox(concreteSt, deckBasis,
                        topCenter + axisX * (endSign * (length * 0.5f + 0.18f)) + axisY * (curbHeight + 0.58f) + axisZ * zPedestal,
                        new Vector3(0.82f, 1.18f, 0.68f));
                }

                // CROSS-C: Monumental Soviet tied-arch river span + galvanized approach streetlamps
                if (isMainHighway)
                {
                    float archRise = 15.2f;
                    float zArch = side * (deckWidth * 0.5f - 0.52f);
                    const int archSegments = 16;

                    for (int si = 0; si < archSegments; si++)
                    {
                        int secIdx = Math.Clamp(si / 4, 0, 3);
                        SurfaceTool secArchSt = archSectionSt[secIdx];
                        float u0 = (float)si / archSegments * 2f - 1f;
                        float u1 = (float)(si + 1) / archSegments * 2f - 1f;
                        float x0 = u0 * archHalfSpan;
                        float x1 = u1 * archHalfSpan;
                        float y0 = curbHeight + archRise * (1f - u0 * u0);
                        float y1 = curbHeight + archRise * (1f - u1 * u1);
                        Vector3 p0 = topCenter + axisX * x0 + axisY * y0 + axisZ * zArch;
                        Vector3 p1 = topCenter + axisX * x1 + axisY * y1 + axisZ * zArch;
                        AppendBridgeStrut(secArchSt, p0, p1, 0.96f, 0.72f, axisZ);

                        // Vertical steel hanger cables/rods with deck tie gussets
                        if (si > 0 && si < archSegments)
                        {
                            Vector3 deckAnchor = topCenter + axisX * x0 + axisY * curbHeight + axisZ * zArch;
                            AppendBridgeBox(darkSteelSt, deckBasis,
                                (p0 + deckAnchor) * 0.5f,
                                new Vector3(0.20f, y0 - curbHeight, 0.20f));
                            AppendBridgeBox(secArchSt, deckBasis,
                                deckAnchor + axisY * 0.28f,
                                new Vector3(0.56f, 0.56f, 0.42f));
                        }
                    }

                    // Stepped concrete arch-springing pilasters connecting down into the main river piers
                    for (int endSign = -1; endSign <= 1; endSign += 2)
                    {
                        float xSpring = endSign * archHalfSpan;
                        AppendBridgeBox(concreteSt, deckBasis,
                            topCenter + axisX * xSpring + axisY * (curbHeight + 0.95f) + axisZ * zArch,
                            new Vector3(3.1f, 1.95f, 1.42f));
                        AppendBridgeBox(concreteSt, deckBasis,
                            topCenter + axisX * xSpring - axisY * (structuralDepth * 0.5f) + axisZ * (side * (deckWidth * 0.5f - 0.10f)),
                            new Vector3(3.5f, structuralDepth + 0.35f, 1.15f));
                    }

                    // Overhead portal and X-bracing struts linking left and right arch ribs (clear >6.8m above 4-lane deck)
                    if (side == 1)
                    {
                        for (int si = 3; si <= archSegments - 3; si++)
                        {
                            int braceSecIdx = Math.Clamp(si / 4, 0, 3);
                            SurfaceTool secBraceSt = archSectionSt[braceSecIdx];
                            float u = (float)si / archSegments * 2f - 1f;
                            float xB = u * archHalfSpan;
                            float yB = curbHeight + archRise * (1f - u * u);
                            if (yB < 6.8f) continue;

                            AppendBridgeBox(secBraceSt, deckBasis,
                                topCenter + axisX * xB + axisY * yB,
                                new Vector3(0.48f, 0.44f, deckWidth - 1.04f));

                            if (si < archSegments - 3)
                            {
                                float uNext = (float)(si + 1) / archSegments * 2f - 1f;
                                float xNext = uNext * archHalfSpan;
                                float yNext = curbHeight + archRise * (1f - uNext * uNext);
                                if (yNext >= 6.8f)
                                {
                                    Vector3 fl = topCenter + axisX * xB + axisY * yB - axisZ * (deckWidth * 0.5f - 0.52f);
                                    Vector3 fr = topCenter + axisX * xB + axisY * yB + axisZ * (deckWidth * 0.5f - 0.52f);
                                    Vector3 bl = topCenter + axisX * xNext + axisY * yNext - axisZ * (deckWidth * 0.5f - 0.52f);
                                    Vector3 br = topCenter + axisX * xNext + axisY * yNext + axisZ * (deckWidth * 0.5f - 0.52f);
                                    AppendBridgeStrut(secBraceSt, fl, br, 0.26f, 0.26f, axisY);
                                    AppendBridgeStrut(secBraceSt, fr, bl, 0.26f, 0.26f, axisY);
                                }
                            }
                        }
                    }

                    // Sturdy Soviet galvanized streetlamp poles along the approach viaducts outside the arch
                    float lampSpacing = 24f;
                    for (float xLamp = -length * 0.5f + 12f; xLamp <= length * 0.5f - 12f; xLamp += lampSpacing)
                    {
                        if (MathF.Abs(xLamp) < archHalfSpan + 4.5f) continue;
                        Vector3 lampBase = topCenter + axisX * xLamp + axisY * curbHeight + axisZ * (side * (deckWidth * 0.5f - 0.34f));
                        AppendBridgeBox(concreteSt, deckBasis, lampBase + axisY * 0.30f, new Vector3(0.42f, 0.60f, 0.42f));
                        AppendBridgeBox(steelSt, deckBasis, lampBase + axisY * 3.7f, new Vector3(0.20f, 6.9f, 0.20f));
                        AppendBridgeBox(steelSt, deckBasis,
                            lampBase + axisY * 7.10f - axisZ * (side * 0.95f),
                            new Vector3(0.14f, 0.14f, 1.95f));
                        AppendBridgeBox(darkSteelSt, deckBasis,
                            lampBase + axisY * 6.98f - axisZ * (side * 1.80f),
                            new Vector3(0.36f, 0.16f, 0.66f));
                    }
                }
                else
                {
                    // CROSS-N: 5.0m steel Warren through-truss with overhead portals & top wind bracing
                    // CROSS-S: 2.45m open steel Warren pony-truss
                    float trussHeight = isThroughTruss ? 5.0f : 2.45f;
                    // Seat sloped end-rakers directly into the concrete entrance pedestals at +/- length * 0.5
                    float trussSpan = length;
                    float zTruss = side * (deckWidth * 0.5f - 0.26f);
                    float bayLen = isThroughTruss ? 9.5f : 8.2f;
                    int bays = Math.Max(4, (int)MathF.Round(trussSpan / bayLen));
                    float actualBay = trussSpan / bays;

                    // Heavy top steel chord spanning cleanly between the sloped end-raker portals
                    float topChordLen = MathF.Max(actualBay, trussSpan - actualBay * 2f);
                    AppendBridgeBox(steelSt, deckBasis,
                        topCenter + axisY * (curbHeight + trussHeight) + axisZ * zTruss,
                        new Vector3(topChordLen + 0.28f, 0.30f, 0.32f));

                    // Lower chord seated flush on the concrete curb
                    AppendBridgeBox(steelSt, deckBasis,
                        topCenter + axisY * (curbHeight + 0.12f) + axisZ * zTruss,
                        new Vector3(trussSpan + 0.12f, 0.22f, 0.28f));

                    // Sloped end-raker posts at both entrances + interior vertical posts & Warren diagonals
                    for (int bi = 0; bi <= bays; bi++)
                    {
                        float x0 = -trussSpan * 0.5f + bi * actualBay;
                        if (bi > 0 && bi < bays)
                        {
                            AppendBridgeBox(steelSt, deckBasis,
                                topCenter + axisX * x0 + axisY * (curbHeight + trussHeight * 0.5f) + axisZ * zTruss,
                                new Vector3(0.22f, trussHeight, 0.24f));
                        }
                        if (bi < bays)
                        {
                            Vector3 bottomLeft = topCenter + axisX * x0 + axisY * (curbHeight + 0.12f) + axisZ * zTruss;
                            Vector3 bottomRight = topCenter + axisX * (x0 + actualBay) + axisY * (curbHeight + 0.12f) + axisZ * zTruss;
                            Vector3 topLeft = topCenter + axisX * x0 + axisY * (curbHeight + trussHeight) + axisZ * zTruss;
                            Vector3 topRight = topCenter + axisX * (x0 + actualBay) + axisY * (curbHeight + trussHeight) + axisZ * zTruss;
                            if (bi == 0)
                            {
                                AppendBridgeStrut(steelSt, bottomLeft, topRight, 0.30f, 0.30f, axisZ);
                            }
                            else if (bi == bays - 1)
                            {
                                AppendBridgeStrut(steelSt, topLeft, bottomRight, 0.30f, 0.30f, axisZ);
                            }
                            else
                            {
                                bool ascending = (bi % 2) == 1;
                                Vector3 dStart = ascending ? bottomLeft : topLeft;
                                Vector3 dEnd = ascending ? topRight : bottomRight;
                                AppendBridgeStrut(steelSt, dStart, dEnd, 0.22f, 0.24f, axisZ);
                            }
                        }
                    }

                    // Overhead portal cross-beams & diagonal top wind bracing on CROSS-N (5.0m clear height for tall Soviet vehicles)
                    if (isThroughTruss && side == 1)
                    {
                        float yTop = curbHeight + trussHeight;
                        float zSpan = deckWidth - 0.52f;
                        for (int bi = 1; bi <= bays - 1; bi++)
                        {
                            float xB = -trussSpan * 0.5f + bi * actualBay;
                            AppendBridgeBox(steelSt, deckBasis,
                                topCenter + axisX * xB + axisY * yTop,
                                new Vector3(0.28f, 0.28f, zSpan));

                            if (bi < bays - 1)
                            {
                                float xNext = -trussSpan * 0.5f + (bi + 1) * actualBay;
                                Vector3 fl = topCenter + axisX * xB + axisY * yTop - axisZ * (zSpan * 0.5f);
                                Vector3 fr = topCenter + axisX * xB + axisY * yTop + axisZ * (zSpan * 0.5f);
                                Vector3 bl = topCenter + axisX * xNext + axisY * yTop - axisZ * (zSpan * 0.5f);
                                Vector3 br = topCenter + axisX * xNext + axisY * yTop + axisZ * (zSpan * 0.5f);
                                AppendBridgeStrut(steelSt, fl, br, 0.16f, 0.16f, axisY);
                                AppendBridgeStrut(steelSt, fr, bl, 0.16f, 0.16f, axisY);
                            }
                        }
                    }
                }
            }

            // 5. Bank abutments (keep exact "Abutment_A" & "Abutment_B" node names) + flared wing walls & riprap stone protection
            MeshInstance3D abutmentA = new()
            {
                Name = "Abutment_A",
                Mesh = new BoxMesh { Size = new Vector3(7.2f, 5.0f, deckWidth * 1.16f) },
                MaterialOverride = concreteMat,
                Position = new Vector3(a.X, hA - 2.58f, a.Y),
                Rotation = new Vector3(0f, yaw2D, 0f)
            };
            bridgeRoot.AddChild(abutmentA);

            MeshInstance3D abutmentB = new()
            {
                Name = "Abutment_B",
                Mesh = new BoxMesh { Size = new Vector3(7.2f, 5.0f, deckWidth * 1.16f) },
                MaterialOverride = concreteMat,
                Position = new Vector3(b.X, hB - 2.58f, b.Y),
                Rotation = new Vector3(0f, yaw2D, 0f)
            };
            bridgeRoot.AddChild(abutmentB);

            for (int endSign = -1; endSign <= 1; endSign += 2)
            {
                Vector3 endPos = endSign < 0 ? pA : pB;
                Vector3 outward = axisX * endSign;
                float flareLen = isMainHighway ? 7.2f : 9.5f;
                for (int side = -1; side <= 1; side += 2)
                {
                    // Flared concrete wing walls retaining the approach embankment
                    Vector3 wingPos = endPos + outward * 3.6f - axisY * 1.45f + axisZ * (side * (deckWidth * 0.56f + 0.72f));
                    AppendBridgeBox(concreteSt, deckBasis, wingPos, new Vector3(6.4f, 2.6f, 0.72f));

                    // Sloped stone riprap bank protection tucked around each abutment
                    Vector3 ripPos = endPos - outward * 2.2f - axisY * 2.25f + axisZ * (side * (deckWidth * 0.62f));
                    AppendBridgeBox(riprapSt, deckBasis, ripPos, new Vector3(8.5f, 2.2f, 3.8f));

                    // Flared W-beam approach crash guardrail guiding highway traffic cleanly into the bridge mouth
                    float zStart = side * (roadwayWidth * 0.5f + 0.22f);
                    float zEnd = side * (roadwayWidth * 0.5f + 1.35f);
                    Vector3 railStart = endPos + outward * 0.6f + axisY * 0.54f + axisZ * zStart;
                    Vector3 railEnd = endPos + outward * (0.6f + flareLen) + axisY * 0.42f + axisZ * zEnd;
                    AppendBridgeStrut(darkSteelSt, railStart, railEnd, 0.24f, 0.10f, axisY);

                    int flarePosts = isMainHighway ? 3 : 4;
                    for (int fp = 1; fp <= flarePosts; fp++)
                    {
                        float ft = (float)fp / flarePosts;
                        Vector3 postTop = railStart.Lerp(railEnd, ft);
                        float py = _plan.SampleTerrainElevation(postTop.X, postTop.Z);
                        float ph = MathF.Max(0.45f, postTop.Y - py + 0.15f);
                        AppendBridgeBox(darkSteelSt, deckBasis,
                            new Vector3(postTop.X, py + ph * 0.5f - 0.10f, postTop.Z),
                            new Vector3(0.11f, ph, 0.11f));
                    }

                    // Iconic Soviet black-and-white highway clearance marker bollards (signalnye stolbiki)
                    for (int bm = 0; bm < 2; bm++)
                    {
                        float distOut = 2.0f + bm * (flareLen * 0.52f);
                        float zBollard = side * (roadwayWidth * 0.5f + 0.55f + bm * 0.55f);
                        Vector3 bWorld = endPos + outward * distOut + axisZ * zBollard;
                        float by = _plan.SampleTerrainElevation(bWorld.X, bWorld.Z);
                        AppendBridgeBox(hazardWhiteSt, deckBasis, new Vector3(bWorld.X, by + 0.42f, bWorld.Z), new Vector3(0.16f, 0.84f, 0.16f));
                        AppendBridgeBox(hazardBlackSt, deckBasis, new Vector3(bWorld.X, by + 0.68f, bWorld.Z), new Vector3(0.17f, 0.20f, 0.17f));
                    }
                }
            }

            // 6. River channel piers with concrete crosshead caps, prominent triangular icebreakers (ledorezy),
            // and dark wet waterline collars. CROSS-C anchors its arch thrust on two monumental channel piers at +/-archHalfSpan.
            List<(float T, bool IsMainArchPier)> pierStations = [];
            if (isMainHighway)
            {
                float tArch = archHalfSpan / length;
                pierStations.Add((0.5f - tArch, true));
                pierStations.Add((0.5f + tArch, true));
                pierStations.Add((0.20f, false));
                pierStations.Add((0.80f, false));
            }
            else
            {
                int candidatePiers = length > 190f ? 4 : (length > 120f ? 3 : 2);
                for (int p = 1; p <= candidatePiers; p++)
                {
                    pierStations.Add(((float)p / (candidatePiers + 1), false));
                }
            }

            int placedPiers = 0;
            foreach ((float t, bool isMainArchPier) in pierStations)
            {
                NumericsVector2 pierPos2D = NumericsVector2.Lerp(a, b, t);
                float deckTopY = Mathf.Lerp(hA, hB, t);
                float deckBottomY = deckTopY - structuralDepth;
                float bedY = _plan.SampleTerrainElevation(pierPos2D.X, pierPos2D.Y);
                float clearance = deckBottomY - bedY;
                if (!isMainArchPier && clearance < 0.70f)
                {
                    continue;
                }

                placedPiers++;
                float pierBaseY = MathF.Min(bedY - 1.5f, 0.5f);
                float pierCapHeight = isMainArchPier ? 0.52f : 0.46f;
                float pierCapBottomY = deckBottomY - pierCapHeight;
                float pierShaftHeight = MathF.Max(0.8f, pierCapBottomY - pierBaseY);
                float pierWidthZ = deckWidth * (isMainArchPier ? 0.92f : 0.84f);
                float pierThickX = isMainArchPier ? 3.4f : (isMainHighway ? 2.4f : 2.0f);
                float iceNoseLen = isMainArchPier ? 4.35f : 2.85f;

                Basis pierBasis = Basis.FromEuler(new Vector3(0f, yaw2D, 0f));
                Vector3 pierAxisX = pierBasis.X;
                Vector3 pierAxisZ = pierBasis.Z;

                // Main concrete pier shaft
                AppendBridgeBox(concreteSt, pierBasis,
                    new Vector3(pierPos2D.X, pierBaseY + pierShaftHeight * 0.5f, pierPos2D.Y),
                    new Vector3(pierThickX, pierShaftHeight, pierWidthZ));

                // Overhanging concrete pier cap (crosshead) directly supporting the under-deck girders
                AppendBridgeBox(concreteSt, pierBasis,
                    new Vector3(pierPos2D.X, pierCapBottomY + pierCapHeight * 0.5f, pierPos2D.Y),
                    new Vector3(pierThickX + 0.9f, pierCapHeight, deckWidth * (isMainArchPier ? 1.02f : 0.94f)));

                // Subtle flush steel expansion joint on asphalt directly above each main pier
                AppendBridgeBox(jointSteelSt, deckBasis,
                    topCenter + axisX * ((t - 0.5f) * length) + axisY * 0.032f,
                    new Vector3(0.18f, 0.010f, roadwayWidth));

                // Prominent upstream & downstream triangular concrete icebreakers jutting clearly past the deck edges
                float iceTopY = MathF.Min(pierCapBottomY + 0.10f, deckBottomY - 0.14f);
                if (iceTopY > pierBaseY + 0.6f)
                {
                    float iceH = iceTopY - pierBaseY;
                    for (int noseSign = -1; noseSign <= 1; noseSign += 2)
                    {
                        Vector3 baseCenter = new(pierPos2D.X, pierBaseY, pierPos2D.Y);
                        AppendPierIcebreaker(concreteSt, baseCenter, pierAxisX, pierAxisZ * noseSign,
                            pierThickX * 0.52f, pierWidthZ * 0.5f, iceNoseLen, iceH);
                    }
                }

                // Dark wet algae/splash collar wrapping both the pier shaft and icebreaker base around water level Y = 2.0m
                if (bedY < 2.25f && pierCapBottomY > 1.7f)
                {
                    float wetBot = MathF.Max(pierBaseY, 1.35f);
                    float wetTop = MathF.Min(pierCapBottomY, 2.52f);
                    float wetH = wetTop - wetBot;
                    if (wetH > 0.15f)
                    {
                        AppendBridgeBox(wetConcreteSt, pierBasis,
                            new Vector3(pierPos2D.X, wetBot + wetH * 0.5f, pierPos2D.Y),
                            new Vector3(pierThickX + 0.08f, wetH, pierWidthZ + 0.08f));
                        for (int noseSign = -1; noseSign <= 1; noseSign += 2)
                        {
                            Vector3 wetBase = new(pierPos2D.X, wetBot, pierPos2D.Y);
                            AppendPierIcebreaker(wetConcreteSt, wetBase, pierAxisX, pierAxisZ * noseSign,
                                pierThickX * 0.54f, pierWidthZ * 0.5f, iceNoseLen + 0.06f, wetH);
                        }
                    }
                }

                // Keep a lightweight named pier marker node for diagnostics / future per-span destruction hooks
                Node3D pierMarker = new()
                {
                    Name = $"Pier_{placedPiers}",
                    Position = new Vector3(pierPos2D.X, pierBaseY + pierShaftHeight * 0.5f, pierPos2D.Y)
                };
                bridgeRoot.AddChild(pierMarker);
            }

            AddCombinedBridgeMesh(bridgeRoot, "ConcreteDetails", concreteSt, concreteMat, castShadows: true);
            AddCombinedBridgeMesh(bridgeRoot, "WetPierCollars", wetConcreteSt, wetConcreteMat, castShadows: false, maxRange: 750f);
            AddCombinedBridgeMesh(bridgeRoot, "SteelSuperstructure", steelSt, bridgeSteelMat, castShadows: true);
            for (int asi = 0; asi < 4; asi++)
            {
                AddCombinedBridgeMesh(bridgeRoot, $"SteelArchSec_{asi}", archSectionSt[asi], archSteelMat, castShadows: true);
            }
            AddCombinedBridgeMesh(bridgeRoot, "SteelGirders", darkSteelSt, darkSteelMat, castShadows: true, maxRange: 950f);
            AddCombinedBridgeMesh(bridgeRoot, "ExpansionJoints", jointSteelSt, jointSteelMat, castShadows: false, maxRange: 650f);
            AddCombinedBridgeMesh(bridgeRoot, "BankRiprap", riprapSt, riprapMat, castShadows: false, maxRange: 800f);
            AddCombinedBridgeMesh(bridgeRoot, "HazardMarkersWhite", hazardWhiteSt, hazardWhiteMat, castShadows: false, maxRange: 600f);
            AddCombinedBridgeMesh(bridgeRoot, "HazardMarkersBlack", hazardBlackSt, hazardBlackMat, castShadows: false, maxRange: 600f);

            int bridgeStructureId = crossing.Id switch
            {
                "CROSS-N" => 1,
                "CROSS-C" => 2,
                "CROSS-S" => 3,
                _ => _bridgeVisuals.Count + 1
            };
            BridgeVisualState visualState = new()
            {
                Id = new StructureId(bridgeStructureId),
                BridgeRoot = bridgeRoot,
                PA = pA,
                PB = pB,
                AxisX = axisX,
                AxisY = axisY,
                AxisZ = axisZ,
                DeckBasis = deckBasis,
                Length = length,
                DeckWidth = deckWidth,
                RoadwayWidth = roadwayWidth,
                SlabThickness = slabThickness,
                GirderHeight = girderHeight,
                ArchHalfSpan = archHalfSpan,
                ArchHingeWest = topCenter - axisX * archHalfSpan,
                ArchHingeEast = topCenter + axisX * archHalfSpan,
                IsMainHighway = isMainHighway,
                ConcreteMat = concreteMat,
                WetConcreteMat = wetConcreteMat,
                SteelMat = isMainHighway ? archSteelMat : bridgeSteelMat,
                CharredSteelMat = charredSteelMat,
                DarkSteelMat = darkSteelMat,
                RoadMat = deckRoadMat
            };
            visualState.ArchSectionPivots[0] = topCenter - axisX * archHalfSpan;
            visualState.ArchSectionPivots[1] = topCenter - axisX * (archHalfSpan * 0.25f) + axisY * 13.5f;
            visualState.ArchSectionPivots[2] = topCenter + axisX * (archHalfSpan * 0.25f) + axisY * 13.5f;
            visualState.ArchSectionPivots[3] = topCenter + axisX * archHalfSpan;
            for (int ci = 0; ci < bridgeRoot.GetChildCount(); ci++)
            {
                if (bridgeRoot.GetChild(ci) is Node3D child)
                {
                    string childName = child.Name;
                    if (isMainHighway && childName.StartsWith("SteelArchSec_", StringComparison.Ordinal) &&
                        int.TryParse(childName.AsSpan("SteelArchSec_".Length), out int secIdx) &&
                        (uint)secIdx < 4u)
                    {
                        visualState.ArchSections[secIdx] = child;
                    }
                    else if (!isMainHighway && childName == "SteelSuperstructure")
                    {
                        visualState.CollapsingArchNodes.Add(child);
                    }
                    else if (childName is "Deck" or "Roadway" or "ConcreteDetails" or "SteelSuperstructure" or "SteelGirders" or "ExpansionJoints" or "HazardMarkersWhite" or "HazardMarkersBlack")
                    {
                        visualState.IntactSpanNodes.Add(child);
                    }
                }
            }
            _bridgeVisuals[visualState.Id] = visualState;
        }
    }

    internal void SyncBridgeStates(ReadOnlySpan<BridgeObservation> bridges, bool snapImmediate = false)
    {
        for (int i = 0; i < bridges.Length; i++)
        {
            BridgeObservation obs = bridges[i];
            if (_bridgeVisuals.TryGetValue(obs.Id, out BridgeVisualState? visual) && visual.AppliedState != obs.State)
            {
                ApplyBridgeDamageState(visual, obs.State, animateCollapse: !snapImmediate);
            }
        }
    }

    internal void ApplyBridgeVisualState(StructureId bridgeId, BridgeDamageState state, bool animateCollapse = false)
    {
        if (_bridgeVisuals.TryGetValue(bridgeId, out BridgeVisualState? visual) && visual.AppliedState != state)
        {
            ApplyBridgeDamageState(visual, state, animateCollapse);
        }
    }

    internal void UpdateBridgeCollapse(double delta)
    {
        if (_activeBridgeCollapseCount <= 0)
            return;

        float dt = (float)delta;
        if (dt <= 0f) return;

        // Progressive 4-section structural failure (~2.55s total):
        // 0.00..1.18s crown blowout (sections 1 & 2 snap loose and drop into mid-river)
        // 0.14..1.42s broken roadway slabs groan & plunge into water
        // 0.38..2.45s outer arch haunches (sections 0 & 3) lose lateral thrust and slowly buckle/topple heavily into the river!
        const float DelayA = 0.14f;
        const float AnimDurationA = 1.12f;
        const float DelayB = 0.28f;
        const float AnimDurationB = 1.22f;
        const float AnimDurationTruss = 1.35f;
        const float TotalDuration = 2.55f;

        // Per-section progressive collapse timings: [0]=WestHaunch, [1]=WestCrown, [2]=EastCrown, [3]=EastHaunch
        ReadOnlySpan<float> secDelays = [0.38f, 0.00f, 0.10f, 0.54f];
        ReadOnlySpan<float> secDurations = [1.82f, 1.08f, 1.18f, 1.92f];

        foreach (BridgeVisualState v in _bridgeVisuals.Values)
        {
            if (v.CollapseAnimTime < 0f)
                continue;

            v.CollapseAnimTime += dt;

            // Progressive 4-piece arch collapse on CROSS-C: crown pieces shatter and drop cleanly into water,
            // then outer haunches lose support and sink heavily into the river with hydrodynamic drag (no rubber bounce!).
            for (int si = 0; si < 4; si++)
            {
                Node3D? secNode = v.ArchSections[si];
                if (secNode is null) continue;
                float uSec = Math.Clamp((v.CollapseAnimTime - secDelays[si]) / secDurations[si], 0f, 1f);
                float easedSec = (si == 1 || si == 2) ? EaseWaterPlunge(uSec) : EaseHeavyArchTopple(uSec);
                secNode.Visible = true;
                secNode.Transform = ComputeArchSectionTransform(v, si, easedSec);
            }

            // Dramatic sideways buckle and gravity plunge of steel truss on secondary crossings
            if (v.CollapsingArchNodes.Count > 0)
            {
                float uArch = Math.Clamp(v.CollapseAnimTime / AnimDurationTruss, 0f, 1f);
                if (uArch >= 1f)
                {
                    for (int ai = 0; ai < v.CollapsingArchNodes.Count; ai++)
                    {
                        v.CollapsingArchNodes[ai].Visible = false;
                        v.CollapsingArchNodes[ai].Transform = Transform3D.Identity;
                    }
                }
                else
                {
                    float easeDrop = uArch * uArch;
                    float easeRoll = uArch * (2f - uArch);
                    Vector3 mid = (v.PA + v.PB) * 0.5f;
                    float dropDist = 10.5f * easeDrop;
                    Basis rollWorld = new Basis(v.AxisX, 0.44f * easeRoll)
                        * new Basis(v.AxisY, 0.08f * easeRoll)
                        * new Basis(v.AxisZ, -0.07f * easeDrop);
                    Vector3 shiftedOrigin = mid - rollWorld * mid + Vector3.Down * dropDist;
                    Transform3D archXform = new(rollWorld, shiftedOrigin);
                    for (int ai = 0; ai < v.CollapsingArchNodes.Count; ai++)
                    {
                        v.CollapsingArchNodes[ai].Visible = true;
                        v.CollapsingArchNodes[ai].Transform = archXform;
                    }
                }
            }

            // Reveal river-eddy foam collars smoothly as crown, slabs, and haunches settle into the river
            if (v.WaterFoamRoot is not null)
            {
                bool showFoam = v.CollapseAnimTime >= 0.72f;
                v.WaterFoamRoot.Visible = showFoam;
                if (showFoam)
                {
                    float uF = Math.Clamp((v.CollapseAnimTime - 0.72f) / 1.15f, 0.15f, 1f);
                    float sF = 0.45f + 0.55f * (uF * (2f - uF));
                    for (int fi = 0; fi < v.WaterFoamRoot.GetChildCount(); fi++)
                    {
                        if (v.WaterFoamRoot.GetChild(fi) is Node3D fp)
                        {
                            fp.Scale = new Vector3(sF, sF, 1f);
                        }
                    }
                }
            }

            // Asymmetric gravity-accelerated drop for West slab (HingePivotA)
            if (v.HingePivotA is not null)
            {
                float uA = Math.Clamp((v.CollapseAnimTime - DelayA) / AnimDurationA, 0f, 1f);
                float easedA = EaseBridgeDrop(uA);
                v.HingePivotA.Basis = v.HingeStartBasisA.Slerp(v.HingeEndBasisA, easedA);
            }

            // Slightly delayed gravity-accelerated drop for East slab (HingePivotB)
            if (v.HingePivotB is not null)
            {
                float uB = Math.Clamp((v.CollapseAnimTime - DelayB) / AnimDurationB, 0f, 1f);
                float easedB = EaseBridgeDrop(uB);
                v.HingePivotB.Basis = v.HingeStartBasisB.Slerp(v.HingeEndBasisB, easedB);
            }

            // Mid-river shattered deck falls vertically into the water
            if (v.MidWreckNode is not null)
            {
                float uM = Math.Clamp(v.CollapseAnimTime / 0.78f, 0f, 1f);
                float dropM = uM * uM;
                v.MidWreckNode.Position = v.MidWreckStartPos.Lerp(v.MidWreckEndPos, dropM);
            }

            // Wave 1 (0.82s): broken crown sections & plunging roadway slabs slam into the river -> full splash curtain + concrete dust
            if (!v.SecondarySplashFired && v.CollapseAnimTime >= 0.82f)
            {
                v.SecondarySplashFired = true;
                Vector3 mid = (v.PA + v.PB) * 0.5f;
                OnBridgeCollapseWaterSplash?.Invoke(v.SplashPosA, v.SplashPosB, mid, v.AxisX, 0);
            }

            // Wave 2 (1.68s): heavy West arch haunch finally slams sideways downstream (South) into the river
            if (!v.ArchSplashWestFired && v.CollapseAnimTime >= 1.68f)
            {
                v.ArchSplashWestFired = true;
                Vector3 mid = (v.PA + v.PB) * 0.5f;
                OnBridgeCollapseWaterSplash?.Invoke(v.ArchSplashWest, v.ArchSplashEast, mid, v.AxisX, 1);
            }

            // Wave 3 (1.92s): heavy East arch haunch finally slams sideways upstream (North) into the river
            if (!v.ArchSplashEastFired && v.CollapseAnimTime >= 1.92f)
            {
                v.ArchSplashEastFired = true;
                Vector3 mid = (v.PA + v.PB) * 0.5f;
                OnBridgeCollapseWaterSplash?.Invoke(v.ArchSplashWest, v.ArchSplashEast, mid, v.AxisX, 2);
            }

            if (v.CollapseAnimTime >= TotalDuration)
            {
                if (v.HingePivotA is not null) v.HingePivotA.Basis = v.HingeEndBasisA;
                if (v.HingePivotB is not null) v.HingePivotB.Basis = v.HingeEndBasisB;
                if (v.MidWreckNode is not null) v.MidWreckNode.Position = v.MidWreckEndPos;
                if (v.WaterFoamRoot is not null)
                {
                    v.WaterFoamRoot.Visible = true;
                    for (int fi = 0; fi < v.WaterFoamRoot.GetChildCount(); fi++)
                    {
                        if (v.WaterFoamRoot.GetChild(fi) is Node3D fp)
                        {
                            fp.Scale = Vector3.One;
                        }
                    }
                }
                for (int si = 0; si < 4; si++)
                {
                    Node3D? secNode = v.ArchSections[si];
                    if (secNode is not null)
                    {
                        secNode.Visible = true;
                        secNode.Transform = ComputeArchSectionTransform(v, si, 1f);
                    }
                }
                for (int ai = 0; ai < v.CollapsingArchNodes.Count; ai++)
                {
                    v.CollapsingArchNodes[ai].Visible = false;
                    v.CollapsingArchNodes[ai].Transform = Transform3D.Identity;
                }
                v.CollapseAnimTime = -1f;
                _activeBridgeCollapseCount = Math.Max(0, _activeBridgeCollapseCount - 1);
            }
        }
    }

    private static Transform3D ComputeArchSectionTransform(BridgeVisualState v, int sectionIndex, float progress)
    {
        float p = Math.Clamp(progress, 0f, 1.05f);
        if (p <= 0.0001f)
            return Transform3D.Identity;

        Vector3 pivot = v.ArchSectionPivots[sectionIndex];
        float rollAngle;
        float pitchAngle;
        float yawAngle;
        Vector3 worldShift;

        switch (sectionIndex)
        {
            case 0: // West Haunch: loses crown thrust, leans slowly downstream (South) and plunges off west pier into river
                rollAngle = 1.18f * p;
                pitchAngle = -0.32f * p;
                yawAngle = 0.09f * p;
                worldShift = Vector3.Down * (5.2f * p);
                break;
            case 1: // West Crown: snaps loose immediately, twists sideways & plunges into mid-river channel with X-bracing exposed
                rollAngle = 0.56f * p;
                pitchAngle = -0.38f * p;
                yawAngle = 0.22f * p;
                worldShift = Vector3.Down * (15.4f * p) + v.AxisZ * (3.6f * p) - v.AxisX * (1.8f * p);
                break;
            case 2: // East Crown: breaks slightly later in opposite twist, crashing asymmetrically into center channel
                rollAngle = -0.66f * p;
                pitchAngle = 0.44f * p;
                yawAngle = -0.26f * p;
                worldShift = Vector3.Down * (15.8f * p) - v.AxisZ * (4.2f * p) + v.AxisX * (1.6f * p);
                break;
            default: // East Haunch: buckles last and heaviest upstream (North) off east pier into river
                rollAngle = -1.24f * p;
                pitchAngle = 0.29f * p;
                yawAngle = -0.07f * p;
                worldShift = Vector3.Down * (5.3f * p);
                break;
        }

        Basis rot = new Basis(v.AxisZ, pitchAngle)
            * new Basis(v.AxisY, yawAngle)
            * new Basis(v.AxisX, rollAngle);
        Vector3 origin = pivot - rot * pivot + worldShift;
        return new Transform3D(rot, origin);
    }

    private static float EaseWaterPlunge(float u)
    {
        // Pure gravity acceleration into water followed by smooth hydrodynamic drag deceleration (zero rubber bounce)
        if (u <= 0f) return 0f;
        if (u >= 1f) return 1f;
        if (u < 0.72f)
        {
            float t = u / 0.72f;
            return 0.78f * t * t;
        }
        float s = (u - 0.72f) / 0.28f;
        return 0.78f + 0.22f * (1f - (1f - s) * (1f - s));
    }

    private static float EaseHeavyArchTopple(float u)
    {
        // Massive steel arch starts leaning slowly under cubic/quadratic inertia, accelerates into the river,
        // and decelerates smoothly into water drag as it comes to rest on the riverbed (zero bounce).
        if (u <= 0f) return 0f;
        if (u >= 1f) return 1f;
        if (u < 0.76f)
        {
            float t = u / 0.76f;
            return 0.82f * (0.35f * t * t + 0.65f * t * t * t);
        }
        float s = (u - 0.76f) / 0.24f;
        return 0.82f + 0.18f * (1f - (1f - s) * (1f - s));
    }

    private static float EaseBridgeDrop(float u)
    {
        // Gravity acceleration followed by a subtle damped structural settle when hitting water/bed
        if (u < 0.86f)
        {
            float t = u / 0.86f;
            return t * t * 1.03f;
        }
        float s = (u - 0.86f) / 0.14f;
        return 1.03f - 0.03f * (3f * s * s - 2f * s * s * s);
    }

    private void ApplyBridgeDamageState(BridgeVisualState visual, BridgeDamageState newState, bool animateCollapse)
    {
        visual.AppliedState = newState;

        if (newState == BridgeDamageState.Damaged)
        {
            if (visual.DamagedRoot is null)
            {
                visual.DamagedRoot = BuildDamagedBridgeOverlay(visual);
                visual.BridgeRoot.AddChild(visual.DamagedRoot);
            }
            visual.DamagedRoot.Visible = true;
            return;
        }

        if (newState == BridgeDamageState.Destroyed)
        {
            for (int i = 0; i < visual.IntactSpanNodes.Count; i++)
            {
                visual.IntactSpanNodes[i].Visible = false;
            }
            if (visual.DamagedRoot is not null)
            {
                visual.DamagedRoot.Visible = false;
            }
            if (visual.DestroyedRoot is null)
            {
                visual.DestroyedRoot = BuildDestroyedBridgeRuins(visual);
                visual.BridgeRoot.AddChild(visual.DestroyedRoot);
            }
            visual.DestroyedRoot.Visible = true;

            if (animateCollapse)
            {
                // Exclude collapsing arch sections from planar water reflection while plunging below Y=2.0m
                // so the mirrored reflection camera never projects submerged steel upside-down on the river.
                for (int si = 0; si < 4; si++)
                {
                    Node3D? secNode = visual.ArchSections[si];
                    if (secNode is not null)
                    {
                        secNode.Transform = Transform3D.Identity;
                        secNode.Visible = true;
                        if (secNode is VisualInstance3D viS) viS.Layers = ReflectionExcludeLayer;
                    }
                }
                for (int ai = 0; ai < visual.CollapsingArchNodes.Count; ai++)
                {
                    visual.CollapsingArchNodes[ai].Transform = Transform3D.Identity;
                    visual.CollapsingArchNodes[ai].Visible = true;
                    if (visual.CollapsingArchNodes[ai] is VisualInstance3D viA) viA.Layers = ReflectionExcludeLayer;
                }
                if (visual.HingePivotA is not null) visual.HingePivotA.Basis = visual.HingeStartBasisA;
                if (visual.HingePivotB is not null) visual.HingePivotB.Basis = visual.HingeStartBasisB;
                if (visual.MidWreckNode is not null) visual.MidWreckNode.Position = visual.MidWreckStartPos;
                if (visual.WaterFoamRoot is not null)
                {
                    visual.WaterFoamRoot.Visible = false;
                }
                if (visual.CollapseAnimTime < 0f)
                {
                    _activeBridgeCollapseCount++;
                }
                visual.CollapseAnimTime = 0f;
                visual.SecondarySplashFired = false;
                visual.ArchSplashWestFired = false;
                visual.ArchSplashEastFired = false;
            }
            else
            {
                for (int si = 0; si < 4; si++)
                {
                    Node3D? secNode = visual.ArchSections[si];
                    if (secNode is not null)
                    {
                        secNode.Visible = true;
                        secNode.Transform = ComputeArchSectionTransform(visual, si, 1f);
                        if (secNode is VisualInstance3D viS) viS.Layers = ReflectionExcludeLayer;
                    }
                }
                for (int ai = 0; ai < visual.CollapsingArchNodes.Count; ai++)
                {
                    visual.CollapsingArchNodes[ai].Visible = false;
                    visual.CollapsingArchNodes[ai].Transform = Transform3D.Identity;
                }
                if (visual.HingePivotA is not null) visual.HingePivotA.Basis = visual.HingeEndBasisA;
                if (visual.HingePivotB is not null) visual.HingePivotB.Basis = visual.HingeEndBasisB;
                if (visual.MidWreckNode is not null) visual.MidWreckNode.Position = visual.MidWreckEndPos;
                if (visual.WaterFoamRoot is not null)
                {
                    visual.WaterFoamRoot.Visible = true;
                    for (int fi = 0; fi < visual.WaterFoamRoot.GetChildCount(); fi++)
                    {
                        if (visual.WaterFoamRoot.GetChild(fi) is Node3D fp)
                        {
                            fp.Scale = Vector3.One;
                        }
                    }
                }
                visual.CollapseAnimTime = -1f;
                visual.SecondarySplashFired = true;
                visual.ArchSplashWestFired = true;
                visual.ArchSplashEastFired = true;
            }
        }
    }

    private static ShaderMaterial CreateBridgeRuinsFoamMaterial()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode depth_draw_never, cull_disabled, diffuse_lambert;

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.5);
    return fract(p.x * p.y);
}

float vnoise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

void fragment() {
    vec2 centered = (UV - 0.5) * 2.0;
    float r = length(centered);
    float radial = smoothstep(1.0, 0.30, r);
    float ring = smoothstep(0.14, 0.46, r) * smoothstep(1.0, 0.58, r);
    vec2 flow_uv = UV * vec2(6.5, 5.2) + vec2(0.0, -TIME * 0.26);
    float n1 = vnoise(flow_uv);
    float n2 = vnoise(flow_uv * 2.4 + vec2(TIME * 0.14, -TIME * 0.40));
    float lacy = smoothstep(0.42, 0.82, n1 * 0.58 + n2 * 0.42);
    float wave_ripple = 0.5 + 0.5 * sin(r * 16.0 - TIME * 2.2 + n1 * 3.0);
    float alpha = (radial * lacy * 0.28 + ring * wave_ripple * lacy * 0.20) * smoothstep(1.0, 0.72, r);
    ALBEDO = mix(vec3(0.55, 0.62, 0.62), vec3(0.80, 0.84, 0.85), lacy);
    ROUGHNESS = 0.72;
    SPECULAR = 0.22;
    ALPHA = clamp(alpha, 0.0, 0.28);
}
"""
        };
        return new ShaderMaterial
        {
            Shader = shader,
            RenderPriority = -54
        };
    }

    private static StandardMaterial3D CreateBridgeCraterMaterial(int variantIndex)
    {
        ParticleEffects.CraterDecalTextures[] variants = ParticleEffects.CraterDecalVariants;
        ParticleEffects.CraterDecalTextures tex = variants[Math.Abs(variantIndex) % variants.Length];
        return new StandardMaterial3D
        {
            AlbedoTexture = tex.Albedo,
            NormalEnabled = true,
            NormalTexture = tex.Normal,
            NormalScale = 1.15f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            Roughness = 0.94f,
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            RenderPriority = -20
        };
    }

    private StandardMaterial3D GetCachedBridgeCraterMaterial(int variantIndex)
    {
        if (_bridgeCraterMaterials is not null && _bridgeCraterMaterials.Length > 0)
        {
            return _bridgeCraterMaterials[Math.Abs(variantIndex) % _bridgeCraterMaterials.Length];
        }
        return CreateBridgeCraterMaterial(variantIndex);
    }

    private Node3D BuildDamagedBridgeOverlay(BridgeVisualState v)
    {
        Node3D root = new() { Name = "DamagedOverlay" };
        SurfaceTool rubbleSt = new();
        rubbleSt.Begin(Mesh.PrimitiveType.Triangles);

        Vector3 mid = (v.PA + v.PB) * 0.5f;
        float halfW = v.RoadwayWidth * 0.34f;
        // 4 organic circular shell craters + scattered chipped concrete spall chunks (zero boxy black rectangles)
        (float AlongFrac, float AcrossFrac, float Diameter, float Yaw)[] craters =
        [
            (-0.14f, -0.32f, 5.2f, 0.4f),
            (-0.02f,  0.26f, 6.4f, 1.9f),
            ( 0.08f, -0.18f, 4.6f, 3.1f),
            ( 0.17f,  0.34f, 4.9f, 5.2f),
        ];

        for (int i = 0; i < craters.Length; i++)
        {
            var cr = craters[i];
            Vector3 c = mid + v.AxisX * (cr.AlongFrac * v.Length) + v.AxisZ * (cr.AcrossFrac * halfW) + v.AxisY * 0.055f;
            MeshInstance3D craterMesh = new()
            {
                Name = $"DamageCrater_{i}",
                Mesh = new QuadMesh { Size = new Vector2(cr.Diameter, cr.Diameter) },
                MaterialOverride = GetCachedBridgeCraterMaterial(i + v.Id.Value),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Transform = new Transform3D(
                    v.DeckBasis * new Basis(Vector3.Up, cr.Yaw) * new Basis(Vector3.Right, -Mathf.Pi * 0.5f),
                    c)
            };
            root.AddChild(craterMesh);

            // Small irregular concrete spall chunks thrown around each blast rim
            for (int r = 0; r < 3; r++)
            {
                float ang = cr.Yaw + r * 2.1f;
                Vector3 off = (v.AxisX * MathF.Cos(ang) + v.AxisZ * MathF.Sin(ang)) * (cr.Diameter * 0.36f);
                Basis rb = v.DeckBasis * Basis.FromEuler(new Vector3(r * 0.3f, ang, (r - 1) * 0.25f));
                AppendBridgeBox(rubbleSt, rb, c + off + v.AxisY * 0.12f, new Vector3(0.55f + r * 0.18f, 0.22f, 0.48f + (r % 2) * 0.20f));
            }
        }

        AddCombinedBridgeMesh(root, "DamageRubble", rubbleSt, v.ConcreteMat, castShadows: false, maxRange: 850f);
        return root;
    }

    private Node3D BuildDestroyedBridgeRuins(BridgeVisualState v)
    {
        Node3D root = new() { Name = "DestroyedSpan" };

        SurfaceTool staticConcreteSt = new();
        staticConcreteSt.Begin(Mesh.PrimitiveType.Triangles);
        SurfaceTool staticSteelSt = new();
        staticSteelSt.Begin(Mesh.PrimitiveType.Triangles);
        SurfaceTool staticDarkSteelSt = new();
        staticDarkSteelSt.Begin(Mesh.PrimitiveType.Triangles);

        Vector3 mid = (v.PA + v.PB) * 0.5f;
        float waterY = 2.0f;

        // Locate exact bank/channel-pier break distances by sampling terrain along the bridge span
        // so dry-land approach viaducts stay standing and ONLY the center river span collapses into water.
        float FindShoreBreakDistance(Vector3 startPt, Vector3 inwardDir)
        {
            float maxSearch = v.Length * 0.40f;
            float found = v.Length * 0.28f;
            for (float d = 12f; d <= maxSearch; d += 2.0f)
            {
                Vector3 probe = startPt + inwardDir * d;
                if (_plan.SampleTerrainElevation(probe.X, probe.Z) < waterY + 0.35f)
                {
                    found = Math.Clamp(d + 2.0f, 16f, maxSearch);
                    break;
                }
            }
            return found;
        }

        // On CROSS-C, snap the fracture directly to the two monumental channel arch piers (+/- ArchHalfSpan)
        // so the standing piers, concrete pilasters, and approach streetlamps never jump when the span collapses.
        // On truss bridges, sample terrain elevation to locate the exact riverbank break line.
        float stubLenA;
        float stubLenB;
        if (v.IsMainHighway && v.ArchHalfSpan > 10f)
        {
            float archPierDist = MathF.Max(18f, v.Length * 0.5f - v.ArchHalfSpan);
            stubLenA = archPierDist;
            stubLenB = archPierDist;
        }
        else
        {
            stubLenA = FindShoreBreakDistance(v.PA, v.AxisX) - 1.5f;
            stubLenB = FindShoreBreakDistance(v.PB, -v.AxisX) + 4.0f;
        }
        float riverGap = MathF.Max(28f, v.Length - stubLenA - stubLenB);
        float plungeLenA = Math.Clamp(riverGap * 0.40f, 16f, 36f);
        float plungeLenB = Math.Clamp(riverGap * 0.31f, 13f, 28f);
        float curbW = v.IsMainHighway ? 1.30f : 0.65f;

        // 1. Both surviving dry-bank approach viaducts + jagged fractured lips + hinged plunging spans
        for (int endSign = -1; endSign <= 1; endSign += 2)
        {
            bool isWest = endSign < 0;
            Vector3 endPt = isWest ? v.PA : v.PB;
            Vector3 inward = isWest ? v.AxisX : -v.AxisX;
            float stubLen = isWest ? stubLenA : stubLenB;
            float plungeLen = isWest ? plungeLenA : plungeLenB;
            Vector3 stubEndPt = endPt + inward * stubLen;

            // Surviving approach deck concrete slab (recessed 3.2m back from jagged fracture fingers)
            float solidLen = MathF.Max(8f, stubLen - 3.2f);
            Vector3 stubCenter = endPt + inward * (solidLen * 0.5f) - v.AxisY * (v.SlabThickness * 0.5f);
            AppendBridgeBox(staticConcreteSt, v.DeckBasis, stubCenter, new Vector3(solidLen + 0.6f, v.SlabThickness, v.DeckWidth));

            // Jagged stepped concrete fracture fingers along the break lip (4 uneven strips across deck width)
            float[] fingerExt = isWest ? [3.8f, 1.6f, 4.4f, 2.3f] : [2.1f, 4.2f, 1.4f, 3.6f];
            float stripW = v.DeckWidth / fingerExt.Length;
            for (int f = 0; f < fingerExt.Length; f++)
            {
                float zCenter = ((f + 0.5f) / fingerExt.Length - 0.5f) * v.DeckWidth;
                float flen = fingerExt[f];
                Vector3 fPos = endPt + inward * (solidLen + flen * 0.5f) - v.AxisY * (v.SlabThickness * 0.5f) + v.AxisZ * zCenter;
                AppendBridgeBox(staticConcreteSt, v.DeckBasis, fPos, new Vector3(flen + 0.3f, v.SlabThickness, stripW + 0.08f));
            }

            // Under-deck girders + jagged bent steel I-beams / exposed rebar jutting past the concrete fracture lip
            int girderCount = v.IsMainHighway ? 5 : 3;
            float girderSpanZ = v.DeckWidth - 1.4f;
            for (int g = 0; g < girderCount; g++)
            {
                float gt = girderCount > 1 ? (float)g / (girderCount - 1) - 0.5f : 0f;
                float zG = gt * girderSpanZ;
                float overhang = 1.6f + ((g * 3 + (isWest ? 1 : 2)) % 4) * 0.95f;
                AppendBridgeBox(v.IsMainHighway ? staticConcreteSt : staticDarkSteelSt, v.DeckBasis,
                    endPt + inward * (stubLen * 0.5f) - v.AxisY * (v.SlabThickness + v.GirderHeight * 0.5f) + v.AxisZ * zG,
                    new Vector3(stubLen, v.GirderHeight, 0.42f));
                // Bent exposed steel rebar / I-beam stub poking raggedly into the gap
                Basis bentBarBasis = v.DeckBasis * Basis.FromEuler(new Vector3((g - 2) * 0.08f, (g % 2 == 0 ? 0.09f : -0.11f), isWest ? -0.26f : 0.28f));
                AppendBridgeBox(staticDarkSteelSt, bentBarBasis,
                    stubEndPt + inward * (overhang * 0.5f) - v.AxisY * (v.SlabThickness * 0.75f + 0.18f) + v.AxisZ * zG,
                    new Vector3(overhang + 1.8f, 0.22f, 0.24f));
            }

            // Surviving asphalt wearing surface on the intact approach viaduct
            ArrayMesh stubRoad = BuildBridgeRoadwayMesh(endPt, endPt + inward * (stubLen - 0.6f), inward, v.AxisY, v.AxisZ, stubLen - 0.6f, v.RoadwayWidth, 0.028f);
            root.AddChild(new MeshInstance3D
            {
                Name = isWest ? "StubRoadA" : "StubRoadB",
                Mesh = stubRoad,
                MaterialOverride = v.RoadMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });

            // Blast crater right at the snapped fracture edge on the approach road
            root.AddChild(new MeshInstance3D
            {
                Name = isWest ? "FractureCraterA" : "FractureCraterB",
                Mesh = new QuadMesh { Size = new Vector2(v.RoadwayWidth * 0.92f, 6.2f) },
                MaterialOverride = GetCachedBridgeCraterMaterial(isWest ? 0 : 2),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Transform = new Transform3D(
                    v.DeckBasis * new Basis(Vector3.Right, -Mathf.Pi * 0.5f),
                    stubEndPt - inward * 1.8f + v.AxisY * 0.055f)
            });

            // Raised curbs and steel guardrails along the intact approach viaduct (stopping jaggedly before fracture)
            for (int side = -1; side <= 1; side += 2)
            {
                float zCurb = side * (v.DeckWidth * 0.5f - curbW * 0.5f);
                float sideStubLen = stubLen - (side > 0 ? (isWest ? 1.8f : 0.5f) : (isWest ? 0.4f : 2.1f));
                AppendBridgeBox(staticConcreteSt, v.DeckBasis,
                    endPt + inward * (sideStubLen * 0.5f) + v.AxisY * 0.13f + v.AxisZ * zCurb,
                    new Vector3(sideStubLen, 0.26f, curbW));

                float zRail = side * (v.DeckWidth * 0.5f - 0.16f);
                float railLen = MathF.Max(4f, sideStubLen - 1.5f);
                AppendBridgeBox(staticSteelSt, v.DeckBasis,
                    endPt + inward * (railLen * 0.5f) + v.AxisY * 0.96f + v.AxisZ * zRail,
                    new Vector3(railLen, 0.12f, 0.10f));
                AppendBridgeBox(staticSteelSt, v.DeckBasis,
                    endPt + inward * (railLen * 0.5f) + v.AxisY * 0.56f + v.AxisZ * zRail,
                    new Vector3(railLen, 0.18f, 0.08f));
                int posts = Math.Max(3, (int)(railLen / 5.0f));
                for (int p = 0; p <= posts; p++)
                {
                    float pd = (float)p / posts * railLen;
                    AppendBridgeBox(staticSteelSt, v.DeckBasis,
                        endPt + inward * pd + v.AxisY * 0.56f + v.AxisZ * zRail,
                        new Vector3(0.14f, 1.05f, 0.14f));
                }
            }

            // Standing concrete channel pier + overhanging crosshead cap directly supporting the fracture lip
            float bedY = _plan.SampleTerrainElevation(stubEndPt.X, stubEndPt.Z);
            float pierTopY = stubEndPt.Y - v.SlabThickness;
            float pierBaseY = MathF.Min(bedY - 0.5f, 0.5f);
            float pierH = MathF.Max(2.5f, pierTopY - pierBaseY);
            AppendBridgeBox(staticConcreteSt, v.DeckBasis,
                new Vector3(stubEndPt.X, pierBaseY + pierH * 0.5f, stubEndPt.Z),
                new Vector3(3.4f, pierH, v.DeckWidth * 0.94f));
            AppendBridgeBox(staticConcreteSt, v.DeckBasis,
                new Vector3(stubEndPt.X, pierTopY - 0.45f, stubEndPt.Z),
                new Vector3(4.3f, 0.90f, v.DeckWidth * 1.04f));

            // On CROSS-C: keep the exact concrete arch-springing pilasters at both piers + surviving approach streetlamps,
            // plus grounded sheared arch-springer stubs curving cleanly out of the concrete pilasters (zero floating bars!)
            if (v.IsMainHighway)
            {
                float structuralDepth = v.SlabThickness + v.GirderHeight;
                for (int side = -1; side <= 1; side += 2)
                {
                    float zArch = side * (v.DeckWidth * 0.5f - 0.52f);
                    // Concrete arch-springing pilasters matching intact CROSS-C position
                    AppendBridgeBox(staticConcreteSt, v.DeckBasis,
                        stubEndPt + v.AxisY * (0.24f + 0.95f) + v.AxisZ * zArch,
                        new Vector3(3.1f, 1.95f, 1.42f));
                    AppendBridgeBox(staticConcreteSt, v.DeckBasis,
                        stubEndPt - v.AxisY * (structuralDepth * 0.5f) + v.AxisZ * (side * (v.DeckWidth * 0.5f - 0.10f)),
                        new Vector3(3.5f, structuralDepth + 0.35f, 1.15f));

                    // Surviving galvanized streetlamps along the intact dry-land approach viaducts
                    float lampSpacing = 24f;
                    for (float dLamp = 12f; dLamp <= stubLen - 4.5f; dLamp += lampSpacing)
                    {
                        Vector3 lampBase = endPt + inward * dLamp + v.AxisY * 0.24f + v.AxisZ * (side * (v.DeckWidth * 0.5f - 0.34f));
                        // Slight blast lean on the pole closest to the fracture
                        bool nearBlast = dLamp > stubLen - 18f;
                        Basis poleBasis = nearBlast
                            ? v.DeckBasis * Basis.FromEuler(new Vector3(side * 0.08f, 0f, isWest ? 0.12f : -0.10f))
                            : v.DeckBasis;
                        AppendBridgeBox(staticConcreteSt, v.DeckBasis, lampBase + v.AxisY * 0.30f, new Vector3(0.42f, 0.60f, 0.42f));
                        AppendBridgeBox(staticSteelSt, poleBasis, lampBase + poleBasis.Y * 3.7f, new Vector3(0.20f, 6.9f, 0.20f));
                        AppendBridgeBox(staticSteelSt, poleBasis,
                            lampBase + poleBasis.Y * 7.10f - poleBasis.Z * (side * 0.95f),
                            new Vector3(0.14f, 0.14f, 1.95f));
                        AppendBridgeBox(staticDarkSteelSt, poleBasis,
                            lampBase + poleBasis.Y * 6.98f - poleBasis.Z * (side * 1.80f),
                            new Vector3(0.36f, 0.16f, 0.66f));
                    }
                }
            }

            // 2. Animated hinged plunging center deck slab (real textured asphalt + jagged concrete + twisted steel!)
            Vector3 hingePt = stubEndPt + inward * 0.35f - v.AxisY * 0.14f;
            float dropY = stubEndPt.Y - (waterY - (isWest ? 1.15f : 0.65f));
            float pitchMag = MathF.Atan2(dropY, plungeLen);
            float signedPitch = isWest ? -pitchMag : pitchMag;
            float rollTwist = isWest ? 0.10f : -0.14f;
            float yawSkew = isWest ? 0.03f : -0.05f;

            Basis hingeStart = v.DeckBasis;
            Basis hingeEnd = v.DeckBasis * Basis.FromEuler(new Vector3(rollTwist, yawSkew, signedPitch));

            Node3D hingePivot = new()
            {
                Name = isWest ? "HingePivotA" : "HingePivotB",
                Position = hingePt,
                Basis = hingeEnd
            };
            root.AddChild(hingePivot);

            SurfaceTool slabConcreteSt = new();
            slabConcreteSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool slabSteelSt = new();
            slabSteelSt.Begin(Mesh.PrimitiveType.Triangles);
            SurfaceTool slabDarkSteelSt = new();
            slabDarkSteelSt.Begin(Mesh.PrimitiveType.Triangles);

            // Local space of hingePivot: X is along v.AxisX (inward = +X for west, -X for east), Y is up, Z is cross-deck
            Vector3 localInward = isWest ? Vector3.Right : Vector3.Left;
            float mainSlabLen = plungeLen - 3.6f;

            // Main concrete deck slab
            AppendBridgeBox(slabConcreteSt, Basis.Identity,
                localInward * (mainSlabLen * 0.5f) - Vector3.Up * (v.SlabThickness * 0.5f),
                new Vector3(mainSlabLen, v.SlabThickness + 0.14f, v.DeckWidth * 0.96f));

            // Jagged broken distal concrete fingers plunging into the water
            float[] distalExt = isWest ? [4.2f, 1.9f, 5.1f, 2.8f] : [3.4f, 4.9f, 2.2f, 1.5f];
            for (int f = 0; f < distalExt.Length; f++)
            {
                float zCenter = ((f + 0.5f) / distalExt.Length - 0.5f) * (v.DeckWidth * 0.94f);
                float flen = distalExt[f];
                AppendBridgeBox(slabConcreteSt, Basis.Identity,
                    localInward * (mainSlabLen + flen * 0.5f) - Vector3.Up * (v.SlabThickness * 0.5f) + Vector3.Back * zCenter,
                    new Vector3(flen + 0.3f, v.SlabThickness + 0.10f, stripW * 0.94f));
            }

            // REAL TEXTURED ASPHALT ROADWAY WITH WHITE LANE MARKINGS right on the plunging broken slab!
            ArrayMesh brokenRoad = BuildBridgeRoadwayMesh(
                Vector3.Zero,
                localInward * (mainSlabLen + 1.2f),
                localInward,
                Vector3.Up,
                isWest ? Vector3.Back : Vector3.Forward,
                mainSlabLen + 1.2f,
                v.RoadwayWidth,
                0.105f);
            hingePivot.AddChild(new MeshInstance3D
            {
                Name = isWest ? "PlungingRoadA" : "PlungingRoadB",
                Mesh = brokenRoad,
                MaterialOverride = v.RoadMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });

            // Circular blast craters + scattered concrete rubble chunks right on the tilted roadway
            hingePivot.AddChild(new MeshInstance3D
            {
                Name = isWest ? "PlungingCraterA" : "PlungingCraterB",
                Mesh = new QuadMesh { Size = new Vector2(6.4f, 6.4f) },
                MaterialOverride = GetCachedBridgeCraterMaterial(isWest ? 1 : 3),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Transform = new Transform3D(
                    new Basis(Vector3.Up, isWest ? 0.7f : 2.3f) * new Basis(Vector3.Right, -Mathf.Pi * 0.5f),
                    localInward * (mainSlabLen * 0.42f) + Vector3.Up * 0.135f + Vector3.Back * (isWest ? -1.4f : 1.7f))
            });

            // Broken curbs along edges of plunging slab + protruding twisted under-deck steel I-beams
            for (int side = -1; side <= 1; side += 2)
            {
                float zCurb = side * (v.DeckWidth * 0.5f - curbW * 0.5f);
                float cLen = mainSlabLen * (side < 0 ? 0.92f : 0.78f);
                AppendBridgeBox(slabConcreteSt, Basis.Identity,
                    localInward * (cLen * 0.5f) + Vector3.Up * 0.13f + Vector3.Back * zCurb,
                    new Vector3(cLen, 0.26f, curbW));
            }
            for (int g = -1; g <= 1; g++)
            {
                float zOff = g * (v.DeckWidth * 0.30f);
                float gExtra = 3.2f + Math.Abs(g) * 1.4f + (isWest ? 1.0f : 0.4f);
                AppendBridgeBox(slabDarkSteelSt, Basis.Identity,
                    localInward * ((mainSlabLen + gExtra) * 0.5f) - Vector3.Up * (v.SlabThickness + 0.24f) + Vector3.Back * zOff,
                    new Vector3(mainSlabLen + gExtra, 0.34f, 0.36f));
            }

            // Torn vertical hanger cables splayed across CROSS-C plunging slabs (the real toppled steel arches remain in the river!),
            // and collapsed side truss wreckage for secondary truss bridges.
            if (v.IsMainHighway)
            {
                for (int h = 0; h < 3; h++)
                {
                    Basis cableB = Basis.FromEuler(new Vector3(0.58f + h * 0.20f, h * 0.42f, isWest ? -0.42f : 0.38f));
                    AppendBridgeBox(slabDarkSteelSt, cableB,
                        localInward * (6.2f + h * 7.1f) + Vector3.Up * 0.48f + Vector3.Back * ((isWest ? 1f : -1f) * (v.DeckWidth * 0.26f - h * 0.65f)),
                        new Vector3(0.14f, 4.4f, 0.14f));
                }
            }
            else
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    float zTruss = side * (v.DeckWidth * 0.42f);
                    Basis trussB = Basis.FromEuler(new Vector3(side * (isWest ? 0.32f : -0.26f), side * 0.10f, 0.05f));
                    AppendBridgeBox(slabSteelSt, trussB,
                        localInward * (plungeLen * 0.48f) + Vector3.Up * 0.78f + Vector3.Back * zTruss,
                        new Vector3(plungeLen * 0.85f, 0.38f, 0.26f));
                }
            }

            // Scattered concrete rubble blocks resting on the tilted slab
            for (int r = 0; r < 6; r++)
            {
                float fracAlong = 0.12f + r * 0.14f;
                float zOff = ((r * 37 + (isWest ? 11 : 23)) % 100 / 100f - 0.5f) * (v.DeckWidth * 0.76f);
                Basis chunkB = Basis.FromEuler(new Vector3(r * 0.45f, r * 1.15f, (r % 2 == 0 ? 0.25f : -0.30f)));
                AppendBridgeBox(slabConcreteSt, chunkB,
                    localInward * (mainSlabLen * fracAlong) + Vector3.Up * 0.32f + Vector3.Back * zOff,
                    new Vector3(1.1f + (r % 3) * 0.65f, 0.48f + (r % 2) * 0.22f, 0.95f + ((r + 1) % 3) * 0.45f));
            }

            AddCombinedBridgeMesh(hingePivot, "SlabConcrete", slabConcreteSt, v.ConcreteMat, castShadows: true);
            AddCombinedBridgeMesh(hingePivot, "SlabSteel", slabSteelSt, v.CharredSteelMat, castShadows: true);
            AddCombinedBridgeMesh(hingePivot, "SlabGirders", slabDarkSteelSt, v.DarkSteelMat, castShadows: false, maxRange: 950f);

            Vector3 splashPt = hingePt + inward * (plungeLen * 0.72f);
            splashPt.Y = waterY;
            if (isWest)
            {
                v.HingePivotA = hingePivot;
                v.HingeStartBasisA = hingeStart;
                v.HingeEndBasisA = hingeEnd;
                v.SplashPosA = splashPt;
                v.ArchSplashWest = v.IsMainHighway
                    ? new Vector3(
                        v.ArchHingeWest.X + v.AxisX.X * (v.ArchHalfSpan * 0.56f) + v.AxisZ.X * 11.5f,
                        waterY,
                        v.ArchHingeWest.Z + v.AxisX.Z * (v.ArchHalfSpan * 0.56f) + v.AxisZ.Z * 11.5f)
                    : splashPt + v.AxisZ * 4.2f;
            }
            else
            {
                v.HingePivotB = hingePivot;
                v.HingeStartBasisB = hingeStart;
                v.HingeEndBasisB = hingeEnd;
                v.SplashPosB = splashPt;
                v.ArchSplashEast = v.IsMainHighway
                    ? new Vector3(
                        v.ArchHingeEast.X - v.AxisX.X * (v.ArchHalfSpan * 0.56f) - v.AxisZ.X * 11.5f,
                        waterY,
                        v.ArchHingeEast.Z - v.AxisX.Z * (v.ArchHalfSpan * 0.56f) - v.AxisZ.Z * 11.5f)
                    : splashPt - v.AxisZ * 4.2f;
            }
        }

        // 3. Half-submerged curved arch crown & wet shattered concrete deck reef poking out of the open river gap
        Vector3 midEndPos = new(mid.X + v.AxisX.X * 3.5f, waterY - 0.12f, mid.Z + v.AxisX.Z * 3.5f);
        Vector3 midStartPos = new(midEndPos.X, mid.Y + 0.5f, midEndPos.Z);
        Node3D midWreck = new()
        {
            Name = "MidRiverWreck",
            Position = midEndPos
        };
        root.AddChild(midWreck);

        SurfaceTool midConcreteSt = new();
        midConcreteSt.Begin(Mesh.PrimitiveType.Triangles);
        SurfaceTool midSteelSt = new();
        midSteelSt.Begin(Mesh.PrimitiveType.Triangles);

        Basis mainChunkB = v.DeckBasis * Basis.FromEuler(new Vector3(0.24f, 0.16f, -0.15f));
        AppendBridgeBox(midConcreteSt, mainChunkB, new Vector3(-3.0f, 0.24f, -1.8f), new Vector3(10.6f, 0.82f, v.DeckWidth * 0.62f));

        // Broken curved steel arch crown arching jaggedly out of the river around the submerged slab
        Vector3 c0 = v.DeckBasis * new Vector3(-9.5f, -0.35f, -3.4f);
        Vector3 c1 = v.DeckBasis * new Vector3(-3.2f, 2.45f, -1.6f);
        Vector3 c2 = v.DeckBasis * new Vector3(3.4f, 2.05f, 0.9f);
        Vector3 c3 = v.DeckBasis * new Vector3(9.2f, -0.45f, 3.2f);
        AppendBridgeStrut(midSteelSt, c0, c1, 0.78f, 0.54f, v.AxisY);
        AppendBridgeStrut(midSteelSt, c1, c2, 0.78f, 0.54f, v.AxisY);
        AppendBridgeStrut(midSteelSt, c2, c3, 0.74f, 0.52f, v.AxisY);
        // Torn cross-bracing diagonal poking up out of the water
        AppendBridgeStrut(midSteelSt, c1, c1 + v.DeckBasis * new Vector3(3.6f, -1.8f, 5.2f), 0.30f, 0.28f, v.AxisY);

        // Secondary half-submerged concrete slab chunk slightly downstream
        Basis subChunkB = v.DeckBasis * Basis.FromEuler(new Vector3(-0.21f, -0.26f, 0.18f));
        AppendBridgeBox(midConcreteSt, subChunkB, new Vector3(5.8f, 0.14f, 3.8f), new Vector3(6.8f, 0.68f, 5.2f));

        AddCombinedBridgeMesh(midWreck, "MidWreckConcrete", midConcreteSt, v.WetConcreteMat, castShadows: true);
        AddCombinedBridgeMesh(midWreck, "MidWreckSteel", midSteelSt, v.CharredSteelMat, castShadows: true);
        v.MidWreckNode = midWreck;
        v.MidWreckStartPos = midStartPos;
        v.MidWreckEndPos = midEndPos;

        // 4. Live animated river-eddy foam collars hugging the waterline around plunging slab tips & mid-river wreckage
        if (_bridgeRuinsFoamMat is not null)
        {
            Node3D foamRoot = new() { Name = "RuinsWaterFoam" };
            root.AddChild(foamRoot);

            void AddFoamPatch(string name, Vector3 worldPos, float sizeX, float sizeZ, float yawExtra)
            {
                Vector3 pos = new(worldPos.X, waterY + 0.045f, worldPos.Z);
                MeshInstance3D patch = new()
                {
                    Name = name,
                    Mesh = new QuadMesh { Size = new Vector2(sizeX, sizeZ) },
                    MaterialOverride = _bridgeRuinsFoamMat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    Layers = WaterVisualLayer,
                    Transform = new Transform3D(
                        v.DeckBasis * new Basis(Vector3.Up, yawExtra) * new Basis(Vector3.Right, -Mathf.Pi * 0.5f),
                        pos)
                };
                foamRoot.AddChild(patch);
            }

            AddFoamPatch("FoamWestTip", v.SplashPosA + v.AxisX * 5.6f, 16f, v.DeckWidth * 1.38f, 0.08f);
            AddFoamPatch("FoamEastTip", v.SplashPosB - v.AxisX * 5.2f, 15f, v.DeckWidth * 1.34f, -0.10f);
            AddFoamPatch("FoamMidWreck", midEndPos, 23f, v.DeckWidth * 1.30f, 0.16f);
            if (v.IsMainHighway)
            {
                AddFoamPatch("FoamArchWest", v.ArchSplashWest - v.AxisZ * 2.2f, 34f, 11.5f, 0.22f);
                AddFoamPatch("FoamArchEast", v.ArchSplashEast + v.AxisZ * 2.2f, 34f, 11.5f, -0.22f);
            }
            v.WaterFoamRoot = foamRoot;
        }

        AddCombinedBridgeMesh(root, "DestroyedConcrete", staticConcreteSt, v.ConcreteMat, castShadows: true);
        AddCombinedBridgeMesh(root, "DestroyedSteel", staticSteelSt, v.SteelMat, castShadows: true);
        AddCombinedBridgeMesh(root, "DestroyedGirders", staticDarkSteelSt, v.DarkSteelMat, castShadows: false, maxRange: 950f);
        return root;
    }

    private static ArrayMesh BuildBridgeRoadwayMesh(
        Vector3 pA,
        Vector3 pB,
        Vector3 axisX,
        Vector3 axisY,
        Vector3 axisZ,
        float length,
        float roadwayWidth,
        float yOffset)
    {
        float halfW = roadwayWidth * 0.5f;
        int segments = Math.Max(8, (int)MathF.Ceiling(length / 6.0f));
        Vector2 rightXZ = new Vector2(axisZ.X, axisZ.Z).Normalized();

        List<Vector3> verts = new((segments + 1) * 2);
        List<Vector3> norms = new((segments + 1) * 2);
        List<Vector2> uvs = new((segments + 1) * 2);
        List<Vector2> uv2s = new((segments + 1) * 2);
        List<int> indices = new(segments * 6);

        // Extend 0.30m past EndA/EndB to meet the approaching road directly under the expansion joint
        Vector3 startPos = pA - axisX * 0.30f + axisY * yOffset;
        Vector3 endPos = pB + axisX * 0.30f + axisY * yOffset;
        float totalLen = length + 0.60f;

        for (int i = 0; i <= segments; i++)
        {
            float frac = (float)i / segments;
            Vector3 c = startPos.Lerp(endPos, frac);
            float dist = frac * totalLen;

            int baseIdx = verts.Count;
            verts.Add(c - axisZ * halfW);
            verts.Add(c + axisZ * halfW);
            norms.Add(axisY);
            norms.Add(axisY);
            uvs.Add(new Vector2(0f, dist));
            uvs.Add(new Vector2(1f, dist));
            uv2s.Add(rightXZ);
            uv2s.Add(rightXZ);

            if (i > 0)
            {
                int a = baseIdx - 2;
                int b = baseIdx - 1;
                int cl = baseIdx;
                int dr = baseIdx + 1;

                indices.Add(a);
                indices.Add(cl);
                indices.Add(b);

                indices.Add(b);
                indices.Add(cl);
                indices.Add(dr);
            }
        }

        using Godot.Collections.Array arrays = new();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = norms.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV2] = uv2s.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();

        ArrayMesh mesh = new();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static void AddCombinedBridgeMesh(Node3D parent, string name, SurfaceTool st, Material material, bool castShadows, float maxRange = 0f)
    {
        // Vertices carry explicit flat per-face normals so steel beams, arches, and concrete edges stay crisp (no smooth pillowing)
        ArrayMesh? mesh = st.Commit();
        if (mesh is null || mesh.GetSurfaceCount() == 0) return;
        MeshInstance3D inst = new()
        {
            Name = name,
            Mesh = mesh,
            MaterialOverride = material,
            CastShadow = castShadows
                ? GeometryInstance3D.ShadowCastingSetting.On
                : GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityRangeEnd = maxRange,
            VisibilityRangeEndMargin = maxRange > 0f ? 60f : 0f
        };
        parent.AddChild(inst);
    }

    private static void AppendBridgeBox(SurfaceTool st, Basis basis, Vector3 center, Vector3 size)
    {
        Vector3 hx = basis.X * (size.X * 0.5f);
        Vector3 hy = basis.Y * (size.Y * 0.5f);
        Vector3 hz = basis.Z * (size.Z * 0.5f);

        Vector3 p000 = center - hx - hy - hz;
        Vector3 p100 = center + hx - hy - hz;
        Vector3 p110 = center + hx + hy - hz;
        Vector3 p010 = center - hx + hy - hz;
        Vector3 p001 = center - hx - hy + hz;
        Vector3 p101 = center + hx - hy + hz;
        Vector3 p111 = center + hx + hy + hz;
        Vector3 p011 = center - hx + hy + hz;

        AppendQuad(st, p010, p110, p111, p011); // +Y top
        AppendQuad(st, p001, p101, p100, p000); // -Y bottom
        AppendQuad(st, p100, p101, p111, p110); // +X
        AppendQuad(st, p001, p000, p010, p011); // -X
        AppendQuad(st, p001, p011, p111, p101); // +Z
        AppendQuad(st, p100, p110, p010, p000); // -Z
    }

    private static void AppendBridgeStrut(SurfaceTool st, Vector3 start, Vector3 end, float width, float depth, Vector3 sideAxis)
    {
        Vector3 delta = end - start;
        float len = delta.Length();
        if (len < 0.05f) return;
        Vector3 axisX = delta / len;
        Vector3 axisZ = sideAxis.Normalized();
        Vector3 axisY = axisZ.Cross(axisX).Normalized();
        axisZ = axisX.Cross(axisY).Normalized();
        Basis strutBasis = new(axisX, axisY, axisZ);
        AppendBridgeBox(st, strutBasis, (start + end) * 0.5f, new Vector3(len, width, depth));
    }

    private static void AppendPierIcebreaker(
        SurfaceTool st,
        Vector3 baseCenter,
        Vector3 axisX,
        Vector3 noseDir,
        float halfWidthX,
        float startOffsetZ,
        float noseLength,
        float height)
    {
        Vector3 up = Vector3.Up * height;
        Vector3 bl = baseCenter - axisX * halfWidthX + noseDir * startOffsetZ;
        Vector3 br = baseCenter + axisX * halfWidthX + noseDir * startOffsetZ;
        Vector3 bTip = baseCenter + noseDir * (startOffsetZ + noseLength);

        Vector3 tl = bl + up;
        Vector3 tr = br + up;
        // Sloped prow cap deflects ice floes smoothly
        Vector3 tTip = baseCenter + noseDir * (startOffsetZ + noseLength * 0.42f) + up * 0.88f;

        AppendQuad(st, bl, bTip, tTip, tl);
        AppendQuad(st, bTip, br, tr, tTip);
        // Sloped triangular top cap with explicit outward flat normal
        Vector3 capNormal = (tTip - tl).Cross(tr - tl);
        if (capNormal.LengthSquared() > 1e-8f)
        {
            capNormal = capNormal.Normalized();
            if (capNormal.Y < 0f) capNormal = -capNormal;
        }
        else
        {
            capNormal = Vector3.Up;
        }
        st.SetSmoothGroup(uint.MaxValue);
        st.SetNormal(capNormal);
        st.AddVertex(tl);
        st.SetNormal(capNormal);
        st.AddVertex(tTip);
        st.SetNormal(capNormal);
        st.AddVertex(tr);
    }

    private static void AppendQuad(SurfaceTool st, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        // Godot clockwise front-face winding: (c - a) x (b - a) points outward
        Vector3 n = (c - a).Cross(b - a);
        n = n.LengthSquared() > 1e-8f ? n.Normalized() : Vector3.Up;
        st.SetSmoothGroup(uint.MaxValue);
        st.SetNormal(n);
        st.AddVertex(a);
        st.SetNormal(n);
        st.AddVertex(b);
        st.SetNormal(n);
        st.AddVertex(c);
        st.SetNormal(n);
        st.AddVertex(a);
        st.SetNormal(n);
        st.AddVertex(c);
        st.SetNormal(n);
        st.AddVertex(d);
    }

    private void SetupStructures()
    {
        _structuresRoot = new Node3D { Name = "StructuresRoot" };
        AddChild(_structuresRoot);

        Texture2D? concreteAlb = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_albedo.png");
        Texture2D? concreteNrm = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_normal.png");

        StandardMaterial3D panelBlockMat = new()
        {
            AlbedoColor = new Color("ababa7"),
            AlbedoTexture = concreteAlb,
            NormalEnabled = concreteNrm is not null,
            NormalTexture = concreteNrm,
            NormalScale = 0.55f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.22f, 0.22f, 0.22f),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.90f
        };

        StandardMaterial3D windowBandMat = new()
        {
            AlbedoColor = new Color("3e4248"),
            Roughness = 0.55f,
            Metallic = 0.15f
        };

        StandardMaterial3D warehouseWallMat = new()
        {
            AlbedoColor = new Color("747c79"),
            AlbedoTexture = concreteAlb,
            NormalEnabled = concreteNrm is not null,
            NormalTexture = concreteNrm,
            NormalScale = 0.65f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.18f, 0.18f, 0.18f),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.88f
        };

        StandardMaterial3D warehouseRoofMat = new()
        {
            AlbedoColor = new Color("4a5252"),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled,
            Roughness = 0.80f
        };

        StandardMaterial3D logMat = new()
        {
            AlbedoColor = new Color("785838"),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled,
            Roughness = 0.95f
        };

        StandardMaterial3D waterTowerMat = new()
        {
            AlbedoColor = new Color("90969a"),
            AlbedoTexture = concreteAlb,
            NormalEnabled = concreteNrm is not null,
            NormalTexture = concreteNrm,
            NormalScale = 0.55f,
            Uv1Triplanar = true,
            Uv1Scale = new Vector3(0.20f, 0.20f, 0.20f),
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.85f
        };

        StandardMaterial3D waterTankMat = new()
        {
            AlbedoColor = new Color("4e5a62"),
            Roughness = 0.65f,
            Metallic = 0.30f
        };

        bool hasPanelkaGlb = BuildingDestructionView.TryLoadPanelkaStoryVariants(
            out Dictionary<int, BuildingDestructionView.PanelkaStoryMeshSet> storyVariants);
        List<(int Floors, Transform3D Transform, Color Tint)> panelkaSections = [];
        List<(Transform3D Transform, Color Tint)> garageBays = [];
        List<(Transform3D Transform, Color Tint)> brickHouses = [];
        List<(Transform3D Transform, Color Tint)> brickBoilers = [];
        List<(Transform3D Transform, Color Tint)> brickSubstations = [];
        uint blockOrdinal = 0;

        foreach (UstyePlanData.Structure structure in _plan.Structures)
        {
            Vector2 min = new(structure.Min.X, structure.Min.Y);
            Vector2 size = new(structure.Size.X, structure.Size.Y);
            Vector2 center = min + size * 0.5f;
            float baseElevation = _plan.SampleTerrainElevation(center.X, center.Y);

            Node3D node = new() { Name = $"Structure_{structure.Id}" };
            _structuresRoot.AddChild(node);

            if (structure.Kind == "panel_block")
            {
                if (_skipDestructiblePanelBlocks)
                {
                    blockOrdinal++;
                    continue;
                }

                if (hasPanelkaGlb)
                {
                    // Replace plain box placeholder with 1-6 chained Soviet precast sections
                    // at true 2-, 3-, 5-, or 9-story floor counts (zero Y-stretch distortion).
                    const float refW = 14.4f;
                    const float refD = 11.8f;
                    int floors = structure.Height <= 8.5f ? 2
                        : structure.Height <= 12.5f ? 3
                        : structure.Height <= 20.0f ? 5
                        : 9;
                    float refH = storyVariants[floors].ReferenceHeight;

                    bool vertical = size.Y > size.X;
                    float length = vertical ? size.Y : size.X;
                    float depth = vertical ? size.X : size.Y;
                    int sectionCount = Math.Max(1, (int)MathF.Round(length / 15.6f));
                    float sectionLength = length / sectionCount;
                    float scaleX = sectionLength / refW;
                    float scaleY = Math.Clamp(structure.Height / (refH + 0.9f), 0.92f, 1.08f);
                    float scaleZ = depth / refD;

                    float yaw = UstyeGroundScenario.ComputeTownBlockYaw(structure.Min, structure.Size, blockOrdinal);
                    Basis rotScale = new Basis(Vector3.Up, yaw).Scaled(new Vector3(scaleX, scaleY, scaleZ));
                    Color blockTint = BuildingDestructionView.GetSovietFacadeTint(blockOrdinal++, floors);

                    for (int s = 0; s < sectionCount; s++)
                    {
                        float sx = vertical ? center.X : min.X + (s + 0.5f) * sectionLength;
                        float sz = vertical ? min.Y + (s + 0.5f) * sectionLength : center.Y;
                        float sy = _plan.SampleTerrainElevation(sx, sz);
                        Transform3D tr = new(rotScale, new Vector3(sx, sy, sz));
                        panelkaSections.Add((floors, tr, blockTint));
                    }
                }
                else
                {
                    MeshInstance3D blockMesh = new()
                    {
                        Name = "BlockBody",
                        Mesh = new BoxMesh { Size = new Vector3(size.X, structure.Height, size.Y) },
                        MaterialOverride = panelBlockMat,
                        Position = new Vector3(center.X, baseElevation + structure.Height * 0.5f, center.Y)
                    };
                    node.AddChild(blockMesh);

                    for (int floor = 1; floor <= 4; floor++)
                    {
                        float yBand = baseElevation + floor * (structure.Height / 5f);
                        MeshInstance3D bandNorth = new()
                        {
                            Name = $"WindowBand_N_{floor}",
                            Mesh = new BoxMesh { Size = new Vector3(size.X * 0.92f, 1.1f, 0.15f) },
                            MaterialOverride = windowBandMat,
                            Position = new Vector3(center.X, yBand, center.Y - size.Y * 0.5f - 0.08f)
                        };
                        node.AddChild(bandNorth);

                        MeshInstance3D bandSouth = new()
                        {
                            Name = $"WindowBand_S_{floor}",
                            Mesh = new BoxMesh { Size = new Vector3(size.X * 0.92f, 1.1f, 0.15f) },
                            MaterialOverride = windowBandMat,
                            Position = new Vector3(center.X, yBand, center.Y + size.Y * 0.5f + 0.08f)
                        };
                        node.AddChild(bandSouth);
                    }

                    MeshInstance3D roofBorder = new()
                    {
                        Name = "RoofParapet",
                        Mesh = new BoxMesh { Size = new Vector3(size.X + 0.4f, 0.6f, size.Y + 0.4f) },
                        MaterialOverride = panelBlockMat,
                        Position = new Vector3(center.X, baseElevation + structure.Height + 0.3f, center.Y)
                    };
                    node.AddChild(roofBorder);
                }
            }
            else if (structure.Kind == "garage")
            {
                bool vertical = size.Y > size.X;
                float length = vertical ? size.Y : size.X;
                float depth = vertical ? size.X : size.Y;
                int bayCount = Math.Max(2, (int)MathF.Round(length / 4.2f));
                float bayLen = length / bayCount;
                float scaleX = bayLen / 4.0f;
                float scaleY = Math.Clamp(structure.Height / 3.24f, 0.85f, 1.25f);
                float scaleZ = depth / 6.4f;
                float yaw = vertical ? (center.X < 2550f ? MathF.PI * 0.5f : -MathF.PI * 0.5f) : (center.Y >= 2450f ? MathF.PI : 0f);
                Basis rotScale = new Basis(Vector3.Up, yaw).Scaled(new Vector3(scaleX, scaleY, scaleZ));
                Color garageTint = (blockOrdinal++ % 2u) == 0u
                    ? new Color(0.86f, 0.87f, 0.85f, 1.0f)
                    : new Color(0.92f, 0.89f, 0.84f, 1.0f);

                for (int b = 0; b < bayCount; b++)
                {
                    float bx = vertical ? center.X : min.X + (b + 0.5f) * bayLen;
                    float bz = vertical ? min.Y + (b + 0.5f) * bayLen : center.Y;
                    float by = _plan.SampleTerrainElevation(bx, bz);
                    garageBays.Add((new Transform3D(rotScale, new Vector3(bx, by, bz)), garageTint));
                }
            }
            else if (structure.Kind == "brick_house")
            {
                bool isBoiler = structure.Id.Contains("BOILER", StringComparison.OrdinalIgnoreCase);
                bool isSubstation = structure.Id.Contains("-TP", StringComparison.OrdinalIgnoreCase);
                bool vertical = size.Y > size.X;
                float length = vertical ? size.Y : size.X;
                float depth = vertical ? size.X : size.Y;
                float refW = isSubstation ? 12.0f : 24.0f;
                float refD = isSubstation ? 10.0f : 13.0f;
                float refH = isSubstation ? 4.5f : 7.2f;
                float scaleX = length / refW;
                float scaleY = Math.Clamp(structure.Height / refH, 0.85f, 1.25f);
                float scaleZ = depth / refD;
                float yaw = vertical ? (center.X < 2550f ? MathF.PI * 0.5f : -MathF.PI * 0.5f) : (center.Y >= 2450f ? MathF.PI : 0f);
                Basis rotScale = new Basis(Vector3.Up, yaw).Scaled(new Vector3(scaleX, scaleY, scaleZ));
                uint idx = blockOrdinal++;
                Color brickTint = isBoiler
                    ? new Color(0.92f, 0.80f, 0.72f, 1.0f)
                    : isSubstation
                        ? new Color(0.94f, 0.90f, 0.82f, 1.0f)
                        : (idx % 3u) switch
                        {
                            0u => new Color(1.04f, 0.88f, 0.78f, 1.0f), // warm red Soviet brick
                            1u => new Color(1.06f, 0.98f, 0.84f, 1.0f), // pale ochre silicate brick
                            _ => new Color(0.96f, 0.94f, 0.88f, 1.0f)   // cream-plastered brick shop
                        };
                Transform3D tr = new(rotScale, new Vector3(center.X, baseElevation, center.Y));
                if (isBoiler) brickBoilers.Add((tr, brickTint));
                else if (isSubstation) brickSubstations.Add((tr, brickTint));
                else brickHouses.Add((tr, brickTint));
            }
            else if (structure.Kind == "warehouse")
            {
                float wallHeight = structure.Height * 0.70f;
                float roofHeight = structure.Height * 0.30f;
                const float foundationSkirt = 2.6f;

                MeshInstance3D wallMesh = new()
                {
                    Name = "WarehouseWalls",
                    Mesh = new BoxMesh { Size = new Vector3(size.X, wallHeight + foundationSkirt, size.Y) },
                    MaterialOverride = warehouseWallMat,
                    Position = new Vector3(center.X, baseElevation + (wallHeight - foundationSkirt) * 0.5f, center.Y)
                };
                node.AddChild(wallMesh);

                MeshInstance3D roofMesh = new()
                {
                    Name = "WarehouseRoof",
                    Mesh = new PrismMesh { Size = new Vector3(size.X + 0.8f, roofHeight, size.Y + 0.8f) },
                    MaterialOverride = warehouseRoofMat,
                    Position = new Vector3(center.X, baseElevation + wallHeight + roofHeight * 0.5f, center.Y)
                };
                node.AddChild(roofMesh);
            }
            else if (structure.Kind == "log_stack")
            {
                MeshInstance3D logStack = new()
                {
                    Name = "LogPile",
                    Mesh = new BoxMesh { Size = new Vector3(size.X, structure.Height, size.Y) },
                    MaterialOverride = logMat,
                    Position = new Vector3(center.X, baseElevation + structure.Height * 0.5f, center.Y)
                };
                node.AddChild(logStack);
            }
            else if (structure.Kind == "water_tower")
            {
                float towerHeight = structure.Height * 0.75f;
                float tankHeight = structure.Height * 0.25f;

                MeshInstance3D towerLeg = new()
                {
                    Name = "TowerBody",
                    Mesh = new CylinderMesh { TopRadius = 2.4f, BottomRadius = 3.6f, Height = towerHeight },
                    MaterialOverride = waterTowerMat,
                    Position = new Vector3(center.X, baseElevation + towerHeight * 0.5f, center.Y)
                };
                node.AddChild(towerLeg);

                MeshInstance3D tank = new()
                {
                    Name = "WaterTank",
                    Mesh = new CylinderMesh { TopRadius = 4.8f, BottomRadius = 4.8f, Height = tankHeight },
                    MaterialOverride = waterTankMat,
                    Position = new Vector3(center.X, baseElevation + towerHeight + tankHeight * 0.5f, center.Y)
                };
                node.AddChild(tank);
            }
        }

        if ((hasPanelkaGlb && panelkaSections.Count > 0) || garageBays.Count > 0 || brickHouses.Count > 0 || brickBoilers.Count > 0 || brickSubstations.Count > 0)
        {
            _panelkaMaterial = BuildingDestructionView.CreatePanelkaPbrMaterial();

            static MultiMesh BuildSectionMultiMesh(Mesh? mesh, List<(Transform3D Transform, Color Tint)> items)
            {
                MultiMesh mm = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseCustomData = true,
                    Mesh = mesh,
                    InstanceCount = items.Count,
                    VisibleInstanceCount = items.Count
                };
                for (int i = 0; i < items.Count; i++)
                {
                    mm.SetInstanceTransform(i, items[i].Transform);
                    mm.SetInstanceCustomData(i, items[i].Tint);
                }
                return mm;
            }

            if (hasPanelkaGlb && panelkaSections.Count > 0)
            {
                _panelkaSectionCount = panelkaSections.Count;
                _panelkaLodLevel = 0;

                // Group panelka sections into 250 m spatial chunks per floor-count variant with tight
                // AABBs so zoomed-in LOD0/LOD1 cameras frustum-cull off-screen districts and mix true
                // 2-, 3-, 5-, and 9-story Soviet buildings with zero Y-stretch distortion.
                const float PanelkaChunkSize = 250f;
                Dictionary<(int Floors, int Cx, int Cz), List<(Transform3D Transform, Color Tint)>> chunks = new();
                Dictionary<int, List<(Transform3D Transform, Color Tint)>> byFloors = new();
                Vector3 townMin = new(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 townMax = new(float.MinValue, float.MinValue, float.MinValue);

                foreach ((int Floors, Transform3D Transform, Color Tint) sec in panelkaSections)
                {
                    Vector3 o = sec.Transform.Origin;
                    int cx = Mathf.FloorToInt(o.X / PanelkaChunkSize);
                    int cz = Mathf.FloorToInt(o.Z / PanelkaChunkSize);
                    (int Floors, int Cx, int Cz) key = (sec.Floors, cx, cz);
                    if (!chunks.TryGetValue(key, out List<(Transform3D Transform, Color Tint)>? list))
                    {
                        list = [];
                        chunks[key] = list;
                    }
                    list.Add((sec.Transform, sec.Tint));

                    if (!byFloors.TryGetValue(sec.Floors, out List<(Transform3D Transform, Color Tint)>? floorList))
                    {
                        floorList = [];
                        byFloors[sec.Floors] = floorList;
                    }
                    floorList.Add((sec.Transform, sec.Tint));

                    townMin = new Vector3(MathF.Min(townMin.X, o.X), MathF.Min(townMin.Y, o.Y), MathF.Min(townMin.Z, o.Z));
                    townMax = new Vector3(MathF.Max(townMax.X, o.X), MathF.Max(townMax.Y, o.Y), MathF.Max(townMax.Z, o.Z));
                }

                List<((int Floors, int Cx, int Cz) Key, List<(Transform3D Transform, Color Tint)> Items, Aabb Bounds)> orderedChunks = new(chunks.Count);
                foreach (KeyValuePair<(int Floors, int Cx, int Cz), List<(Transform3D Transform, Color Tint)>> kv in chunks)
                {
                    Vector3 cMin = new(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 cMax = new(float.MinValue, float.MinValue, float.MinValue);
                    foreach ((Transform3D Transform, Color Tint) item in kv.Value)
                    {
                        Vector3 o = item.Transform.Origin;
                        cMin = new Vector3(MathF.Min(cMin.X, o.X), MathF.Min(cMin.Y, o.Y), MathF.Min(cMin.Z, o.Z));
                        cMax = new Vector3(MathF.Max(cMax.X, o.X), MathF.Max(cMax.Y, o.Y), MathF.Max(cMax.Z, o.Z));
                    }

                    float heightPad = kv.Key.Floors >= 8 ? 32f : 22f;
                    Vector3 padMin = new(cMin.X - 14f, cMin.Y - 2f, cMin.Z - 14f);
                    Vector3 padMax = new(cMax.X + 14f, cMax.Y + heightPad, cMax.Z + 14f);
                    orderedChunks.Add((kv.Key, kv.Value, new Aabb(padMin, padMax - padMin)));
                }
                orderedChunks.Sort(static (a, b) =>
                {
                    int cmp = a.Key.Floors.CompareTo(b.Key.Floors);
                    if (cmp != 0) return cmp;
                    cmp = a.Key.Cx.CompareTo(b.Key.Cx);
                    return cmp != 0 ? cmp : a.Key.Cz.CompareTo(b.Key.Cz);
                });

                for (int lod = 0; lod < 3; lod++)
                {
                    Node3D lodRoot = new()
                    {
                        Name = $"PanelkaBlocks_LOD{lod}",
                        Visible = lod == 0
                    };

                    if (lod == 2)
                    {
                        Vector3 padMin = new(townMin.X - 14f, townMin.Y - 2f, townMin.Z - 14f);
                        Vector3 padMax = new(townMax.X + 14f, townMax.Y + 34f, townMax.Z + 14f);
                        Aabb townBounds = new(padMin, padMax - padMin);
                        foreach (KeyValuePair<int, List<(Transform3D Transform, Color Tint)>> kv in byFloors)
                        {
                            MultiMeshInstance3D mmi = new()
                            {
                                Name = $"PanelkaChunk_{kv.Key}F_All",
                                Multimesh = BuildSectionMultiMesh(storyVariants[kv.Key].Lod2, kv.Value),
                                MaterialOverride = _panelkaMaterial,
                                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                                CustomAabb = townBounds
                            };
                            lodRoot.AddChild(mmi);
                        }
                    }
                    else
                    {
                        for (int c = 0; c < orderedChunks.Count; c++)
                        {
                            ((int Floors, int Cx, int Cz) key, List<(Transform3D Transform, Color Tint)> items, Aabb bounds) = orderedChunks[c];
                            BuildingDestructionView.PanelkaStoryMeshSet set = storyVariants[key.Floors];
                            Mesh visualMesh = lod == 0 ? set.Lod0 : set.Lod1;
                            uint chunkLayers = (bounds.End.X < 2260f || bounds.Position.X > 2980f)
                                ? ReflectionExcludeLayer
                                : 1u;
                            MultiMeshInstance3D visualChunk = new()
                            {
                                Name = $"PanelkaChunk_{key.Floors}F_{key.Cx}_{key.Cz}",
                                Multimesh = BuildSectionMultiMesh(visualMesh, items),
                                MaterialOverride = _panelkaMaterial,
                                Layers = chunkLayers,
                                CastShadow = lod == 0
                                    ? GeometryInstance3D.ShadowCastingSetting.Off
                                    : GeometryInstance3D.ShadowCastingSetting.On,
                                CustomAabb = bounds
                            };
                            lodRoot.AddChild(visualChunk);
                        }

                        if (lod == 0)
                        {
                            // Consolidate LOD0 building shadows into 1 lightweight Lod2 proxy per story variant
                            // (4 shadow draw calls total instead of ~35 chunk proxies, using fast default depth-only shader).
                            Vector3 padMin = new(townMin.X - 14f, townMin.Y - 2f, townMin.Z - 14f);
                            Vector3 padMax = new(townMax.X + 14f, townMax.Y + 34f, townMax.Z + 14f);
                            Aabb townShadowBounds = new(padMin, padMax - padMin);
                            foreach (KeyValuePair<int, List<(Transform3D Transform, Color Tint)>> kv in byFloors)
                            {
                                MultiMesh shadowMm = new()
                                {
                                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                                    UseCustomData = false,
                                    Mesh = storyVariants[kv.Key].Lod2,
                                    InstanceCount = kv.Value.Count,
                                    VisibleInstanceCount = kv.Value.Count
                                };
                                for (int i = 0; i < kv.Value.Count; i++)
                                {
                                    shadowMm.SetInstanceTransform(i, kv.Value[i].Transform);
                                }
                                lodRoot.AddChild(new MultiMeshInstance3D
                                {
                                    Name = $"PanelkaShadow_{kv.Key}F_All",
                                    Multimesh = shadowMm,
                                    CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
                                    CustomAabb = townShadowBounds
                                });
                            }
                        }
                    }

                    _structuresRoot.AddChild(lodRoot);
                    _panelkaLodRoots[lod] = lodRoot;
                }
            }

            _minorStructureShadowCasters.Clear();
            if (garageBays.Count > 0)
            {
                Mesh garageMesh = BuildingDestructionView.BuildGarageBayMesh();
                Vector3 gMin = new(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 gMax = new(float.MinValue, float.MinValue, float.MinValue);
                foreach ((Transform3D Transform, Color Tint) item in garageBays)
                {
                    Vector3 o = item.Transform.Origin;
                    gMin = new Vector3(MathF.Min(gMin.X, o.X), MathF.Min(gMin.Y, o.Y), MathF.Min(gMin.Z, o.Z));
                    gMax = new Vector3(MathF.Max(gMax.X, o.X), MathF.Max(gMax.Y, o.Y), MathF.Max(gMax.Z, o.Z));
                }

                MultiMeshInstance3D garageBatch = new()
                {
                    Name = "GarageRowsBatch",
                    Multimesh = BuildSectionMultiMesh(garageMesh, garageBays),
                    MaterialOverride = _panelkaMaterial,
                    Layers = ReflectionExcludeLayer,
                    CastShadow = _vegetationShadowsEnabled
                        ? GeometryInstance3D.ShadowCastingSetting.On
                        : GeometryInstance3D.ShadowCastingSetting.Off,
                    CustomAabb = new Aabb(
                        new Vector3(gMin.X - 6f, gMin.Y - 1f, gMin.Z - 6f),
                        new Vector3(gMax.X - gMin.X + 12f, gMax.Y - gMin.Y + 8f, gMax.Z - gMin.Z + 12f))
                };
                _structuresRoot.AddChild(garageBatch);
                _minorStructureShadowCasters.Add(garageBatch);
            }

            void AddBrickBatch(string batchName, Mesh mesh, List<(Transform3D Transform, Color Tint)> items, float padH, bool minorShadowOnlyClose = false)
            {
                if (items.Count == 0) return;
                Vector3 bMin = new(float.MaxValue, float.MaxValue, float.MaxValue);
                Vector3 bMax = new(float.MinValue, float.MinValue, float.MinValue);
                foreach ((Transform3D Transform, Color Tint) item in items)
                {
                    Vector3 o = item.Transform.Origin;
                    bMin = new Vector3(MathF.Min(bMin.X, o.X), MathF.Min(bMin.Y, o.Y), MathF.Min(bMin.Z, o.Z));
                    bMax = new Vector3(MathF.Max(bMax.X, o.X), MathF.Max(bMax.Y, o.Y), MathF.Max(bMax.Z, o.Z));
                }
                MultiMeshInstance3D batchInst = new()
                {
                    Name = batchName,
                    Multimesh = BuildSectionMultiMesh(mesh, items),
                    MaterialOverride = _panelkaMaterial,
                    Layers = minorShadowOnlyClose ? ReflectionExcludeLayer : 1u,
                    CastShadow = (!minorShadowOnlyClose || _vegetationShadowsEnabled)
                        ? GeometryInstance3D.ShadowCastingSetting.On
                        : GeometryInstance3D.ShadowCastingSetting.Off,
                    CustomAabb = new Aabb(
                        new Vector3(bMin.X - 18f, bMin.Y - 2f, bMin.Z - 18f),
                        new Vector3(bMax.X - bMin.X + 36f, bMax.Y - bMin.Y + padH, bMax.Z - bMin.Z + 36f))
                };
                _structuresRoot.AddChild(batchInst);
                if (minorShadowOnlyClose)
                {
                    _minorStructureShadowCasters.Add(batchInst);
                }
            }

            AddBrickBatch("BrickHousesBatch", BuildingDestructionView.BuildSovietBrickHouseMesh(hasChimney: false, isSubstation: false), brickHouses, 14f);
            AddBrickBatch("BrickBoilersBatch", BuildingDestructionView.BuildSovietBrickHouseMesh(hasChimney: true, isSubstation: false), brickBoilers, 26f);
            AddBrickBatch("BrickSubstationsBatch", BuildingDestructionView.BuildSovietBrickHouseMesh(hasChimney: false, isSubstation: true), brickSubstations, 9f, minorShadowOnlyClose: true);

            SyncRoadFogParameters();
        }
    }

    private void SetupLocalContext()
    {
        _contextRoot = new Node3D { Name = "LocalContextRoot" };
        AddChild(_contextRoot);

        Texture2D? courtyardAlb = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_albedo.png");
        Texture2D? courtyardNrm = GD.Load<Texture2D>("res://Assets/Buildings/Panelka1464/Textures/concrete_panel_normal.png");
        StandardMaterial3D concretePadMat = new()
        {
            AlbedoColor = new Color("6a6d70"),
            AlbedoTexture = courtyardAlb,
            NormalEnabled = courtyardNrm is not null,
            NormalTexture = courtyardNrm,
            NormalScale = 0.40f,
            Uv1Triplanar = true,
            Uv1WorldTriplanar = true,
            Uv1Scale = new Vector3(0.16f, 0.16f, 0.16f),
            Roughness = 0.90f
        };

        StandardMaterial3D timberPalletMat = new()
        {
            AlbedoColor = new Color("654c30"),
            Roughness = 0.92f
        };

        StandardMaterial3D earthenBermMat = new()
        {
            AlbedoColor = new Color("4a473c"),
            Roughness = 0.96f
        };

        List<Transform3D> courtyardTransforms = [];
        foreach (UstyePlanData.Structure st in _plan.Structures)
        {
            if (st.Kind is "panel_block" or "brick_house" or "garage")
            {
                float margin = st.Kind == "garage" ? 4.0f : st.Kind == "brick_house" ? 5.2f : 7.0f;
                Vector2 center = new Vector2(st.Min.X, st.Min.Y) + new Vector2(st.Size.X, st.Size.Y) * 0.5f;
                float y = _plan.SampleTerrainElevation(center.X, center.Y);
                Basis padScale = Basis.Identity.Scaled(new Vector3(st.Size.X + margin, 0.55f, st.Size.Y + margin));
                courtyardTransforms.Add(new Transform3D(padScale, new Vector3(center.X, y - 0.17f, center.Y)));
            }
        }

        if (courtyardTransforms.Count > 0)
        {
            MultiMesh padMm = new()
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = new BoxMesh { Size = Vector3.One },
                InstanceCount = courtyardTransforms.Count,
                VisibleInstanceCount = courtyardTransforms.Count
            };
            for (int i = 0; i < courtyardTransforms.Count; i++)
            {
                padMm.SetInstanceTransform(i, courtyardTransforms[i]);
            }
            MultiMeshInstance3D padBatch = new()
            {
                Name = "CourtyardPadsBatch",
                Multimesh = padMm,
                MaterialOverride = concretePadMat,
                Layers = ReflectionExcludeLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            _contextRoot.AddChild(padBatch);
        }

        // Batch all terrain-conforming concrete civic squares into one mesh (strictly bounded between streets so zero
        // curb overlap and zero sloped-corner clipping, with elevation +0.055m safely below road ribbons at +0.12m).
        ArrayMesh mergedPlazasMesh = BuildMergedTerrainConformingPlazas(cellStep: 4.0f, liftY: 0.055f);
        _contextRoot.AddChild(new MeshInstance3D
        {
            Name = "UrbanPlazas_Merged",
            Mesh = mergedPlazasMesh,
            MaterialOverride = concretePadMat,
            Layers = ReflectionExcludeLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });

        SetupUrbanStreetFurniture(courtyardAlb, courtyardNrm);

        Vector3[] lumberPiles =
        [
            new(2470f, 0f, 3620f),
            new(2490f, 0f, 3635f),
            new(2510f, 0f, 3650f)
        ];
        for (int i = 0; i < lumberPiles.Length; i++)
        {
            Vector3 pos = lumberPiles[i];
            float y = _plan.SampleTerrainElevation(pos.X, pos.Z);
            MeshInstance3D pile = new()
            {
                Name = $"LumberPile_{i}",
                Mesh = new BoxMesh { Size = new Vector3(18f, 2.2f, 6.5f) },
                MaterialOverride = timberPalletMat,
                Position = new Vector3(pos.X, y + 1.1f, pos.Z),
                Rotation = new Vector3(0f, 0.2f * i, 0f)
            };
            _contextRoot.AddChild(pile);
        }

        Vector3[] depotBerms =
        [
            new(3440f, 0f, 2660f),
            new(3570f, 0f, 2660f),
            new(3440f, 0f, 2790f),
            new(3570f, 0f, 2790f)
        ];
        for (int i = 0; i < depotBerms.Length; i++)
        {
            Vector3 pos = depotBerms[i];
            float y = _plan.SampleTerrainElevation(pos.X, pos.Z);
            MeshInstance3D berm = new()
            {
                Name = $"DepotBerm_{i}",
                Mesh = new BoxMesh { Size = new Vector3(85f, 2.8f, 5.0f) },
                MaterialOverride = earthenBermMat,
                Position = new Vector3(pos.X, y + 1.4f, pos.Z)
            };
            _contextRoot.AddChild(berm);
        }
    }

    private void SetupUrbanStreetFurniture(Texture2D? concreteAlb, Texture2D? concreteNrm)
    {
        if (_contextRoot is null) return;

        // 1. Boulevard concrete/steel streetlight poles along main town avenues & central highway
        List<Transform3D> lampTransforms = [];
        void CollectLampsAlong(NumericsVector2[] pts, float roadHalfW, float spacing, bool bothSides)
        {
            float accum = spacing * 0.5f;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                NumericsVector2 a = pts[i];
                NumericsVector2 b = pts[i + 1];
                float segLen = NumericsVector2.Distance(a, b);
                if (segLen < 1f) continue;
                NumericsVector2 dir = (b - a) / segLen;
                NumericsVector2 perp = new(-dir.Y, dir.X);
                float yaw = MathF.Atan2(perp.X, perp.Y);

                float d = accum;
                while (d < segLen)
                {
                    NumericsVector2 p = a + dir * d;
                    if (p.X >= 1800f && p.X <= 3240f && p.Y >= 1940f && p.Y <= 2900f)
                    {
                        float rDist = UstyePlanData.DistanceToPolyline(p, _plan.RiverSpline) - _plan.RiverWidth * 0.5f;
                        if (rDist > 22f)
                        {
                            int sideCount = bothSides ? 2 : 1;
                            for (int s = 0; s < sideCount; s++)
                            {
                                float sign = s == 0 ? 1f : -1f;
                                NumericsVector2 lp = p + perp * (sign * (roadHalfW + 1.8f));
                                if (!IsPointInsideAnyStructure(lp, pad: 2.2f))
                                {
                                    float ly = _plan.SampleTerrainElevation(lp.X, lp.Y);
                                    if (ly > 2.8f)
                                    {
                                        float poleYaw = sign > 0f ? yaw + MathF.PI : yaw;
                                        lampTransforms.Add(new Transform3D(new Basis(Vector3.Up, poleYaw), new Vector3(lp.X, ly, lp.Y)));
                                    }
                                }
                            }
                        }
                    }
                    d += spacing;
                }
                accum = d - segLen;
            }
        }

        UstyePlanData.Road? centralRoad = _plan.Roads.FirstOrDefault(r => r.Id == "central");
        if (centralRoad is not null)
        {
            CollectLampsAlong(centralRoad.Points, centralRoad.Width * 0.5f, spacing: 46f, bothSides: true);
        }
        foreach ((string id, float w, NumericsVector2[] pts) in TownStreets)
        {
            if (id is "W_Embankment" or "W_SquareNorth" or "W_SquareSouth" or "W_SquareWest"
                or "E_Boulevard" or "E_NorthRing" or "E_EastRing" or "E_CentralN" or "E_SouthMid")
            {
                CollectLampsAlong(pts, w * 0.5f, spacing: 56f, bothSides: false);
            }
        }

        if (lampTransforms.Count > 0)
        {
            SurfaceTool st = new();
            st.Begin(Mesh.PrimitiveType.Triangles);
            void AddBox(Vector3 c, Vector3 sz, Color col)
            {
                float hx = sz.X * 0.5f, hy = sz.Y * 0.5f, hz = sz.Z * 0.5f;
                Vector3[] p =
                [
                    c + new Vector3(-hx,-hy,hz), c + new Vector3(-hx,hy,hz), c + new Vector3(hx,hy,hz), c + new Vector3(hx,-hy,hz),
                    c + new Vector3(hx,-hy,-hz), c + new Vector3(hx,hy,-hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(-hx,-hy,-hz),
                    c + new Vector3(hx,-hy,hz), c + new Vector3(hx,hy,hz), c + new Vector3(hx,hy,-hz), c + new Vector3(hx,-hy,-hz),
                    c + new Vector3(-hx,-hy,-hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(-hx,hy,hz), c + new Vector3(-hx,-hy,hz),
                    c + new Vector3(-hx,hy,hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(hx,hy,-hz), c + new Vector3(hx,hy,hz),
                ];
                Vector3[] n = [Vector3.Back, Vector3.Forward, Vector3.Right, Vector3.Left, Vector3.Up];
                for (int f = 0; f < 5; f++)
                {
                    st.SetColor(col); st.SetNormal(n[f]);
                    st.AddVertex(p[f * 4 + 0]); st.AddVertex(p[f * 4 + 1]); st.AddVertex(p[f * 4 + 2]);
                    st.AddVertex(p[f * 4 + 0]); st.AddVertex(p[f * 4 + 2]); st.AddVertex(p[f * 4 + 3]);
                }
            }
            Color poleCol = new("5f6468");
            Color armCol = new("4a4f54");
            Color headCol = new("9e9c90");
            AddBox(new Vector3(0f, 3.8f, 0f), new Vector3(0.26f, 8.2f, 0.26f), poleCol);
            AddBox(new Vector3(0f, 7.95f, 0.95f), new Vector3(0.14f, 0.14f, 2.0f), armCol);
            AddBox(new Vector3(0f, 7.82f, 1.88f), new Vector3(0.42f, 0.20f, 0.72f), headCol);
            ArrayMesh lampMesh = st.Commit();

            StandardMaterial3D lampMat = new()
            {
                VertexColorUseAsAlbedo = true,
                Roughness = 0.78f,
                Metallic = 0.20f
            };
            MultiMesh lampMm = new()
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = lampMesh,
                InstanceCount = lampTransforms.Count,
                VisibleInstanceCount = lampTransforms.Count
            };
            for (int i = 0; i < lampTransforms.Count; i++) lampMm.SetInstanceTransform(i, lampTransforms[i]);
            _contextRoot.AddChild(new MultiMeshInstance3D
            {
                Name = "StreetlightsBatch",
                Multimesh = lampMm,
                MaterialOverride = lampMat,
                Layers = ReflectionExcludeLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = 520f,
                VisibilityRangeEndMargin = 40f
            });
        }

        // 2. Classic Soviet concrete & blue-steel bus stop pavilions along town boulevards
        (float X, float Z, float Yaw)[] busStops =
        [
            (2438f, 2436f, 0f),
            (2780f, 2464f, MathF.PI),
            (2216f, 2314f, 0f),
            (2294f, 2194f, MathF.PI),
            (2808f, 2248f, -MathF.PI * 0.5f),
            (2808f, 2594f, -MathF.PI * 0.5f),
            (3048f, 2422f, MathF.PI * 0.5f),
            (2262f, 2618f, MathF.PI * 0.5f),
        ];
        List<Transform3D> busStopTransforms = [];
        foreach ((float bx, float bz, float byaw) in busStops)
        {
            if (IsPointInsideAnyStructure(new NumericsVector2(bx, bz), pad: 2.5f)) continue;
            float y = _plan.SampleTerrainElevation(bx, bz);
            busStopTransforms.Add(new Transform3D(new Basis(Vector3.Up, byaw), new Vector3(bx, y, bz)));
        }
        if (busStopTransforms.Count > 0)
        {
            SurfaceTool bst = new();
            bst.Begin(Mesh.PrimitiveType.Triangles);
            void AddBusBox(Vector3 c, Vector3 sz, Color col)
            {
                float hx = sz.X * 0.5f, hy = sz.Y * 0.5f, hz = sz.Z * 0.5f;
                Vector3[] p =
                [
                    c + new Vector3(-hx,-hy,hz), c + new Vector3(-hx,hy,hz), c + new Vector3(hx,hy,hz), c + new Vector3(hx,-hy,hz),
                    c + new Vector3(hx,-hy,-hz), c + new Vector3(hx,hy,-hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(-hx,-hy,-hz),
                    c + new Vector3(hx,-hy,hz), c + new Vector3(hx,hy,hz), c + new Vector3(hx,hy,-hz), c + new Vector3(hx,-hy,-hz),
                    c + new Vector3(-hx,-hy,-hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(-hx,hy,hz), c + new Vector3(-hx,-hy,hz),
                    c + new Vector3(-hx,hy,hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(hx,hy,-hz), c + new Vector3(hx,hy,hz),
                ];
                Vector3[] n = [Vector3.Back, Vector3.Forward, Vector3.Right, Vector3.Left, Vector3.Up];
                for (int f = 0; f < 5; f++)
                {
                    bst.SetColor(col); bst.SetNormal(n[f]);
                    bst.AddVertex(p[f * 4 + 0]); bst.AddVertex(p[f * 4 + 1]); bst.AddVertex(p[f * 4 + 2]);
                    bst.AddVertex(p[f * 4 + 0]); bst.AddVertex(p[f * 4 + 2]); bst.AddVertex(p[f * 4 + 3]);
                }
            }
            Color shelterBlue = new("4d6b7a");
            Color roofConcrete = new("8b8e8c");
            Color benchWood = new("7a5838");
            AddBusBox(new Vector3(0f, 1.25f, -0.92f), new Vector3(4.4f, 2.5f, 0.16f), shelterBlue);
            AddBusBox(new Vector3(-2.12f, 1.25f, 0f), new Vector3(0.16f, 2.5f, 2.0f), shelterBlue);
            AddBusBox(new Vector3(2.12f, 1.25f, 0f), new Vector3(0.16f, 2.5f, 2.0f), shelterBlue);
            AddBusBox(new Vector3(0f, 2.58f, 0.18f), new Vector3(4.9f, 0.22f, 2.5f), roofConcrete);
            AddBusBox(new Vector3(0f, 0.48f, -0.58f), new Vector3(3.6f, 0.12f, 0.48f), benchWood);
            MultiMesh busMm = new()
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = bst.Commit(),
                InstanceCount = busStopTransforms.Count,
                VisibleInstanceCount = busStopTransforms.Count
            };
            for (int i = 0; i < busStopTransforms.Count; i++) busMm.SetInstanceTransform(i, busStopTransforms[i]);
            _contextRoot.AddChild(new MultiMeshInstance3D
            {
                Name = "BusStopsBatch",
                Multimesh = busMm,
                MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.85f },
                Layers = ReflectionExcludeLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = 580f,
                VisibilityRangeEndMargin = 40f
            });
        }

        // 3. Soviet PO-2 precast concrete perimeter fences around schoolyard, depot, and garage cooperatives
        List<Transform3D> fenceTransforms = [];
        void CollectFenceLine(Vector2 a, Vector2 b)
        {
            float dist = a.DistanceTo(b);
            int panels = Math.Max(1, (int)MathF.Floor(dist / 3.2f));
            Vector2 dir = (b - a) / MathF.Max(dist, 0.01f);
            float yaw = MathF.Atan2(dir.X, dir.Y) + MathF.PI * 0.5f;
            for (int i = 0; i < panels; i++)
            {
                Vector2 p = a + dir * ((i + 0.5f) * (dist / panels));
                if (IsPointInsideAnyStructure(new NumericsVector2(p.X, p.Y), pad: 1.5f)) continue;
                float y = _plan.SampleTerrainElevation(p.X, p.Y);
                fenceTransforms.Add(new Transform3D(new Basis(Vector3.Up, yaw), new Vector3(p.X, y + 0.95f, p.Y)));
            }
        }
        // Schoolyard northern & eastern concrete perimeter
        CollectFenceLine(new(2888f, 2124f), new(2978f, 2124f));
        CollectFenceLine(new(2978f, 2124f), new(2978f, 2230f));
        // West garage cooperative rear wall & East garage perimeter
        CollectFenceLine(new(1982f, 2834f), new(2104f, 2834f));
        CollectFenceLine(new(3176f, 2658f), new(3176f, 2806f));
        // DEPOT-AREA industrial compound fence
        CollectFenceLine(new(3318f, 2584f), new(3700f, 2584f));
        CollectFenceLine(new(3318f, 2884f), new(3700f, 2884f));

        if (fenceTransforms.Count > 0)
        {
            StandardMaterial3D fenceMat = new()
            {
                AlbedoColor = new Color("868984"),
                AlbedoTexture = concreteAlb,
                NormalEnabled = concreteNrm is not null,
                NormalTexture = concreteNrm,
                NormalScale = 0.50f,
                Uv1Triplanar = true,
                Uv1Scale = new Vector3(0.35f, 0.35f, 0.35f),
                Roughness = 0.92f
            };
            MultiMesh fenceMm = new()
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = new BoxMesh { Size = new Vector3(3.05f, 2.2f, 0.22f) },
                InstanceCount = fenceTransforms.Count,
                VisibleInstanceCount = fenceTransforms.Count
            };
            for (int i = 0; i < fenceTransforms.Count; i++) fenceMm.SetInstanceTransform(i, fenceTransforms[i]);
            _contextRoot.AddChild(new MultiMeshInstance3D
            {
                Name = "ConcreteFencesBatch",
                Multimesh = fenceMm,
                MaterialOverride = fenceMat,
                Layers = ReflectionExcludeLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = 560f,
                VisibilityRangeEndMargin = 40f
            });
        }

        // 4. Courtyard wooden gazebos / pergola pavilions tucked inside panelka microdistrict yards
        Vector2[] gazebos =
        [
            new(2216f, 2166f), new(1966f, 2134f), new(2016f, 2266f), new(2370f, 2558f),
            new(2210f, 2736f), new(2872f, 2124f), new(2908f, 2318f), new(2996f, 2436f),
            new(2856f, 2616f), new(2996f, 2738f), new(3132f, 2262f), new(2666f, 2050f),
        ];
        List<Transform3D> gazeboTransforms = [];
        foreach (Vector2 g in gazebos)
        {
            if (IsPointInsideAnyStructure(new NumericsVector2(g.X, g.Y), pad: 3.5f)) continue;
            float y = _plan.SampleTerrainElevation(g.X, g.Y);
            if (y > 2.8f)
            {
                gazeboTransforms.Add(new Transform3D(Basis.Identity, new Vector3(g.X, y, g.Y)));
            }
        }
        if (gazeboTransforms.Count > 0)
        {
            SurfaceTool gst = new();
            gst.Begin(Mesh.PrimitiveType.Triangles);
            void AddGazBox(Vector3 c, Vector3 sz, Color col)
            {
                float hx = sz.X * 0.5f, hy = sz.Y * 0.5f, hz = sz.Z * 0.5f;
                Vector3[] p =
                [
                    c + new Vector3(-hx,-hy,hz), c + new Vector3(-hx,hy,hz), c + new Vector3(hx,hy,hz), c + new Vector3(hx,-hy,hz),
                    c + new Vector3(hx,-hy,-hz), c + new Vector3(hx,hy,-hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(-hx,-hy,-hz),
                    c + new Vector3(hx,-hy,hz), c + new Vector3(hx,hy,hz), c + new Vector3(hx,hy,-hz), c + new Vector3(hx,-hy,-hz),
                    c + new Vector3(-hx,-hy,-hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(-hx,hy,hz), c + new Vector3(-hx,-hy,hz),
                    c + new Vector3(-hx,hy,hz), c + new Vector3(-hx,hy,-hz), c + new Vector3(hx,hy,-hz), c + new Vector3(hx,hy,hz),
                ];
                Vector3[] n = [Vector3.Back, Vector3.Forward, Vector3.Right, Vector3.Left, Vector3.Up];
                for (int f = 0; f < 5; f++)
                {
                    gst.SetColor(col); gst.SetNormal(n[f]);
                    gst.AddVertex(p[f * 4 + 0]); gst.AddVertex(p[f * 4 + 1]); gst.AddVertex(p[f * 4 + 2]);
                    gst.AddVertex(p[f * 4 + 0]); gst.AddVertex(p[f * 4 + 2]); gst.AddVertex(p[f * 4 + 3]);
                }
            }
            Color woodCol = new("73583c");
            Color roofCol = new("4b5e4c");
            foreach (float px in new[] { -1.45f, 1.45f })
            {
                foreach (float pz in new[] { -1.45f, 1.45f })
                {
                    AddGazBox(new Vector3(px, 1.15f, pz), new Vector3(0.16f, 2.3f, 0.16f), woodCol);
                }
            }
            AddGazBox(new Vector3(0f, 2.42f, 0f), new Vector3(3.6f, 0.24f, 3.6f), roofCol);
            AddGazBox(new Vector3(0f, 2.70f, 0f), new Vector3(2.3f, 0.34f, 2.3f), roofCol);
            AddGazBox(new Vector3(0f, 0.72f, 0f), new Vector3(1.1f, 0.10f, 1.4f), woodCol);
            MultiMesh gazMm = new()
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = gst.Commit(),
                InstanceCount = gazeboTransforms.Count,
                VisibleInstanceCount = gazeboTransforms.Count
            };
            for (int i = 0; i < gazeboTransforms.Count; i++) gazMm.SetInstanceTransform(i, gazeboTransforms[i]);
            _contextRoot.AddChild(new MultiMeshInstance3D
            {
                Name = "CourtyardGazebosBatch",
                Multimesh = gazMm,
                MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.88f },
                Layers = ReflectionExcludeLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = 520f,
                VisibilityRangeEndMargin = 40f
            });
        }
    }

    private static readonly (string Name, float MinX, float MinZ, float MaxX, float MaxZ)[] UrbanCivicPlazas =
    [
        ("WestCentralSquare", 2152f, 2248f, 2284f, 2297f),
        ("WestShopSquare",    2206f, 2311f, 2278f, 2366f),
        ("EastSchoolyard",    2888f, 2162f, 2974f, 2236f),
        ("EastClinicCourt",   3068f, 2592f, 3122f, 2634f),
    ];

    private ArrayMesh BuildMergedTerrainConformingPlazas(float cellStep, float liftY)
    {
        List<Vector3> verts = [];
        List<Vector3> norms = [];
        List<Vector2> uvs = [];
        List<int> indices = [];

        for (int p = 0; p < UrbanCivicPlazas.Length; p++)
        {
            (_, float minX, float minZ, float maxX, float maxZ) = UrbanCivicPlazas[p];
            int cols = Math.Max(2, (int)MathF.Ceiling((maxX - minX) / cellStep));
            int rows = Math.Max(2, (int)MathF.Ceiling((maxZ - minZ) / cellStep));
            int vCols = cols + 1;
            int baseVert = verts.Count;

            for (int r = 0; r <= rows; r++)
            {
                float wz = Mathf.Lerp(minZ, maxZ, (float)r / rows);
                for (int c = 0; c <= cols; c++)
                {
                    float wx = Mathf.Lerp(minX, maxX, (float)c / cols);
                    float wy = _plan.SampleTerrainElevation(wx, wz) + liftY;
                    verts.Add(new Vector3(wx, wy, wz));
                    norms.Add(Vector3.Up);
                    uvs.Add(new Vector2((wx - minX) * 0.12f, (wz - minZ) * 0.12f));
                }
            }

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int a = baseVert + r * vCols + c;
                    int b = a + 1;
                    int d = baseVert + (r + 1) * vCols + c;
                    int e = d + 1;
                    indices.Add(a); indices.Add(b); indices.Add(d);
                    indices.Add(b); indices.Add(e); indices.Add(d);
                }
            }
        }

        using Godot.Collections.Array arr = new();
        arr.Resize((int)Mesh.ArrayType.Max);
        arr[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arr[(int)Mesh.ArrayType.Normal] = norms.ToArray();
        arr[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arr[(int)Mesh.ArrayType.Index] = indices.ToArray();
        ArrayMesh mesh = new();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr);
        return mesh;
    }

    private bool IsPointInsideAnyStructure(NumericsVector2 p, float pad)
    {
        foreach (UstyePlanData.Structure st in _plan.Structures)
        {
            if (p.X >= st.Min.X - pad && p.X <= st.Min.X + st.Size.X + pad &&
                p.Y >= st.Min.Y - pad && p.Y <= st.Min.Y + st.Size.Y + pad)
            {
                return true;
            }
        }
        return false;
    }

    private void SetupLandmarkSites()
    {
        _landmarksRoot = new Node3D { Name = "LandmarksRoot" };
        AddChild(_landmarksRoot);

        StandardMaterial3D stoneChurchMat = new()
        {
            AlbedoColor = new Color("c8c4bc"),
            Roughness = 0.92f
        };

        StandardMaterial3D churchRoofMat = new()
        {
            AlbedoColor = new Color("586356"),
            Roughness = 0.75f
        };

        StandardMaterial3D copperSpireMat = new()
        {
            AlbedoColor = new Color("427a65"),
            Roughness = 0.50f,
            Metallic = 0.35f
        };

        StandardMaterial3D redMastMat = new()
        {
            AlbedoColor = new Color("c4352b"),
            Roughness = 0.65f,
            Metallic = 0.25f
        };

        StandardMaterial3D whiteMastMat = new()
        {
            AlbedoColor = new Color("e8e8ea"),
            Roughness = 0.65f
        };

        StandardMaterial3D beaconMat = new()
        {
            AlbedoColor = new Color("ff3322"),
            EmissionEnabled = true,
            Emission = new Color("ff2211"),
            EmissionEnergyMultiplier = 3.0f
        };

        foreach (UstyePlanData.Site site in _plan.Sites)
        {
            Vector2 pos = new(site.Position.X, site.Position.Y);
            float baseElevation = _plan.SampleTerrainElevation(pos.X, pos.Y);

            if (site.Id == "OBS-W")
            {
                Node3D church = new() { Name = "Landmark_Church" };
                _landmarksRoot.AddChild(church);

                MeshInstance3D nave = new()
                {
                    Name = "Nave",
                    Mesh = new BoxMesh { Size = new Vector3(32f, 12f, 16f) },
                    MaterialOverride = stoneChurchMat,
                    Position = new Vector3(pos.X, baseElevation + 6f, pos.Y)
                };
                church.AddChild(nave);

                MeshInstance3D roof = new()
                {
                    Name = "NaveRoof",
                    Mesh = new BoxMesh { Size = new Vector3(33f, 5f, 17f) },
                    MaterialOverride = churchRoofMat,
                    Position = new Vector3(pos.X, baseElevation + 14.5f, pos.Y)
                };
                church.AddChild(roof);

                MeshInstance3D tower = new()
                {
                    Name = "BellTower",
                    Mesh = new BoxMesh { Size = new Vector3(9f, 22f, 9f) },
                    MaterialOverride = stoneChurchMat,
                    Position = new Vector3(pos.X - 16f, baseElevation + 11f, pos.Y)
                };
                church.AddChild(tower);

                MeshInstance3D spire = new()
                {
                    Name = "Spire",
                    Mesh = new CylinderMesh { TopRadius = 0.2f, BottomRadius = 4.8f, Height = 9f },
                    MaterialOverride = copperSpireMat,
                    Position = new Vector3(pos.X - 16f, baseElevation + 26.5f, pos.Y)
                };
                church.AddChild(spire);
            }
            else if (site.Id == "OBS-E")
            {
                Node3D mast = new() { Name = "Landmark_RadioMast" };
                _landmarksRoot.AddChild(mast);

                int sections = 6;
                float secHeight = 6.0f;
                for (int s = 0; s < sections; s++)
                {
                    float ySec = baseElevation + s * secHeight + secHeight * 0.5f;
                    float width = Mathf.Lerp(2.8f, 1.2f, (float)s / sections);
                    MeshInstance3D seg = new()
                    {
                        Name = $"MastSegment_{s}",
                        Mesh = new BoxMesh { Size = new Vector3(width, secHeight, width) },
                        MaterialOverride = s % 2 == 0 ? redMastMat : whiteMastMat,
                        Position = new Vector3(pos.X, ySec, pos.Y)
                    };
                    mast.AddChild(seg);
                }

                MeshInstance3D crossArm = new()
                {
                    Name = "AntennaCrossArm",
                    Mesh = new BoxMesh { Size = new Vector3(10f, 0.4f, 0.4f) },
                    MaterialOverride = whiteMastMat,
                    Position = new Vector3(pos.X, baseElevation + sections * secHeight - 1.5f, pos.Y)
                };
                mast.AddChild(crossArm);

                MeshInstance3D beacon = new()
                {
                    Name = "MastBeacon",
                    Mesh = new BoxMesh { Size = new Vector3(0.8f, 0.8f, 0.8f) },
                    MaterialOverride = beaconMat,
                    Position = new Vector3(pos.X, baseElevation + sections * secHeight + 0.5f, pos.Y)
                };
                mast.AddChild(beacon);
            }
            else if (site.Id == "LIGHT")
            {
                Node3D lighthouse = new() { Name = "Landmark_Lighthouse" };
                _landmarksRoot.AddChild(lighthouse);

                float towerH = 20f;
                MeshInstance3D tower = new()
                {
                    Name = "LighthouseTower",
                    Mesh = new CylinderMesh { TopRadius = 3.6f, BottomRadius = 5.2f, Height = towerH },
                    MaterialOverride = whiteMastMat,
                    Position = new Vector3(pos.X, baseElevation + towerH * 0.5f, pos.Y)
                };
                lighthouse.AddChild(tower);

                MeshInstance3D gallery = new()
                {
                    Name = "GalleryRing",
                    Mesh = new CylinderMesh { TopRadius = 4.6f, BottomRadius = 4.6f, Height = 0.8f },
                    MaterialOverride = redMastMat,
                    Position = new Vector3(pos.X, baseElevation + towerH + 0.4f, pos.Y)
                };
                lighthouse.AddChild(gallery);

                MeshInstance3D lantern = new()
                {
                    Name = "LanternHouse",
                    Mesh = new CylinderMesh { TopRadius = 2.8f, BottomRadius = 2.8f, Height = 3.5f },
                    MaterialOverride = beaconMat,
                    Position = new Vector3(pos.X, baseElevation + towerH + 2.5f, pos.Y)
                };
                lighthouse.AddChild(lantern);

                MeshInstance3D dome = new()
                {
                    Name = "LanternDome",
                    Mesh = new CylinderMesh { TopRadius = 0.3f, BottomRadius = 3.0f, Height = 1.8f },
                    MaterialOverride = redMastMat,
                    Position = new Vector3(pos.X, baseElevation + towerH + 4.8f, pos.Y)
                };
                lighthouse.AddChild(dome);
            }
        }
    }

    private static ArrayMesh CreateOffsetMesh(PrimitiveMesh primitive, Vector3 offset)
    {
        using Godot.Collections.Array arrays = primitive.GetMeshArrays();
        Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        for (int i = 0; i < verts.Length; i++)
        {
            verts[i] += offset;
        }
        arrays[(int)Mesh.ArrayType.Vertex] = verts;

        ArrayMesh mesh = new();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static Mesh BuildConiferTreeMesh() => TreeMeshBuilder.BuildConiferMesh();

    private static Mesh BuildDeciduousTreeMesh() => TreeMeshBuilder.BuildDeciduousMesh();

    private static ShaderMaterial CreateTreeMaterial(
        string foliageTexturePath,
        Color foliagePrimary,
        Color foliageAlt,
        Color foliageAutumn,
        Color barkColor,
        float birchBarkMix)
    {
        Shader? treeShader = GD.Load<Shader>("res://UstyeTree.gdshader");
        Texture2D? foliageTex = GD.Load<Texture2D>(foliageTexturePath);
        Texture2D? macroTex = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");
        ShaderMaterial mat = new() { Shader = treeShader };
        if (foliageTex is not null) mat.SetShaderParameter("foliage_albedo", foliageTex);
        if (macroTex is not null) mat.SetShaderParameter("macro_tex", macroTex);
        mat.SetShaderParameter("foliage_tint", foliagePrimary);
        mat.SetShaderParameter("foliage_alt_tint", foliageAlt);
        mat.SetShaderParameter("foliage_autumn_tint", foliageAutumn);
        mat.SetShaderParameter("bark_tint", barkColor);
        mat.SetShaderParameter("birch_bark_mix", birchBarkMix);
        mat.SetShaderParameter("wetness", 0f);
        return mat;
    }

    private void SetupVegetation()
    {
        _vegetationRoot = new Node3D { Name = "VegetationRoot" };
        AddChild(_vegetationRoot);

        _coniferTreeMesh = BuildConiferTreeMesh();
        _coniferLod1Mesh = TreeMeshBuilder.BuildConiferLod1Mesh();
        _coniferMat = CreateTreeMaterial(
            foliageTexturePath: "res://Assets/Foliage/conifer_branch_albedo.png",
            foliagePrimary: new Color("365e32"),
            foliageAlt: new Color("486f39"),
            foliageAutumn: new Color("576032"),
            barkColor: new Color("3c2d21"),
            birchBarkMix: 0.0f);

        _deciduousTreeMesh = BuildDeciduousTreeMesh();
        _deciduousLod1Mesh = TreeMeshBuilder.BuildDeciduousLod1Mesh();
        _deciduousMat = CreateTreeMaterial(
            foliageTexturePath: "res://Assets/Foliage/deciduous_branch_albedo.png",
            foliagePrimary: new Color("40582c"),
            foliageAlt: new Color("606631"),
            foliageAutumn: new Color("866d2e"),
            barkColor: new Color("4a4238"),
            birchBarkMix: 0.42f);

        Mesh understoryBushMesh = TreeMeshBuilder.BuildUnderstoryBushMesh();

        const float chunkSize = 500f;
        int chunkCols = (int)(_plan.ExtentX / chunkSize);
        int chunkRows = (int)(_plan.ExtentZ / chunkSize);

        List<Transform3D>[,] coniferBuckets = new List<Transform3D>[chunkCols, chunkRows];
        List<Transform3D>[,] deciduousBuckets = new List<Transform3D>[chunkCols, chunkRows];
        List<Transform3D>[,] understoryBuckets = new List<Transform3D>[chunkCols, chunkRows];

        for (int cz = 0; cz < chunkRows; cz++)
        {
            for (int cx = 0; cx < chunkCols; cx++)
            {
                coniferBuckets[cx, cz] = [];
                deciduousBuckets[cx, cz] = [];
                understoryBuckets[cx, cz] = [];
            }
        }

        foreach (UstyePlanData.Region region in _plan.Regions)
        {
            Vector2[] poly = new Vector2[region.Polygon.Length];
            for (int i = 0; i < region.Polygon.Length; i++)
                poly[i] = new Vector2(region.Polygon[i].X, region.Polygon[i].Y);

            if (region.Kind == "dense_forest")
            {
                CollectChunkedTrees(poly, step: 34f, clusterSpread: 7.4f, isDense: true, chunkSize, chunkCols, chunkRows, coniferBuckets, understoryBuckets);
            }
            else if (region.Kind == "sparse_forest")
            {
                CollectChunkedTrees(poly, step: 44f, clusterSpread: 6.4f, isDense: false, chunkSize, chunkCols, chunkRows, deciduousBuckets, understoryBuckets);
            }
        }

        // Populate lush Soviet residential courtyard birches & oaks inside TOWN-WEST and TOWN-EAST
        // (batched inside existing DeciduousMultiMeshes -> 0 extra draw calls and fully destructible in combat!)
        foreach (UstyePlanData.Region region in _plan.Regions)
        {
            if (region.Kind != "urban") continue;
            CollectUrbanCourtyardTrees(region.Polygon, chunkSize, chunkCols, chunkRows, deciduousBuckets, understoryBuckets);
        }

        _coniferMultiMeshes.Clear();
        _deciduousMultiMeshes.Clear();
        _coniferChunkCenters.Clear();
        _deciduousChunkCenters.Clear();
        List<(MultiMesh MultiMesh, List<Transform3D> Transforms)> coniferChunkData = [];
        List<(MultiMesh MultiMesh, List<Transform3D> Transforms)> deciduousChunkData = [];
        List<(MultiMesh MultiMesh, List<Transform3D> Transforms)> understoryChunkData = [];

        for (int cz = 0; cz < chunkRows; cz++)
        {
            for (int cx = 0; cx < chunkCols; cx++)
            {
                // Exclude distant inland forest chunks from planar water reflections (only riparian chunks can reflect)
                uint forestLayers = IsRiparianChunk(cx, cz) ? 1u : ReflectionExcludeLayer;
                Vector2 chunkCenter = new((cx + 0.5f) * chunkSize, (cz + 0.5f) * chunkSize);

                List<Transform3D> conifers = coniferBuckets[cx, cz];
                if (conifers.Count > 0)
                {
                    MultiMesh mm = new()
                    {
                        TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                        UseCustomData = true,
                        Mesh = _coniferTreeMesh,
                        InstanceCount = conifers.Count
                    };
                    for (int i = 0; i < conifers.Count; i++)
                    {
                        mm.SetInstanceTransform(i, conifers[i]);
                    }

                    MultiMeshInstance3D mmi = new()
                    {
                        Name = $"Conifers_{cx}_{cz}",
                        Multimesh = mm,
                        MaterialOverride = _coniferMat,
                        Layers = forestLayers,
                        CastShadow = _vegetationShadowsEnabled
                            ? GeometryInstance3D.ShadowCastingSetting.On
                            : GeometryInstance3D.ShadowCastingSetting.Off
                    };
                    _vegetationRoot.AddChild(mmi);
                    _coniferMultiMeshes.Add(mmi);
                    _coniferChunkCenters.Add(chunkCenter);
                    coniferChunkData.Add((mm, conifers));
                }

                List<Transform3D> deciduous = deciduousBuckets[cx, cz];
                if (deciduous.Count > 0)
                {
                    MultiMesh mm = new()
                    {
                        TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                        UseCustomData = true,
                        Mesh = _deciduousTreeMesh,
                        InstanceCount = deciduous.Count
                    };
                    for (int i = 0; i < deciduous.Count; i++)
                    {
                        mm.SetInstanceTransform(i, deciduous[i]);
                    }

                    MultiMeshInstance3D mmi = new()
                    {
                        Name = $"Deciduous_{cx}_{cz}",
                        Multimesh = mm,
                        MaterialOverride = _deciduousMat,
                        Layers = forestLayers,
                        CastShadow = _vegetationShadowsEnabled
                            ? GeometryInstance3D.ShadowCastingSetting.On
                            : GeometryInstance3D.ShadowCastingSetting.Off
                    };
                    _vegetationRoot.AddChild(mmi);
                    _deciduousMultiMeshes.Add(mmi);
                    _deciduousChunkCenters.Add(chunkCenter);
                    deciduousChunkData.Add((mm, deciduous));
                }

                List<Transform3D> understory = understoryBuckets[cx, cz];
                if (understory.Count > 0)
                {
                    MultiMesh mm = new()
                    {
                        TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                        UseCustomData = true,
                        Mesh = understoryBushMesh,
                        InstanceCount = understory.Count
                    };
                    for (int i = 0; i < understory.Count; i++)
                    {
                        mm.SetInstanceTransform(i, understory[i]);
                    }

                    MultiMeshInstance3D mmi = new()
                    {
                        Name = $"Understory_{cx}_{cz}",
                        Multimesh = mm,
                        MaterialOverride = _deciduousMat,
                        Layers = ReflectionExcludeLayer,
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                        VisibilityRangeEnd = 420f,
                        VisibilityRangeEndMargin = 40f
                    };
                    _vegetationRoot.AddChild(mmi);
                    understoryChunkData.Add((mm, understory));
                }
            }
        }

        _coniferChunkLod1 = new bool[_coniferMultiMeshes.Count];
        _deciduousChunkLod1 = new bool[_deciduousMultiMeshes.Count];

        _forestDestruction = new ForestDestructionController(chunkSize, chunkCols, chunkRows);
        _forestDestruction.Initialize(
            _vegetationRoot,
            coniferChunkData,
            deciduousChunkData,
            (wx, wz) => SmoothNoise2D(wx + 211f, wz - 97f, 0.045f),
            _plan.SampleTerrainElevation,
            understoryChunkData);
        SyncRoadFogParameters();
    }

    private void SetupShorelineDetails()
    {
        if (_contextRoot is null) return;

        Random rng = new(7731);
        List<Transform3D> reedTransforms = [];
        List<Color> reedColors = [];
        List<Transform3D> stoneTransforms = [];
        List<Color> stoneColors = [];
        List<Transform3D> bushTransforms = [];
        List<Transform3D> riversideTreeTransforms = [];

        NumericsVector2[] spline = _plan.RiverSpline;
        for (int i = 0; i < spline.Length - 1; i++)
        {
            NumericsVector2 a = spline[i];
            NumericsVector2 b = spline[i + 1];
            float segLen = NumericsVector2.Distance(a, b);
            int steps = Math.Max(1, (int)(segLen / 8.0f));
            NumericsVector2 tangent = NumericsVector2.Normalize(b - a);
            NumericsVector2 bankNormal = new(-tangent.Y, tangent.X);

            for (int s = 0; s < steps; s++)
            {
                float frac = (s + (float)rng.NextDouble() * 0.70f) / steps;
                NumericsVector2 center = NumericsVector2.Lerp(a, b, frac);

                for (int side = -1; side <= 1; side += 2)
                {
                    // Probe outward from channel edge to locate natural water-edge bank elevation (Y ~ 2.0..3.1m)
                    float baseOffset = _plan.RiverWidth * 0.34f;
                    float foundDist = -1f;
                    for (float d = baseOffset; d <= baseOffset + 42f; d += 2.2f)
                    {
                        NumericsVector2 probe = center + bankNormal * (side * d);
                        if (probe.X < 25f || probe.X > 4975f || probe.Y < 25f || probe.Y > 4975f) break;
                        float h = _plan.SampleTerrainElevation(probe.X, probe.Y);
                        if (h >= 2.02f && h <= 3.10f)
                        {
                            foundDist = d;
                            break;
                        }
                    }

                    if (foundDist < 0f) continue;
                    NumericsVector2 bankPos = center + bankNormal * (side * (foundDist + ((float)rng.NextDouble() - 0.35f) * 2.6f));
                    if (IsNearCrossingOrRoad(bankPos, crossingPad: 10f)) continue;

                    // Broken organic marsh reed coves (varied width & height, open gaps between beds so no linear hedge look)
                    float patchNoise = SmoothNoise2D(bankPos.X * 0.85f + 19f, bankPos.Y * 0.85f - 27f, 0.016f);
                    if (patchNoise > 0.42f)
                    {
                        int clusterCount = rng.Next(8, 16);
                        float bedWidth = 3.5f + (patchNoise - 0.42f) * 9.0f;
                        for (int c = 0; c < clusterCount; c++)
                        {
                            float alongOff = ((float)rng.NextDouble() - 0.5f) * 11.5f;
                            float acrossOff = ((float)rng.NextDouble() - 0.38f) * bedWidth;
                            float jx = bankPos.X + tangent.X * alongOff + bankNormal.X * (side * acrossOff);
                            float jz = bankPos.Y + tangent.Y * alongOff + bankNormal.Y * (side * acrossOff);
                            float jy = _plan.SampleTerrainElevation(jx, jz);
                            if (jy < 1.82f || jy > 2.95f) continue;

                            float scaleXZ = 0.72f + (float)rng.NextDouble() * 1.10f;
                            float scaleY = 0.42f + (float)rng.NextDouble() * 0.88f;
                            float yaw = (float)(rng.NextDouble() * Math.PI * 2.0);
                            float tiltX = ((float)rng.NextDouble() - 0.5f) * 0.22f;
                            float tiltZ = ((float)rng.NextDouble() - 0.5f) * 0.22f;
                            Basis basis = Basis.FromEuler(new Vector3(tiltX, yaw, tiltZ)).Scaled(new Vector3(scaleXZ, scaleY, scaleXZ));
                            reedTransforms.Add(new Transform3D(basis, new Vector3(jx, jy - 0.10f, jz)));

                            float dryMix = (float)rng.NextDouble();
                            reedColors.Add(new Color(
                                Mathf.Lerp(0.13f, 0.24f, dryMix),
                                Mathf.Lerp(0.19f, 0.26f, dryMix),
                                Mathf.Lerp(0.08f, 0.12f, dryMix),
                                1f));
                        }
                    }

                    // Natural riparian alder / willow shrubs framing both rural and urban riverbanks
                    float shrubNoise = SmoothNoise2D(bankPos.X - 41f, bankPos.Y + 63f, 0.015f);
                    if (shrubNoise > 0.40f && rng.NextDouble() < 0.65)
                    {
                        int shrubCount = rng.Next(2, 5);
                        for (int sh = 0; sh < shrubCount; sh++)
                        {
                            float upDist = 3.2f + (float)rng.NextDouble() * 10.5f;
                            float alongOff = ((float)rng.NextDouble() - 0.5f) * 11.0f;
                            NumericsVector2 bPos = bankPos + bankNormal * (side * upDist) + tangent * alongOff;
                            if (bPos.X < 30f || bPos.X > 4970f || bPos.Y < 30f || bPos.Y > 4970f) continue;
                            if (IsNearCrossingOrRoad(bPos, crossingPad: 11f) || IsNearUrbanStructure(bPos)) continue;
                            float by = _plan.SampleTerrainElevation(bPos.X, bPos.Y);
                            if (by < 2.45f || by > 4.35f) continue;

                            float bScale = 0.78f + (float)rng.NextDouble() * 0.92f;
                            float bYaw = (float)(rng.NextDouble() * Math.PI * 2.0);
                            Basis bBasis = Basis.Identity.Rotated(Vector3.Up, bYaw).Scaled(new Vector3(bScale, bScale * 0.90f, bScale));
                            bushTransforms.Add(new Transform3D(bBasis, new Vector3(bPos.X, by - 0.12f, bPos.Y)));
                        }
                    }

                    // Riverside deciduous willow/alder trees in organic groves breaking up bare grassy riverbanks
                    float groveNoise = SmoothNoise2D(bankPos.X + 89f, bankPos.Y - 113f, 0.012f);
                    if (groveNoise > 0.46f && rng.NextDouble() < 0.42)
                    {
                        int treeCount = groveNoise > 0.68f ? rng.Next(2, 4) : 1;
                        for (int tr = 0; tr < treeCount; tr++)
                        {
                            float upDist = 6.5f + (float)rng.NextDouble() * 12.5f;
                            float alongOff = ((float)rng.NextDouble() - 0.5f) * 14.0f;
                            NumericsVector2 tPos = bankPos + bankNormal * (side * upDist) + tangent * alongOff;
                            if (tPos.X < 40f || tPos.X > 4960f || tPos.Y < 40f || tPos.Y > 4960f) continue;
                            if (IsNearCrossingOrRoad(tPos, crossingPad: 16f) || IsNearUrbanStructure(tPos, pad: 13f)) continue;
                            float ty = _plan.SampleTerrainElevation(tPos.X, tPos.Y);
                            if (ty < 2.70f || ty > 5.80f) continue;

                            float tScale = 0.68f + (float)rng.NextDouble() * 0.52f;
                            float tYaw = (float)(rng.NextDouble() * Math.PI * 2.0);
                            // Gentle natural riverward lean
                            float leanAngle = 0.06f + (float)rng.NextDouble() * 0.08f;
                            Vector3 leanAxis = new(-bankNormal.Y * side, 0f, bankNormal.X * side);
                            Basis tBasis = Basis.Identity
                                .Rotated(leanAxis.Normalized(), leanAngle)
                                .Rotated(Vector3.Up, tYaw)
                                .Scaled(Vector3.One * tScale);
                            riversideTreeTransforms.Add(new Transform3D(tBasis, new Vector3(tPos.X, ty - 0.12f, tPos.Y)));
                        }
                    }

                    // Weathered granite river boulders & cobble clusters along rocky bank edges
                    if (rng.NextDouble() < 0.42)
                    {
                        int stoneCluster = rng.Next(2, 5);
                        for (int stIdx = 0; stIdx < stoneCluster; stIdx++)
                        {
                            float sx = bankPos.X - bankNormal.X * (side * 0.8f) + ((float)rng.NextDouble() - 0.5f) * 5.2f;
                            float sz = bankPos.Y - bankNormal.Y * (side * 0.8f) + ((float)rng.NextDouble() - 0.5f) * 5.2f;
                            float sy = _plan.SampleTerrainElevation(sx, sz);
                            if (sy >= 1.82f && sy <= 2.68f)
                            {
                                float rx = 0.48f + (float)rng.NextDouble() * 0.82f;
                                float ry = 0.24f + (float)rng.NextDouble() * 0.38f;
                                float rz = 0.42f + (float)rng.NextDouble() * 0.76f;
                                float yaw = (float)(rng.NextDouble() * Math.PI * 2.0);
                                Basis basis = Basis.FromEuler(new Vector3(0f, yaw, 0f)).Scaled(new Vector3(rx, ry, rz));
                                stoneTransforms.Add(new Transform3D(basis, new Vector3(sx, sy - ry * 0.42f, sz)));

                                float shade = 0.52f + (float)rng.NextDouble() * 0.34f;
                                stoneColors.Add(new Color(0.27f * shade, 0.27f * shade, 0.24f * shade, 1f));
                            }
                        }
                    }
                }
            }
        }

        // Protective granite riprap boulder armour clustered organically around all bridge bank abutments
        foreach (UstyePlanData.Crossing crossing in _plan.Crossings)
        {
            NumericsVector2 span = crossing.EndB - crossing.EndA;
            float spanLen = span.Length();
            if (spanLen < 1f) continue;
            NumericsVector2 dir = span / spanLen;
            NumericsVector2 right = new(-dir.Y, dir.X);

            for (int endIdx = 0; endIdx < 2; endIdx++)
            {
                NumericsVector2 endPt = endIdx == 0 ? crossing.EndA : crossing.EndB;
                NumericsVector2 inward = endIdx == 0 ? dir : -dir;
                for (int side = -1; side <= 1; side += 2)
                {
                    for (int r = 0; r < 14; r++)
                    {
                        float along = -4.5f + (float)rng.NextDouble() * 11.5f;
                        float lateral = crossing.DeckWidth * 0.54f + 0.6f + (float)rng.NextDouble() * 4.8f;
                        NumericsVector2 sp = endPt + inward * along + right * (side * lateral);
                        float sy = _plan.SampleTerrainElevation(sp.X, sp.Y);
                        // Only tuck riprap boulders along actual sloped riverbanks, never on flat urban lawn
                        if (sy < 1.75f || sy > 3.15f) continue;

                        float rx = 0.55f + (float)rng.NextDouble() * 0.90f;
                        float ry = 0.30f + (float)rng.NextDouble() * 0.44f;
                        float rz = 0.50f + (float)rng.NextDouble() * 0.85f;
                        float yaw = (float)(rng.NextDouble() * Math.PI * 2.0);
                        Basis basis = Basis.FromEuler(new Vector3(0f, yaw, 0f)).Scaled(new Vector3(rx, ry, rz));
                        stoneTransforms.Add(new Transform3D(basis, new Vector3(sp.X, sy - ry * 0.42f, sp.Y)));

                        float shade = 0.50f + (float)rng.NextDouble() * 0.34f;
                        stoneColors.Add(new Color(0.28f * shade, 0.28f * shade, 0.25f * shade, 1f));
                    }
                }
            }
        }

        // Spatial 5-band Z-chunking (1000m per band) so frustum & shadow culling skip offscreen riverbank instances
        const int zBands = 5;
        float bandSize = _plan.ExtentZ / zBands;

        static int GetBand(float z, float size, int count) => Math.Clamp((int)(z / size), 0, count - 1);

        if (reedTransforms.Count > 0)
        {
            ArrayMesh reedMesh = BuildReedTuftMesh();
            StandardMaterial3D reedMat = new()
            {
                VertexColorUseAsAlbedo = true,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
                Roughness = 0.88f,
                SpecularMode = BaseMaterial3D.SpecularModeEnum.Disabled
            };
            List<int>[] reedBands = new List<int>[zBands];
            for (int b = 0; b < zBands; b++) reedBands[b] = [];
            for (int i = 0; i < reedTransforms.Count; i++)
            {
                reedBands[GetBand(reedTransforms[i].Origin.Z, bandSize, zBands)].Add(i);
            }
            for (int b = 0; b < zBands; b++)
            {
                List<int> idxs = reedBands[b];
                if (idxs.Count == 0) continue;
                MultiMesh mmReeds = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseColors = true,
                    Mesh = reedMesh,
                    InstanceCount = idxs.Count
                };
                for (int j = 0; j < idxs.Count; j++)
                {
                    mmReeds.SetInstanceTransform(j, reedTransforms[idxs[j]]);
                    mmReeds.SetInstanceColor(j, reedColors[idxs[j]]);
                }
                _contextRoot.AddChild(new MultiMeshInstance3D
                {
                    Name = $"ShorelineReeds_{b}",
                    Multimesh = mmReeds,
                    MaterialOverride = reedMat,
                    Layers = ReflectionExcludeLayer,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    VisibilityRangeEnd = 460f,
                    VisibilityRangeEndMargin = 55f
                });
            }
        }

        if (bushTransforms.Count > 0 && _deciduousMat is not null)
        {
            Mesh bushMesh = TreeMeshBuilder.BuildUnderstoryBushMesh();
            List<int>[] bushBands = new List<int>[zBands];
            for (int b = 0; b < zBands; b++) bushBands[b] = [];
            for (int i = 0; i < bushTransforms.Count; i++)
            {
                bushBands[GetBand(bushTransforms[i].Origin.Z, bandSize, zBands)].Add(i);
            }
            for (int b = 0; b < zBands; b++)
            {
                List<int> idxs = bushBands[b];
                if (idxs.Count == 0) continue;
                MultiMesh mmBushes = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    Mesh = bushMesh,
                    InstanceCount = idxs.Count
                };
                for (int j = 0; j < idxs.Count; j++)
                {
                    mmBushes.SetInstanceTransform(j, bushTransforms[idxs[j]]);
                }
                _contextRoot.AddChild(new MultiMeshInstance3D
                {
                    Name = $"ShorelineBushes_{b}",
                    Multimesh = mmBushes,
                    MaterialOverride = _deciduousMat,
                    Layers = ReflectionExcludeLayer,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    VisibilityRangeEnd = 520f,
                    VisibilityRangeEndMargin = 60f
                });
            }
        }

        _shorelineTreeMultiMeshes.Clear();
        if (riversideTreeTransforms.Count > 0 && _deciduousMat is not null && _deciduousTreeMesh is not null)
        {
            List<int>[] treeBands = new List<int>[zBands];
            for (int b = 0; b < zBands; b++) treeBands[b] = [];
            for (int i = 0; i < riversideTreeTransforms.Count; i++)
            {
                treeBands[GetBand(riversideTreeTransforms[i].Origin.Z, bandSize, zBands)].Add(i);
            }
            for (int b = 0; b < zBands; b++)
            {
                List<int> idxs = treeBands[b];
                if (idxs.Count == 0) continue;
                MultiMesh mmTrees = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    Mesh = _deciduousTreeMesh,
                    InstanceCount = idxs.Count
                };
                Vector2 sumPos = Vector2.Zero;
                for (int j = 0; j < idxs.Count; j++)
                {
                    Transform3D tr = riversideTreeTransforms[idxs[j]];
                    mmTrees.SetInstanceTransform(j, tr);
                    sumPos += new Vector2(tr.Origin.X, tr.Origin.Z);
                }
                MultiMeshInstance3D treeInst = new()
                {
                    Name = $"ShorelineTrees_{b}",
                    Multimesh = mmTrees,
                    MaterialOverride = _deciduousMat,
                    CastShadow = _vegetationShadowsEnabled
                        ? GeometryInstance3D.ShadowCastingSetting.On
                        : GeometryInstance3D.ShadowCastingSetting.Off,
                    VisibilityRangeEnd = 900f,
                    VisibilityRangeEndMargin = 85f
                };
                _contextRoot.AddChild(treeInst);
                _shorelineTreeMultiMeshes.Add(treeInst);
                _shorelineTreeChunkCenters.Add(sumPos / idxs.Count);
            }
            _shorelineTreeChunkLod1 = new bool[_shorelineTreeMultiMeshes.Count];
        }

        if (stoneTransforms.Count > 0)
        {
            SphereMesh stoneMesh = new()
            {
                Radius = 0.5f,
                Height = 1.0f,
                RadialSegments = 7,
                Rings = 4
            };
            StandardMaterial3D stoneMat = new()
            {
                VertexColorUseAsAlbedo = true,
                DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
                Roughness = 0.78f
            };
            List<int>[] stoneBands = new List<int>[zBands];
            for (int b = 0; b < zBands; b++) stoneBands[b] = [];
            for (int i = 0; i < stoneTransforms.Count; i++)
            {
                stoneBands[GetBand(stoneTransforms[i].Origin.Z, bandSize, zBands)].Add(i);
            }
            for (int b = 0; b < zBands; b++)
            {
                List<int> idxs = stoneBands[b];
                if (idxs.Count == 0) continue;
                MultiMesh mmStones = new()
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseColors = true,
                    Mesh = stoneMesh,
                    InstanceCount = idxs.Count
                };
                for (int j = 0; j < idxs.Count; j++)
                {
                    mmStones.SetInstanceTransform(j, stoneTransforms[idxs[j]]);
                    mmStones.SetInstanceColor(j, stoneColors[idxs[j]]);
                }
                _contextRoot.AddChild(new MultiMeshInstance3D
                {
                    Name = $"ShorelineStones_{b}",
                    Multimesh = mmStones,
                    MaterialOverride = stoneMat,
                    Layers = ReflectionExcludeLayer,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    VisibilityRangeEnd = 400f,
                    VisibilityRangeEndMargin = 50f
                });
            }
        }
    }

    private bool IsNearUrbanStructure(NumericsVector2 p, float pad = 9f)
    {
        foreach (UstyePlanData.Structure st in _plan.Structures)
        {
            if (p.X >= st.Min.X - pad && p.X <= st.Min.X + st.Size.X + pad &&
                p.Y >= st.Min.Y - pad && p.Y <= st.Min.Y + st.Size.Y + pad)
            {
                return true;
            }
        }
        foreach ((_, float width, NumericsVector2[] pts) in TownStreets)
        {
            for (int i = 0; i < pts.Length - 1; i++)
            {
                if (DistancePointToSegment2D(p, pts[i], pts[i + 1]) < width + 6f) return true;
            }
        }
        return false;
    }

    private bool IsNearCrossingOrRoad(NumericsVector2 p, float crossingPad = 14f)
    {
        foreach (UstyePlanData.Crossing crossing in _plan.Crossings)
        {
            float d = DistancePointToSegment2D(p, crossing.EndA, crossing.EndB);
            if (d < crossing.DeckWidth + crossingPad) return true;
        }
        foreach (UstyePlanData.Road road in _plan.Roads)
        {
            NumericsVector2[] pts = road.Points;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                if (DistancePointToSegment2D(p, pts[i], pts[i + 1]) < road.Width + 9f) return true;
            }
        }
        return false;
    }

    private static float DistancePointToSegment2D(NumericsVector2 p, NumericsVector2 a, NumericsVector2 b)
    {
        NumericsVector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 1e-4f) return NumericsVector2.Distance(p, a);
        float t = Math.Clamp(NumericsVector2.Dot(p - a, ab) / lenSq, 0f, 1f);
        return NumericsVector2.Distance(p, a + ab * t);
    }

    private static ArrayMesh BuildReedTuftMesh()
    {
        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);

        // 14 fuller organically fanned marsh reed/sedge blades with dark shaded roots and muted olive-sage tips
        Color rootCol = new(0.42f, 0.48f, 0.34f, 1f);
        Color tipCol = new(0.84f, 0.86f, 0.64f, 1f);
        const int bladeCount = 14;
        for (int b = 0; b < bladeCount; b++)
        {
            float angle = b * (MathF.PI * 2f / bladeCount) + (b % 2) * 0.17f;
            float dx = MathF.Cos(angle);
            float dz = MathF.Sin(angle);
            float perpX = -dz;
            float perpZ = dx;

            float baseOff = 0.08f + (b % 3) * 0.14f;
            float h = 1.12f + (b % 4) * 0.28f;
            float lean = 0.26f + (b % 3) * 0.20f;
            float halfW = 0.16f;

            Vector3 bLeft = new(dx * baseOff - perpX * halfW, 0f, dz * baseOff - perpZ * halfW);
            Vector3 bRight = new(dx * baseOff + perpX * halfW, 0f, dz * baseOff + perpZ * halfW);
            Vector3 tip = new(dx * (baseOff + lean), h, dz * (baseOff + lean));

            st.SetColor(rootCol);
            st.AddVertex(bLeft);
            st.SetColor(rootCol);
            st.AddVertex(bRight);
            st.SetColor(tipCol);
            st.AddVertex(tip);
        }

        st.GenerateNormals();
        return st.Commit();
    }

    public bool VegetationShadowsEnabled => _vegetationShadowsEnabled;
    public bool TerrainShadowsEnabled => _terrainShadowsEnabled;

    public void SetVegetationShadowsEnabled(bool enabled)
    {
        if (_vegetationShadowsEnabled == enabled)
        {
            return;
        }

        _vegetationShadowsEnabled = enabled;
        GeometryInstance3D.ShadowCastingSetting setting = enabled
            ? GeometryInstance3D.ShadowCastingSetting.On
            : GeometryInstance3D.ShadowCastingSetting.Off;
        SetListShadowCasting(_coniferMultiMeshes, setting);
        SetListShadowCasting(_deciduousMultiMeshes, setting);
        SetListShadowCasting(_shorelineTreeMultiMeshes, setting);
        SetListShadowCasting(_minorStructureShadowCasters, setting);
    }

    public void SetTerrainShadowsEnabled(bool enabled)
    {
        if (_terrainShadowsEnabled == enabled)
        {
            return;
        }

        _terrainShadowsEnabled = enabled;
        GeometryInstance3D.ShadowCastingSetting coarseSetting = enabled
            ? GeometryInstance3D.ShadowCastingSetting.On
            : GeometryInstance3D.ShadowCastingSetting.Off;
        SetListShadowCasting(_coarseTerrainShadowCasters, coarseSetting);

        for (int i = 0; i < _terrainShadowProxies.Count; i++)
        {
            MeshInstance3D proxy = _terrainShadowProxies[i];
            if (!GodotObject.IsInstanceValid(proxy)) continue;
            proxy.CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
            proxy.Visible = enabled;
        }
    }

    private static int[] BuildQuadIndices(int vCols, int vRows)
    {
        int[] indices = new int[(vCols - 1) * (vRows - 1) * 6];
        int iOffset = 0;
        for (int lz = 0; lz < vRows - 1; lz++)
        {
            for (int lx = 0; lx < vCols - 1; lx++)
            {
                int a = lz * vCols + lx;
                int b = a + 1;
                int c = (lz + 1) * vCols + lx;
                int d = c + 1;

                indices[iOffset++] = a;
                indices[iOffset++] = b;
                indices[iOffset++] = c;

                indices[iOffset++] = b;
                indices[iOffset++] = d;
                indices[iOffset++] = c;
            }
        }
        return indices;
    }

    private static void SetListShadowCasting<T>(List<T> instances, GeometryInstance3D.ShadowCastingSetting setting)
        where T : GeometryInstance3D
    {
        for (int i = 0; i < instances.Count; i++)
        {
            if (GodotObject.IsInstanceValid(instances[i]))
            {
                instances[i].CastShadow = setting;
            }
        }
    }

    private bool IsInClearing(Vector2 pt)
    {
        foreach (UstyePlanData.Region reg in _plan.Regions)
        {
            if (reg.Kind != "dense_forest" && reg.Kind != "sparse_forest")
            {
                if (UstyePlanData.PointInPolygon(new NumericsVector2(pt.X, pt.Y), reg.Polygon))
                    return true;
            }
        }
        foreach (UstyePlanData.Structure st in _plan.Structures)
        {
            if (pt.X >= st.Min.X - 12f && pt.X <= st.Min.X + st.Size.X + 12f &&
                pt.Y >= st.Min.Y - 12f && pt.Y <= st.Min.Y + st.Size.Y + 12f)
            {
                return true;
            }
        }
        foreach (UstyePlanData.Road road in _plan.Roads)
        {
            if (UstyePlanData.DistanceToPolyline(new NumericsVector2(pt.X, pt.Y), road.Points) < 14f)
                return true;
        }
        foreach (UstyePlanData.Road access in _plan.AccessRoads)
        {
            if (UstyePlanData.DistanceToPolyline(new NumericsVector2(pt.X, pt.Y), access.Points) < 14f)
                return true;
        }
        for (int i = 0; i < TownStreets.Length; i++)
        {
            if (UstyePlanData.DistanceToPolyline(new NumericsVector2(pt.X, pt.Y), TownStreets[i].Points) < TownStreets[i].Width * 0.5f + 5.5f)
                return true;
        }
        return false;
    }

    private void CollectUrbanCourtyardTrees(
        NumericsVector2[] poly,
        float chunkSize,
        int chunkCols,
        int chunkRows,
        List<Transform3D>[,] deciduousBuckets,
        List<Transform3D>[,] understoryBuckets)
    {
        float minX = poly.Min(p => p.X);
        float maxX = poly.Max(p => p.X);
        float minZ = poly.Min(p => p.Y);
        float maxZ = poly.Max(p => p.Y);

        const float step = 38f;
        for (float z = minZ + 12f; z <= maxZ - 12f; z += step)
        {
            for (float x = minX + 12f; x <= maxX - 12f; x += step)
            {
                float jx = (SmoothNoise2D(x + 31f, z + 17f, 0.08f) - 0.5f) * 14f;
                float jz = (SmoothNoise2D(x - 19f, z + 53f, 0.08f) - 0.5f) * 14f;
                Vector2 pt = new(x + jx, z + jz);
                if (!UstyePlanData.PointInPolygon(new NumericsVector2(pt.X, pt.Y), poly)) continue;
                float riverBankDist = UstyePlanData.DistanceToPolyline(new NumericsVector2(pt.X, pt.Y), _plan.RiverSpline) - _plan.RiverWidth * 0.5f;
                bool inRiverPark = riverBankDist >= 22f && riverBankDist <= 46f;
                bool inTownPark = inRiverPark ||
                    (pt.X >= 2810f && pt.X <= 3030f && pt.Y >= 2095f && pt.Y <= 2280f) ||
                    (pt.X >= 2145f && pt.X <= 2295f && pt.Y >= 2255f && pt.Y <= 2335f);
                if (SmoothNoise2D(pt.X, pt.Y, 0.045f) < (inTownPark ? 0.34f : 0.48f)) continue;

                // Keep Setup 0/2/3 spawn pockets and central plazas clear for clean armor lanes
                if (pt.X >= 2250f && pt.X <= 2365f && pt.Y >= 2205f && pt.Y <= 2315f) continue;
                if (pt.X >= 2045f && pt.X <= 2125f && pt.Y >= 2060f && pt.Y <= 2265f) continue;
                if (pt.X >= 2438f && pt.X <= 2498f && pt.Y >= 2420f && pt.Y <= 2474f) continue;
                if (pt.X >= 2728f && pt.X <= 2784f && pt.Y >= 2420f && pt.Y <= 2474f) continue;

                float y = _plan.SampleTerrainElevation(pt.X, pt.Y);
                if (y <= 3.0f) continue;

                // Keep generous clearance from every panel block, highway, town street, and riverbank
                if (IsNearUrbanObstacle(pt)) continue;

                int cx = Math.Clamp((int)(pt.X / chunkSize), 0, chunkCols - 1);
                int cz = Math.Clamp((int)(pt.Y / chunkSize), 0, chunkRows - 1);
                float scale = 0.80f + 0.42f * SmoothNoise2D(pt.X + 7f, pt.Y - 13f, 0.09f);
                float rot = SmoothNoise2D(pt.X + 71f, pt.Y, 0.05f) * MathF.Tau;
                Basis basis = Basis.Identity.Rotated(Vector3.Up, rot).Scaled(Vector3.One * scale);
                deciduousBuckets[cx, cz].Add(new Transform3D(basis, new Vector3(pt.X, y, pt.Y)));

                if (SmoothNoise2D(pt.X - 41f, pt.Y + 29f, 0.11f) > 0.55f)
                {
                    Vector2 bushPt = pt + new Vector2(MathF.Cos(rot) * 3.4f, MathF.Sin(rot) * 3.4f);
                    if (!IsNearUrbanObstacle(bushPt))
                    {
                        float by = _plan.SampleTerrainElevation(bushPt.X, bushPt.Y);
                        float bScale = 0.72f + 0.38f * SmoothNoise2D(bushPt.X, bushPt.Y, 0.12f);
                        Basis bBasis = Basis.Identity.Rotated(Vector3.Up, rot + 1.2f).Scaled(Vector3.One * bScale);
                        understoryBuckets[cx, cz].Add(new Transform3D(bBasis, new Vector3(bushPt.X, by, bushPt.Y)));
                    }
                }
            }
        }
    }

    private bool IsNearUrbanObstacle(Vector2 pt)
    {
        NumericsVector2 npt = new(pt.X, pt.Y);
        foreach (UstyePlanData.Structure st in _plan.Structures)
        {
            if (pt.X >= st.Min.X - 9.5f && pt.X <= st.Min.X + st.Size.X + 9.5f &&
                pt.Y >= st.Min.Y - 9.5f && pt.Y <= st.Min.Y + st.Size.Y + 9.5f)
                return true;
        }
        foreach (UstyePlanData.Road road in _plan.Roads)
        {
            if (UstyePlanData.DistanceToPolyline(npt, road.Points) < road.Width * 0.5f + 7.5f)
                return true;
        }
        for (int i = 0; i < TownStreets.Length; i++)
        {
            if (UstyePlanData.DistanceToPolyline(npt, TownStreets[i].Points) < TownStreets[i].Width * 0.5f + 5.5f)
                return true;
        }
        if (UstyePlanData.DistanceToPolyline(npt, _plan.RiverSpline) < _plan.RiverWidth * 0.5f + 16f)
            return true;
        for (int i = 0; i < UrbanCivicPlazas.Length; i++)
        {
            (_, float minX, float minZ, float maxX, float maxZ) = UrbanCivicPlazas[i];
            if (pt.X >= minX - 2.5f && pt.X <= maxX + 2.5f && pt.Y >= minZ - 2.5f && pt.Y <= maxZ + 2.5f)
                return true;
        }
        return false;
    }

    private void CollectChunkedTrees(
        Vector2[] polygon,
        float step,
        float clusterSpread,
        bool isDense,
        float chunkSize,
        int chunkCols,
        int chunkRows,
        List<Transform3D>[,] buckets,
        List<Transform3D>[,] understoryBuckets)
    {
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;
        NumericsVector2[] numPoly = new NumericsVector2[polygon.Length];
        for (int i = 0; i < polygon.Length; i++)
        {
            Vector2 p = polygon[i];
            numPoly[i] = new(p.X, p.Y);
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minZ) minZ = p.Y;
            if (p.Y > maxZ) maxZ = p.Y;
        }

        minX = MathF.Max(0f, minX);
        maxX = MathF.Min(_plan.ExtentX, maxX);
        minZ = MathF.Max(0f, minZ);
        maxZ = MathF.Min(_plan.ExtentZ, maxZ);

        for (float z = minZ; z <= maxZ; z += step)
        {
            for (float x = minX; x <= maxX; x += step)
            {
                // Broad grove density noise creates natural interlocking clusters with occasional narrow glades
                float groveDensity = SmoothNoise2D(x * 0.7f + 31f, z * 0.7f - 53f, 0.014f);
                if (isDense && groveDensity < 0.24f) continue;

                float jX = (SmoothNoise2D(x + 13f, z - 37f, 0.05f) - 0.5f) * (step * 0.65f);
                float jZ = (SmoothNoise2D(x - 47f, z + 29f, 0.05f) - 0.5f) * (step * 0.65f);
                Vector2 centerPt = new(x + jX, z + jZ);

                if (!UstyePlanData.PointInPolygon(new NumericsVector2(centerPt.X, centerPt.Y), numPoly) || IsInClearing(centerPt))
                {
                    continue;
                }

                // Place 2-3 clustered trees with interlocking crowns so woodland reads as dense European groves
                int members = groveDensity > 0.60f ? 3 : 2;
                float baseAngle = SmoothNoise2D(centerPt.X + 71f, centerPt.Y - 19f, 0.04f) * MathF.Tau;
                for (int m = 0; m < members; m++)
                {
                    Vector2 samplePt = centerPt;
                    if (m > 0)
                    {
                        float ang = baseAngle + m * 2.15f + SmoothNoise2D(centerPt.X + m * 17f, centerPt.Y, 0.09f) * 0.8f;
                        float dist = clusterSpread * (0.62f + 0.55f * SmoothNoise2D(centerPt.X, centerPt.Y + m * 23f, 0.08f));
                        samplePt = new Vector2(centerPt.X + MathF.Cos(ang) * dist, centerPt.Y + MathF.Sin(ang) * dist);
                        if (!UstyePlanData.PointInPolygon(new NumericsVector2(samplePt.X, samplePt.Y), numPoly) || IsInClearing(samplePt))
                        {
                            continue;
                        }
                    }

                    float y = _plan.SampleTerrainElevation(samplePt.X, samplePt.Y);
                    if (y <= 2.2f) continue;

                    int cx = Math.Clamp((int)(samplePt.X / chunkSize), 0, chunkCols - 1);
                    int cz = Math.Clamp((int)(samplePt.Y / chunkSize), 0, chunkRows - 1);

                    // Natural age/height diversity: dominant central canopy + shorter side companions
                    float sizeBias = m == 0 ? 1.0f : (0.76f + 0.24f * SmoothNoise2D(samplePt.X + 19f, samplePt.Y, 0.11f));
                    float scale = (0.78f + 0.50f * SmoothNoise2D(samplePt.X, samplePt.Y, 0.08f)) * sizeBias;
                    float rot = SmoothNoise2D(samplePt.X + 100f, samplePt.Y, 0.03f) * MathF.Tau;
                    float leanX = (SmoothNoise2D(samplePt.X - 61f, samplePt.Y + 43f, 0.07f) - 0.5f) * 0.10f;
                    float leanZ = (SmoothNoise2D(samplePt.X + 83f, samplePt.Y - 19f, 0.07f) - 0.5f) * 0.10f;

                    Basis basis = Basis.Identity
                        .Rotated(Vector3.Up, rot)
                        .Rotated(Vector3.Right, leanX)
                        .Rotated(Vector3.Back, leanZ)
                        .Scaled(Vector3.One * scale);
                    buckets[cx, cz].Add(new Transform3D(basis, new Vector3(samplePt.X, y, samplePt.Y)));
                }

                // Tuck 1-2 low understory bushes around the cluster roots to ground trunks into the woodland floor
                int bushCount = groveDensity > 0.52f ? 2 : 1;
                for (int b = 0; b < bushCount; b++)
                {
                    float bAng = baseAngle + 1.05f + b * 2.85f;
                    float bDist = clusterSpread * (0.45f + 0.45f * SmoothNoise2D(centerPt.X - b * 31f, centerPt.Y, 0.09f));
                    Vector2 bPt = new(centerPt.X + MathF.Cos(bAng) * bDist, centerPt.Y + MathF.Sin(bAng) * bDist);
                    float by = _plan.SampleTerrainElevation(bPt.X, bPt.Y);
                    if (by <= 2.2f || IsInClearing(bPt)) continue;

                    int bcx = Math.Clamp((int)(bPt.X / chunkSize), 0, chunkCols - 1);
                    int bcz = Math.Clamp((int)(bPt.Y / chunkSize), 0, chunkRows - 1);
                    float bScale = 0.72f + 0.58f * SmoothNoise2D(bPt.X + 41f, bPt.Y - 27f, 0.12f);
                    float bRot = SmoothNoise2D(bPt.X, bPt.Y + 91f, 0.05f) * MathF.Tau;
                    Basis bBasis = Basis.Identity.Rotated(Vector3.Up, bRot).Scaled(Vector3.One * bScale);
                    understoryBuckets[bcx, bcz].Add(new Transform3D(bBasis, new Vector3(bPt.X, by, bPt.Y)));
                }
            }
        }
    }

    private void SetupScaleVehicles()
    {
        _vehiclesRoot = new Node3D { Name = "ScaleVehiclesRoot" };
        AddChild(_vehiclesRoot);
        _scaleVehicles.Clear();

        PlaceScaleVehicle("t62", "soviet", new Vector3(2160f, 0f, 2435f), -0.1f);
        PlaceScaleVehicle("btr70", "soviet", new Vector3(2140f, 0f, 2465f), 0.2f);
        PlaceScaleVehicle("brdm2", null, new Vector3(2500f, 0f, 2450f), 0f);
        PlaceScaleVehicle("m60a1", "us", new Vector3(2800f, 0f, 2450f), MathF.PI);
        PlaceScaleVehicle("m60a1", "us", new Vector3(3050f, 0f, 2435f), MathF.PI + 0.15f);
        PlaceScaleVehicle("btr70", "soviet", new Vector3(2530f, 0f, 3630f), 0.8f);
    }

    private void PlaceScaleVehicle(string id, string? faction, Vector3 pos, float yaw)
    {
        VehicleVisual? visual = VehicleVisualCatalog.InstantiateVisual(id, faction, _initialVehicleCameraSize);
        if (visual is null) return;

        Node3D root = visual.Root;
        float groundY = _plan.SampleTerrainElevation(pos.X, pos.Z);
        Vector3 groundPos = new(pos.X, groundY, pos.Z);
        root.Position = groundPos;
        root.Rotation = new Vector3(0f, yaw, 0f);
        _vehiclesRoot?.AddChild(root);

        _scaleVehicles.Add(new ScaleVehicle(id, faction, visual, groundPos));
    }

    public void UpdateVehicleLods(float cameraSize)
    {
        foreach (ScaleVehicle sv in _scaleVehicles)
        {
            sv.UpdateLod(cameraSize);
        }
    }

    public void UpdateBuildingLods(float cameraSize)
    {
        if (_panelkaSectionCount == 0)
            return;

        int targetLod = cameraSize <= 220f ? 0 : cameraSize <= 480f ? 1 : 2;
        if (targetLod == _panelkaLodLevel)
            return;

        _panelkaLodLevel = targetLod;
        for (int i = 0; i < 3; i++)
        {
            if (_panelkaLodRoots[i] is { } root)
            {
                root.Visible = i == targetLod;
            }
        }
    }

    public bool HasUpwardFrontFaces()
    {
        if (_terrainRoot is null)
        {
            SetupTerrain();
        }
        if (_terrainRoot is null || _terrainRoot.GetChildCount() == 0) return false;
        if (_terrainRoot.GetChild(0) is not MeshInstance3D firstChunk) return false;
        ArrayMesh? mesh = firstChunk.Mesh as ArrayMesh;
        if (mesh is null || mesh.GetSurfaceCount() == 0) return false;
        using Godot.Collections.Array arrays = mesh.SurfaceGetArrays(0);
        Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        if (verts.Length < 3 || indices.Length < 3) return false;

        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector3 a = verts[indices[i]], b = verts[indices[i + 1]], c = verts[indices[i + 2]];
            if ((b - a).Cross(c - a).Y >= 0) return false;
        }
        return indices.Length > 0;
    }

    public bool HasUpwardRoadFrontFaces()
    {
        if (_roadsRoot is null) return false;
        int checkedTriangles = 0;
        foreach (Node child in _roadsRoot.GetChildren())
        {
            if (child is MeshInstance3D mi && mi.Mesh is ArrayMesh mesh && mesh.GetSurfaceCount() > 0)
            {
                using Godot.Collections.Array arrays = mesh.SurfaceGetArrays(0);
                Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = verts[indices[i]];
                    Vector3 b = verts[indices[i + 1]];
                    Vector3 c = verts[indices[i + 2]];
                    Vector3 clockwiseNormal = (c - a).Cross(b - a).Normalized();
                    if (clockwiseNormal.Dot(Vector3.Up) <= 0.8f) return false;
                    checkedTriangles++;
                }
            }
        }
        return checkedTriangles > 0;
    }
}
