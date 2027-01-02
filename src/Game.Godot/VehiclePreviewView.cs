using DeadGround.Engine;
using Godot;

namespace DeadGround.Client;

/// <summary>
/// Standalone vehicle inspection and preview view for Dead Ground.
/// Renders the T-62 MBT alongside legacy prototype vehicles, ground grid,
/// human scale reference, camera presets, LOD inspection, and recoil/combat effects.
/// </summary>
public partial class VehiclePreviewView : Node3D
{
    public sealed record CameraPreset(
        string Name,
        Vector3 Position,
        Vector3 Target,
        bool Orthogonal = false,
        float OrthoSize = 10f);

    private readonly CameraPreset[] _presets =
    [
        new("Front", new Vector3(0, 2.8f, -16), new Vector3(0, 1.1f, -0.8f), true, 8.5f),
        new("Side Profile", new Vector3(16, 1.4f, -1.2f), new Vector3(0, 1.4f, -1.2f), true, 8.5f),
        new("Rear", new Vector3(0, 2.8f, 16), new Vector3(0, 1.1f, -0.8f), true, 8.5f),
        new("Top", new Vector3(0, 20, -1.2f), new Vector3(0, 0, -1.2f), true, 13.5f),
        new("Three-Quarter", new Vector3(10, 5, -13), new Vector3(0, 1, -0.8f), true, 8.5f),
        new("RTS Close", new Vector3(0, 31, 22), new Vector3(0, 0, 0), true, 38),
        new("RTS Normal", new Vector3(0, 61, 43), new Vector3(0, 0, 0), true, 75),
        new("RTS Distant", new Vector3(0, 131, 92), new Vector3(0, 0, 0), true, 160)
    ];

    private Camera3D _camera = null!;
    private Node3D _vehiclesContainer = null!;
    private Node3D _t62Root = null!;
    private Node3D _tankRoot = null!;
    private Node3D _reconRoot = null!;
    private Node3D? _t62ModelInstance;

    private Node3D? _turretYaw;
    private Node3D? _gunPitch;
    private Node3D? _barrelRecoil;
    private Node3D? _muzzle;
    private Vector3 _barrelBindPosition;

    private float _currentYaw;
    private float _currentPitch;
    private float _recoilAmount;

    private int _selectedLod = 0; // 0=LOD0, 1=LOD1, 2=LOD2, -1=Auto
    private int _effectiveLod = 0;
    private int _presetIndex = 4; // Default Three-Quarter Hero

    private Label3D _t62Label = null!;
    private Label _presetLabel = null!;
    private Label _lodLabel = null!;
    private Label _diagnosticsLabel = null!;

    private CombatEffects _combatEffects = null!;
    private MeshInstance3D _measuredGrid = null!;
    private Node3D _humanReference = null!;
    private bool _comparisonVisible;

    private string? _captureOutputDir;
    private string _previewUnitId = "t62";
    private int _captureIndex;
    private double _captureTimer;
    private readonly int[] _capturePresets = [4, 1, 0, 2, 3, 5, 6, 7];
    private readonly int[] _triangleCounts = new int[3];
    private bool _isCapturing;

    public Node3D? T62ModelInstance => _t62ModelInstance;
    public Node3D? TurretYawNode => _turretYaw;
    public Node3D? GunPitchNode => _gunPitch;
    public Node3D? BarrelRecoilNode => _barrelRecoil;
    public Node3D? MuzzleNode => _muzzle;
    public int EffectiveLod => _effectiveLod;
    public int SelectedLod => _selectedLod;
    internal Camera3D InspectionCamera => _camera;

    public override void _Ready()
    {
        string[] userArgs = OS.GetCmdlineUserArgs();
        string[] allArgs = OS.GetCmdlineArgs();
        ParseCaptureArgs(userArgs, allArgs);

        string manifestPath = _previewUnitId switch
        {
            "pmp_kraz255" => "res://Assets/Vehicles/PmpKraz255/manifest.json",
            "m812_ribbon" => "res://Assets/Vehicles/M812Ribbon/manifest.json",
            "m113a1" => "res://Assets/Vehicles/M113A1/manifest.json",
            "m577" => "res://Assets/Vehicles/M577/manifest.json",
            "m151a2" => "res://Assets/Vehicles/M151A2/manifest.json",
            "mi24d" => "res://Assets/Vehicles/MI24D/manifest.json",
            "ah1s" => "res://Assets/Vehicles/AH1S/manifest.json",
            "t62alt" => "res://Assets/Vehicles/T62Alt/manifest.json",
            "m60a1" => "res://Assets/Vehicles/M60/manifest.json",
            _ => "res://Assets/Vehicles/T62/manifest.json"
        };
        using (System.Text.Json.JsonDocument manifest = System.Text.Json.JsonDocument.Parse(
            Godot.FileAccess.GetFileAsString(manifestPath)))
        {
            foreach (System.Text.Json.JsonElement lod in manifest.RootElement.GetProperty("lods").EnumerateArray())
                _triangleCounts[lod.GetProperty("lod").GetInt32()] = lod.GetProperty("triangles").GetInt32();
        }
        SetupEnvironment();
        SetupGround();
        SetupHumanReference();

        _vehiclesContainer = new Node3D { Name = "VehiclesContainer" };
        AddChild(_vehiclesContainer);

        SetupCombatEffects();
        SetupVehicles();
        SetComparisonVisible(false);
        BuildHud();

        SelectPreset(_presetIndex);
        ApplyLod(_selectedLod);

        if (!string.IsNullOrEmpty(_captureOutputDir))
        {
            _isCapturing = true;
            _captureIndex = 0;
            _captureTimer = 0.25;
            SelectPreset(_capturePresets[0]);
        }
    }

