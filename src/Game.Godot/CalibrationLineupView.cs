using System.Diagnostics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Sandbox;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace DeadGround.Client;

/// <summary>
/// Standing visual calibration lineup per docs/art-direction.md section 10.
/// Places representative infantry, Cold War vehicles, helicopter, all 3 vehicle wreck
/// archetypes, Soviet panelka and civic architecture, asphalt road, and European woodland
/// side by side under identical baseline daylight (cool_clear_day, Perspective FOV 43 deg)
/// with live weather cycling (storm_rain, amber_sunset, night_ops) and automated capture.
/// </summary>
public sealed partial class CalibrationLineupView : Node3D
{
    public sealed record CameraPreset(
        string Id,
        string Name,
        Vector3 Position,
        Vector3 Target,
        float FovDeg = 43f);

    private static readonly string[] WeatherCycle =
    [
        "cool_clear_day",
        "storm_rain",
        "amber_sunset",
        "overcast",
        "night_ops"
    ];

    private static readonly CameraPreset[] Presets =
    [
        new("lineup_overview", "Calibration Lineup Overview", new Vector3(7f, 24f, 54f), new Vector3(7f, 2.4f, 2f)),
        new("mbts_pbr_closeup", "T-62, M60A1 and Infantry Scale", new Vector3(-13.5f, 4.4f, 15.8f), new Vector3(-11.5f, 1.3f, 3.2f)),
        new("support_fleet", "BTR-70, BRDM-2, BM-21 and Strela-10", new Vector3(13.5f, 6.8f, 23.5f), new Vector3(13.5f, 1.8f, 3.5f)),
        new("wreck_archetypes", "Wreck Archetypes (Immobilized / Fire / Cook-Off / Cold)", new Vector3(1.8f, 8.2f, 38.5f), new Vector3(1.8f, 2.0f, 15.5f)),
        new("rts_gameplay_150m", "Primary RTS Gameplay Distance (150 m, 55 deg)", new Vector3(6f, 123f, 92f), new Vector3(6f, 0f, 4f)),
        new("low_horizon_20deg", "Low Horizon Silhouette Check (20 deg)", new Vector3(-26f, 6.8f, 26f), new Vector3(6f, 3.2f, -4f)),
        new("combat_vfx_calibers", "Combat VFX: Rifle / MG Ricochet / RPG HEAT / Tank Cannon", new Vector3(2.5f, 24.5f, 108f), new Vector3(2.5f, 2.0f, 60f)),
        new("combat_vfx_kills_smoke", "Combat VFX: Destruction Archetypes & Honest LOS Smoke", new Vector3(13.5f, 27.5f, 104f), new Vector3(13.5f, 3.0f, 50f))
    ];

    private const string GroundShaderCode = """
shader_type spatial;
render_mode cull_back, diffuse_burley;

global uniform float weather_wetness;

uniform sampler2D meadow_albedo : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D meadow_normal : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D dry_albedo : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D slope_albedo : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D macro_tex : filter_linear_mipmap, repeat_enable;

varying vec3 world_pos;

void vertex() {
    world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec2 xz = world_pos.xz;
    // Non-harmonic rotated dual macro lookups eliminate diagonal tiling bands at 150 m RTS altitude.
    vec2 rot_xz = vec2(xz.x * 0.80 - xz.y * 0.60, xz.x * 0.60 + xz.y * 0.80);
    vec4 macro_far = texture(macro_tex, xz * 0.0042 + vec2(0.11, 0.27));
    vec4 macro_mid = texture(macro_tex, rot_xz * 0.019 + vec2(0.37, 0.19));

    float dry_mix = smoothstep(0.34, 0.74, macro_far.r * 0.62 + macro_mid.g * 0.38);
    vec3 meadow = mix(
        texture(meadow_albedo, xz * 0.072).rgb,
        texture(meadow_albedo, rot_xz * 0.023 + vec2(0.41, 0.17)).rgb,
        0.38);
    vec3 dry = mix(
        texture(dry_albedo, rot_xz * 0.058).rgb,
        texture(dry_albedo, xz * 0.019 + vec2(0.23, 0.51)).rgb,
        0.35);
    vec3 col = mix(meadow, dry, dry_mix * 0.52) * mix(0.90, 1.08, macro_mid.a);

    // Subtle worn soil shoulder and compacted earth around the vehicle staging pad and building yard.
    float road_verge = 1.0 - smoothstep(4.8, 9.5, abs(xz.y - (-4.5)) + (macro_mid.r - 0.5) * 2.2);
    float yard_pad = (1.0 - smoothstep(14.0, 26.0, abs(xz.y - (-20.0)))) * (1.0 - smoothstep(26.0, 42.0, abs(xz.x - 4.0)));
    float soil_blend = clamp(road_verge * 0.42 + yard_pad * 0.26 * macro_mid.g, 0.0, 0.55);
    vec3 soil = texture(slope_albedo, xz * 0.068).rgb * mix(0.86, 1.08, macro_far.g);
    col = mix(col, soil, soil_blend);

    float px_size = max(length(dFdx(xz)), length(dFdy(xz)));
    float norm_fade = smoothstep(0.65, 0.14, px_size);
    if (norm_fade > 0.01) {
        vec2 n_xy = texture(meadow_normal, xz * 0.072).xy * 2.0 - 1.0;
        vec3 perturbed = normalize(vec3(n_xy.x * 0.34 * norm_fade, 1.0, n_xy.y * 0.34 * norm_fade));
        NORMAL = normalize(mat3(VIEW_MATRIX) * perturbed);
    }

    float wet = clamp(weather_wetness, 0.0, 1.0);
    col *= mix(1.0, 0.74, wet);
    ALBEDO = col;
    ROUGHNESS = mix(0.94, 0.42, wet * mix(0.55, 1.0, macro_mid.b));
    SPECULAR = mix(0.06, 0.36, wet);
}
""";

    private readonly string[]? _customArgs;
    private readonly List<UnitView> _unitViews = [];
    private readonly List<WreckView> _wreckViews = [];
    private readonly List<ShaderMaterial> _wetSyncedMaterials = [];

    private EnvironmentView _environmentView = null!;
    private Camera3D _camera = null!;
    private Node3D _worldRoot = null!;
    private HeightMap? _rangeHeightMap;
    private UnitViewSet? _rangeUnitViews;
    private CombatEffects? _combatEffects;
    private SmokeView? _smokeView;
    private ClientReplica? _smokeReplica;
    private uint _vfxEventId = 50_000u;
    private float _vfxSalvoTimer;
    private bool _vfxRangeActive;
    private string? _combatVfxCaptureDir;
    private bool _isCapturingCombatVfx;
    private int _combatVfxStep;
    private double _combatVfxStepTimer;
    private bool _combatVfxStepTriggered;
    private DisplaySettings _displaySettings = DisplaySettings.CreateDefault();
    private BenchmarkRenderOverrides? _previousBenchmarkOverrides;
    private Viewport? _subscribedViewport;
    private Window? _subscribedWindow;
    private Label? _headerLabel;
    private Label? _statusLabel;
    private Label? _fpsLabel;
    private double _fpsTimer;
    private int _lastReportedFps = -1;

