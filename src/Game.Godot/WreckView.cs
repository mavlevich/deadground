using DeadGround.Engine;
using Godot;

namespace DeadGround.Client;

internal enum WreckDamageArchetype : byte
{
    Immobilized = 0,
    InternalFire = 1,
    CatastrophicCookOff = 2
}

internal sealed class WreckView
{
    private static Shader? s_wreckShader;
    private static ShaderMaterial? s_defaultWreckMaterial;

    private static readonly StringName WreckSeedParam = "wreck_seed";
    private static readonly StringName CharAmountParam = "char_amount";
    private static readonly StringName EmberIntensityParam = "ember_intensity";
    private static readonly StringName RemnantPaintParam = "remnant_paint";

    public WreckId Id
    {
        get => _id;
        set
        {
            if (_id == value) return;
            _id = value;
            if (!_hasArchetypeOverride)
            {
                _archetype = ResolveArchetype(value);
            }
            _seed = ComputeSeed(value);
            _charAmount = ComputeCharAmount(_archetype, _seed);
            ApplyArchetypePoseAndShaderParams();
        }
    }

    public Node3D Root { get; } = new();
    internal Node3D Model { get; }
    internal string? UnitId { get; }
    internal bool HasVehicleModel { get; }
    internal int ActiveLod => _activeLod;
    internal WreckDamageArchetype Archetype => _archetype;
    internal float CharAmount => _charAmount;
    internal float AppliedEmberIntensity => _appliedEmber;
    internal ShaderMaterial WreckMaterial => _wreckMaterial;
    public int DestructionTick { get; set; }
    public bool IsSmoking => _smokeEmitter is not null && _smokeEmitter.Emitting;
    public bool IsBurning => _fireEmitter is not null && _fireEmitter.Emitting;
    public int ActiveEmitterCount => (IsSmoking ? 1 : 0) + (IsBurning ? 1 : 0);

    public const float FireDurationSeconds = 8.0f;
    public const float CookOffFireDurationSeconds = 11.5f;
    public const float SmokeDurationSeconds = 45.0f;

    private readonly VehicleVisual? _visual;
    private readonly ShaderMaterial _wreckMaterial;
    private readonly Node3D?[]? _turretNodes;
    private readonly Vector3[]? _turretBindPositions;
    private readonly Node3D?[]? _gunPitchNodes;
    private readonly List<GeometryInstance3D>?[]? _lodGeoms;
    private readonly GeometryInstance3D? _placeholderGeom;
    private readonly Vector3 _remnantPaint;
    private readonly bool _isHelicopter;
    private GpuParticles3D? _fireEmitter;
    private GpuParticles3D? _emberEmitter;
    private GpuParticles3D? _smokeEmitter;
    private WreckId _id;
    private WreckDamageArchetype _archetype;
    private bool _hasArchetypeOverride;
    private float _seed;
    private float _charAmount;
    private float _appliedEmber = -1f;
    private int _activeLod;
    private float _hullHeading;
    private float _turretYaw;

    internal static ShaderMaterial CreateWreckPbrMaterial()
    {
        s_wreckShader ??= GD.Load<Shader>("res://VehicleWreckPbr.gdshader");
        ShaderMaterial mat = new() { Shader = s_wreckShader };
        mat.SetShaderParameter("fog_enabled", false);
        mat.SetShaderParameter("map_size", new Vector2(5000f, 5000f));
        return mat;
    }

    private static ShaderMaterial DefaultWreckMaterial => s_defaultWreckMaterial ??= CreateWreckPbrMaterial();

    internal static WreckDamageArchetype ResolveArchetype(WreckId id)
    {
        if (id.Value == 0) return WreckDamageArchetype.InternalFire;
        uint h = MixHash(id.Value);
        uint bucket = h % 100u;
        if (bucket < 35u) return WreckDamageArchetype.Immobilized;
        if (bucket < 80u) return WreckDamageArchetype.InternalFire;
        return WreckDamageArchetype.CatastrophicCookOff;
    }

    private static uint MixHash(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }

