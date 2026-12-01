using System.Diagnostics;
using DeadGround.Engine;
using DeadGround.Sandbox;
using Godot;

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
        new("low_horizon_20deg", "Low Horizon Silhouette Check (20 deg)", new Vector3(-26f, 6.8f, 26f), new Vector3(6f, 3.2f, -4f))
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
            ("ch47d", "us", "helicopter", new(37.5f, 0f, 2.5f), 146f, 0f)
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
        if (_isCapturing || !string.IsNullOrEmpty(_singleScreenshotPath) || _runBenchmark)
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
            Text = "[1-6 / C] Camera Preset  |  [E] Cycle Weather  |  [F] Toggle Wreck Fire/Smoke",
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