    private void ParseCaptureArgs(string[] userArgs, string[] allArgs)
    {
        string[] args = userArgs.Length > 0 ? userArgs : allArgs;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--vehicle-preview-variant" && i + 1 < args.Length)
            {
                _selectedLod = args[i + 1] switch
                {
                    "rts" => 1,
                    "distant" => 2,
                    _ => 0
                };
            }
            if (args[i] == "--vehicle-preview-capture" && i + 1 < args.Length)
            {
                _captureOutputDir = args[i + 1];
            }
            if (args[i] == "--vehicle-preview-unit" && i + 1 < args.Length)
            {
                _previewUnitId = args[i + 1].Trim().ToLowerInvariant();
            }
        }
    }

    private void SetupEnvironment()
    {
        // Warm afternoon key sun from the front-right-upper quadrant (+X, +Y, -Z) so the front grille,
        // right side profile, wheel wells, and armor reliefs receive crisp raking sunlight and self-shadows.
        AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-36, 132, 0),
            LightColor = new Color("fff1dc"),
            LightEnergy = 1.45f,
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowMaxDistance = 42f,
            DirectionalShadowSplit1 = 0.14f,
            DirectionalShadowSplit2 = 0.34f,
            DirectionalShadowSplit3 = 0.62f,
            ShadowBias = 0.014f,
            ShadowNormalBias = 0.75f,
            ShadowBlur = 1.15f
        });

        // Subtle cool sky rim/fill from rear-left so shadowed running gear retains sculpted legibility.
        AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-24, -48, 0),
            LightColor = new Color("b8cde4"),
            LightEnergy = 0.28f,
            ShadowEnabled = false
        });

        ProceduralSkyMaterial skyMat = new()
        {
            SkyTopColor = new Color("3f5f85"),
            SkyHorizonColor = new Color("b8c5cf"),
            GroundHorizonColor = new Color("6d7265"),
            GroundBottomColor = new Color("2f332c"),
            SunAngleMax = 18f,
            EnergyMultiplier = 1.0f
        };
        Sky sky = new() { SkyMaterial = skyMat };

        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = _previewUnitId is "m151a2" or "mi24d" or "ah1s"
                    ? Godot.Environment.BGMode.Sky
                    : Godot.Environment.BGMode.Color,
                BackgroundColor = new Color("161d1a"),
                Sky = sky,
                AmbientLightSource = Godot.Environment.AmbientSource.Sky,
                AmbientLightSkyContribution = 0.85f,
                AmbientLightColor = new Color("c5ccd0"),
                AmbientLightEnergy = 0.55f,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                TonemapMode = Godot.Environment.ToneMapper.Aces,
                TonemapExposure = 1.02f,
                SsaoEnabled = true,
                SsaoRadius = 0.65f,
                SsaoIntensity = 1.25f,
                SsaoPower = 1.4f
            }
        });

        _camera = new Camera3D
        {
            Far = 1000,
            Current = true,
            Fov = 45f
        };
        AddChild(_camera);
    }

    private void SetupGround()
    {
        // Weathered dark tarmac/concrete inspection apron with subtle procedural grain so contact shadows read cleanly.
        FastNoiseLite groundNoise = new()
        {
            Seed = 42,
            NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth,
            Frequency = 0.08f,
            FractalOctaves = 4
        };
        NoiseTexture2D groundAlbedoNoise = new()
        {
            Width = 512,
            Height = 512,
            Seamless = true,
            Noise = groundNoise,
            ColorRamp = new Gradient
            {
                Offsets = [0.0f, 0.55f, 1.0f],
                Colors = [new Color("494e48"), new Color("51564f"), new Color("585d55")]
            }
        };
        NoiseTexture2D groundBump = new()
        {
            Width = 512,
            Height = 512,
            Seamless = true,
            AsNormalMap = true,
            BumpStrength = 1.1f,
            Noise = new FastNoiseLite
            {
                Seed = 77,
                NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth,
                Frequency = 0.16f,
                FractalOctaves = 4
            }
        };

        StandardMaterial3D groundMat = new()
        {
            AlbedoTexture = groundAlbedoNoise,
            NormalEnabled = true,
            NormalTexture = groundBump,
            NormalScale = 0.18f,
            Uv1Scale = new Vector3(14f, 14f, 14f),
            Roughness = 0.94f,
            MetallicSpecular = 0.22f
        };

        MeshInstance3D ground = new()
        {
            Mesh = new PlaneMesh { Size = new Vector2(120, 120) },
            Position = Vector3.Zero,
            MaterialOverride = groundMat
        };
        AddChild(ground);

        // Measured 1-meter and 5-meter grid lines
        _measuredGrid = CreateMeasuredGrid(radiusMeters: 25);
        _measuredGrid.Visible = false;
        AddChild(_measuredGrid);
    }

    private static MeshInstance3D CreateMeasuredGrid(int radiusMeters)
    {
        List<Vector3> minorLines = [];
        List<Vector3> majorLines = [];

        for (int i = -radiusMeters; i <= radiusMeters; i++)
        {
            float coord = i;
            bool isMajor = (i % 5 == 0);
            List<Vector3> targetList = isMajor ? majorLines : minorLines;

            // X-parallel lines
            targetList.Add(new Vector3(-radiusMeters, 0.005f, coord));
            targetList.Add(new Vector3(radiusMeters, 0.005f, coord));

            // Z-parallel lines
            targetList.Add(new Vector3(coord, 0.005f, -radiusMeters));
            targetList.Add(new Vector3(coord, 0.005f, radiusMeters));
        }

        ArrayMesh mesh = new();

        if (minorLines.Count > 0)
        {
            using Godot.Collections.Array minorArrays = new();
            minorArrays.Resize((int)Mesh.ArrayType.Max);
            minorArrays[(int)Mesh.ArrayType.Vertex] = minorLines.ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines, minorArrays);
            mesh.SurfaceSetMaterial(0, new StandardMaterial3D
            {
                AlbedoColor = new Color(0.28f, 0.35f, 0.30f, 0.50f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            });
        }

        if (majorLines.Count > 0)
        {
            using Godot.Collections.Array majorArrays = new();
            majorArrays.Resize((int)Mesh.ArrayType.Max);
            majorArrays[(int)Mesh.ArrayType.Vertex] = majorLines.ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines, majorArrays);
            int surfIdx = mesh.GetSurfaceCount() - 1;
            mesh.SurfaceSetMaterial(surfIdx, new StandardMaterial3D
            {
                AlbedoColor = new Color(0.48f, 0.58f, 0.45f, 0.90f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            });
        }

        return new MeshInstance3D
        {
            Mesh = mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    private void SetupHumanReference()
    {
        Node3D humanRoot = new() { Position = new Vector3(-2.4f, 0, 0) };
        _humanReference = humanRoot;
        AddChild(humanRoot);

        StandardMaterial3D humanMat = new()
        {
            AlbedoColor = new Color("8e9982"),
            Roughness = 0.85f
        };

        // Torso / body: height 1.40 m (center Y = 0.70)
        MeshInstance3D body = new()
        {
            Mesh = new BoxMesh { Size = new Vector3(0.40f, 1.40f, 0.25f) },
            Position = new Vector3(0, 0.70f, 0),
            MaterialOverride = humanMat
        };
        humanRoot.AddChild(body);

        // Head: diameter 0.24 m, height reaches exactly 1.80 m (summit Y = 1.80)
        MeshInstance3D head = new()
        {
            Mesh = new SphereMesh { Radius = 0.12f, Height = 0.24f },
            Position = new Vector3(0, 1.68f, 0),
            MaterialOverride = humanMat
        };
        humanRoot.AddChild(head);

        Label3D humanLabel = new()
        {
            Text = "Human Reference\n1.80 m Height",
            Position = new Vector3(0, 2.15f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 18,
            Modulate = new Color("edc76b")
        };
        humanRoot.AddChild(humanLabel);
    }

    private void SetupCombatEffects()
    {
        _combatEffects = new CombatEffects(HeightMap.CreatePrototype());
        AddChild(_combatEffects);
    }

    private void SetupVehicles()
    {
        // 1. Center Station: T-62 Main Battle Tank (True physical scale 1.0)
        _t62Root = new Node3D { Name = "T62_Station", Position = new Vector3(0, 0, 0) };
        _vehiclesContainer.AddChild(_t62Root);

        _t62Label = new Label3D
        {
            Position = new Vector3(0, 3.2f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 20,
            Modulate = new Color("ffffff")
        };
        _t62Root.AddChild(_t62Label);

        // 2. Middle-Left Station: Recon Vehicle (Legacy game scale 0.75)
        _reconRoot = new Node3D { Name = "ReconVehicle_Station", Position = new Vector3(-4.8f, 0, 0) };
        _vehiclesContainer.AddChild(_reconRoot);

        PackedScene? reconScene = GD.Load<PackedScene>("res://Assets/Vehicles/recon.glb");
        if (reconScene is not null)
        {
            Node3D recon = reconScene.Instantiate<Node3D>();
            recon.Scale = Vector3.One * 0.75f;
            _reconRoot.AddChild(recon);
        }

        Label3D reconLabel = new()
        {
            Text = "RECON / legacy scale",
            Position = new Vector3(0, 2.5f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 18,
            Modulate = new Color("b0bcad")
        };
        _reconRoot.AddChild(reconLabel);

        // 3. Far-Left Station: Prototype Tank (Legacy game scale 0.75)
        _tankRoot = new Node3D { Name = "PrototypeTank_Station", Position = new Vector3(-8.2f, 0, 0) };
        _vehiclesContainer.AddChild(_tankRoot);

        PackedScene? tankScene = GD.Load<PackedScene>("res://Assets/Vehicles/tank.glb");
        if (tankScene is not null)
        {
            Node3D tank = tankScene.Instantiate<Node3D>();
            tank.Scale = Vector3.One * 0.75f;
            _tankRoot.AddChild(tank);
        }

        Label3D tankLabel = new()
        {
            Text = "PROTOTYPE / legacy scale",
            Position = new Vector3(0, 2.9f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 18,
            Modulate = new Color("b0bcad")
        };
        _tankRoot.AddChild(tankLabel);
    }

    public void ApplyLod(int lodIndex)
    {
        _selectedLod = lodIndex;
        int targetLod = lodIndex == -1 ? DetermineAutoLod() : lodIndex;
        LoadT62Model(targetLod);
    }

    private int DetermineAutoLod()
    {
        if (_camera is null) return 0;
        float distance = _camera.Projection == Camera3D.ProjectionType.Orthogonal ? _camera.Size : _camera.Position.DistanceTo(Vector3.Zero);
        if (distance < UnitView.Lod1CameraSize) return 0;
        if (distance < UnitView.Lod2CameraSize) return 1;
        return 2;
    }

    private void LoadT62Model(int lod)
    {
        _effectiveLod = lod;

        if (_t62ModelInstance is not null)
        {
            _t62Root.RemoveChild(_t62ModelInstance);
            _t62ModelInstance.QueueFree();
            _t62ModelInstance = null;
        }

        string scenePath = (_previewUnitId, lod) switch
        {
            ("pmp_kraz255", 1) => "res://Assets/Vehicles/PmpKraz255/pmp_kraz255_lod1.glb",
            ("pmp_kraz255", 2) => "res://Assets/Vehicles/PmpKraz255/pmp_kraz255_lod2.glb",
            ("pmp_kraz255", _) => "res://Assets/Vehicles/PmpKraz255/pmp_kraz255.glb",
            ("m812_ribbon", 1) => "res://Assets/Vehicles/M812Ribbon/m812_ribbon_lod1.glb",
            ("m812_ribbon", 2) => "res://Assets/Vehicles/M812Ribbon/m812_ribbon_lod2.glb",
            ("m812_ribbon", _) => "res://Assets/Vehicles/M812Ribbon/m812_ribbon.glb",
            ("m113a1", 1) => "res://Assets/Vehicles/M113A1/m113a1_lod1.glb",
            ("m113a1", 2) => "res://Assets/Vehicles/M113A1/m113a1_lod2.glb",
            ("m113a1", _) => "res://Assets/Vehicles/M113A1/m113a1.glb",
            ("m577", 1) => "res://Assets/Vehicles/M577/m577_lod1.glb",
            ("m577", 2) => "res://Assets/Vehicles/M577/m577_lod2.glb",
            ("m577", _) => "res://Assets/Vehicles/M577/m577.glb",
            ("m151a2", 1) => "res://Assets/Vehicles/M151A2/m151a2_lod1.glb",
            ("m151a2", 2) => "res://Assets/Vehicles/M151A2/m151a2_lod2.glb",
            ("m151a2", _) => "res://Assets/Vehicles/M151A2/m151a2.glb",
            ("mi24d", 1) => "res://Assets/Vehicles/MI24D/mi24d_lod1.glb",
            ("mi24d", 2) => "res://Assets/Vehicles/MI24D/mi24d_lod2.glb",
            ("mi24d", _) => "res://Assets/Vehicles/MI24D/mi24d.glb",
            ("ah1s", 1) => "res://Assets/Vehicles/AH1S/ah1s_lod1.glb",
            ("ah1s", 2) => "res://Assets/Vehicles/AH1S/ah1s_lod2.glb",
            ("ah1s", _) => "res://Assets/Vehicles/AH1S/ah1s.glb",
            ("t62alt", 1) => "res://Assets/Vehicles/T62Alt/t62alt_lod1.glb",
            ("t62alt", 2) => "res://Assets/Vehicles/T62Alt/t62alt_lod2.glb",
            ("t62alt", _) => "res://Assets/Vehicles/T62Alt/t62alt.glb",
            ("m60a1", 1) => "res://Assets/Vehicles/M60/m60_lod1.glb",
            ("m60a1", 2) => "res://Assets/Vehicles/M60/m60_lod2.glb",
            ("m60a1", _) => "res://Assets/Vehicles/M60/m60.glb",
            (_, 1) => "res://Assets/Vehicles/T62/t62_lod1.glb",
            (_, 2) => "res://Assets/Vehicles/T62/t62_lod2.glb",
            _ => "res://Assets/Vehicles/T62/t62.glb"
        };

        PackedScene? scene = GD.Load<PackedScene>(scenePath);
        if (scene is null)
        {
            GD.PushError($"Failed to load preview vehicle model from {scenePath}");
            return;
        }

        string displayTitle = _previewUnitId switch
        {
            "pmp_kraz255" => "KrAZ-255B PMP",
            "m812_ribbon" => "M812 Ribbon Bridge",
            "m113a1" => "M113A1 Battle Taxi",
            "m577" => "M577 Command",
            "m151a2" => "M151A2 MUTT",
            "mi24d" => "Mi-24D Hind-D",
            "ah1s" => "AH-1S Cobra",
            "t62alt" => "T-62",
            "m60a1" => "M60A1 Patton",
            _ => "T-62"
        };
        string nodePrefix = _previewUnitId switch
        {
            "pmp_kraz255" => "PmpKraz255",
            "m812_ribbon" => "M812Ribbon",
            "m113a1" => "M113A1",
            "m577" => "M577",
            "m151a2" => "M151A2",
            "mi24d" => "MI24D",
            "ah1s" => "AH1S",
            "t62alt" => "T62Alt",
            "m60a1" => "M60A1",
            _ => "T62"
        };
        _t62ModelInstance = scene.Instantiate<Node3D>();
        _t62ModelInstance.Name = $"{nodePrefix}_LOD{lod}";
        _t62ModelInstance.Scale = Vector3.One; // True scale 1.0
        _t62Root.AddChild(_t62ModelInstance);
        _t62Label.Position = _previewUnitId switch
        {
            "mi24d" or "ah1s" => new Vector3(0, 5.4f, 0),
            "pmp_kraz255" or "m812_ribbon" or "m577" => new Vector3(0, 4.1f, 0),
            _ => new Vector3(0, 3.2f, 0)
        };

        // Hide flight rotor blur discs in ground inspection preview so solid blades read crisply.
        if (_t62ModelInstance.FindChild("MainRotorBlur", true, false) is Node3D mainBlur)
            mainBlur.Visible = false;
        if (_t62ModelInstance.FindChild("TailRotorBlur", true, false) is Node3D tailBlur)
            tailBlur.Visible = false;

        // Find functional hierarchy nodes
        _turretYaw = _t62ModelInstance.FindChild("TurretYaw", true, false) as Node3D;
        _gunPitch = _t62ModelInstance.FindChild("GunPitch", true, false) as Node3D;
        _barrelRecoil = _t62ModelInstance.FindChild("BarrelRecoil", true, false) as Node3D;
        _muzzle = _t62ModelInstance.FindChild("Muzzle", true, false) as Node3D;

        _barrelBindPosition = _barrelRecoil?.Position ?? Vector3.Zero;
        if (_barrelRecoil is not null)
            _barrelRecoil.Position = _barrelBindPosition + new Vector3(0, 0, _recoilAmount);

        // Reapply current articulation angles
        SetTurretYaw(_currentYaw);
        SetGunPitch(_currentPitch);

        string role = lod switch { 1 => "RTS", 2 => "DISTANT", _ => "CLOSE" };
        string lodName = $"{role} / LOD{lod} ({_triangleCounts[lod]:N0} tris)";

        string autoTag = _selectedLod == -1 ? " [Auto]" : string.Empty;
        _t62Label.Text = $"{displayTitle} / LOD{lod}{autoTag}";

        if (_lodLabel is not null)
        {
            _lodLabel.Text = $"ACTIVE MODEL: {lodName}{autoTag}";
        }
    }

    public void SetTurretYaw(float yawDegrees)
    {
        _currentYaw = yawDegrees;
        if (_turretYaw is not null)
        {
            _turretYaw.RotationDegrees = new Vector3(0, yawDegrees, 0);
        }
        UpdateDiagnostics();
    }

    public void SetGunPitch(float pitchDegrees)
    {
        // Documented T-62 elevation limits: -6 deg depression to +16 deg elevation
        _currentPitch = Mathf.Clamp(pitchDegrees, -6f, 16f);
        if (_gunPitch is not null)
        {
            _gunPitch.RotationDegrees = new Vector3(_currentPitch, 0, 0);
        }
        UpdateDiagnostics();
    }

    public void ResetPose()
    {
        SetTurretYaw(0f);
        SetGunPitch(0f);
        _recoilAmount = 0f;
        if (_barrelRecoil is not null)
        {
            _barrelRecoil.Position = _barrelBindPosition;
        }
    }

    public void FireTestShot()
    {
        Vector3 origin = new(0, 1.85f, -6.02f);
        Vector3 shotDir = Vector3.Forward;

        if (_muzzle is not null)
        {
            origin = _muzzle.GlobalPosition;
            shotDir = -_muzzle.GlobalBasis.Z.Normalized();
        }

        Vector3 target = origin + shotDir * 50.0f;

        // Visual and audio combat feedback
        _combatEffects.SpawnDirectShot(origin, target);

        // Apply physical recoil to BarrelRecoil node
        _recoilAmount = 0.35f;
        if (_barrelRecoil is not null)
        {
            _barrelRecoil.Position = _barrelBindPosition + new Vector3(0, 0, _recoilAmount);
        }
    }

    private readonly CameraPreset[] _compactHeroPresets =
    [
        new("Front", new Vector3(0.0f, 1.38f, -4.35f), new Vector3(0.0f, 0.96f, -0.05f), false, 4.4f),
        new("Side Profile", new Vector3(4.55f, 1.28f, -0.05f), new Vector3(0.0f, 0.96f, -0.05f), false, 4.4f),
        new("Rear", new Vector3(0.0f, 1.52f, 4.45f), new Vector3(0.0f, 0.96f, -0.05f), false, 4.4f),
        new("Top", new Vector3(0.0f, 7.10f, 0.05f), new Vector3(0.0f, 0.55f, 0.08f), false, 6.4f),
        new("Three-Quarter", new Vector3(3.25f, 1.72f, -3.55f), new Vector3(0.0f, 0.92f, -0.05f), false, 4.4f),
        new("RTS Close", new Vector3(0, 31, 22), new Vector3(0, 0, 0), true, 38),
        new("RTS Normal", new Vector3(0, 61, 43), new Vector3(0, 0, 0), true, 75),
        new("RTS Distant", new Vector3(0, 131, 92), new Vector3(0, 0, 0), true, 160)
    ];

    private readonly CameraPreset[] _helicopterHeroPresets =
    [
        new("Front", new Vector3(0.0f, 3.1f, -15.5f), new Vector3(0.0f, 2.15f, -0.8f), false, 14f),
        new("Side Profile", new Vector3(19.5f, 2.8f, 0.2f), new Vector3(0.0f, 2.25f, 0.2f), false, 16f),
        new("Rear", new Vector3(0.0f, 3.4f, 16.5f), new Vector3(0.0f, 2.25f, 0.0f), false, 14f),
        new("Top", new Vector3(0.0f, 30.5f, 0.25f), new Vector3(0.0f, 1.5f, 0.2f), false, 22f),
        new("Three-Quarter", new Vector3(13.2f, 4.6f, -12.8f), new Vector3(0.0f, 2.15f, -0.4f), false, 15f),
        new("RTS Close", new Vector3(0, 31, 22), new Vector3(0, 0, 0), true, 38),
        new("RTS Normal", new Vector3(0, 61, 43), new Vector3(0, 0, 0), true, 75),
        new("RTS Distant", new Vector3(0, 131, 92), new Vector3(0, 0, 0), true, 160)
    ];

    private CameraPreset[] ActivePresets => _previewUnitId switch
    {
        "m151a2" => _compactHeroPresets,
        "mi24d" or "ah1s" => _helicopterHeroPresets,
        _ => _presets
    };

    public void SelectPreset(int index)
    {
        CameraPreset[] presets = ActivePresets;
        _presetIndex = Mathf.Wrap(index, 0, presets.Length);
        CameraPreset preset = presets[_presetIndex];

        _camera.Projection = preset.Orthogonal
            ? Camera3D.ProjectionType.Orthogonal
            : Camera3D.ProjectionType.Perspective;

        if (preset.Orthogonal)
        {
            _camera.Size = preset.OrthoSize;
        }
        else
        {
            _camera.Fov = 38f;
        }

        _camera.Position = preset.Position;
        Vector3 lookDirection = preset.Target - preset.Position;
        Vector3 up = MathF.Abs(lookDirection.Normalized().Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
        _camera.LookAt(preset.Target, up);
        SetInspectionLabelsVisible(preset.OrthoSize >= 38);

        if (_presetLabel is not null)
        {
            _presetLabel.Text = $"CAMERA PRESET [{_presetIndex + 1}/{presets.Length}]: {preset.Name.ToUpperInvariant()}";
        }

        if (_selectedLod == -1)
        {
            LoadT62Model(DetermineAutoLod());
        }

        UpdateDiagnostics();
    }

    private void SetComparisonVisible(bool visible)
    {
        _comparisonVisible = visible;
        _tankRoot.Visible = visible;
        _reconRoot.Visible = visible;
        _humanReference.Visible = visible;
    }

    private void SetInspectionLabelsVisible(bool visible)
    {
        foreach (Node station in _vehiclesContainer.GetChildren())
            foreach (Node child in station.GetChildren())
                if (child is Label3D label) label.Visible = visible;
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;

        // Smooth recoil recovery
        if (_recoilAmount > 0f)
        {
            _recoilAmount = Mathf.MoveToward(_recoilAmount, 0f, dt * 3.5f);
            if (_barrelRecoil is not null)
            {
                _barrelRecoil.Position = _barrelBindPosition + new Vector3(0, 0, _recoilAmount);
            }
        }

        // Advance visual combat effects
        _combatEffects.Update(delta);
        _combatEffects.UpdateListener(_camera.Position);

        // Automated capture runner
        if (_isCapturing)
        {
            _captureTimer -= delta;
            if (_captureTimer <= 0)
            {
                CaptureCurrentFrame();
                _captureIndex++;
                if (_captureIndex < _capturePresets.Length)
                {
                    SelectPreset(_capturePresets[_captureIndex]);
                    _captureTimer = 0.20;
                }
                else
                {
                    _isCapturing = false;
                    GD.Print($"VEHICLE_PREVIEW_CAPTURES_OK {_capturePresets.Length} frames saved to {_captureOutputDir}");
                    GetTree().Quit(0);
                }
            }
        }
    }

    private void CaptureCurrentFrame()
    {
        if (string.IsNullOrEmpty(_captureOutputDir)) return;

        DirAccess.MakeDirAbsolute(_captureOutputDir);
        Image? img = GetViewport().GetTexture().GetImage();
        if (img is not null)
        {
            string presetName = _presets[_presetIndex].Name.ToLowerInvariant().Replace(" ", "_").Replace("(", "").Replace(")", "").Replace("/", "_");
            string prefix = _previewUnitId == "t62" ? "t62" : _previewUnitId;
            string filename = $"{prefix}_preview_{_captureIndex}_{presetName}.png";
            string fullPath = $"{_captureOutputDir}/{filename}";
            Error err = img.SavePng(fullPath);
            if (err == Error.Ok)
            {
                GD.Print($"SAVED_PREVIEW_FRAME {fullPath}");
            }
            else
            {
                GD.PushError($"Failed to save preview frame to {fullPath}: {err}");
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
            return;

        switch (keyEvent.Keycode)
        {
            case Key.A or Key.Left:
                SetTurretYaw(_currentYaw - 15f);
                break;
            case Key.D or Key.Right:
                SetTurretYaw(_currentYaw + 15f);
                break;
            case Key.W or Key.Up:
                SetGunPitch(_currentPitch + 2f);
                break;
            case Key.S or Key.Down:
                SetGunPitch(_currentPitch - 2f);
                break;
            case Key.Space:
                FireTestShot();
                break;
            case Key.R:
                ResetPose();
                break;
            case Key.Tab:
                SetComparisonVisible(!_comparisonVisible);
                break;
            case Key.G:
                _measuredGrid.Visible = !_measuredGrid.Visible;
                break;
            case Key.C:
                SelectPreset(_presetIndex + 1);
                break;
            case Key.Key1:
                ApplyLod(0);
                break;
            case Key.Key2:
                ApplyLod(1);
                break;
            case Key.Key3:
                ApplyLod(2);
                break;
            case Key.Key4 or Key.Key0:
                ApplyLod(-1); // Auto LOD
                break;
        }
    }

    private void BuildHud()
    {
        CanvasLayer canvas = new();
        AddChild(canvas);

        // Top info header
        PanelContainer topPanel = new()
        {
            Position = new Vector2(24, 20),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        topPanel.AddThemeStyleboxOverride("panel", PanelStyle());

        MarginContainer topMargin = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        foreach (string side in new[] { "left", "right", "top", "bottom" })
        {
            topMargin.AddThemeConstantOverride("margin_" + side, 16);
        }

        VBoxContainer topStack = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        topStack.AddThemeConstantOverride("separation", 6);

        Label title = new()
        {
            Text = _previewUnitId switch
            {
                "pmp_kraz255" => "DEAD GROUND   /   KRAZ-255B PMP VEHICLE ASSET PREVIEW",
                "m812_ribbon" => "DEAD GROUND   /   M812 RIBBON BRIDGE VEHICLE ASSET PREVIEW",
                "m113a1" => "DEAD GROUND   /   M113A1 APC VEHICLE ASSET PREVIEW",
                "m577" => "DEAD GROUND   /   M577 COMMAND VEHICLE ASSET PREVIEW",
                "m151a2" => "DEAD GROUND   /   M151A2 MUTT VEHICLE ASSET PREVIEW",
                "mi24d" => "DEAD GROUND   /   MI-24D HIND-D ATTACK HELICOPTER PREVIEW",
                "ah1s" => "DEAD GROUND   /   BELL AH-1S COBRA ATTACK HELICOPTER PREVIEW",
                "t62alt" => "DEAD GROUND   /   T-62 VEHICLE ASSET PREVIEW",
                "m60a1" => "DEAD GROUND   /   M60A1 VEHICLE ASSET PREVIEW",
                _ => "DEAD GROUND   /   T-62 VEHICLE ASSET PREVIEW"
            },
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        title.AddThemeFontSizeOverride("font_size", 18);
        title.AddThemeColorOverride("font_color", new Color("edc76b"));
        topStack.AddChild(title);

        _presetLabel = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _presetLabel.AddThemeFontSizeOverride("font_size", 14);
        _presetLabel.AddThemeColorOverride("font_color", new Color("ffffff"));
        topStack.AddChild(_presetLabel);

        _lodLabel = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _lodLabel.AddThemeFontSizeOverride("font_size", 13);
        _lodLabel.AddThemeColorOverride("font_color", new Color("b0bcad"));
        topStack.AddChild(_lodLabel);

        _diagnosticsLabel = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _diagnosticsLabel.AddThemeFontSizeOverride("font_size", 12);
        _diagnosticsLabel.AddThemeColorOverride("font_color", new Color("788574"));
        topStack.AddChild(_diagnosticsLabel);

        topMargin.AddChild(topStack);
        topPanel.AddChild(topMargin);
        canvas.AddChild(topPanel);

        // Bottom controls footer
        PanelContainer bottomPanel = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        canvas.AddChild(bottomPanel);
        bottomPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
        bottomPanel.OffsetLeft = 24;
        bottomPanel.OffsetRight = -24;
        bottomPanel.OffsetTop = -82;
        bottomPanel.OffsetBottom = -18;
        bottomPanel.AddThemeStyleboxOverride("panel", PanelStyle());

        MarginContainer bottomMargin = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        foreach (string side in new[] { "left", "right", "top", "bottom" })
        {
            bottomMargin.AddThemeConstantOverride("margin_" + side, 10);
        }

        Label controls = new()
        {
            Text = "[C] Camera / [A/D] Turret / [W/S] Gun / [Space] Fire / [R] Reset\n[1/2/3/4] LOD 0/1/2/Auto / [Tab] Comparison and scale reference / [G] Measured grid",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        controls.AddThemeFontSizeOverride("font_size", 13);
        controls.AddThemeColorOverride("font_color", new Color("edc76b"));

        bottomMargin.AddChild(controls);
        bottomPanel.AddChild(bottomMargin);

        UpdateDiagnostics();
    }

    private void UpdateDiagnostics()
    {
        if (_diagnosticsLabel is null) return;
        _diagnosticsLabel.Text = $"Turret Yaw: {_currentYaw:F1} deg  |  Gun Pitch: {_currentPitch:F1} deg (-6 to +16)  |  Muzzle: ({_muzzle?.GlobalPosition.X ?? 0:F2}, {_muzzle?.GlobalPosition.Y ?? 0:F2}, {_muzzle?.GlobalPosition.Z ?? 0:F2})";
    }

    private static StyleBoxFlat PanelStyle() => new()
    {
        BgColor = new Color(0.06f, 0.08f, 0.07f, 0.92f),
        BorderColor = new Color("46533e"),
        BorderWidthBottom = 1,
        BorderWidthTop = 1,
        BorderWidthLeft = 1,
        BorderWidthRight = 1,
        CornerRadiusBottomLeft = 5,
        CornerRadiusBottomRight = 5,
        CornerRadiusTopLeft = 5,
        CornerRadiusTopRight = 5
    };
}