    private int _presetIndex;
    private int _weatherIndex;
    private bool _wreckEffectsEnabled = true;
    private float _showcaseClock;

    private string? _captureOutputDir;
    private string? _singleScreenshotPath;
    private double _screenshotDelay = 1.15;
    private bool _isCapturing;
    private int _captureIndex;
    private double _captureTimer;
    private bool _runBenchmark;
    private int _benchmarkWarmupFrames = 20;
    private int _benchmarkTargetFrames = 120;
    private long _lastFrameTimestamp;
    private readonly List<double> _benchFrameTimes = [];
    private readonly List<double> _benchCpuTimes = [];

    public EnvironmentView EnvironmentView => _environmentView;
    public Camera3D Camera => _camera;
    public int PresetCount => Presets.Length;
    public int ActivePresetIndex => _presetIndex;
    public string ActiveWeatherId => WeatherCycle[_weatherIndex];
    internal IReadOnlyList<UnitView> UnitViews => _unitViews;
    internal IReadOnlyList<WreckView> WreckViews => _wreckViews;

    public CalibrationLineupView() : this(null) { }

    public CalibrationLineupView(string[]? customArgs)
    {
        Name = "CalibrationLineupView";
        _customArgs = customArgs;
    }

    private string[] EffectiveArgs => _customArgs ?? [.. OS.GetCmdlineArgs(), .. OS.GetCmdlineUserArgs()];