    private static float ComputeSeed(WreckId id)
    {
        uint h = MixHash(id.Value == 0 ? 17u : id.Value * 2654435761u);
        return (h & 0xFFFFu) / 65535.0f;
    }

    private static float ComputeCharAmount(WreckDamageArchetype archetype, float seed) => archetype switch
    {
        WreckDamageArchetype.Immobilized => 0.36f + seed * 0.16f,
        WreckDamageArchetype.InternalFire => 0.74f + seed * 0.12f,
        WreckDamageArchetype.CatastrophicCookOff => 0.90f + seed * 0.08f,
        _ => 0.76f
    };

    private static Vector3 ResolveRemnantPaint(string? unitId, string? faction)
    {
        // True linear RGB values matching authored sRGB military paints (#404736 US MERDC, #555739 Soviet 4BO)
        // slightly darkened and desaturated from battlefield dust and heat.
        if (string.Equals(faction, "us", StringComparison.OrdinalIgnoreCase) ||
            (unitId is not null && (unitId.Contains("m60", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("m113", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("m577", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("m151", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("m812", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("ch47", StringComparison.OrdinalIgnoreCase))))
        {
            return new Vector3(0.052f, 0.064f, 0.036f);
        }

        if (string.Equals(faction, "soviet", StringComparison.OrdinalIgnoreCase) ||
            (unitId is not null && (unitId.Contains("t62", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("btr", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("brdm", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("bm21", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("pmp", StringComparison.OrdinalIgnoreCase) ||
                                    unitId.Contains("strela", StringComparison.OrdinalIgnoreCase))))
        {
            return new Vector3(0.088f, 0.092f, 0.040f);
        }

        return new Vector3(0.068f, 0.072f, 0.046f);
    }

    public WreckView(ushort definition = 0, float? initialCameraSize = null)
        : this(UnitViewSet.GetDefaultUnitId(definition), initialCameraSize: initialCameraSize) { }

    public WreckView(
        string? unitId,
        string? faction = null,
        float? initialCameraSize = null,
        ShaderMaterial? sharedMaterial = null,
        WreckId wreckId = default,
        WreckDamageArchetype? archetypeOverride = null)
    {
        UnitId = unitId;
        _wreckMaterial = sharedMaterial ?? DefaultWreckMaterial;
        _id = wreckId;
        _hasArchetypeOverride = archetypeOverride.HasValue;
        _archetype = archetypeOverride ?? ResolveArchetype(wreckId);
        _seed = ComputeSeed(wreckId);
        _charAmount = ComputeCharAmount(_archetype, _seed);
        _remnantPaint = ResolveRemnantPaint(unitId, faction);
        _isHelicopter = unitId is not null && unitId.Contains("ch47", StringComparison.OrdinalIgnoreCase);

        _visual = VehicleVisualCatalog.InstantiateVisual(unitId, faction, initialCameraSize);
        HasVehicleModel = _visual is not null;

        if (_visual is not null)
        {
            Model = _visual.Root;
            _activeLod = _visual.ActiveLod;
            _turretNodes = new Node3D?[_visual.LodCount];
            _turretBindPositions = new Vector3[_visual.LodCount];
            _gunPitchNodes = new Node3D?[_visual.LodCount];
            _lodGeoms = new List<GeometryInstance3D>?[_visual.LodCount];

            Node3D initialNode = _visual.GetOrCreateLod(_activeLod);
            InitializeLod(_activeLod, initialNode);
        }
        else
        {
            MeshInstance3D box = new()
            {
                Name = "PlaceholderWreck",
                Mesh = new BoxMesh { Size = new Vector3(2.5f, 1.2f, 4.5f) },
                MaterialOverride = _wreckMaterial
            };
            _placeholderGeom = box;
            Model = box;
            ApplyShaderParamsToGeometry(box, ember: 0f);
        }

        Root.AddChild(Model);
        ApplyHullPose();
    }

    internal void SetArchetypeOverride(WreckDamageArchetype archetype)
    {
        _hasArchetypeOverride = true;
        _archetype = archetype;
        _charAmount = ComputeCharAmount(_archetype, _seed);
        ApplyArchetypePoseAndShaderParams();
    }

    internal bool WantsFire(float ageSeconds)
    {
        if (ageSeconds < 0f) return false;
        return _archetype switch
        {
            WreckDamageArchetype.Immobilized => false,
            WreckDamageArchetype.CatastrophicCookOff => ageSeconds < CookOffFireDurationSeconds,
            _ => ageSeconds < FireDurationSeconds
        };
    }

    internal float ComputeTargetEmber(float ageSeconds)
    {
        if (DestructionTick == 0 || ageSeconds < 0f || ageSeconds >= SmokeDurationSeconds)
            return 0f;

        return _archetype switch
        {
            WreckDamageArchetype.Immobilized => 0f,
            WreckDamageArchetype.InternalFire => ageSeconds >= 24.0f
                ? 0f
                : 1.15f * MathF.Pow(1f - ageSeconds / 24.0f, 1.45f),
            WreckDamageArchetype.CatastrophicCookOff => ageSeconds >= 30.0f
                ? 0f
                : 1.65f * MathF.Pow(1f - ageSeconds / 30.0f, 1.25f),
            _ => 0f
        };
    }

    internal void PrewarmShowcaseEffects()
    {
        if (_fireEmitter is not null)
        {
            _fireEmitter.Preprocess = 1.8f;
            _fireEmitter.Restart();
        }
        if (_emberEmitter is not null)
        {
            _emberEmitter.Preprocess = 1.8f;
            _emberEmitter.Restart();
        }
        if (_smokeEmitter is not null)
        {
            _smokeEmitter.Preprocess = 5.2f;
            _smokeEmitter.Restart();
        }
    }

    internal void SetShowcaseEmber(float emberIntensity)
    {
        float clamped = Mathf.Clamp(emberIntensity, 0f, 2.0f);
        _appliedEmber = clamped;
        PushEmberToActiveGeoms(clamped);
    }

    internal bool IsLodLoaded(int index) => _visual is not null && _visual.IsLoaded(index);

    internal Node3D? GetLod(int index) => _visual?.GetLoadedLod(index);

    public void Update(WreckObservation wreck, float groundY)
    {
        _hullHeading = wreck.HullHeading;
        _turretYaw = wreck.TurretYaw;
        Root.Position = new Vector3(wreck.Position.X, groundY, wreck.Position.Y);
        ApplyHullPose();
        ApplyTurretPose(_activeLod);
    }

    internal bool UpdateLod(float cameraSize)
    {
        int unlimited = int.MaxValue;
        return UpdateLod(cameraSize, ref unlimited);
    }

    internal bool UpdateLod(float cameraSize, ref int remainingInstantiations)
    {
        if (_visual is null || _turretNodes is null) return false;

        int targetLod = VehicleLod.SelectNextLod(cameraSize, _activeLod, _visual.LodCount);
        if (targetLod == _activeLod) return false;

        bool firstLoad = !_visual.IsLoaded(targetLod);
        if (firstLoad)
        {
            if (remainingInstantiations <= 0) return false;
            remainingInstantiations--;
        }

        _visual.SwitchLod(targetLod, out Node3D next);
        _activeLod = targetLod;
        if (firstLoad)
        {
            InitializeLod(targetLod, next);
        }
        else if (_appliedEmber >= 0f)
        {
            PushEmberToActiveGeoms(_appliedEmber);
        }

        ApplyTurretPose(targetLod);
        return true;
    }

    internal void UpdateEffects(float ageSeconds, bool allowEffects)
    {
        bool allowFire = allowEffects && WantsFire(ageSeconds);
        bool allowSmoke = allowEffects && ageSeconds >= 0f && ageSeconds < SmokeDurationSeconds;
        UpdateEffects(ageSeconds, allowFire, allowSmoke);
    }

    internal void UpdateEffects(float ageSeconds, bool allowFire, bool allowSmoke)
    {
        float targetEmber = ComputeTargetEmber(ageSeconds);
        if (MathF.Abs(targetEmber - _appliedEmber) > 0.02f || (targetEmber <= 0.001f && _appliedEmber > 0.001f))
        {
            _appliedEmber = targetEmber;
            PushEmberToActiveGeoms(targetEmber);
        }

        if (ageSeconds >= SmokeDurationSeconds || ageSeconds < 0f)
        {
            if (_fireEmitter is not null && _fireEmitter.Emitting) _fireEmitter.Emitting = false;
            if (_emberEmitter is not null && _emberEmitter.Emitting) _emberEmitter.Emitting = false;
            if (_smokeEmitter is not null && _smokeEmitter.Emitting) _smokeEmitter.Emitting = false;
            if (ageSeconds >= SmokeDurationSeconds)
            {
                if (_fireEmitter is not null)
                {
                    Root.RemoveChild(_fireEmitter);
                    _fireEmitter.QueueFree();
                    _fireEmitter = null;
                    _emberEmitter = null;
                }
                if (_smokeEmitter is not null)
                {
                    Root.RemoveChild(_smokeEmitter);
                    _smokeEmitter.QueueFree();
                    _smokeEmitter = null;
                }
            }
            return;
        }

        bool effectiveFire = allowFire && WantsFire(ageSeconds);
        if (effectiveFire)
        {
            if (_fireEmitter is null)
            {
                bool cookOff = _archetype == WreckDamageArchetype.CatastrophicCookOff;
                _fireEmitter = cookOff
                    ? ParticleEffects.CreateWreckCookOffFire()
                    : ParticleEffects.CreateWreckFire();
                _fireEmitter.Position = cookOff
                    ? new Vector3(0f, 1.88f, -0.05f)
                    : new Vector3(0f, 1.78f, 0.36f);
                _emberEmitter = ParticleEffects.CreateWreckEmbers(cookOff);
                _fireEmitter.AddChild(_emberEmitter);
                Root.AddChild(_fireEmitter);
            }
            if (!_fireEmitter.Emitting) _fireEmitter.Emitting = true;
            if (_emberEmitter is not null && !_emberEmitter.Emitting) _emberEmitter.Emitting = true;
        }
        else
        {
            if (_fireEmitter is not null && _fireEmitter.Emitting) _fireEmitter.Emitting = false;
            if (_emberEmitter is not null && _emberEmitter.Emitting) _emberEmitter.Emitting = false;
        }

        if (allowSmoke)
        {
            if (_smokeEmitter is null)
            {
                _smokeEmitter = _archetype switch
                {
                    WreckDamageArchetype.Immobilized => ParticleEffects.CreateWreckLightSmoke(),
                    WreckDamageArchetype.CatastrophicCookOff => ParticleEffects.CreateWreckCookOffSmoke(),
                    _ => ParticleEffects.CreateWreckSmoke()
                };
                _smokeEmitter.Position = _archetype switch
                {
                    WreckDamageArchetype.CatastrophicCookOff => new Vector3(0f, 2.30f, -0.05f),
                    WreckDamageArchetype.Immobilized => new Vector3(0f, 1.62f, 0.72f),
                    _ => new Vector3(0f, 1.96f, 0.36f)
                };
                Root.AddChild(_smokeEmitter);
            }
            if (!_smokeEmitter.Emitting) _smokeEmitter.Emitting = true;
        }
        else if (_smokeEmitter is not null && _smokeEmitter.Emitting)
        {
            _smokeEmitter.Emitting = false;
        }
    }

    internal void ClearEffects()
    {
        DestructionTick = 0;
        _appliedEmber = 0f;
        PushEmberToActiveGeoms(0f);
        if (_fireEmitter is not null)
        {
            Root.RemoveChild(_fireEmitter);
            _fireEmitter.QueueFree();
            _fireEmitter = null;
            _emberEmitter = null;
        }
        if (_smokeEmitter is not null)
        {
            Root.RemoveChild(_smokeEmitter);
            _smokeEmitter.QueueFree();
            _smokeEmitter = null;
        }
    }

    private void InitializeLod(int lodIndex, Node3D lodNode)
    {
        List<GeometryInstance3D> geoms = [];
        ApplyCharredMaterial(lodNode, _wreckMaterial, geoms);
        _lodGeoms![lodIndex] = geoms;

        Node3D? turret = lodNode.FindChild("TurretYaw", recursive: true, owned: false) as Node3D;
        _turretNodes![lodIndex] = turret;
        if (turret is not null)
        {
            _turretBindPositions![lodIndex] = turret.Position;
        }
        _gunPitchNodes![lodIndex] = lodNode.FindChild("GunPitch", recursive: true, owned: false) as Node3D;

        float ember = _appliedEmber >= 0f ? _appliedEmber : 0f;
        for (int i = 0; i < geoms.Count; i++)
        {
            ApplyShaderParamsToGeometry(geoms[i], ember);
        }
        ApplyTurretPose(lodIndex);
    }

    private void ApplyArchetypePoseAndShaderParams()
    {
        float ember = _appliedEmber >= 0f ? _appliedEmber : 0f;
        if (_lodGeoms is not null)
        {
            for (int lod = 0; lod < _lodGeoms.Length; lod++)
            {
                List<GeometryInstance3D>? geoms = _lodGeoms[lod];
                if (geoms is null) continue;
                for (int i = 0; i < geoms.Count; i++)
                {
                    ApplyShaderParamsToGeometry(geoms[i], ember);
                }
                ApplyTurretPose(lod);
            }
        }
        else if (_placeholderGeom is not null)
        {
            ApplyShaderParamsToGeometry(_placeholderGeom, ember);
        }

        ApplyHullPose();
    }

    private void ApplyShaderParamsToGeometry(GeometryInstance3D geom, float ember)
    {
        geom.SetInstanceShaderParameter(WreckSeedParam, _seed);
        geom.SetInstanceShaderParameter(CharAmountParam, _charAmount);
        geom.SetInstanceShaderParameter(EmberIntensityParam, ember);
        geom.SetInstanceShaderParameter(RemnantPaintParam, _remnantPaint);
    }

    private void PushEmberToActiveGeoms(float ember)
    {
        if (_lodGeoms is not null)
        {
            List<GeometryInstance3D>? geoms = _lodGeoms[_activeLod];
            if (geoms is not null)
            {
                for (int i = 0; i < geoms.Count; i++)
                {
                    geoms[i].SetInstanceShaderParameter(EmberIntensityParam, ember);
                }
            }
        }
        else if (_placeholderGeom is not null)
        {
            _placeholderGeom.SetInstanceShaderParameter(EmberIntensityParam, ember);
        }
    }

    private void ApplyHullPose()
    {
        float sideSign = (_seed >= 0.5f) ? 1f : -1f;
        float rollDeg = _archetype switch
        {
            WreckDamageArchetype.Immobilized => sideSign * (2.6f + _seed * 2.2f),
            WreckDamageArchetype.InternalFire => sideSign * (1.4f + _seed * 1.8f),
            WreckDamageArchetype.CatastrophicCookOff => sideSign * (3.0f + _seed * 2.4f),
            _ => 0f
        };
        float pitchDeg = _archetype == WreckDamageArchetype.CatastrophicCookOff ? -2.2f : -1.2f;
        // Preserve exact Model.Rotation.Y = _hullHeading for yaw checks while giving subtle blown-suspension list.
        Model.Rotation = new Vector3(Mathf.DegToRad(pitchDeg), _hullHeading, Mathf.DegToRad(rollDeg));
    }

    private void ApplyTurretPose(int lodIndex)
    {
        if (_turretNodes is null || _turretBindPositions is null || _gunPitchNodes is null)
            return;

        Node3D? turret = _turretNodes[lodIndex];
        if (turret is not null)
        {
            float relYaw = Mathf.Wrap(_turretYaw - _hullHeading, -Mathf.Pi, Mathf.Pi);
            Vector3 bindPos = _turretBindPositions[lodIndex];
            if (_archetype == WreckDamageArchetype.CatastrophicCookOff && !_isHelicopter)
            {
                // Ammo rack detonation blows the turret slightly off the ring and cants it sharply.
                float dirAngle = _seed * Mathf.Tau;
                float shift = 0.36f + (_seed * 0.18f);
                float tiltSign = (_seed >= 0.5f) ? 1f : -1f;
                turret.Position = bindPos + new Vector3(
                    MathF.Cos(dirAngle) * shift,
                    0.06f,
                    MathF.Sin(dirAngle) * shift * 0.85f);
                turret.Rotation = new Vector3(
                    Mathf.DegToRad(15f + _seed * 8f),
                    relYaw + tiltSign * Mathf.DegToRad(18f + _seed * 14f),
                    tiltSign * Mathf.DegToRad(14f + _seed * 9f));
            }
            else
            {
                turret.Position = bindPos;
                turret.Rotation = new Vector3(0f, relYaw, 0f);
            }
        }

        Node3D? gunPitch = _gunPitchNodes[lodIndex];
        if (gunPitch is not null && !_isHelicopter)
        {
            float droopDeg = _archetype switch
            {
                WreckDamageArchetype.Immobilized => -(5.0f + _seed * 3.0f),
                WreckDamageArchetype.InternalFire => -(3.5f + _seed * 2.5f),
                WreckDamageArchetype.CatastrophicCookOff => 6.0f + _seed * 8.0f,
                _ => -4.0f
            };
            gunPitch.Rotation = new Vector3(Mathf.DegToRad(droopDeg), 0f, 0f);
        }
    }

    internal static void ApplyCharredMaterial(Node node, Material material, List<GeometryInstance3D>? collectedGeoms = null)
    {
        // Hide flight rotor blur discs and open-top vehicle crew meshes on wrecks.
        string name = node.Name.ToString();
        if (name == "FrontRotorBlur" || name == "RearRotorBlur" ||
            name == "MainRotorBlur" || name == "TailRotorBlur" ||
            name.StartsWith("Crew", StringComparison.Ordinal))
        {
            if (node is Node3D hiddenNode)
            {
                hiddenNode.Visible = false;
            }
            if (node is GeometryInstance3D hiddenGeom)
            {
                hiddenGeom.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
            return;
        }

        if (node is Node3D partNode)
        {
            if (name == "FrontRotor" || name == "MainRotor")
            {
                partNode.Rotation = new Vector3(Mathf.DegToRad(9f), Mathf.DegToRad(18f), Mathf.DegToRad(-7f));
            }
            else if (name == "RearRotor" || name == "TailRotor")
            {
                partNode.Rotation = new Vector3(Mathf.DegToRad(-11f), Mathf.DegToRad(-24f), Mathf.DegToRad(8f));
            }
            else if (name == "RearRamp")
            {
                partNode.Rotation = new Vector3(Mathf.DegToRad(26f), 0f, 0f);
            }
            else if (name == "RearDoorLeft")
            {
                partNode.Rotation = new Vector3(0f, Mathf.DegToRad(-52f), 0f);
            }
            else if (name == "RearDoorRight")
            {
                partNode.Rotation = new Vector3(0f, Mathf.DegToRad(38f), 0f);
            }
        }

        if (node is GeometryInstance3D geom)
        {
            bool isDecalOrMarking = name.Contains("Marking", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Decal", StringComparison.OrdinalIgnoreCase);
            if (isDecalOrMarking)
            {
                // Markings burn off or get obscured on wrecks and should never cast shadow-pass draw calls.
                geom.Visible = false;
                geom.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                return;
            }

            if (name.Contains("Antenna", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Optic", StringComparison.OrdinalIgnoreCase))
            {
                geom.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }

            geom.MaterialOverride = material;
            collectedGeoms?.Add(geom);
        }

        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            ApplyCharredMaterial(node.GetChild(i), material, collectedGeoms);
        }
    }
}