    public override void _Ready()
    {
        ParseArgs();
        string[] effectiveArgs = EffectiveArgs;
        _displaySettings = DisplaySettings.ParseCommandLine(effectiveArgs, SettingsPanel.LoadConfig());
        BenchmarkRenderOverrides cliOverrides = DisplaySettings.ParseBenchmarkOverrides(effectiveArgs);
        _previousBenchmarkOverrides = SettingsPanel.ActiveBenchmarkOverrides;
        SettingsPanel.ActiveBenchmarkOverrides = cliOverrides;

        _environmentView = new EnvironmentView();
        AddChild(_environmentView);
        _environmentView.ApplyBenchmarkOverrides(cliOverrides);

        _camera = new Camera3D
        {
            Name = "CalibrationCamera",
            Projection = Camera3D.ProjectionType.Perspective,
            Fov = 43f,
            Near = 0.25f,
            Far = 2400f,
            Current = true
        };
        AddChild(_camera);

        _worldRoot = new Node3D { Name = "LineupWorld" };
        AddChild(_worldRoot);

        BuildGroundAndRoad();
        BuildArchitectureBackdrop();
        BuildWoodlandBackdrop();
        BuildInfantryAndVehicles();
        BuildWreckArchetypes();
        BuildCombatVfxRange();
        BuildHud();

        ApplyWeather(_weatherIndex);
        ApplyWindowRenderPolicy();
        SubscribeWindowMetrics();
        SelectPreset(_presetIndex);
        UpdateWreckShowcaseEffects();

        if (_runBenchmark)
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            Godot.Engine.MaxFps = 0;
            _lastFrameTimestamp = Stopwatch.GetTimestamp();
        }
        else if (!string.IsNullOrEmpty(_combatVfxCaptureDir))
        {
            _isCapturingCombatVfx = true;
            _combatVfxStep = 0;
            _combatVfxStepTriggered = false;
            _combatVfxStepTimer = 0.0;
            SetupCombatVfxCaptureStep(0);
        }
        else if (!string.IsNullOrEmpty(_captureOutputDir))
        {
            _isCapturing = true;
            _captureIndex = 0;
            _captureTimer = 1.15;
            SelectPreset(0);
        }
    }

    private void ParseArgs()
    {
        string[] args = EffectiveArgs;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--env-profile" && i + 1 < args.Length)
            {
                string requested = args[i + 1].Trim().ToLowerInvariant();
                int idx = Array.IndexOf(WeatherCycle, requested);
                if (idx >= 0) _weatherIndex = idx;
            }
            else if (args[i] == "--preset" && i + 1 < args.Length && int.TryParse(args[i + 1], out int preset))
            {
                _presetIndex = Mathf.Wrap(preset, 0, Presets.Length);
            }
            else if (args[i] == "--calibration-capture" && i + 1 < args.Length)
            {
                _captureOutputDir = args[i + 1];
            }
            else if (args[i] == "--combat-vfx-capture" && i + 1 < args.Length)
            {
                _combatVfxCaptureDir = args[i + 1];
            }
            else if (args[i] == "--screenshot" && i + 1 < args.Length)
            {
                _singleScreenshotPath = args[i + 1];
            }
            else if (args[i] == "--benchmark")
            {
                _runBenchmark = true;
            }
        }
    }

    private void BuildGroundAndRoad()
    {
        Shader groundShader = new() { Code = GroundShaderCode };
        ShaderMaterial groundMat = new() { Shader = groundShader };
        Texture2D? meadowAlb = GD.Load<Texture2D>("res://Assets/Terrain/meadow_grass_albedo.png");
        Texture2D? meadowNrm = GD.Load<Texture2D>("res://Assets/Terrain/meadow_grass_normal.png");
        Texture2D? dryAlb = GD.Load<Texture2D>("res://Assets/Terrain/dry_field_albedo.png");
        Texture2D? slopeAlb = GD.Load<Texture2D>("res://Assets/Terrain/slope_soil_albedo.png");
        Texture2D? macro = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");
        if (meadowAlb is not null) groundMat.SetShaderParameter("meadow_albedo", meadowAlb);
        if (meadowNrm is not null) groundMat.SetShaderParameter("meadow_normal", meadowNrm);
        if (dryAlb is not null) groundMat.SetShaderParameter("dry_albedo", dryAlb);
        if (slopeAlb is not null) groundMat.SetShaderParameter("slope_albedo", slopeAlb);
        if (macro is not null) groundMat.SetShaderParameter("macro_tex", macro);

        MeshInstance3D ground = new()
        {
            Name = "CalibrationGround",
            Mesh = new PlaneMesh { Size = new Vector2(260f, 260f) },
            MaterialOverride = groundMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _worldRoot.AddChild(ground);

        // Asphalt highway strip using the production UstyeRoad.gdshader.
        Shader? roadShader = GD.Load<Shader>("res://UstyeRoad.gdshader");
        ShaderMaterial roadMat = new() { Shader = roadShader, RenderPriority = -1 };
        Texture2D? asphAlb = GD.Load<Texture2D>("res://Assets/Terrain/asphalt_albedo.png");
        Texture2D? asphNrm = GD.Load<Texture2D>("res://Assets/Terrain/asphalt_normal.png");
        Texture2D? gravAlb = GD.Load<Texture2D>("res://Assets/Terrain/gravel_albedo.png");
        Texture2D? gravNrm = GD.Load<Texture2D>("res://Assets/Terrain/gravel_normal.png");
        if (asphAlb is not null) roadMat.SetShaderParameter("asphalt_albedo", asphAlb);
        if (asphNrm is not null) roadMat.SetShaderParameter("asphalt_normal", asphNrm);
        if (gravAlb is not null) roadMat.SetShaderParameter("gravel_albedo", gravAlb);
        if (gravNrm is not null) roadMat.SetShaderParameter("gravel_normal", gravNrm);
        if (macro is not null) roadMat.SetShaderParameter("macro_tex", macro);
        roadMat.SetShaderParameter("road_type", 0);
        roadMat.SetShaderParameter("fog_enabled", false);
        _wetSyncedMaterials.Add(roadMat);

        MeshInstance3D road = new()
        {
            Name = "CalibrationRoad",
            Mesh = BuildRoadStripMesh(length: 180f, width: 11.5f, zCenter: -4.5f),
            MaterialOverride = roadMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _worldRoot.AddChild(road);
    }

    private static ArrayMesh BuildRoadStripMesh(float length, float width, float zCenter)
    {
        float halfL = length * 0.5f;
        float halfW = width * 0.5f;
        const float y = 0.03f;

        Vector3[] verts =
        [
            new(-halfL, y, zCenter - halfW),
            new(halfL, y, zCenter - halfW),
            new(halfL, y, zCenter + halfW),
            new(-halfL, y, zCenter + halfW)
        ];
        Vector3[] norms = [Vector3.Up, Vector3.Up, Vector3.Up, Vector3.Up];
        Vector2[] uvs =
        [
            new(0f, 0f),
            new(0f, length),
            new(1f, length),
            new(1f, 0f)
        ];
        // UV2 stores unit cross-axis (+UV.x in XZ = +Z).
        Vector2[] uv2s = [new(0f, 1f), new(0f, 1f), new(0f, 1f), new(0f, 1f)];
        int[] indices = [0, 1, 2, 0, 2, 3];

        using Godot.Collections.Array arrays = new();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = norms;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = uv2s;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        ArrayMesh mesh = new();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void BuildArchitectureBackdrop()
    {
        Node3D buildingsRoot = new() { Name = "CalibrationBuildings" };
        _worldRoot.AddChild(buildingsRoot);

        ShaderMaterial panelkaMat = BuildingDestructionView.CreatePanelkaPbrMaterial();
        _wetSyncedMaterials.Add(panelkaMat);

        if (BuildingDestructionView.TryLoadPanelkaStoryVariants(out Dictionary<int, BuildingDestructionView.PanelkaStoryMeshSet> variants))
        {
            if (variants.TryGetValue(5, out BuildingDestructionView.PanelkaStoryMeshSet fiveStory))
            {
                for (int s = 0; s < 2; s++)
                {
                    MeshInstance3D section = new()
                    {
                        Name = $"Panelka5F_{s}",
                        Mesh = fiveStory.Lod0,
                        MaterialOverride = panelkaMat,
                        Position = new Vector3(-20f + s * 14.4f, 0f, -21.5f)
                    };
                    buildingsRoot.AddChild(section);
                }
            }

            if (variants.TryGetValue(2, out BuildingDestructionView.PanelkaStoryMeshSet civic))
            {
                MeshInstance3D hall = new()
                {
                    Name = "CivicHall2F",
                    Mesh = civic.Lod0,
                    MaterialOverride = panelkaMat,
                    Position = new Vector3(13.5f, 0f, -21.5f),
                    Scale = new Vector3(1.25f, 1f, 1.05f)
                };
                buildingsRoot.AddChild(hall);
            }
        }

        Mesh garageMesh = BuildingDestructionView.BuildGarageBayMesh();
        for (int g = 0; g < 3; g++)
        {
            MeshInstance3D bay = new()
            {
                Name = $"GarageBay_{g}",
                Mesh = garageMesh,
                MaterialOverride = panelkaMat,
                Position = new Vector3(31f + g * 4.05f, 0f, -19.0f)
            };
            buildingsRoot.AddChild(bay);
        }
    }

    private void BuildWoodlandBackdrop()
    {
        Node3D treesRoot = new() { Name = "CalibrationTrees" };
        _worldRoot.AddChild(treesRoot);

        Shader? treeShader = GD.Load<Shader>("res://UstyeTree.gdshader");
        Texture2D? macro = GD.Load<Texture2D>("res://Assets/Terrain/macro_noise.png");

        ShaderMaterial coniferMat = CreateTreeMat(
            treeShader,
            "res://Assets/Foliage/conifer_branch_albedo.png",
            macro,
            new Color("365e32"),
            new Color("486f39"),
            new Color("576032"),
            new Color("3c2d21"),
            birchBarkMix: 0f);
        ShaderMaterial deciduousMat = CreateTreeMat(
            treeShader,
            "res://Assets/Foliage/deciduous_branch_albedo.png",
            macro,
            new Color("40582c"),
            new Color("606631"),
            new Color("866d2e"),
            new Color("4a4238"),
            birchBarkMix: 0.48f);

        _wetSyncedMaterials.Add(coniferMat);
        _wetSyncedMaterials.Add(deciduousMat);

        Mesh coniferMesh = TreeMeshBuilder.BuildConiferMesh();
        Mesh deciduousMesh = TreeMeshBuilder.BuildDeciduousMesh();

        (Vector3 Pos, float Scale, float Yaw, bool Conifer)[] placements =
        [
            (new(-37f, 0f, -16f), 1.05f, 0.3f, true),
            (new(-41f, 0f, -24f), 1.18f, 1.2f, false),
            (new(-33f, 0f, -26f), 0.96f, 2.4f, true),
            (new(0.5f, 0f, -25f), 1.02f, 0.8f, false),
            (new(46f, 0f, -16f), 1.10f, 1.9f, false),
            (new(50f, 0f, -24f), 1.22f, 3.0f, true),
            (new(43f, 0f, -27f), 0.92f, 4.1f, true)
        ];

        List<Transform3D> coniferTransforms = [];
        List<Transform3D> deciduousTransforms = [];

        for (int i = 0; i < placements.Length; i++)
        {
            (Vector3 pos, float scale, float yaw, bool conifer) = placements[i];
            Transform3D xform = new(Basis.Identity.Rotated(Vector3.Up, yaw).Scaled(Vector3.One * scale), pos);
            if (conifer) coniferTransforms.Add(xform);
            else deciduousTransforms.Add(xform);
        }

        AddTreeBatch(treesRoot, "CalibrationConifers", coniferMesh, coniferMat, coniferTransforms);
        AddTreeBatch(treesRoot, "CalibrationDeciduous", deciduousMesh, deciduousMat, deciduousTransforms);
    }

    private static void AddTreeBatch(
        Node3D parent,
        string name,
        Mesh mesh,
        ShaderMaterial material,
        List<Transform3D> transforms)
    {
        if (transforms.Count == 0) return;
        MultiMesh mm = new()
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            Mesh = mesh,
            InstanceCount = transforms.Count
        };
        for (int i = 0; i < transforms.Count; i++)
        {
            mm.SetInstanceTransform(i, transforms[i]);
            float hue = (i * 0.37f + 0.21f) % 1.0f;
            mm.SetInstanceCustomData(i, new Color(hue, 0f, 0f, 1f));
        }
        parent.AddChild(new MultiMeshInstance3D
        {
            Name = name,
            Multimesh = mm,
            MaterialOverride = material
        });
    }

    private static ShaderMaterial CreateTreeMat(
        Shader? shader,
        string foliagePath,
        Texture2D? macro,
        Color primary,
        Color alt,
        Color autumn,
        Color bark,
        float birchBarkMix)
    {
        ShaderMaterial mat = new() { Shader = shader };
        Texture2D? foliage = GD.Load<Texture2D>(foliagePath);
        if (foliage is not null) mat.SetShaderParameter("foliage_albedo", foliage);
        if (macro is not null) mat.SetShaderParameter("macro_tex", macro);
        mat.SetShaderParameter("foliage_tint", primary);
        mat.SetShaderParameter("foliage_alt_tint", alt);
        mat.SetShaderParameter("foliage_autumn_tint", autumn);
        mat.SetShaderParameter("bark_tint", bark);
        mat.SetShaderParameter("birch_bark_mix", birchBarkMix);
        mat.SetShaderParameter("wetness", 0f);
        mat.SetShaderParameter("fog_enabled", false);
        return mat;
    }

    private void BuildInfantryAndVehicles()
    {
        Node3D unitsRoot = new() { Name = "CalibrationUnits" };
        _worldRoot.AddChild(unitsRoot);

        // Infantry scale reference at true 1:1 metric scale beside the T-62.
        (string UnitId, string Faction, string Class, Vector3 Pos, float YawDeg, string Anim)[] infantry =
        [
            ("soviet_rifleman", "soviet", "infantry", new(-22.2f, 0f, 4.2f), 18f, "AimStanding"),
            ("soviet_rpg", "soviet", "infantry", new(-20.4f, 0f, 4.4f), 12f, "AimStanding"),
            ("us_rifleman", "us", "infantry", new(-18.6f, 0f, 4.2f), -10f, "AimStanding")
        ];

        for (int i = 0; i < infantry.Length; i++)
        {
            (string id, string faction, string cls, Vector3 pos, float yawDeg, string anim) = infantry[i];
            UnitView view = new(id, faction, cls, initialCameraSize: 20f);
            view.Root.Name = $"Lineup_{id}";
            view.Root.Position = pos;
            view.SetHullHeading(Mathf.DegToRad(yawDeg));
            view.PlayAnimation(anim);
            HideShowcaseOverlays(view);
            unitsRoot.AddChild(view.Root);
            _unitViews.Add(view);
        }

        // Cold War vehicle lineup at true 1:1 metric scale angled 3/4 toward the camera & sun.
        (string UnitId, string Faction, string Class, Vector3 Pos, float YawDeg, float TurretYawDeg)[] vehicles =
        [
            ("t62", "soviet", "tank", new(-13.5f, 0f, 3.2f), 152f, 18f),
            ("m60a1", "us", "tank", new(-5.5f, 0f, 3.2f), 152f, -14f),
            ("btr70", "soviet", "apc", new(2.5f, 0f, 3.4f), 152f, 12f),
            ("brdm2", "soviet", "recon", new(9.5f, 0f, 3.6f), 152f, -10f),
            ("bm21", "soviet", "artillery", new(16.8f, 0f, 3.2f), 152f, 22f),
            ("strela10", "soviet", "anti_air", new(24.5f, 0f, 3.4f), 152f, -18f),
            ("m48_chaparral", "us", "anti_air", new(31.2f, 0f, 3.4f), 152f, 16f),
            ("ch47d", "us", "helicopter", new(44.5f, 0f, 2.5f), 146f, 0f),
            ("mi8mt", "soviet", "helicopter", new(65.0f, 0f, 2.5f), 146f, 0f)
        ];

        for (int i = 0; i < vehicles.Length; i++)
        {
            (string id, string faction, string cls, Vector3 pos, float yawDeg, float turretYawDeg) = vehicles[i];
            UnitView view = new(id, faction, cls, initialCameraSize: 20f);
            view.Root.Name = $"Lineup_{id}";
            view.Root.Position = pos;
            view.SetHullHeading(Mathf.DegToRad(yawDeg));
            if (MathF.Abs(turretYawDeg) > 0.1f)
            {
                Node3D? turret = view.Model.FindChild("TurretYaw", recursive: true, owned: false) as Node3D;
                if (turret is not null)
                {
                    turret.Rotation = new Vector3(0f, Mathf.DegToRad(turretYawDeg), 0f);
                }
            }
            HideShowcaseOverlays(view);
            unitsRoot.AddChild(view.Root);
            _unitViews.Add(view);
        }
    }

    private static void HideShowcaseOverlays(UnitView view)
    {
        for (int i = 0; i < view.Root.GetChildCount(); i++)
        {
            Node child = view.Root.GetChild(i);
            if (!ReferenceEquals(child, view.Model) && child is Node3D n3)
            {
                n3.Visible = false;
            }
        }
    }

    private void BuildWreckArchetypes()
    {
        Node3D wrecksRoot = new() { Name = "CalibrationWrecks" };
        _worldRoot.AddChild(wrecksRoot);

        ShaderMaterial wreckMat = WreckView.CreateWreckPbrMaterial();
        (string UnitId, string Faction, uint Id, WreckDamageArchetype Archetype, Vector3 Pos, float YawDeg, float TurretDeg, bool ActiveFx)[] specs =
        [
            ("t62", "soviet", 101u, WreckDamageArchetype.Immobilized, new(-11.5f, 0f, 15.5f), 156f, 174f, true),
            ("t62", "soviet", 202u, WreckDamageArchetype.InternalFire, new(-2.5f, 0f, 15.5f), 148f, 132f, true),
            ("m60a1", "us", 303u, WreckDamageArchetype.CatastrophicCookOff, new(6.5f, 0f, 15.5f), 154f, 188f, true),
            ("btr70", "soviet", 404u, WreckDamageArchetype.InternalFire, new(15.0f, 0f, 15.5f), 145f, 165f, false)
        ];

        for (int i = 0; i < specs.Length; i++)
        {
            (string unitId, string faction, uint id, WreckDamageArchetype archetype, Vector3 pos, float yawDeg, float turretDeg, bool activeFx) = specs[i];
            WreckView wreck = new(unitId, faction, initialCameraSize: 20f, sharedMaterial: wreckMat, wreckId: new WreckId(id), archetypeOverride: archetype);
            wreck.Root.Name = $"LineupWreck_{archetype}_{i}";
            WreckObservation obs = new(
                new WreckId(id),
                Definition: 0,
                Position: new System.Numerics.Vector2(pos.X, pos.Z),
                SupportSurface: 0,
                HullHeading: Mathf.DegToRad(yawDeg),
                TurretYaw: Mathf.DegToRad(turretDeg));
            wreck.Update(obs, groundY: 0f);
            wreck.DestructionTick = activeFx ? 1 : 0;
            wrecksRoot.AddChild(wreck.Root);
            _wreckViews.Add(wreck);
        }
    }

    private void BuildCombatVfxRange()
    {
        _rangeHeightMap = new HeightMap(65, 65, 4f, 0.01f, new ushort[65 * 65]);
        _rangeUnitViews = new UnitViewSet(_worldRoot, _rangeHeightMap);
        _combatEffects = new CombatEffects(_rangeHeightMap);
        _worldRoot.AddChild(_combatEffects);
        _smokeView = new SmokeView(_rangeHeightMap);
        _worldRoot.AddChild(_smokeView);
        _smokeReplica = new ClientReplica();

        // Place authentic 1:1 Cold War infantry and vehicles on a 30 m Combat VFX Range (Z = 48..78)
        // so RPG-7V sustainer ignition (>11.5 m), rifle/MG tracer bursts, ricochets, muzzle blast dust,
        // and all 4 hit-vs-kill tiers read cleanly side by side.
        (string Key, string Faction, string Class, Vector3 Pos, float YawDeg, string? Anim)[] rangeProps =
        [
            // Lane 1 (X = -15 / -12.5): Soviet AK-74 & US M16A1 firing at opposing rifleman
            ("soviet_rifleman", "soviet", "infantry", new(-15.5f, 0f, 77.5f), 180f, "AimStanding"),
            ("us_rifleman", "us", "infantry", new(-12.5f, 0f, 77.5f), 180f, "AimStanding"),
            ("us_rifleman", "us", "infantry", new(-15.5f, 0f, 48.0f), 0f, "AimStanding"),

            // Lane 2 (X = -5): BTR-70 14.5 mm KPVT firing at M60A1 (glancing ricochet)
            ("btr70", "soviet", "apc", new(-5.0f, 0f, 78.0f), 0f, null),
            ("m60a1", "us", "tank", new(-5.0f, 0f, 48.0f), 155f, null),

            // Lane 3 (X = +5): Soviet RPG-7V firing across 30 m at M60A1 (backblast + sustainer contrail + HEAT RDX soot)
            ("soviet_rpg", "soviet", "infantry", new(5.0f, 0f, 77.5f), 180f, "AimStanding"),
            ("m60a1", "us", "tank", new(5.0f, 0f, 48.0f), 162f, null),

            // Lane 4 (X = +15): T-62 115 mm cannon firing at M60A1 + adjacent ground miss earth plume
            ("t62", "soviet", "tank", new(15.0f, 0f, 78.0f), 0f, null),
            ("m60a1", "us", "tank", new(15.0f, 0f, 48.0f), 170f, null),

            // Extra M60A1 target hull at X = -15 (Z = 48) for Preset 8 non-lethal vs 3 destruction archetypes directly on tank hulls
            ("m60a1", "us", "tank", new(-15.0f, 0f, 52.5f), 160f, null),
        ];

        for (int i = 0; i < rangeProps.Length; i++)
        {
            var entry = rangeProps[i];
            UnitView uv = new(entry.Key, entry.Faction, entry.Class, initialCameraSize: 20f);
            _worldRoot.AddChild(uv.Root);
            uv.UpdatePosition(entry.Pos);
            uv.SetHullHeading(Mathf.DegToRad(entry.YawDeg));
            if (entry.Anim is not null)
            {
                uv.PlayAnimation(entry.Anim);
            }
            HideShowcaseOverlays(uv);
        }
    }

    private static WreckId FindArchetypeWreckId(WreckDamageArchetype wanted)
    {
        for (uint id = 1u; id < 200u; id++)
        {
            WreckId wid = new(id);
            if (WreckView.ResolveArchetype(wid) == wanted)
            {
                return wid;
            }
        }
        return new WreckId(1u);
    }

    private void TriggerCaliberSalvo()
    {
        if (_combatEffects is null || _rangeUnitViews is null) return;
        ushort akId = WeaponPresentation.MakeId(WeaponPresentationKind.RifleAk, 0);
        ushort m16Id = WeaponPresentation.MakeId(WeaponPresentationKind.Rifle, 0);
        ushort mgId = WeaponPresentation.MakeId(WeaponPresentationKind.MachineGun, 0);
        ushort rpgId = WeaponPresentation.MakeId(WeaponPresentationKind.AntiTankRocket, 0);
        ushort cannonId = WeaponPresentation.MakeId(WeaponPresentationKind.Cannon, 0);

        CombatEventObservation[] events =
        [
            // Lane 1 (X = -15.5 / -12.5): Small arms AK-74 (Soviet green-gold) & M16A1 (NATO red-amber) mid-flight bursts + tiny dry hits
            new(++_vfxEventId, 100, CombatEventKind.ShotFired, akId,
                new NumericsVector3(-15.5f, 1.18f, 76.6f), new NumericsVector3(-15.5f, 1.12f, 48.2f), default, HitResult.Penetrated),
            new(++_vfxEventId, 100, CombatEventKind.ShotFired, m16Id,
                new NumericsVector3(-12.5f, 1.18f, 76.6f), new NumericsVector3(-12.5f, 0.12f, 48.2f), default, HitResult.Miss),
            new(++_vfxEventId, 100, CombatEventKind.TookFire, akId,
                new NumericsVector3(-15.5f, 1.18f, 76.6f), new NumericsVector3(-15.5f, 1.15f, 48.4f), default, HitResult.Penetrated),

            // Lane 2 (X = -5.0): Heavy MG 14.5 mm tracer burst + glancing armor ricochet sparks off M60A1 glacis
            new(++_vfxEventId, 100, CombatEventKind.ShotFired, mgId,
                new NumericsVector3(-5.0f, 2.05f, 74.8f), new NumericsVector3(-5.0f, 1.75f, 50.2f), default, HitResult.Deflected),
            new(++_vfxEventId, 100, CombatEventKind.TookFire, mgId,
                new NumericsVector3(-5.0f, 2.05f, 74.8f), new NumericsVector3(-5.0f, 1.75f, 50.2f), default, HitResult.Deflected),

            // Lane 3 (X = +5.0): RPG-7V launch (30 m span: compact rear backblast + mid-air sustainer burn & contrail) + dark RDX HEAT hit
            new(++_vfxEventId, 100, CombatEventKind.ShotFired, rpgId,
                new NumericsVector3(5.0f, 1.28f, 76.6f), new NumericsVector3(5.0f, 1.75f, 50.2f), default, HitResult.Penetrated),
            new(++_vfxEventId, 98, CombatEventKind.ShotFired, rpgId,
                new NumericsVector3(5.0f, 1.28f, 76.6f), new NumericsVector3(5.0f, 1.75f, 50.2f), default, HitResult.Penetrated),
            new(++_vfxEventId, 98, CombatEventKind.TookFire, rpgId,
                new NumericsVector3(5.0f, 1.28f, 76.6f), new NumericsVector3(5.0f, 2.05f, 50.2f), default, HitResult.Penetrated),

            // Lane 4 (X = +15.0): 115 mm tank cannon muzzle blast dust + barrel smoke + tracer + non-lethal hit + tall cohesive earth plume miss
            new(++_vfxEventId, 100, CombatEventKind.ShotFired, cannonId,
                new NumericsVector3(15.0f, 2.05f, 74.0f), new NumericsVector3(15.0f, 1.85f, 50.2f), default, HitResult.Penetrated),
            new(++_vfxEventId, 98, CombatEventKind.TookFire, cannonId,
                new NumericsVector3(21.0f, 2.05f, 74.0f), new NumericsVector3(21.5f, 0.05f, 50.0f), default, HitResult.Miss),
        ];

        _combatEffects.ProcessEvents(events, _rangeUnitViews, currentTick: 100);
    }

    private void TriggerKillsAndSmokeSalvo()
    {
        if (_combatEffects is null || _rangeUnitViews is null || _smokeView is null || _smokeReplica is null) return;
        ushort cannonId = WeaponPresentation.MakeId(WeaponPresentationKind.Cannon, 0);

        WreckId immobId = FindArchetypeWreckId(WreckDamageArchetype.Immobilized);
        WreckId fireId = FindArchetypeWreckId(WreckDamageArchetype.InternalFire);
        WreckId cookOffId = FindArchetypeWreckId(WreckDamageArchetype.CatastrophicCookOff);

        CombatEventObservation[] events =
        [
            // Centered directly on the 4 M60A1 target hulls from left to right:
            // Non-lethal cannon penetration (X = -15), Immobilized knockout (X = -5), InternalFire (X = +5), CatastrophicCookOff (X = +15)
            new(++_vfxEventId, 100, CombatEventKind.TookFire, cannonId,
                new NumericsVector3(-15f, 2.0f, 72f), new NumericsVector3(-15f, 1.85f, 54.0f), default, HitResult.Penetrated),
            new(++_vfxEventId, 100, CombatEventKind.UnitDestroyed, 9999,
                NumericsVector3.Zero, new NumericsVector3(-5f, 0.2f, 48.0f), immobId),
            new(++_vfxEventId, 100, CombatEventKind.UnitDestroyed, 9999,
                NumericsVector3.Zero, new NumericsVector3(5f, 0.2f, 48.0f), fireId),
            new(++_vfxEventId, 100, CombatEventKind.UnitDestroyed, 9999,
                NumericsVector3.Zero, new NumericsVector3(15f, 0.2f, 48.0f), cookOffId),
        ];

        _combatEffects.ProcessEvents(events, _rangeUnitViews, currentTick: 100);

        // Right: Honest LOS tactical smoke comparison (Dense tau >= 1.0 opaque wall at X = +34 vs Fading tau < 1.0 opening screen at X = +53)
        SmokeCloudObservation[] clouds =
        [
            new SmokeCloudObservation(new SmokeCloudId(901), new NumericsVector2(34f, 50f), 0, 9.5f, 6.5f, CreatedTick: 10, ExpiresTick: 2110, BloomTicks: 40, FadeTicks: 300, OpticalDensity: 0.25f),
            new SmokeCloudObservation(new SmokeCloudId(902), new NumericsVector2(53f, 50f), 0, 9.5f, 6.5f, CreatedTick: 10, ExpiresTick: 215, BloomTicks: 40, FadeTicks: 200, OpticalDensity: 0.25f),
        ];
        byte[] buf = new byte[WireProtocol.MaxMessageSize];
        int written = WireProtocol.WriteSnapshot(buf, 1, 185, ReadOnlySpan<OwnUnitObservation>.Empty, smokeClouds: clouds);
        if (_smokeReplica.TryApply(buf.AsSpan(0, written)))
        {
            _smokeView.Update(0.016f, _smokeReplica, 185.0);
        }
    }

    private void SetupCombatVfxCaptureStep(int step)
    {
        _combatEffects?.Clear();
        _smokeView?.Clear();
        _vfxRangeActive = true;
        _combatVfxStepTriggered = false;
        _combatVfxStepTimer = 0.22;

        switch (step)
        {
            case 0:
                ApplyWeather(0); // cool_clear_day
                SelectPreset(6); // combat_vfx_calibers
                break;
            case 1:
                ApplyWeather(0); // cool_clear_day
                SelectPreset(7); // combat_vfx_kills_smoke
                break;
            case 2:
                ApplyWeather(1); // storm_rain
                SelectPreset(6); // combat_vfx_calibers
                break;
            case 3:
                ApplyWeather(2); // amber_sunset
                SelectPreset(6); // combat_vfx_calibers
                break;
            case 4:
                ApplyWeather(2); // amber_sunset
                SelectPreset(7); // combat_vfx_kills_smoke
                break;
            case 5:
                ApplyWeather(0); // cool_clear_day
                _camera.Fov = 43f;
                _camera.Position = new Vector3(4f, 118f, 146f);
                _camera.LookAt(new Vector3(4f, 0f, 54f), Vector3.Up);
                _environmentView.UpdateHazeForCamera(150f, _camera.Position, pitchEstimate());
                break;
        }
    }

    private void UpdateWreckShowcaseEffects()
    {
        for (int i = 0; i < _wreckViews.Count; i++)
        {
            WreckView wreck = _wreckViews[i];
            if (wreck.DestructionTick == 0 || !_wreckEffectsEnabled)
            {
                wreck.UpdateEffects(WreckView.SmokeDurationSeconds + 1f, allowFire: false, allowSmoke: false);
                wreck.SetShowcaseEmber(0f);
                continue;
            }

            float sampleAge = wreck.Archetype switch
            {
                WreckDamageArchetype.Immobilized => 4.0f,
                WreckDamageArchetype.InternalFire => 3.0f,
                WreckDamageArchetype.CatastrophicCookOff => 2.0f,
                _ => 3.0f
            };
            wreck.UpdateEffects(sampleAge, allowFire: wreck.WantsFire(sampleAge), allowSmoke: true);
            wreck.PrewarmShowcaseEffects();
        }
    }

    public override void _ExitTree()
    {
        SettingsPanel.ActiveBenchmarkOverrides = _previousBenchmarkOverrides;
        _previousBenchmarkOverrides = null;
        if (_subscribedViewport is not null && GodotObject.IsInstanceValid(_subscribedViewport))
        {
            _subscribedViewport.SizeChanged -= ApplyWindowRenderPolicy;
        }
        _subscribedViewport = null;

        if (_subscribedWindow is not null && GodotObject.IsInstanceValid(_subscribedWindow))
        {
            _subscribedWindow.DpiChanged -= ApplyWindowRenderPolicy;
        }
        _subscribedWindow = null;
        base._ExitTree();
    }

    private void SubscribeWindowMetrics()
    {
        _subscribedViewport = GetViewport();
        if (_subscribedViewport is not null)
        {
            _subscribedViewport.SizeChanged += ApplyWindowRenderPolicy;
        }
        _subscribedWindow = GetWindow();
        if (_subscribedWindow is not null)
        {
            _subscribedWindow.DpiChanged += ApplyWindowRenderPolicy;
        }
    }

    private void ApplyWindowRenderPolicy()
    {
        if (!IsInsideTree()) return;
        Viewport? vp = GetViewport();
        SettingsPanel.ApplyWindowRenderPolicy(GetWindow(), vp, _displaySettings);
        _environmentView?.SetDisplayOutputAndSsao(
            _displaySettings.AmbientOcclusion,
            SettingsPanel.ResolveWindowPixelSize(vp));
    }

    public void ApplyWeather(int weatherIndex)
    {
        _weatherIndex = Mathf.Wrap(weatherIndex, 0, WeatherCycle.Length);
        string profileId = WeatherCycle[_weatherIndex];
        EnvironmentProfile profile = EnvironmentProfile.Load(profileId);
        _environmentView.ApplyProfile(profile, _displaySettings.Quality);
        // The calibration arena spans ~140 m; clamp directional cascades to 2 splits / 220 m
        // for sharper close-up shadows and ~45% fewer shadow-pass draw calls and primitives.
        if (_environmentView.Sun.ShadowEnabled && _displaySettings.Quality != EnvironmentQuality.Low)
        {
            _environmentView.Sun.DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits;
            _environmentView.Sun.DirectionalShadowMaxDistance = 220f;
        }
        if (IsInsideTree())
        {
            _environmentView.SetDisplayOutputAndSsao(
                _displaySettings.AmbientOcclusion,
                SettingsPanel.ResolveWindowPixelSize(GetViewport()));
        }
        _environmentView.UpdateHazeForCamera(120f, _camera.Position, pitchEstimate());

        float wet = _environmentView.ActiveWetness;
        for (int i = 0; i < _wetSyncedMaterials.Count; i++)
        {
            _wetSyncedMaterials[i].SetShaderParameter("wetness", wet);
        }
        _combatEffects?.ApplyEnvironment(profile);
        _smokeView?.ApplyEnvironment(profile);

        UpdateHudText();
    }

    public void SelectPreset(int index)
    {
        _presetIndex = Mathf.Wrap(index, 0, Presets.Length);
        CameraPreset preset = Presets[_presetIndex];
        _camera.Fov = preset.FovDeg;
        _camera.Position = preset.Position;
        _camera.LookAt(preset.Target, Vector3.Up);
        _environmentView.UpdateHazeForCamera(preset.Id == "rts_gameplay_150m" ? 150f : 120f, _camera.Position, pitchEstimate());
        bool rangePreset = _presetIndex >= 6;
        if (rangePreset && !_vfxRangeActive)
        {
            _vfxRangeActive = true;
            _vfxSalvoTimer = 0.05f;
        }
        else if (!rangePreset && !_isCapturingCombatVfx && _vfxRangeActive)
        {
            _vfxRangeActive = false;
            _combatEffects?.Clear();
            _smokeView?.Clear();
        }
        UpdateHudText();
    }

    private float pitchEstimate()
    {
        CameraPreset preset = Presets[_presetIndex];
        Vector3 d = (preset.Target - preset.Position).Normalized();
        return MathF.Asin(Mathf.Clamp(-d.Y, 0f, 1f));
    }

    public override void _Process(double delta)
    {
        _showcaseClock += (float)delta;
        _combatEffects?.Update(delta);
        if (_vfxRangeActive && !_isCapturingCombatVfx)
        {
            if (_presetIndex == 7 && _smokeReplica is not null)
            {
                _smokeView?.Update((float)delta, _smokeReplica, 185.0);
            }
            _vfxSalvoTimer -= (float)delta;
            if (_vfxSalvoTimer <= 0f)
            {
                _vfxSalvoTimer = 3.2f;
                if (_presetIndex == 6) TriggerCaliberSalvo();
                else if (_presetIndex == 7) TriggerKillsAndSmokeSalvo();
            }
        }

        if (_isCapturingCombatVfx && !string.IsNullOrEmpty(_combatVfxCaptureDir))
        {
            if (_smokeReplica is not null && (_combatVfxStep == 1 || _combatVfxStep == 4 || _combatVfxStep == 5))
            {
                _smokeView?.Update((float)delta, _smokeReplica, 185.0);
            }
            _combatVfxStepTimer -= delta;
            if (!_combatVfxStepTriggered && _combatVfxStepTimer <= 0.0)
            {
                _combatVfxStepTriggered = true;
                if (_combatVfxStep is 0 or 2 or 3)
                {
                    TriggerCaliberSalvo();
                    _combatVfxStepTimer = 0.085; // Mid-flight tracers, RPG sustainer contrail/backblast, cannon blast dust, ricochet sparks, RDX soot & earth plume
                }
                else if (_combatVfxStep is 1 or 4)
                {
                    TriggerKillsAndSmokeSalvo();
                    _combatVfxStepTimer = 0.16; // Peak fireball / smoke / clod contrast above all 4 target M60A1 hulls
                }
                else
                {
                    TriggerCaliberSalvo();
                    TriggerKillsAndSmokeSalvo();
                    _combatVfxStepTimer = 0.12;
                }
                return;
            }

            if (_combatVfxStepTriggered && _combatVfxStepTimer <= 0.0)
            {
                string filename = _combatVfxStep switch
                {
                    0 => "00_calibers_cool_clear_day.png",
                    1 => "01_kills_and_smoke_cool_clear_day.png",
                    2 => "02_calibers_storm_rain.png",
                    3 => "03_calibers_amber_sunset.png",
                    4 => "04_kills_and_smoke_amber_sunset.png",
                    _ => "05_rts_150m_combat_vfx_cool_clear_day.png"
                };
                SaveScreenshot($"{_combatVfxCaptureDir}/{filename}");
                _combatVfxStep++;
                if (_combatVfxStep < 6)
                {
                    SetupCombatVfxCaptureStep(_combatVfxStep);
                }
                else
                {
                    _isCapturingCombatVfx = false;
                    GD.Print($"COMBAT_VFX_CAPTURES_OK 6 frames saved to {_combatVfxCaptureDir}");
                    GetTree().Quit(0);
                }
            }
            return;
        }

        if (!_runBenchmark && !_isCapturing && string.IsNullOrEmpty(_singleScreenshotPath) && _fpsLabel is not null)
        {
            _fpsTimer -= delta;
            if (_fpsTimer <= 0.0)
            {
                _fpsTimer = 0.25;
                int fps = (int)MathF.Round((float)Godot.Engine.GetFramesPerSecond());
                if (fps != _lastReportedFps)
                {
                    _lastReportedFps = fps;
                    Viewport? vp = GetViewport();
                    Vector2I px = SettingsPanel.ResolveWindowPixelSize(vp);
                    float scale = vp?.Scaling3DScale ?? 1f;
                    _fpsLabel.Text = $"FPS: {fps}  |  RENDER: {(int)(px.X * scale)}x{(int)(px.Y * scale)} (scale {scale:F2})  |  SSAO: {(_environmentView.GodotEnvironment.SsaoEnabled ? "ON" : "OFF")}";
                }
            }
        }

        if (_runBenchmark)
        {
            long now = Stopwatch.GetTimestamp();
            double frameMs = (now - _lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
            _lastFrameTimestamp = now;
            if (_benchmarkWarmupFrames > 0)
            {
                _benchmarkWarmupFrames--;
                return;
            }
            _benchFrameTimes.Add(frameMs);
            _benchCpuTimes.Add(Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0);
            if (_benchFrameTimes.Count >= _benchmarkTargetFrames)
            {
                PrintBenchmarkSummary();
                GetTree().Quit(0);
            }
            return;
        }

        if (!string.IsNullOrEmpty(_singleScreenshotPath))
        {
            _screenshotDelay -= delta;
            if (_screenshotDelay <= 0.0)
            {
                SaveScreenshot(_singleScreenshotPath);
                _singleScreenshotPath = null;
                GetTree().Quit(0);
            }
            return;
        }

        if (_isCapturing && !string.IsNullOrEmpty(_captureOutputDir))
        {
            _captureTimer -= delta;
            if (_captureTimer <= 0.0)
            {
                CameraPreset preset = Presets[_captureIndex];
                string file = $"{_captureOutputDir}/{_captureIndex:D2}_{preset.Id}_{ActiveWeatherId}.png";
                SaveScreenshot(file);
                _captureIndex++;
                if (_captureIndex < Presets.Length)
                {
                    SelectPreset(_captureIndex);
                    _captureTimer = 0.45;
                }
                else
                {
                    _isCapturing = false;
                    GD.Print($"CALIBRATION_LINEUP_CAPTURES_OK {Presets.Length} frames saved to {_captureOutputDir}");
                    GetTree().Quit(0);
                }
            }
        }
    }

    private void PrintBenchmarkSummary()
    {
        _benchFrameTimes.Sort();
        double p50 = _benchFrameTimes[_benchFrameTimes.Count / 2];
        double p95 = _benchFrameTimes[(int)(_benchFrameTimes.Count * 0.95)];
        double p99 = _benchFrameTimes[(int)(_benchFrameTimes.Count * 0.99)];
        double max = _benchFrameTimes[^1];
        double meanCpu = 0.0;
        for (int i = 0; i < _benchCpuTimes.Count; i++) meanCpu += _benchCpuTimes[i];
        meanCpu /= Math.Max(1, _benchCpuTimes.Count);
        int over33 = 0;
        for (int i = 0; i < _benchFrameTimes.Count; i++)
        {
            if (_benchFrameTimes[i] > 33.3) over33++;
        }
        Viewport? vp = GetViewport();
        Vector2I px = SettingsPanel.ResolveWindowPixelSize(vp);
        float scale = vp?.Scaling3DScale ?? 1f;
        int draws = (int)Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
        int prims = (int)Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame);
        GD.Print(FormattableString.Invariant(
            $"CALIBRATION_BENCH preset={Presets[_presetIndex].Id} weather={ActiveWeatherId} out={px.X}x{px.Y} scale={scale:F2} msaa={vp?.Msaa3D} ssao={_environmentView.GodotEnvironment.SsaoEnabled} splits={_environmentView.Sun.DirectionalShadowMode} draws={draws} prims={prims} frames={_benchFrameTimes.Count} p50={p50:F2}ms ({1000.0 / Math.Max(0.1, p50):F1} fps) p95={p95:F2}ms p99={p99:F2}ms max={max:F2}ms over33ms={over33} mean_cpu={meanCpu:F2}ms"));
    }

    private void SaveScreenshot(string fullPath)
    {
        string? dir = System.IO.Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            DirAccess.MakeDirRecursiveAbsolute(dir);
        }
        Image? img = GetViewport().GetTexture().GetImage();
        if (img is not null)
        {
            Error err = img.SavePng(fullPath);
            if (err == Error.Ok)
            {
                GD.Print($"CALIBRATION_SCREENSHOT_SAVED {fullPath}");
            }
            else
            {
                GD.PushError($"Failed to save calibration screenshot {fullPath}: {err}");
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_isCapturing || _isCapturingCombatVfx || !string.IsNullOrEmpty(_singleScreenshotPath) || _runBenchmark)
            return;
        if (@event is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
            return;

        switch (keyEvent.Keycode)
        {
            case Key.C:
                SelectPreset(_presetIndex + 1);
                break;
            case Key.E:
                ApplyWeather(_weatherIndex + 1);
                break;
            case Key.F:
                _wreckEffectsEnabled = !_wreckEffectsEnabled;
                UpdateWreckShowcaseEffects();
                UpdateHudText();
                break;
            case Key.Key1:
                SelectPreset(0);
                break;
            case Key.Key2:
                SelectPreset(1);
                break;
            case Key.Key3:
                SelectPreset(2);
                break;
            case Key.Key4:
                SelectPreset(3);
                break;
            case Key.Key5:
                SelectPreset(4);
                break;
            case Key.Key6:
                SelectPreset(5);
                break;
            case Key.Key7:
                SelectPreset(6);
                break;
            case Key.Key8:
                SelectPreset(7);
                break;
            case Key.V:
                if (_presetIndex == 7) TriggerKillsAndSmokeSalvo();
                else TriggerCaliberSalvo();
                break;
        }
    }

    private void BuildHud()
    {
        CanvasLayer canvas = new() { Name = "CalibrationHud" };
        AddChild(canvas);

        PanelContainer panel = new()
        {
            Position = new Vector2(18, 16),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        StyleBoxFlat style = new()
        {
            BgColor = new Color(0.06f, 0.08f, 0.07f, 0.84f),
            BorderColor = new Color("46533e"),
            BorderWidthBottom = 1,
            BorderWidthTop = 1,
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4
        };
        panel.AddThemeStyleboxOverride("panel", style);

        MarginContainer margin = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        margin.AddThemeConstantOverride("margin_left", 14);
        margin.AddThemeConstantOverride("margin_right", 14);
        margin.AddThemeConstantOverride("margin_top", 10);
        margin.AddThemeConstantOverride("margin_bottom", 10);

        VBoxContainer stack = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        stack.AddThemeConstantOverride("separation", 4);

        _headerLabel = new Label
        {
            Text = "DEAD GROUND / CALIBRATION LINEUP (1:1 METRIC SCALE, FOV 43 DEG)",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _headerLabel.AddThemeFontSizeOverride("font_size", 15);
        _headerLabel.AddThemeColorOverride("font_color", new Color("edc76b"));
        stack.AddChild(_headerLabel);

        _statusLabel = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _statusLabel.AddThemeFontSizeOverride("font_size", 13);
        _statusLabel.AddThemeColorOverride("font_color", new Color("dce2d8"));
        stack.AddChild(_statusLabel);

        _fpsLabel = new Label
        {
            Text = "FPS: --",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _fpsLabel.AddThemeFontSizeOverride("font_size", 12);
        _fpsLabel.AddThemeColorOverride("font_color", new Color("b6d8a8"));
        stack.AddChild(_fpsLabel);

        Label hint = new()
        {
            Text = "[1-8 / C] Camera Preset (7-8 Combat VFX)  |  [E] Cycle Weather  |  [F] Wreck FX  |  [V] Fire Salvo",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        hint.AddThemeFontSizeOverride("font_size", 11);
        hint.AddThemeColorOverride("font_color", new Color("96a492"));
        stack.AddChild(hint);

        margin.AddChild(stack);
        panel.AddChild(margin);
        canvas.AddChild(panel);
    }

    private void UpdateHudText()
    {
        if (_statusLabel is null) return;
        CameraPreset preset = Presets[_presetIndex];
        _statusLabel.Text = $"VIEW [{_presetIndex + 1}/{Presets.Length}]: {preset.Name}  |  WEATHER: {ActiveWeatherId} (wetness {_environmentView.ActiveWetness:F2})  |  WRECK FX: {(_wreckEffectsEnabled ? "ON" : "OFF")}";
    }
}
