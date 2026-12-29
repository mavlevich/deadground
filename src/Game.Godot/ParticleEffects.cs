using Godot;

namespace DeadGround.Client;

// Shared procedural particle systems and sculpted volumetric cloud atlases for
// vehicles, direct-fire weapons, and indirect-fire rocket artillery.
// Everything is generated deterministically in code with zero external texture files.
internal static class ParticleEffects
{
    internal const float VisibilityHalfExtent = 25f;

    // Active sun lighting synced from EnvironmentProfile (defaults match cool_clear_day).
    private static readonly Vector3 DefaultSunDir = new Vector3(0.46f, 0.74f, 0.49f).Normalized();
    private static Vector3 _activeSunDir = DefaultSunDir;
    private static Vector3 _activeSunColor = new(1.06f, 1.00f, 0.91f);
    private static Vector3 _activeShadowColor = new(0.28f, 0.32f, 0.39f);

    internal static Vector3 ActiveSunDir => _activeSunDir;
    internal static Vector3 ActiveSunColorLinear => _activeSunColor;
    internal static Vector3 ActiveShadowColorLinear => _activeShadowColor;

    internal readonly struct CraterDecalTextures(Texture2D albedo, Texture2D normal, Texture2D orm)
    {
        public Texture2D Albedo { get; } = albedo;
        public Texture2D Normal { get; } = normal;
        public Texture2D Orm { get; } = orm;
    }

    internal const int CraterDecalVariantCount = 4;

    private static Texture2D? _softDot;
    private static Texture2D? _cloudPuff;
    private static Texture2D? _sculptedPuffAtlas;
    private static Texture2D? _clodAtlas;
    private static Texture2D? _hotGlow;
    private static Texture2D? _craterTexture;
    private static CraterDecalTextures[]? _craterDecalVariants;

    private static QuadMesh? _drawPass;
    private static QuadMesh? _litCloudDrawPass;
    private static QuadMesh? _litDebrisDrawPass;
    private static QuadMesh? _ejectaJetDrawPass;
    private static QuadMesh? _additiveFireDrawPass;
    private static QuadMesh? _wreckFlameDrawPass;
    private static QuadMesh? _additiveSparkDrawPass;
    private static QuadMesh? _waterWakeDrawPass;
    private static QuadMesh? _waterSplashDrawPass;
    private static ParticleProcessMaterial? _waterSplashPlumeProcess;
    private static ParticleProcessMaterial? _waterSplashSprayProcess;
    private static ParticleProcessMaterial? _concreteCollapseDustProcess;
    private static CurveTexture? _waterWakeSize;
    private static GradientTexture1D? _waterWakeColor;

    private static ParticleProcessMaterial? _blastDustProcess;
    private static ParticleProcessMaterial? _barrelSmokeProcess;
    private static ParticleProcessMaterial? _wreckFireProcess;
    private static ParticleProcessMaterial? _wreckCookOffFireProcess;
    private static ParticleProcessMaterial? _wreckEmbersProcess;
    private static ParticleProcessMaterial? _wreckCookOffEmbersProcess;
    private static ParticleProcessMaterial? _wreckSmokeProcess;
    private static ParticleProcessMaterial? _wreckCookOffSmokeProcess;
    private static ParticleProcessMaterial? _wreckLightSmokeProcess;
    private static ParticleProcessMaterial? _rocketBackblastProcess;
    private static ParticleProcessMaterial? _rpgBackblastProcess;
    private static ParticleProcessMaterial? _rocketLaunchGroundBankProcess;
    private static ParticleProcessMaterial? _rocketContrailProcess;
    private static ParticleProcessMaterial? _rpgContrailProcess;
    private static ParticleProcessMaterial? _heatImpactSmokeProcess;
    private static ParticleProcessMaterial? _heatImpactSparksProcess;
    private static ParticleProcessMaterial? _artilleryFireballProcess;
    private static ParticleProcessMaterial? _artillerySparksProcess;
    private static ParticleProcessMaterial? _artilleryDirtPlumeProcess;
    private static ParticleProcessMaterial? _artilleryDebrisProcess;
    private static ParticleProcessMaterial? _artilleryEjectaJetsProcess;
    private static ParticleProcessMaterial? _artilleryGroundDustRingProcess;
    private static ParticleProcessMaterial? _impactSparksProcess;
    private static ParticleProcessMaterial? _samContrailProcess;
    private static ParticleProcessMaterial? _flareSmokeTrailProcess;
    private static ParticleProcessMaterial? _airburstSmokeProcess;
    private static ParticleProcessMaterial? _airburstShrapnelProcess;

    private static CurveTexture? _movementDustSize;
    private static CurveTexture? _wreckFlameTaperSize;
    private static CurveTexture? _wreckSmokeSize;
    private static GradientTexture1D? _movementDustColor;
    private static GradientTexture1D? _wreckFireColor;
    private static GradientTexture1D? _wreckCookOffFireColor;
    private static GradientTexture1D? _wreckSmokeColor;
    private static GradientTexture1D? _wreckCookOffSmokeColor;
    private static GradientTexture1D? _wreckLightSmokeColor;

    internal static Texture2D SoftDot => _softDot ??= CreateSoftDot();
    internal static Texture2D CloudPuff => _cloudPuff ??= CreateCloudPuffTexture();
    internal static Texture2D SculptedPuffAtlas => _sculptedPuffAtlas ??= CreateSculptedPuffAtlas();
    internal static Texture2D ClodAtlas => _clodAtlas ??= CreateClodAtlas();
    internal static Texture2D HotGlow => _hotGlow ??= CreateHotGlowTexture();
    internal static Texture2D CraterTexture => _craterTexture ??= CreateCraterTexture();
    internal static CraterDecalTextures[] CraterDecalVariants => _craterDecalVariants ??= CreateCraterDecalVariants();

    internal static QuadMesh DrawPass => _drawPass ??= CreateDrawPass();
    internal static QuadMesh LitCloudDrawPass => _litCloudDrawPass ??= CreateLitCloudDrawPass();
    internal static QuadMesh LitDebrisDrawPass => _litDebrisDrawPass ??= CreateLitDebrisDrawPass();
    internal static QuadMesh EjectaJetDrawPass => _ejectaJetDrawPass ??= CreateEjectaJetDrawPass();
    internal static QuadMesh AdditiveFireDrawPass => _additiveFireDrawPass ??= CreateAdditiveFireDrawPass();
    internal static QuadMesh WreckFlameDrawPass => _wreckFlameDrawPass ??= CreateWreckFlameDrawPass();
    internal static QuadMesh AdditiveSparkDrawPass => _additiveSparkDrawPass ??= CreateAdditiveSparkDrawPass();

    // 4-variant scorched earth crater decal shader with deterministic per-position tile selection.
    internal static ShaderMaterial CreateCraterMaterial()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, depth_draw_never, cull_disabled;
uniform sampler2D crater_atlas : source_color, filter_linear_mipmap;
varying float v_tile;
void vertex() {
    v_tile = floor(fract(sin(dot(MODEL_MATRIX[3].xz, vec2(19.19, 73.37))) * 43758.5453) * 4.0);
}
void fragment() {
    float cx = mod(v_tile, 2.0);
    float cy = floor(v_tile * 0.5);
    vec2 uv = (vec2(cx, cy) + clamp(UV, 0.01, 0.99)) * 0.5;
    vec4 tex = texture(crater_atlas, uv);
    ALBEDO = tex.rgb;
    ALPHA = tex.a;
}
"""
        };
        ShaderMaterial mat = new() { Shader = shader };
        mat.SetShaderParameter("crater_atlas", CraterTexture);
        return mat;
    }

    // Harmonizes shared unshaded smoke, dust, and ejecta particle shaders with the active EnvironmentProfile.
    // Called only on profile load or weather switch (zero per-frame overhead).
    internal static void ApplyEnvironment(EnvironmentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        Basis sunBasis = Basis.FromEuler(new Vector3(
            Mathf.DegToRad(profile.Sun.Pitch),
            Mathf.DegToRad(profile.Sun.Yaw),
            0f));
        Vector3 sunDir = sunBasis.Z.Normalized();
        if (sunDir.Y < 0.14f)
        {
            sunDir = new Vector3(sunDir.X, 0.32f, sunDir.Z).Normalized();
        }
        _activeSunDir = sunDir;

        Color sunSrgb = EnvironmentProfile.TryParseHexColor(profile.Sun.ColorHex, out Color parsedSun)
            ? parsedSun
            : new Color(1.0f, 0.96f, 0.89f);
        Color ambientSrgb = EnvironmentProfile.TryParseHexColor(profile.Ambient.ColorHex, out Color parsedAmbient)
            ? parsedAmbient
            : new Color(0.55f, 0.62f, 0.72f);
        Color skySrgb = EnvironmentProfile.TryParseHexColor(profile.Sky.SkyHorizonColorHex, out Color parsedSky)
            ? parsedSky
            : new Color(0.62f, 0.69f, 0.76f);

        Color sunLin = sunSrgb.SrgbToLinear();
        Color ambientLin = ambientSrgb.SrgbToLinear();
        Color skyLin = skySrgb.SrgbToLinear();

        float sunEnergy = Math.Clamp(profile.Sun.Energy, 0.08f, 1.55f);
        float keyScale = Math.Clamp(0.24f + sunEnergy * 0.76f, 0.22f, 1.25f);
        _activeSunColor = new Vector3(
            Math.Clamp(sunLin.R * keyScale * 1.12f, 0.12f, 1.38f),
            Math.Clamp(sunLin.G * keyScale * 1.10f, 0.13f, 1.32f),
            Math.Clamp(sunLin.B * keyScale * 1.08f, 0.14f, 1.28f));

        float ambEnergy = Math.Clamp(profile.Ambient.Energy, 0.12f, 1.20f);
        float shadowScale = Math.Clamp(0.26f + ambEnergy * 0.56f, 0.12f, 0.86f);
        Color shadowMix = ambientLin.Lerp(skyLin, 0.34f);
        _activeShadowColor = new Vector3(
            Math.Clamp(shadowMix.R * shadowScale, 0.05f, 0.52f),
            Math.Clamp(shadowMix.G * shadowScale, 0.06f, 0.54f),
            Math.Clamp(shadowMix.B * shadowScale, 0.08f, 0.58f));

        if (_litCloudDrawPass?.Material is ShaderMaterial litCloudMat)
        {
            ApplyEnvironmentToLitSmokeMaterial(litCloudMat);
        }
        if (_ejectaJetDrawPass?.Material is ShaderMaterial ejectaMat)
        {
            ejectaMat.SetShaderParameter("sun_dir", _activeSunDir);
        }
    }

    internal static void ApplyEnvironmentToLitSmokeMaterial(ShaderMaterial? mat)
    {
        if (mat is null) return;
        mat.SetShaderParameter("sun_dir", _activeSunDir);
        mat.SetShaderParameter("sun_color", _activeSunColor);
        mat.SetShaderParameter("shadow_color", _activeShadowColor);
    }

    // Shared sun-lit volumetric billboard material for standalone pooled smoke quads (zero depth-buffer reads).
    internal static ShaderMaterial CreateLitSmokeQuadMaterial(Color baseTint, float maxAlpha = 0.80f)
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, depth_draw_never, cull_disabled;
uniform sampler2D puff_atlas : filter_linear_mipmap;
uniform vec3 sun_dir = vec3(0.46, 0.74, 0.49);
uniform vec3 sun_color = vec3(1.06, 1.00, 0.91);
uniform vec3 shadow_color = vec3(0.28, 0.32, 0.39);
uniform vec4 tint = vec4(0.36, 0.34, 0.31, 0.72);
varying float v_tile;
void vertex() {
    mat4 mat_world = mat4(
        normalize(INV_VIEW_MATRIX[0]),
        normalize(INV_VIEW_MATRIX[1]),
        normalize(INV_VIEW_MATRIX[2]),
        MODEL_MATRIX[3]
    );
    vec3 scale_vec = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz)
    );
    mat_world[0] *= scale_vec.x;
    mat_world[1] *= scale_vec.y;
    mat_world[2] *= scale_vec.z;
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    // Deterministic tile index from world position so adjacent quads never stamp the same cloud
    v_tile = floor(fract(sin(dot(MODEL_MATRIX[3].xz, vec2(12.9898, 78.233))) * 43758.5453) * 16.0);
}
void fragment() {
    float col_idx = mod(v_tile, 4.0);
    float row_idx = floor(v_tile * 0.25);
    vec2 tile_uv = (vec2(col_idx, row_idx) + clamp(UV, 0.02, 0.98)) * 0.25;
    vec4 tex = texture(puff_atlas, tile_uv);
    vec2 n_xy = tex.rg * 2.0 - 1.0;
    float n_z = sqrt(max(0.06, 1.0 - dot(n_xy, n_xy)));
    vec3 n_world = normalize(
        INV_VIEW_MATRIX[0].xyz * n_xy.x +
        INV_VIEW_MATRIX[1].xyz * (-n_xy.y) +
        INV_VIEW_MATRIX[2].xyz * n_z
    );
    float ndl = dot(n_world, normalize(sun_dir)) * 0.5 + 0.5;
    vec3 lit = mix(shadow_color, sun_color, smoothstep(0.16, 0.88, ndl));
    lit *= mix(0.80, 1.05, ndl * (1.0 - tex.b * 0.28));

    vec2 p = UV * 2.0 - 1.0;
    float radial_soft = 1.0 - smoothstep(0.62, 0.98, length(p));

    ALBEDO = tint.rgb * lit;
    ALPHA = clamp(tex.a * tint.a * radial_soft, 0.0, 0.90);
}
"""
        };
        ShaderMaterial mat = new() { Shader = shader };
        mat.SetShaderParameter("puff_atlas", SculptedPuffAtlas);
        ApplyEnvironmentToLitSmokeMaterial(mat);
        mat.SetShaderParameter("tint", new Color(baseTint.R, baseTint.G, baseTint.B, maxAlpha));
        return mat;
    }

    // Ground dust thrown forward and sideways by the muzzle blast of a tank gun.
    internal static GpuParticles3D CreateBlastDust() => CreateEmitter(
        "MuzzleBlastDust",
        oneShot: true,
        amount: 52,
        lifetime: 2.6f,
        explosiveness: 0.92f,
        _blastDustProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.12f, -1f),
            Spread = 74f,
            InitialVelocityMin = 4.5f,
            InitialVelocityMax = 14.5f,
            DampingMin = 3.2f,
            DampingMax = 5.2f,
            Gravity = new Vector3(0.40f, 0.28f, 0.16f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -22f,
            AngularVelocityMax = 22f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 0.85f,
            TurbulenceNoiseScale = 3.2f,
            TurbulenceInfluenceMin = 0.06f,
            TurbulenceInfluenceMax = 0.16f,
            ScaleMin = 2.8f,
            ScaleMax = 5.8f,
            ScaleCurve = CreatePlumeScaleCurve(),
            ColorInitialRamp = CreateDustVariationRamp(),
            ColorRamp = Fade(new Color(0.66f, 0.59f, 0.47f, 0.86f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(1.4f, 0.10f, 0.8f),
        },
        DrawPass);

    // Pale grey cordite gun smoke drifting out of the muzzle after firing.
    internal static GpuParticles3D CreateBarrelSmoke() => CreateEmitter(
        "BarrelSmoke",
        oneShot: true,
        amount: 26,
        lifetime: 3.2f,
        explosiveness: 0.14f,
        _barrelSmokeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.42f, -0.58f),
            Spread = 24f,
            InitialVelocityMin = 0.7f,
            InitialVelocityMax = 2.4f,
            DampingMin = 0.8f,
            DampingMax = 1.4f,
            Gravity = new Vector3(0.32f, 0.30f, 0.12f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -18f,
            AngularVelocityMax = 18f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 0.65f,
            TurbulenceNoiseScale = 2.6f,
            TurbulenceInfluenceMin = 0.05f,
            TurbulenceInfluenceMax = 0.14f,
            ScaleMin = 1.3f,
            ScaleMax = 3.0f,
            ScaleCurve = Grow(0.26f),
            ColorRamp = Fade(new Color(0.72f, 0.71f, 0.68f, 0.60f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.14f,
        },
        DrawPass);

    // Dust kicked up by tracks or wheels while driving.
    internal static GpuParticles3D CreateMovementDust(Vector3 boxExtents) => CreateEmitter(
        "MovementDust",
        oneShot: false,
        amount: 64,
        lifetime: 2.2f,
        explosiveness: 0f,
        new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 45f,
            InitialVelocityMin = 0.4f,
            InitialVelocityMax = 1.2f,
            DampingMin = 0.6f,
            DampingMax = 1f,
            Gravity = new Vector3(0f, -0.15f, 0f),
            AngleMin = -180f,
            AngleMax = 180f,
            ScaleMin = 1.6f,
            ScaleMax = 2.8f,
            ScaleCurve = _movementDustSize ??= Grow(0.45f),
            ColorRamp = _movementDustColor ??= Fade(new Color(0.56f, 0.49f, 0.38f, 0.56f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = boxExtents,
        },
        DrawPass);

    private static QuadMesh WaterWakeDrawPass => _waterWakeDrawPass ??= BuildWaterWakeDrawPass();

    private static QuadMesh BuildWaterWakeDrawPass()
    {
        StandardMaterial3D mat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            AlbedoTexture = CloudPuff,
            RenderPriority = -55,
            NoDepthTest = false,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        };
        return new QuadMesh
        {
            Size = new Vector2(1.0f, 1.0f),
            Material = mat
        };
    }

    // Frothy surface foam wake and bow spray kicked up by swimming amphibious hulls (zero hint_depth_texture).
    internal static GpuParticles3D CreateWaterWake(Vector3 boxExtents) => CreateEmitter(
        "AmphibiousWaterWake",
        oneShot: false,
        amount: 42,
        lifetime: 1.9f,
        explosiveness: 0f,
        new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.0f, 1f),
            Spread = 36f,
            InitialVelocityMin = 0.35f,
            InitialVelocityMax = 1.05f,
            DampingMin = 0.75f,
            DampingMax = 1.35f,
            Gravity = new Vector3(0f, -0.02f, 0f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -14f,
            AngularVelocityMax = 14f,
            ScaleMin = 0.85f,
            ScaleMax = 1.85f,
            ScaleCurve = _waterWakeSize ??= Grow(0.40f),
            ColorRamp = _waterWakeColor ??= Fade(new Color(0.68f, 0.74f, 0.75f, 0.28f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = boxExtents,
        },
        WaterWakeDrawPass);

    private static QuadMesh WaterSplashDrawPass => _waterSplashDrawPass ??= BuildWaterSplashDrawPass();

    private static QuadMesh BuildWaterSplashDrawPass()
    {
        StandardMaterial3D mat = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel,
            DiffuseMode = BaseMaterial3D.DiffuseModeEnum.Lambert,
            Roughness = 0.85f,
            VertexColorUseAsAlbedo = true,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            AlbedoTexture = CloudPuff,
            RenderPriority = 0,
            NoDepthTest = false,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        };
        return new QuadMesh
        {
            Size = Vector2.One,
            Material = mat
        };
    }

    // Tall, cohesive aerated white-water geyser column kicked up by shells, rockets, or falling bridge spans hitting water.
    internal static GpuParticles3D CreateWaterSplashPlume() => CreateEmitter(
        "WaterSplashPlume",
        oneShot: true,
        amount: 52,
        lifetime: 1.75f,
        explosiveness: 0.88f,
        _waterSplashPlumeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 13f,
            InitialVelocityMin = 6.0f,
            InitialVelocityMax = 14.5f,
            DampingMin = 1.2f,
            DampingMax = 2.2f,
            Gravity = new Vector3(0f, -15.5f, 0f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -24f,
            AngularVelocityMax = 24f,
            ScaleMin = 2.4f,
            ScaleMax = 4.8f,
            ScaleCurve = Grow(0.42f),
            ColorRamp = Fade(new Color(0.84f, 0.89f, 0.90f, 0.62f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.95f,
        },
        WaterSplashDrawPass);

    // Dense low mist wall and frothy collar hugging the waterline around a water impact (zero sparse dot spray).
    internal static GpuParticles3D CreateWaterSplashSpray() => CreateEmitter(
        "WaterSplashSpray",
        oneShot: true,
        amount: 42,
        lifetime: 1.45f,
        explosiveness: 0.92f,
        _waterSplashSprayProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.38f, 0f),
            Spread = 52f,
            InitialVelocityMin = 1.6f,
            InitialVelocityMax = 4.8f,
            DampingMin = 2.4f,
            DampingMax = 3.8f,
            Gravity = new Vector3(0f, -9.5f, 0f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -28f,
            AngularVelocityMax = 28f,
            ScaleMin = 2.2f,
            ScaleMax = 4.4f,
            ScaleCurve = Grow(0.48f),
            ColorRamp = Fade(new Color(0.80f, 0.86f, 0.88f, 0.42f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Ring,
            EmissionRingRadius = 1.4f,
            EmissionRingInnerRadius = 0.35f,
            EmissionRingHeight = 0.20f,
            EmissionRingAxis = Vector3.Up,
        },
        WaterSplashDrawPass);

    // Wide rolling pale-grey pulverized concrete dust cloud billowing off fractured bridge piers and collapsing spans.
    internal static GpuParticles3D CreateConcreteCollapseDust() => CreateEmitter(
        "ConcreteCollapseDust",
        oneShot: true,
        amount: 46,
        lifetime: 5.8f,
        explosiveness: 0.86f,
        _concreteCollapseDustProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.55f, 0f),
            Spread = 78f,
            InitialVelocityMin = 1.8f,
            InitialVelocityMax = 6.2f,
            DampingMin = 2.4f,
            DampingMax = 4.2f,
            Gravity = new Vector3(0.35f, 0.42f, 0.25f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -18f,
            AngularVelocityMax = 18f,
            ScaleMin = 3.8f,
            ScaleMax = 7.6f,
            ScaleCurve = Grow(0.45f),
            ColorRamp = Fade(new Color(0.74f, 0.72f, 0.68f, 0.54f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 2.4f,
        },
        WaterSplashDrawPass,
        visibilityHalfExtent: 90f);

    // Vertically licking diesel/compartment flame tongues rising from engine deck and turret hatches.
    internal static GpuParticles3D CreateWreckFire() => CreateEmitter(
        "WreckFire",
        oneShot: false,
        amount: 24,
        lifetime: 0.72f,
        explosiveness: 0.0f,
        _wreckFireProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0.14f, 1f, 0.06f),
            Spread = 14f,
            InitialVelocityMin = 1.6f,
            InitialVelocityMax = 3.1f,
            DampingMin = 0.85f,
            DampingMax = 1.65f,
            Gravity = new Vector3(0.32f, 0.65f, 0.14f),
            ScaleMin = 0.95f,
            ScaleMax = 1.65f,
            ScaleCurve = _wreckFlameTaperSize ??= CreateFlameTaperCurve(),
            ColorRamp = _wreckFireColor ??= CreateFireRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.42f, 0.08f, 0.56f),
        },
        WreckFlameDrawPass);

    // Roaring vertical ammo cook-off torch jetting out of a breached turret ring.
    internal static GpuParticles3D CreateWreckCookOffFire() => CreateEmitter(
        "WreckCookOffFire",
        oneShot: false,
        amount: 34,
        lifetime: 0.82f,
        explosiveness: 0.0f,
        _wreckCookOffFireProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0.15f, 1f, 0.07f),
            Spread = 11f,
            InitialVelocityMin = 2.6f,
            InitialVelocityMax = 4.8f,
            DampingMin = 0.95f,
            DampingMax = 1.80f,
            Gravity = new Vector3(0.38f, 0.95f, 0.16f),
            ScaleMin = 1.25f,
            ScaleMax = 2.25f,
            ScaleCurve = _wreckFlameTaperSize ??= CreateFlameTaperCurve(),
            ColorRamp = _wreckCookOffFireColor ??= CreateExplosionFireRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.46f, 0.09f, 0.46f),
        },
        WreckFlameDrawPass);

    // Rising incandescent ember sparks drifting up into the black smoke column of a burning wreck.
    internal static GpuParticles3D CreateWreckEmbers(bool cookOff) => CreateEmitter(
        cookOff ? "WreckCookOffEmbers" : "WreckEmbers",
        oneShot: false,
        amount: cookOff ? 24 : 14,
        lifetime: cookOff ? 2.1f : 1.7f,
        explosiveness: 0.0f,
        cookOff
            ? (_wreckCookOffEmbersProcess ??= new ParticleProcessMaterial
            {
                ParticleFlagAlignY = true,
                Direction = new Vector3(0.18f, 1f, 0.08f),
                Spread = 28f,
                InitialVelocityMin = 2.8f,
                InitialVelocityMax = 6.2f,
                DampingMin = 0.45f,
                DampingMax = 1.10f,
                Gravity = new Vector3(0.85f, 0.95f, 0.34f),
                TurbulenceEnabled = true,
                TurbulenceNoiseStrength = 2.2f,
                TurbulenceNoiseScale = 3.2f,
                TurbulenceInfluenceMin = 0.10f,
                TurbulenceInfluenceMax = 0.28f,
                ScaleMin = 0.18f,
                ScaleMax = 0.36f,
                ScaleCurve = Shrink(0.18f),
                ColorRamp = CreateSparksRamp(),
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
                EmissionBoxExtents = new Vector3(0.50f, 0.12f, 0.50f),
            })
            : (_wreckEmbersProcess ??= new ParticleProcessMaterial
            {
                ParticleFlagAlignY = true,
                Direction = new Vector3(0.16f, 1f, 0.07f),
                Spread = 32f,
                InitialVelocityMin = 2.0f,
                InitialVelocityMax = 4.8f,
                DampingMin = 0.50f,
                DampingMax = 1.15f,
                Gravity = new Vector3(0.76f, 0.80f, 0.30f),
                TurbulenceEnabled = true,
                TurbulenceNoiseStrength = 1.9f,
                TurbulenceNoiseScale = 3.5f,
                TurbulenceInfluenceMin = 0.08f,
                TurbulenceInfluenceMax = 0.24f,
                ScaleMin = 0.14f,
                ScaleMax = 0.28f,
                ScaleCurve = Shrink(0.18f),
                ColorRamp = CreateSparksRamp(),
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
                EmissionBoxExtents = new Vector3(0.45f, 0.10f, 0.55f),
            }),
        AdditiveSparkDrawPass,
        visibilityHalfExtent: 30f);

    // Lighter curling dark-grey diesel smoke rising cleanly from an immobilized knocked-out engine deck.
    internal static GpuParticles3D CreateWreckLightSmoke() => CreateEmitter(
        "WreckLightSmoke",
        oneShot: false,
        amount: 22,
        lifetime: 4.4f,
        explosiveness: 0.0f,
        _wreckLightSmokeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0.16f, 1f, 0.07f),
            Spread = 14f,
            InitialVelocityMin = 1.2f,
            InitialVelocityMax = 2.2f,
            DampingMin = 0.30f,
            DampingMax = 0.56f,
            Gravity = new Vector3(0.62f, 0.52f, 0.26f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -14f,
            AngularVelocityMax = 14f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 0.90f,
            TurbulenceNoiseScale = 3.2f,
            TurbulenceInfluenceMin = 0.06f,
            TurbulenceInfluenceMax = 0.16f,
            ScaleMin = 1.15f,
            ScaleMax = 3.25f,
            ScaleCurve = _wreckSmokeSize ??= Grow(0.28f),
            ColorRamp = _wreckLightSmokeColor ??= CreateLightEngineSmokeRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.42f, 0.10f, 0.50f),
        },
        LitCloudDrawPass);

    // Heavy oily carbon-black turbulent smoke column rising from a burning armored vehicle with warm fire-lit base.
    internal static GpuParticles3D CreateWreckSmoke() => CreateEmitter(
        "WreckSmoke",
        oneShot: false,
        amount: 46,
        lifetime: 6.2f,
        explosiveness: 0.0f,
        _wreckSmokeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0.20f, 1f, 0.09f),
            Spread = 12f,
            InitialVelocityMin = 2.4f,
            InitialVelocityMax = 4.2f,
            DampingMin = 0.20f,
            DampingMax = 0.42f,
            Gravity = new Vector3(1.15f, 1.05f, 0.44f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -16f,
            AngularVelocityMax = 16f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.35f,
            TurbulenceNoiseScale = 3.4f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.22f,
            ScaleMin = 1.85f,
            ScaleMax = 6.4f,
            ScaleCurve = _wreckSmokeSize ??= Grow(0.28f),
            ColorInitialRamp = CreateSootVariationRamp(),
            ColorRamp = _wreckSmokeColor ??= CreateSmokeRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.54f, 0.14f, 0.68f),
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 48f);

    // Towering dense black petroleum & cordite smoke pillar marking a catastrophic ammunition cook-off.
    internal static GpuParticles3D CreateWreckCookOffSmoke() => CreateEmitter(
        "WreckCookOffSmoke",
        oneShot: false,
        amount: 54,
        lifetime: 7.0f,
        explosiveness: 0.0f,
        _wreckCookOffSmokeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0.20f, 1f, 0.09f),
            Spread = 11f,
            InitialVelocityMin = 3.0f,
            InitialVelocityMax = 5.2f,
            DampingMin = 0.18f,
            DampingMax = 0.38f,
            Gravity = new Vector3(1.35f, 1.32f, 0.52f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -18f,
            AngularVelocityMax = 18f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.48f,
            TurbulenceNoiseScale = 3.2f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.24f,
            ScaleMin = 2.15f,
            ScaleMax = 7.8f,
            ScaleCurve = _wreckSmokeSize ??= Grow(0.28f),
            ColorInitialRamp = CreateSootVariationRamp(),
            ColorRamp = _wreckCookOffSmokeColor ??= CreateCookOffSmokeRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.56f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 56f);

    // Violent downward-angled propellant backblast from BM-21 tubes lingering ~8.5s around the firing position.
    internal static GpuParticles3D CreateRocketBackblast() => CreateEmitter(
        "RocketBackblast",
        oneShot: true,
        amount: 48,
        lifetime: 8.5f,
        explosiveness: 0.92f,
        _rocketBackblastProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0f, 1f),
            Spread = 24f,
            InitialVelocityMin = 14f,
            InitialVelocityMax = 38f,
            DampingMin = 6.2f,
            DampingMax = 10.5f,
            Gravity = new Vector3(0.65f, 0.85f, 0.28f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -26f,
            AngularVelocityMax = 26f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.9f,
            TurbulenceNoiseScale = 3.8f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.24f,
            ScaleMin = 3.6f,
            ScaleMax = 11.5f,
            ScaleCurve = Grow(0.16f),
            ColorInitialRamp = CreateDustVariationRamp(),
            ColorRamp = CreateBackblastRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.45f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 75f);

    // Compact, directional RPG-7V shoulder-fired venturi backblast cone (distinct from BM-21 Grad barrage).
    internal static GpuParticles3D CreateRpgBackblastParticles() => CreateEmitter(
        "RpgBackblast",
        oneShot: true,
        amount: 22,
        lifetime: 2.6f,
        explosiveness: 0.96f,
        _rpgBackblastProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.08f, -1f),
            Spread = 19f,
            InitialVelocityMin = 7.5f,
            InitialVelocityMax = 18.5f,
            DampingMin = 5.4f,
            DampingMax = 8.8f,
            Gravity = new Vector3(0.24f, 0.52f, 0.14f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -28f,
            AngularVelocityMax = 28f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.15f,
            TurbulenceNoiseScale = 3.2f,
            TurbulenceInfluenceMin = 0.06f,
            TurbulenceInfluenceMax = 0.18f,
            ScaleMin = 0.85f,
            ScaleMax = 2.45f,
            ScaleCurve = Grow(0.20f),
            ColorInitialRamp = CreateDustVariationRamp(),
            ColorRamp = CreateBackblastRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.22f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 35f);

    // Dense ground-deflected dust & propellant bank blooming radially where the downward exhaust hits the dirt.
    internal static GpuParticles3D CreateRocketLaunchGroundBankParticles() => CreateEmitter(
        "RocketLaunchGroundBank",
        oneShot: true,
        amount: 42,
        lifetime: 8.2f,
        explosiveness: 0.90f,
        _rocketLaunchGroundBankProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.14f, 0f),
            Spread = 180f,
            Flatness = 0.84f,
            InitialVelocityMin = 6f,
            InitialVelocityMax = 22f,
            DampingMin = 5.5f,
            DampingMax = 9.0f,
            Gravity = new Vector3(0.70f, 0.65f, 0.30f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -22f,
            AngularVelocityMax = 22f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.7f,
            TurbulenceNoiseScale = 3.6f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.22f,
            ScaleMin = 3.2f,
            ScaleMax = 10.2f,
            ScaleCurve = Grow(0.20f),
            ColorInitialRamp = CreateDustVariationRamp(),
            ColorRamp = CreateLaunchGroundBankRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Ring,
            EmissionRingRadius = 1.8f,
            EmissionRingInnerRadius = 0.4f,
            EmissionRingHeight = 0.35f,
            EmissionRingAxis = Vector3.Up,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 75f);

    // Continuous, dense, razor-tight-to-billowing sun-lit white rocket smoke ribbon lingering ~13.5s in the sky.
    internal static GpuParticles3D CreateRocketContrail() => CreateEmitter(
        "RocketContrail",
        oneShot: false,
        amount: 280,
        lifetime: 13.5f,
        explosiveness: 0.0f,
        _rocketContrailProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.03f, 1f),
            Spread = 6f,
            InitialVelocityMin = 0.5f,
            InitialVelocityMax = 1.8f,
            DampingMin = 2.2f,
            DampingMax = 3.8f,
            Gravity = new Vector3(0.75f, 0.20f, 0.32f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -12f,
            AngularVelocityMax = 12f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 2.1f,
            TurbulenceNoiseScale = 4.8f,
            TurbulenceInfluenceMin = 0.04f,
            TurbulenceInfluenceMax = 0.20f,
            ScaleMin = 4.6f,
            ScaleMax = 6.8f,
            ScaleCurve = CreateContrailScaleCurve(),
            ColorRamp = CreateRocketContrailRamp(),
            // Tight cross-section at nozzle + elongated along tail axis so fast 160 m/s flight leaves a crisp continuous ribbon
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.09f, 0.09f, 2.2f),
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 1200f);

    // Continuous, crisp, thin sunlit light-gray smoke ribbon from a PG-7V sustainer motor
    // (dense enough along the axis to stay unbroken at 294 m/s while remaining ~5x slimmer than BM-21 Grad).
    internal static GpuParticles3D CreateRpgContrail() => CreateEmitter(
        "RpgContrail",
        oneShot: false,
        amount: 210,
        lifetime: 3.8f,
        explosiveness: 0.0f,
        _rpgContrailProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.02f, 1f),
            Spread = 5f,
            InitialVelocityMin = 0.35f,
            InitialVelocityMax = 1.1f,
            DampingMin = 2.6f,
            DampingMax = 4.2f,
            Gravity = new Vector3(0.28f, 0.16f, 0.14f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -16f,
            AngularVelocityMax = 16f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 0.95f,
            TurbulenceNoiseScale = 3.6f,
            TurbulenceInfluenceMin = 0.03f,
            TurbulenceInfluenceMax = 0.15f,
            ScaleMin = 0.72f,
            ScaleMax = 1.38f,
            ScaleCurve = CreateContrailScaleCurve(),
            ColorRamp = CreateRpgContrailRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.05f, 0.05f, 1.9f),
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 550f);

    // Compact, snappy dark charcoal-gray RDX (A-IX-1) soot puff characteristic of an 85 mm PG-7V HEAT warhead detonation.
    internal static GpuParticles3D CreateHeatImpactSmoke() => CreateEmitter(
        "HeatImpactSmoke",
        oneShot: true,
        amount: 22,
        lifetime: 3.4f,
        explosiveness: 0.97f,
        _heatImpactSmokeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.35f, -0.45f),
            Spread = 140f,
            InitialVelocityMin = 3.2f,
            InitialVelocityMax = 11.5f,
            DampingMin = 5.2f,
            DampingMax = 8.4f,
            Gravity = new Vector3(0.25f, 0.65f, 0.15f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -28f,
            AngularVelocityMax = 28f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.25f,
            TurbulenceNoiseScale = 3.4f,
            TurbulenceInfluenceMin = 0.06f,
            TurbulenceInfluenceMax = 0.20f,
            ScaleMin = 1.95f,
            ScaleMax = 4.10f,
            ScaleCurve = CreatePlumeScaleCurve(),
            ColorRamp = CreateHeatSmokeRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.48f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 45f);

    // High-velocity directional shower of incandescent copper/steel spall sparks spraying out from a HEAT impact.
    internal static GpuParticles3D CreateHeatImpactSparks() => CreateEmitter(
        "HeatImpactSparks",
        oneShot: true,
        amount: 40,
        lifetime: 0.56f,
        explosiveness: 0.98f,
        _heatImpactSparksProcess ??= new ParticleProcessMaterial
        {
            ParticleFlagAlignY = true,
            Direction = new Vector3(0f, 0.24f, -1f),
            Spread = 38f,
            InitialVelocityMin = 14f,
            InitialVelocityMax = 36f,
            DampingMin = 0.85f,
            DampingMax = 1.95f,
            Gravity = new Vector3(0f, -24f, 0f),
            ScaleMin = 0.34f,
            ScaleMax = 0.78f,
            ScaleCurve = Shrink(0.16f),
            ColorRamp = CreateSparksRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.24f,
        },
        AdditiveSparkDrawPass,
        visibilityHalfExtent: 55f);

    // Brief, violent, ragged incandescent detonation flash tongues bursting out from the base of the blast column.
    internal static GpuParticles3D CreateArtilleryFireballParticles() => CreateEmitter(
        "ArtilleryFireball",
        oneShot: true,
        amount: 32,
        lifetime: 0.22f,
        explosiveness: 0.99f,
        _artilleryFireballProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 72f,
            InitialVelocityMin = 4.5f,
            InitialVelocityMax = 17.0f,
            DampingMin = 10.5f,
            DampingMax = 16.0f,
            Gravity = new Vector3(0f, 1.2f, 0f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -85f,
            AngularVelocityMax = 85f,
            ScaleMin = 1.1f,
            ScaleMax = 3.4f,
            ScaleCurve = CreateFireballScaleCurve(),
            ColorRamp = CreateExplosionFireRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.65f,
        },
        AdditiveFireDrawPass,
        visibilityHalfExtent: 35f);

    // Crisp, velocity-stretched incandescent steel/shrapnel streaks.
    internal static GpuParticles3D CreateArtillerySparksParticles() => CreateEmitter(
        "ArtillerySparks",
        oneShot: true,
        amount: 28,
        lifetime: 0.72f,
        explosiveness: 0.98f,
        _artillerySparksProcess ??= new ParticleProcessMaterial
        {
            ParticleFlagAlignY = true,
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 64f,
            InitialVelocityMin = 20f,
            InitialVelocityMax = 48f,
            DampingMin = 0.5f,
            DampingMax = 1.4f,
            Gravity = new Vector3(0f, -24f, 0f),
            ScaleMin = 0.38f,
            ScaleMax = 0.85f,
            ScaleCurve = Shrink(0.20f),
            ColorRamp = CreateSparksRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.5f,
        },
        AdditiveSparkDrawPass,
        visibilityHalfExtent: 60f);

    // Cohesive vertical dark soil, turf, and dust fountain streaks erupting upward in a ragged geyser cone.
    internal static GpuParticles3D CreateArtilleryEjectaJetsParticles() => CreateEmitter(
        "ArtilleryEjectaJets",
        oneShot: true,
        amount: 22,
        lifetime: 1.35f,
        explosiveness: 0.96f,
        _artilleryEjectaJetsProcess ??= new ParticleProcessMaterial
        {
            ParticleFlagAlignY = true,
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 20f,
            InitialVelocityMin = 13f,
            InitialVelocityMax = 29f,
            DampingMin = 0.95f,
            DampingMax = 2.15f,
            Gravity = new Vector3(0f, -26f, 0f),
            ScaleMin = 0.78f,
            ScaleMax = 1.55f,
            ScaleCurve = CreateEjectaJetScaleCurve(),
            ColorInitialRamp = CreateClodVariationRamp(),
            ColorRamp = CreateEjectaJetRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.85f,
        },
        EjectaJetDrawPass,
        visibilityHalfExtent: 65f);

    // Realistic-sized tumbling dark soil clods and torn turf chunks arcing out parabolically and raining onto the grass.
    internal static GpuParticles3D CreateArtilleryDebrisParticles() => CreateEmitter(
        "ArtilleryDebris",
        oneShot: true,
        amount: 84,
        lifetime: 2.65f,
        explosiveness: 0.95f,
        _artilleryDebrisProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 46f,
            InitialVelocityMin = 11f,
            InitialVelocityMax = 31f,
            DampingMin = 0.18f,
            DampingMax = 0.65f,
            Gravity = new Vector3(0f, -25f, 0f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -360f,
            AngularVelocityMax = 360f,
            ScaleMin = 0.18f,
            ScaleMax = 0.64f,
            ScaleCurve = CreateDebrisScaleCurve(),
            ColorInitialRamp = CreateClodVariationRamp(),
            ColorRamp = CreateDebrisRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 1.3f,
        },
        LitDebrisDrawPass,
        visibilityHalfExtent: 70f);

    // Ground-hugging 3D radial dust skirt blasted violently sideways across the grass by the blast overpressure.
    internal static GpuParticles3D CreateArtilleryGroundDustRingParticles() => CreateEmitter(
        "ArtilleryGroundDustRing",
        oneShot: true,
        amount: 40,
        lifetime: 4.2f,
        explosiveness: 0.95f,
        _artilleryGroundDustRingProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.12f, 0f),
            Spread = 180f,
            Flatness = 0.88f,
            InitialVelocityMin = 12f,
            InitialVelocityMax = 32f,
            DampingMin = 7.0f,
            DampingMax = 11.5f,
            Gravity = new Vector3(0.55f, 0.42f, 0.24f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -26f,
            AngularVelocityMax = 26f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.55f,
            TurbulenceNoiseScale = 3.4f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.24f,
            ScaleMin = 2.8f,
            ScaleMax = 9.5f,
            ScaleCurve = Grow(0.20f),
            ColorInitialRamp = CreateDustVariationRamp(),
            ColorRamp = Fade(new Color(0.24f, 0.20f, 0.14f, 0.66f)),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Ring,
            EmissionRingRadius = 2.4f,
            EmissionRingInnerRadius = 1.2f,
            EmissionRingHeight = 0.4f,
            EmissionRingAxis = Vector3.Up,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 75f);

    // Violent explosive punch -> aerodynamic brake -> heavy boiling dark soot & earth cauliflower cap (9.5s).
    internal static GpuParticles3D CreateArtilleryDirtPlumeParticles() => CreateEmitter(
        "ArtilleryDirtPlume",
        oneShot: true,
        amount: 68,
        lifetime: 9.5f,
        explosiveness: 0.92f,
        _artilleryDirtPlumeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 1f, 0f),
            Spread = 22f,
            InitialVelocityMin = 10.0f,
            InitialVelocityMax = 34.0f,
            DampingMin = 4.6f,
            DampingMax = 8.4f,
            Gravity = new Vector3(0.75f, 0.42f, 0.30f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -20f,
            AngularVelocityMax = 20f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 2.4f,
            TurbulenceNoiseScale = 4.4f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.28f,
            ScaleMin = 4.2f,
            ScaleMax = 15.0f,
            ScaleCurve = CreatePlumeScaleCurve(),
            ColorInitialRamp = CreateArtilleryPlumeVariationRamp(),
            ColorRamp = CreateArtilleryPlumeRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 1.8f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 110f);

    // Crisp velocity-stretched hot sparks for direct-fire armor hits and ricochets (-Z aligned for LookAt orientation).
    internal static GpuParticles3D CreateImpactSparksParticles() => CreateEmitter(
        "ImpactSparks",
        oneShot: true,
        amount: 24,
        lifetime: 0.40f,
        explosiveness: 0.96f,
        _impactSparksProcess ??= new ParticleProcessMaterial
        {
            ParticleFlagAlignY = true,
            Direction = new Vector3(0f, 0.24f, -1f),
            Spread = 34f,
            InitialVelocityMin = 8f,
            InitialVelocityMax = 22f,
            DampingMin = 1.2f,
            DampingMax = 2.6f,
            Gravity = new Vector3(0f, -20f, 0f),
            ScaleMin = 0.32f,
            ScaleMax = 0.68f,
            ScaleCurve = Shrink(0.18f),
            ColorRamp = CreateSparksRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.18f,
        },
        AdditiveSparkDrawPass,
        visibilityHalfExtent: 25f);

    // Dense, crisp sunlit white-silver contrail left across the sky by a 9M37M SAM motor.
    internal static GpuParticles3D CreateSamContrail() => CreateEmitter(
        "SamContrail",
        oneShot: false,
        amount: 190,
        lifetime: 5.5f,
        explosiveness: 0f,
        _samContrailProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0f, 1f),
            Spread = 10f,
            InitialVelocityMin = 1.0f,
            InitialVelocityMax = 3.0f,
            DampingMin = 2.8f,
            DampingMax = 4.6f,
            Gravity = new Vector3(0.35f, 0.22f, 0.18f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -16f,
            AngularVelocityMax = 16f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 0.95f,
            TurbulenceNoiseScale = 3.4f,
            TurbulenceInfluenceMin = 0.05f,
            TurbulenceInfluenceMax = 0.15f,
            ScaleMin = 1.05f,
            ScaleMax = 4.0f,
            ScaleCurve = Grow(0.28f),
            ColorRamp = CreateSamContrailRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.18f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 640f);

    // Curling sunlit white magnesium smoke ribbon trailing behind each falling decoy flare.
    internal static GpuParticles3D CreateFlareSmokeTrail() => CreateEmitter(
        "FlareSmokeTrail",
        oneShot: false,
        amount: 40,
        lifetime: 2.6f,
        explosiveness: 0f,
        _flareSmokeTrailProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.35f, 0f),
            Spread = 32f,
            InitialVelocityMin = 0.4f,
            InitialVelocityMax = 1.6f,
            DampingMin = 2.0f,
            DampingMax = 3.6f,
            Gravity = new Vector3(0.38f, 0.35f, 0.18f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -24f,
            AngularVelocityMax = 24f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.0f,
            TurbulenceNoiseScale = 3.6f,
            TurbulenceInfluenceMin = 0.05f,
            TurbulenceInfluenceMax = 0.16f,
            ScaleMin = 0.95f,
            ScaleMax = 3.2f,
            ScaleCurve = Grow(0.28f),
            ColorRamp = CreateFlareSmokeRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.16f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 140f);

    // Characteristic mid-air dark-gray AA proximity-fuze HE-Frag flak cloud.
    internal static GpuParticles3D CreateAirburstSmokePuff() => CreateEmitter(
        "AirburstSmokePuff",
        oneShot: true,
        amount: 26,
        lifetime: 4.8f,
        explosiveness: 0.95f,
        _airburstSmokeProcess ??= new ParticleProcessMaterial
        {
            Direction = new Vector3(0f, 0.15f, 0f),
            Spread = 180f,
            InitialVelocityMin = 4.5f,
            InitialVelocityMax = 15.5f,
            DampingMin = 4.8f,
            DampingMax = 7.6f,
            Gravity = new Vector3(0.55f, 0.35f, 0.25f),
            AngleMin = -180f,
            AngleMax = 180f,
            AngularVelocityMin = -25f,
            AngularVelocityMax = 25f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.6f,
            TurbulenceNoiseScale = 3.8f,
            TurbulenceInfluenceMin = 0.08f,
            TurbulenceInfluenceMax = 0.24f,
            ScaleMin = 2.6f,
            ScaleMax = 7.2f,
            ScaleCurve = Grow(0.36f),
            ColorRamp = CreateAirburstFlakRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 1.1f,
        },
        LitCloudDrawPass,
        visibilityHalfExtent: 45f);

    // 360-degree incandescent white-gold shrapnel needle burst for SAM airbursts.
    internal static GpuParticles3D CreateAirburstShrapnelSparks() => CreateEmitter(
        "AirburstShrapnelSparks",
        oneShot: true,
        amount: 42,
        lifetime: 0.52f,
        explosiveness: 0.98f,
        _airburstShrapnelProcess ??= new ParticleProcessMaterial
        {
            ParticleFlagAlignY = true,
            Direction = new Vector3(0f, 0f, 0f),
            Spread = 180f,
            InitialVelocityMin = 18f,
            InitialVelocityMax = 44f,
            DampingMin = 3.5f,
            DampingMax = 5.5f,
            Gravity = new Vector3(0f, -12f, 0f),
            ScaleMin = 0.55f,
            ScaleMax = 1.25f,
            ScaleCurve = Shrink(0.16f),
            ColorRamp = CreateSparksRamp(),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.6f,
        },
        AdditiveSparkDrawPass,
        visibilityHalfExtent: 38f);

    private static GradientTexture1D MakeGradient(params (float Offset, Color Color)[] stops)
    {
        float[] offsets = new float[stops.Length];
        Color[] colors = new Color[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            offsets[i] = stops[i].Offset;
            colors[i] = stops[i].Color;
        }
        return new GradientTexture1D
        {
            Gradient = new Gradient
            {
                Offsets = offsets,
                Colors = colors
            }
        };
    }

    private static GradientTexture1D CreateSamContrailRamp() => MakeGradient(
        (0.00f, new Color(0.98f, 0.96f, 0.92f, 0.88f)),
        (0.18f, new Color(0.93f, 0.92f, 0.90f, 0.72f)),
        (0.55f, new Color(0.86f, 0.86f, 0.85f, 0.44f)),
        (0.85f, new Color(0.82f, 0.83f, 0.84f, 0.16f)),
        (1.00f, new Color(0.80f, 0.82f, 0.84f, 0.00f)));

    private static GradientTexture1D CreateFlareSmokeRamp() => MakeGradient(
        (0.00f, new Color(1.00f, 0.97f, 0.88f, 0.84f)),
        (0.22f, new Color(0.95f, 0.94f, 0.90f, 0.62f)),
        (0.65f, new Color(0.88f, 0.89f, 0.88f, 0.28f)),
        (1.00f, new Color(0.84f, 0.86f, 0.87f, 0.00f)));

    private static GradientTexture1D CreateAirburstFlakRamp() => MakeGradient(
        (0.00f, new Color(0.62f, 0.46f, 0.28f, 0.88f)),
        (0.12f, new Color(0.030f, 0.029f, 0.029f, 0.86f)),
        (0.52f, new Color(0.048f, 0.048f, 0.050f, 0.60f)),
        (0.82f, new Color(0.078f, 0.080f, 0.084f, 0.24f)),
        (1.00f, new Color(0.105f, 0.108f, 0.112f, 0.00f)));

    private static GpuParticles3D CreateEmitter(
        string name,
        bool oneShot,
        int amount,
        float lifetime,
        float explosiveness,
        ParticleProcessMaterial process,
        QuadMesh? drawPass = null,
        float visibilityHalfExtent = VisibilityHalfExtent)
    {
        return new GpuParticles3D
        {
            Name = name,
            Amount = amount,
            Lifetime = lifetime,
            Explosiveness = explosiveness,
            OneShot = oneShot,
            Emitting = false,
            LocalCoords = false,
            ProcessMaterial = process,
            DrawPass1 = drawPass ?? DrawPass,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(
                new Vector3(-visibilityHalfExtent, -6f, -visibilityHalfExtent),
                new Vector3(visibilityHalfExtent * 2f, MathF.Max(36f, visibilityHalfExtent * 0.85f), visibilityHalfExtent * 2f)),
        };
    }

    private static QuadMesh CreateDrawPass()
    {
        StandardMaterial3D material = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
            BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true,
            AlbedoTexture = CloudPuff,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
        };
        return new QuadMesh { Size = Vector2.One, Material = material };
    }

    // Sun-lit 16-variant sculpted 3D-normal volumetric cloud billboard shader with
    // organic wispy dissolution and zero depth-buffer reads (zero Metal TBDR resolve stall).
    private static QuadMesh CreateLitCloudDrawPass()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, depth_draw_never, cull_disabled;
uniform sampler2D puff_atlas : filter_linear_mipmap;
uniform vec3 sun_dir = vec3(0.46, 0.74, 0.49);
uniform vec3 sun_color = vec3(1.07, 1.01, 0.91);
uniform vec3 shadow_color = vec3(0.28, 0.32, 0.39);
varying vec4 v_color;
varying float v_rot;
varying float v_age;
varying float v_tile;
void vertex() {
    mat4 mat_world = mat4(
        normalize(INV_VIEW_MATRIX[0]),
        normalize(INV_VIEW_MATRIX[1]),
        normalize(INV_VIEW_MATRIX[2]),
        MODEL_MATRIX[3]
    );
    float angle = INSTANCE_CUSTOM.x;
    float c = cos(angle);
    float s = sin(angle);
    mat4 rot_mat = mat4(
        vec4(c, -s, 0.0, 0.0),
        vec4(s,  c, 0.0, 0.0),
        vec4(0.0, 0.0, 1.0, 0.0),
        vec4(0.0, 0.0, 0.0, 1.0)
    );
    vec3 scale_vec = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz)
    );
    mat_world = mat_world * rot_mat;
    mat_world[0] *= scale_vec.x;
    mat_world[1] *= scale_vec.y;
    mat_world[2] *= scale_vec.z;
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    v_color = COLOR;
    v_rot = angle;
    v_age = INSTANCE_CUSTOM.y;
    v_tile = float(INSTANCE_ID % 16);
}
void fragment() {
    float col_idx = mod(v_tile, 4.0);
    float row_idx = floor(v_tile * 0.25);
    // Subtle internal rolling UV shift as the puff ages so clouds boil instead of looking static
    vec2 local_uv = clamp(UV + vec2(sin(v_age * 3.1 + v_tile) * 0.035, -v_age * 0.045), 0.02, 0.98);
    vec2 tile_uv = (vec2(col_idx, row_idx) + local_uv) * 0.25;
    vec4 tex = texture(puff_atlas, tile_uv);

    // Secondary detail sample from neighboring tile to break up any silhouette repetition
    float tile2 = mod(v_tile + 7.0, 16.0);
    vec2 tile_uv2 = (vec2(mod(tile2, 4.0), floor(tile2 * 0.25)) + clamp(UV.yx, 0.02, 0.98)) * 0.25;
    float detail_mask = texture(puff_atlas, tile_uv2).a;

    // Reconstruct sculpted 3D cauliflower normal rotated back into world space so tops are always sunlit
    vec2 n_xy = tex.rg * 2.0 - 1.0;
    float c = cos(v_rot);
    float s = sin(v_rot);
    vec2 n_view = vec2(n_xy.x * c - n_xy.y * s, n_xy.x * s + n_xy.y * c);
    float n_z = sqrt(max(0.06, 1.0 - dot(n_view, n_view)));
    vec3 n_world = normalize(
        INV_VIEW_MATRIX[0].xyz * n_view.x +
        INV_VIEW_MATRIX[1].xyz * (-n_view.y) +
        INV_VIEW_MATRIX[2].xyz * n_z
    );

    float ndl = dot(n_world, normalize(sun_dir)) * 0.5 + 0.5;
    // Soft powder-like forward/silver-lining scattering at thin cloud rims
    float rim = pow(1.0 - clamp(tex.b, 0.0, 1.0), 1.6) * 0.16;
    vec3 lit = mix(shadow_color, sun_color, smoothstep(0.14, 0.88, ndl)) + sun_color * rim * ndl;
    lit *= mix(0.78, 1.06, ndl * (1.0 - tex.b * 0.30));

    // Organic wispy age erosion plus soft radial feathering (eliminates circular puff outlines and depth stalls)
    vec2 p = UV * 2.0 - 1.0;
    float radial_soft = 1.0 - smoothstep(0.58, 0.98, length(p));
    float density = mix(tex.a, tex.a * (0.64 + 0.56 * detail_mask), 0.42);
    float erode_cut = 0.08 + v_age * 0.50;
    float eroded = smoothstep(erode_cut, erode_cut + 0.40, density) * radial_soft;

    // Internal fire reflection inside dense lower soot folds (detonation flash or burning wreck base under-glow)
    float warmth = max(0.0, v_color.r - max(v_color.g, v_color.b) * 1.24);
    float fire_fade = 1.0 - smoothstep(0.0, 0.16, v_age);
    float underside = smoothstep(0.22, 0.90, UV.y);
    float crevice_glow = smoothstep(0.28, 0.82, tex.b) * warmth * fire_fade * mix(0.55, 1.15, underside);
    vec3 internal_fire = vec3(2.8, 0.78, 0.12) * crevice_glow * 1.05;

    float birth_fade = smoothstep(0.0, 0.04, v_age);
    ALBEDO = v_color.rgb * lit + internal_fire;
    ALPHA = clamp(eroded * v_color.a * birth_fade, 0.0, 0.92);
}
"""
        };
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("puff_atlas", SculptedPuffAtlas);
        ApplyEnvironmentToLitSmokeMaterial(material);
        return new QuadMesh { Size = Vector2.One, Material = material };
    }

    // 4-variant jagged dark earth clods & turf chunks with sunlit top shading.
    private static QuadMesh CreateLitDebrisDrawPass()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, cull_disabled;
uniform sampler2D clod_atlas : filter_linear_mipmap;
varying vec4 v_color;
varying float v_tile;
void vertex() {
    mat4 mat_world = mat4(
        normalize(INV_VIEW_MATRIX[0]),
        normalize(INV_VIEW_MATRIX[1]),
        normalize(INV_VIEW_MATRIX[2]),
        MODEL_MATRIX[3]
    );
    float angle = INSTANCE_CUSTOM.x;
    float c = cos(angle);
    float s = sin(angle);
    mat4 rot_mat = mat4(
        vec4(c, -s, 0.0, 0.0),
        vec4(s,  c, 0.0, 0.0),
        vec4(0.0, 0.0, 1.0, 0.0),
        vec4(0.0, 0.0, 0.0, 1.0)
    );
    vec3 scale_vec = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz)
    );
    mat_world = mat_world * rot_mat;
    mat_world[0] *= scale_vec.x;
    mat_world[1] *= scale_vec.y;
    mat_world[2] *= scale_vec.z;
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    v_color = COLOR;
    v_tile = float(INSTANCE_ID % 4);
}
void fragment() {
    float cx = mod(v_tile, 2.0);
    float cy = floor(v_tile * 0.5);
    vec2 uv = (vec2(cx, cy) + clamp(UV, 0.02, 0.98)) * 0.5;
    vec4 tex = texture(clod_atlas, uv);
    if (tex.a < 0.28) discard;
    // Directional warm sunlight on upper side of tumbling dirt clod vs cool shadow underside
    float top_lit = mix(0.55, 1.15, clamp(1.0 - UV.y, 0.0, 1.0));
    vec3 sun_tint = mix(vec3(0.78, 0.82, 0.90), vec3(1.08, 1.00, 0.88), clamp(1.0 - UV.y, 0.0, 1.0));
    ALBEDO = v_color.rgb * tex.rgb * top_lit * sun_tint;
    ALPHA = tex.a * v_color.a;
}
"""
        };
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("clod_atlas", ClodAtlas);
        return new QuadMesh { Size = Vector2.One, Material = material };
    }

    // 16-variant ragged high-contrast blackbody flame tongues with rapid tearing (zero depth-buffer reads).
    private static QuadMesh CreateAdditiveFireDrawPass()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled;
uniform sampler2D puff_atlas : filter_linear_mipmap;
varying vec4 v_color;
varying float v_age;
varying float v_tile;
void vertex() {
    mat4 mat_world = mat4(
        normalize(INV_VIEW_MATRIX[0]),
        normalize(INV_VIEW_MATRIX[1]),
        normalize(INV_VIEW_MATRIX[2]),
        MODEL_MATRIX[3]
    );
    float angle = INSTANCE_CUSTOM.x;
    float c = cos(angle);
    float s = sin(angle);
    mat4 rot_mat = mat4(
        vec4(c, -s, 0.0, 0.0),
        vec4(s,  c, 0.0, 0.0),
        vec4(0.0, 0.0, 1.0, 0.0),
        vec4(0.0, 0.0, 0.0, 1.0)
    );
    vec3 scale_vec = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz)
    );
    mat_world = mat_world * rot_mat;
    mat_world[0] *= scale_vec.x;
    mat_world[1] *= scale_vec.y;
    mat_world[2] *= scale_vec.z;
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    v_color = COLOR;
    v_age = INSTANCE_CUSTOM.y;
    v_tile = float(INSTANCE_ID % 16);
}
void fragment() {
    float col_idx = mod(v_tile, 4.0);
    float row_idx = floor(v_tile * 0.25);
    vec2 tile_uv = (vec2(col_idx, row_idx) + clamp(UV, 0.02, 0.98)) * 0.25;
    vec4 tex = texture(puff_atlas, tile_uv);

    float tile2 = mod(v_tile + 11.0, 16.0);
    vec2 tile_uv2 = (vec2(mod(tile2, 4.0), floor(tile2 * 0.25)) + clamp(UV.yx, 0.02, 0.98)) * 0.25;
    float shred = texture(puff_atlas, tile_uv2).a;

    // Shred flame tongues rapidly as they expand so zero smooth round glow puffs appear
    vec2 p = UV * 2.0 - 1.0;
    float radial_soft = 1.0 - smoothstep(0.55, 0.98, length(p));
    float flame_mask = tex.a * (0.45 + 0.85 * shred);
    float cut = 0.22 + v_age * 0.52;
    float ragged = smoothstep(cut, cut + 0.34, flame_mask) * radial_soft;

    // Hot incandescent core in thick center, deeper crimson-amber at torn edges
    float hot_core = smoothstep(0.32, 0.84, tex.b * ragged);
    vec3 edge_col = v_color.rgb * vec3(1.0, 0.45, 0.14);
    vec3 core_col = v_color.rgb * vec3(1.25, 1.15, 0.85);
    ALBEDO = mix(edge_col, core_col, hot_core);
    ALPHA = clamp(ragged * v_color.a, 0.0, 0.92);
}
"""
        };
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("puff_atlas", SculptedPuffAtlas);
        return new QuadMesh { Size = Vector2.One, Material = material };
    }

    // World-up leaning cylindrical billboard shader for tall, ragged, licking vehicle-fire tongues (zero depth reads).
    private static QuadMesh CreateWreckFlameDrawPass()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled;
uniform sampler2D puff_atlas : filter_linear_mipmap;
varying vec4 v_color;
varying float v_age;
varying float v_tile;
void vertex() {
    // Lean slightly with the battlefield breeze so flames feed directly into the rising smoke column
    vec3 up_dir = normalize(vec3(0.15, 1.0, 0.07));
    vec3 cam_dir = normalize(INV_VIEW_MATRIX[2].xyz);
    vec3 right_dir = cross(up_dir, cam_dir);
    if (dot(right_dir, right_dir) < 0.0001) {
        right_dir = normalize(INV_VIEW_MATRIX[0].xyz);
    } else {
        right_dir = normalize(right_dir);
    }
    vec3 fwd_dir = normalize(cross(right_dir, up_dir));
    float scale_x = max(0.001, length(MODEL_MATRIX[0].xyz));
    float scale_y = max(0.001, length(MODEL_MATRIX[1].xyz));
    mat4 mat_world = mat4(
        vec4(right_dir * scale_x, 0.0),
        vec4(up_dir * scale_y, 0.0),
        vec4(fwd_dir * scale_x, 0.0),
        MODEL_MATRIX[3]
    );
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    v_color = COLOR;
    v_age = INSTANCE_CUSTOM.y;
    v_tile = float(INSTANCE_ID % 16);
}
void fragment() {
    // UV.y = 1.0 at flame base (hatch/turret ring), UV.y = 0.0 at whipping top tip
    float h = 1.0 - UV.y;
    float sway = sin(h * 5.2 - TIME * 7.8 + v_tile * 1.9) * 0.10 * h;
    float x_off = (UV.x - 0.5) + sway;
    // Broad base hugging the hatch tapering sharply into a whipping point at the top
    float half_w = mix(0.42, 0.07, pow(h, 0.85));
    float radial = abs(x_off) / max(0.03, half_w);

    float col_idx = mod(v_tile, 4.0);
    float row_idx = floor(v_tile * 0.25);
    vec2 scroll_uv1 = vec2(clamp(UV.x + sway * 0.5, 0.03, 0.97), fract(UV.y * 1.15 + TIME * 2.15 + v_tile * 0.23));
    vec2 tile_uv1 = (vec2(col_idx, row_idx) + clamp(scroll_uv1, 0.02, 0.98)) * 0.25;
    float n1 = texture(puff_atlas, tile_uv1).a;

    float tile2 = mod(v_tile + 9.0, 16.0);
    vec2 scroll_uv2 = vec2(clamp(1.0 - UV.x - sway * 0.4, 0.03, 0.97), fract(UV.y * 2.1 + TIME * 3.45 + v_tile * 0.41));
    vec2 tile_uv2 = (vec2(mod(tile2, 4.0), floor(tile2 * 0.25)) + clamp(scroll_uv2, 0.02, 0.98)) * 0.25;
    float n2 = texture(puff_atlas, tile_uv2).a;

    float turb = n1 * 0.58 + n2 * 0.42;
    float body = 1.0 - smoothstep(0.18, 0.96, radial + (0.56 - turb) * (0.48 + 0.55 * h));
    float base_soft = smoothstep(0.0, 0.14, h);
    float tip_cut = 1.0 - smoothstep(0.45, 0.98, h + v_age * 0.32 - (turb - 0.5) * 0.38);
    float mask = body * base_soft * tip_cut;

    // Blackbody heat profile: blinding white-gold throat at base -> roaring orange -> crimson-red licking tips
    float temp = clamp((1.0 - h * 0.88) * (0.62 + 0.58 * turb) * (1.0 - v_age * 0.45), 0.0, 1.0);
    vec3 crimson = vec3(1.15, 0.18, 0.02);
    vec3 orange = vec3(2.45, 0.82, 0.10);
    vec3 white_hot = vec3(4.2, 3.2, 1.45);
    vec3 col = mix(crimson, orange, smoothstep(0.18, 0.58, temp));
    col = mix(col, white_hot, smoothstep(0.58, 0.92, temp));

    float age_env = smoothstep(0.0, 0.08, v_age) * (1.0 - smoothstep(0.65, 1.0, v_age));
    ALBEDO = col * (0.55 + 0.45 * v_color.rgb);
    ALPHA = clamp(mask * v_color.a * age_env * 0.88, 0.0, 0.88);
}
"""
        };
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("puff_atlas", SculptedPuffAtlas);
        return new QuadMesh { Size = new Vector2(0.95f, 1.85f), Material = material };
    }

    // Velocity-aligned cylindrical billboard shader for jagged dirt/fragmentation ejecta spikes (zero depth reads).
    private static QuadMesh CreateEjectaJetDrawPass()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, depth_draw_never, cull_disabled;
uniform sampler2D puff_atlas : filter_linear_mipmap;
uniform vec3 sun_dir = vec3(0.46, 0.74, 0.49);
varying vec4 v_color;
varying float v_age;
varying float v_tile;
void vertex() {
    vec3 vel_axis = MODEL_MATRIX[1].xyz;
    float scale_y = max(0.001, length(vel_axis));
    float scale_x = max(0.001, length(MODEL_MATRIX[0].xyz));
    vec3 up_dir = vel_axis / scale_y;
    vec3 cam_dir = normalize(INV_VIEW_MATRIX[2].xyz);
    vec3 right_dir = cross(up_dir, cam_dir);
    if (dot(right_dir, right_dir) < 0.0001) {
        right_dir = normalize(INV_VIEW_MATRIX[0].xyz);
    } else {
        right_dir = normalize(right_dir);
    }
    vec3 fwd_dir = normalize(cross(right_dir, up_dir));
    mat4 mat_world = mat4(
        vec4(right_dir * scale_x, 0.0),
        vec4(up_dir * scale_y, 0.0),
        vec4(fwd_dir * scale_x, 0.0),
        MODEL_MATRIX[3]
    );
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    v_color = COLOR;
    v_age = INSTANCE_CUSTOM.y;
    v_tile = float(INSTANCE_ID % 16);
}
void fragment() {
    // Shredded fibrous dirt-and-clod spray fountain: dense dark earth clump at tip (UV.y -> 0), granular soil spray tail (UV.y -> 1)
    float along = UV.y;
    float half_w = mix(0.11, 0.46, pow(along, 0.68));
    float radial = abs(UV.x - 0.5) / max(0.03, half_w);
    float col_idx = mod(v_tile, 4.0);
    float row_idx = floor(v_tile * 0.25);
    vec2 stretched_uv = vec2(clamp(UV.x, 0.04, 0.96), fract(UV.y * 1.65 - v_age * 0.35));
    vec2 tile_uv = (vec2(col_idx, row_idx) + clamp(stretched_uv, 0.02, 0.98)) * 0.25;
    float noise = texture(puff_atlas, tile_uv).a;

    float tile2 = mod(v_tile + 5.0, 16.0);
    vec2 grain_uv = (vec2(mod(tile2, 4.0), floor(tile2 * 0.25)) + fract(UV * vec2(2.4, 3.8))) * 0.25;
    float grain = texture(puff_atlas, grain_uv).a;

    float shredded = noise * (0.42 + 0.88 * grain);
    float core_shape = (1.0 - smoothstep(0.24, 0.98, radial + (0.52 - shredded) * 0.62));
    float tip_fade = smoothstep(0.0, 0.09, along) * (1.0 - smoothstep(0.52, 1.0, along));
    float alpha = core_shape * tip_fade * (0.48 + 0.65 * shredded);

    // Rich dark soil clod head grading into dusty upturned loam spray along the trailing curtain
    vec3 tip_col = vec3(0.11, 0.085, 0.062);
    vec3 tail_col = vec3(0.38, 0.31, 0.23);
    vec3 base_col = mix(tip_col, tail_col, smoothstep(0.10, 0.72, along));
    float top_light = mix(0.62, 1.12, clamp(1.0 - along * 0.45 + (grain - 0.5) * 0.45, 0.0, 1.0));

    ALBEDO = base_col * v_color.rgb * top_light;
    ALPHA = clamp(alpha * v_color.a * 0.86, 0.0, 0.86);
}
"""
        };
        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("puff_atlas", SculptedPuffAtlas);
        material.SetShaderParameter("sun_dir", _activeSunDir);
        return new QuadMesh { Size = new Vector2(1.15f, 3.15f), Material = material };
    }

    private static QuadMesh CreateAdditiveSparkDrawPass()
    {
        // Velocity-aligned incandescent shrapnel needle streak (never vanishes edge-on from any RTS angle).
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, depth_draw_never, cull_disabled, fog_disabled;
varying vec4 v_color;
void vertex() {
    vec3 vel_axis = MODEL_MATRIX[1].xyz;
    float scale_y = max(0.001, length(vel_axis));
    float scale_x = max(0.001, length(MODEL_MATRIX[0].xyz));
    vec3 up_dir = vel_axis / scale_y;
    vec3 cam_dir = normalize(INV_VIEW_MATRIX[2].xyz);
    vec3 right_dir = cross(up_dir, cam_dir);
    if (dot(right_dir, right_dir) < 0.0001) {
        right_dir = normalize(INV_VIEW_MATRIX[0].xyz);
    } else {
        right_dir = normalize(right_dir);
    }
    vec3 fwd_dir = normalize(cross(right_dir, up_dir));
    mat4 mat_world = mat4(
        vec4(right_dir * scale_x, 0.0),
        vec4(up_dir * scale_y, 0.0),
        vec4(fwd_dir * scale_x, 0.0),
        MODEL_MATRIX[3]
    );
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
    v_color = COLOR;
}
void fragment() {
    float dx = abs(UV.x - 0.5) * 2.0;
    float radial = pow(clamp(1.0 - dx, 0.0, 1.0), 2.4);
    float along = clamp(1.0 - UV.y, 0.0, 1.0);
    float streak = smoothstep(0.0, 0.14, UV.y) * pow(along, 0.65);
    ALBEDO = v_color.rgb;
    ALPHA = radial * streak * v_color.a;
}
"""
        };
        ShaderMaterial material = new() { Shader = shader };
        return new QuadMesh { Size = new Vector2(0.085f, 1.05f), Material = material };
    }

    private static Texture2D CreateSoftDot()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.6f, 1f],
            Colors = [new Color(1f, 1f, 1f, 1f), new Color(1f, 1f, 1f, 0.7f), new Color(1f, 1f, 1f, 0f)],
        };
        return new GradientTexture2D
        {
            Gradient = gradient,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.5f),
            FillTo = new Vector2(1f, 0.5f),
            Width = 64,
            Height = 64,
        };
    }

    // 4x4 (16 unique tiles) 512x512 sculpted volumetric cumulus atlas:
    // RG = 3D cauliflower bump normal, B = internal thickness, A = ragged cloud density.
    private static Texture2D CreateSculptedPuffAtlas()
    {
        const int tileSize = 128;
        const int grid = 4;
        const int atlasSize = tileSize * grid;
        byte[] pixels = new byte[atlasSize * atlasSize * 4];
        float[] heightField = new float[tileSize * tileSize];
        float[] alphaField = new float[tileSize * tileSize];

        for (int ty = 0; ty < grid; ty++)
        {
            for (int tx = 0; tx < grid; tx++)
            {
                int tileIdx = ty * grid + tx;
                float seedX = (tileIdx * 17.31f) % 97f + 3.1f;
                float seedY = (tileIdx * 29.73f) % 89f + 6.7f;
                float aspectX = 0.88f + (tileIdx % 3) * 0.11f;
                float aspectY = 0.88f + ((tileIdx / 3) % 3) * 0.11f;

                for (int y = 0; y < tileSize; y++)
                {
                    float ny = (y + 0.5f) / tileSize * 2f - 1f;
                    for (int x = 0; x < tileSize; x++)
                    {
                        float nx = (x + 0.5f) / tileSize * 2f - 1f;
                        float ex = nx * aspectX;
                        float ey = ny * aspectY;
                        float r = MathF.Sqrt(ex * ex + ey * ey);

                        // Domain-warped multi-lobe cumulus billows unique to this atlas cell
                        float warpX = (Fbm2D(nx * 2.0f + seedX, ny * 2.0f + seedY) - 0.5f) * 0.48f;
                        float warpY = (Fbm2D(nx * 2.0f + seedY + 13.1f, ny * 2.0f + seedX + 5.9f) - 0.5f) * 0.48f;
                        float lobes = Fbm2D((nx + warpX) * 2.9f + seedX * 0.7f, (ny + warpY) * 2.9f + seedY * 0.7f);
                        float wisps = Fbm2D(nx * 6.8f + seedX * 1.3f, ny * 6.8f + seedY * 1.1f);

                        float edge = 1f - SmoothStep(0.24f + (lobes - 0.5f) * 0.48f, 0.94f, r);
                        float core = 1f - SmoothStep(0.0f, 0.68f, r);
                        float density = Math.Clamp(edge * (0.44f + 0.64f * lobes) + core * 0.22f, 0f, 1f);
                        density = density * density * (3f - 2f * density);

                        float sphereH = MathF.Sqrt(MathF.Max(0f, 1f - MathF.Min(1f, r * r)));
                        float h = sphereH * 0.50f + lobes * 0.34f + wisps * 0.16f;

                        int localIdx = y * tileSize + x;
                        alphaField[localIdx] = density;
                        heightField[localIdx] = h * (0.32f + 0.68f * density);
                    }
                }

                for (int y = 0; y < tileSize; y++)
                {
                    int ym = Math.Max(0, y - 1);
                    int yp = Math.Min(tileSize - 1, y + 1);
                    int ay = ty * tileSize + y;
                    for (int x = 0; x < tileSize; x++)
                    {
                        int xm = Math.Max(0, x - 1);
                        int xp = Math.Min(tileSize - 1, x + 1);
                        float dhdx = (heightField[y * tileSize + xp] - heightField[y * tileSize + xm]) * 7.2f;
                        float dhdy = (heightField[yp * tileSize + x] - heightField[ym * tileSize + x]) * 7.2f;

                        float nx = (x + 0.5f) / tileSize * 2f - 1f;
                        float ny = (y + 0.5f) / tileSize * 2f - 1f;
                        Vector3 normal = new Vector3(nx * 0.52f - dhdx, ny * 0.52f - dhdy, 0.84f).Normalized();

                        int ax = tx * tileSize + x;
                        int pIdx = (ay * atlasSize + ax) * 4;
                        pixels[pIdx] = (byte)MathF.Round(Math.Clamp(normal.X * 0.5f + 0.5f, 0f, 1f) * 255f);
                        pixels[pIdx + 1] = (byte)MathF.Round(Math.Clamp(normal.Y * 0.5f + 0.5f, 0f, 1f) * 255f);
                        pixels[pIdx + 2] = (byte)MathF.Round(Math.Clamp(heightField[y * tileSize + x], 0f, 1f) * 255f);
                        pixels[pIdx + 3] = (byte)MathF.Round(Math.Clamp(alphaField[y * tileSize + x], 0f, 1f) * 255f);
                    }
                }
            }
        }

        Image img = Image.CreateFromData(atlasSize, atlasSize, useMipmaps: false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(img);
    }

    // 2x2 (4 distinct irregular shapes) 128x128 dark soil clod & turf debris atlas.
    private static Texture2D CreateClodAtlas()
    {
        const int tileSize = 64;
        const int atlasSize = tileSize * 2;
        byte[] pixels = new byte[atlasSize * atlasSize * 4];
        for (int ty = 0; ty < 2; ty++)
        {
            for (int tx = 0; tx < 2; tx++)
            {
                int idx = ty * 2 + tx;
                float sx = 2.3f + idx * 11.7f;
                float sy = 9.1f + idx * 7.3f;
                float ax = 0.85f + (idx % 2) * 0.35f;
                float ay = 1.15f - (idx % 2) * 0.28f;
                for (int y = 0; y < tileSize; y++)
                {
                    float ny = (y + 0.5f) / tileSize * 2f - 1f;
                    for (int x = 0; x < tileSize; x++)
                    {
                        float nx = (x + 0.5f) / tileSize * 2f - 1f;
                        float r = MathF.Sqrt(nx * nx * ax + ny * ny * ay);
                        float n = Fbm2D(nx * 3.8f + sx, ny * 3.8f + sy);
                        float mask = 1f - SmoothStep(0.32f + (n - 0.5f) * 0.44f, 0.46f + (n - 0.5f) * 0.44f, r);
                        float shade = Math.Clamp(0.68f - ny * 0.28f + (n - 0.5f) * 0.36f, 0.22f, 1.0f);
                        byte v = (byte)MathF.Round(shade * 255f);
                        int p = ((ty * tileSize + y) * atlasSize + (tx * tileSize + x)) * 4;
                        pixels[p] = v;
                        pixels[p + 1] = v;
                        pixels[p + 2] = v;
                        pixels[p + 3] = (byte)MathF.Round(mask * 255f);
                    }
                }
            }
        }
        Image img = Image.CreateFromData(atlasSize, atlasSize, useMipmaps: false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(img);
    }

    // Ragged multi-octave cloud sprite for tank dust and additive flame tongues.
    private static Texture2D CreateCloudPuffTexture()
    {
        const int size = 128;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            float ny = (y + 0.5f) / size * 2f - 1f;
            for (int x = 0; x < size; x++)
            {
                float nx = (x + 0.5f) / size * 2f - 1f;
                float r = MathF.Sqrt(nx * nx + ny * ny);
                float n = Fbm2D(nx * 3.0f + 4.1f, ny * 3.0f + 7.3f);
                float detail = Fbm2D(nx * 6.5f + 13.7f, ny * 6.5f + 2.9f);

                float edge = 1f - SmoothStep(0.24f + (n - 0.5f) * 0.42f, 0.94f, r);
                float alpha = Math.Clamp(edge * (0.50f + 0.55f * n * (0.7f + 0.3f * detail)), 0f, 1f);
                alpha *= alpha * (3f - 2f * alpha);

                byte lum = (byte)MathF.Round(Math.Clamp(0.76f - ny * 0.16f + (detail - 0.5f) * 0.24f, 0.42f, 1f) * 255f);
                int idx = (y * size + x) * 4;
                pixels[idx] = lum;
                pixels[idx + 1] = lum;
                pixels[idx + 2] = lum;
                pixels[idx + 3] = (byte)MathF.Round(alpha * 255f);
            }
        }
        Image img = Image.CreateFromData(size, size, useMipmaps: false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(img);
    }

    // Tight intense hot-core flare for sparks, muzzle cores, and rocket nozzles.
    private static Texture2D CreateHotGlowTexture()
    {
        const int size = 64;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            float ny = (y + 0.5f) / size * 2f - 1f;
            for (int x = 0; x < size; x++)
            {
                float nx = (x + 0.5f) / size * 2f - 1f;
                float r = MathF.Sqrt(nx * nx + ny * ny);
                float core = MathF.Exp(-r * r * 11.5f);
                float halo = MathF.Exp(-r * r * 3.4f) * 0.28f;
                float alpha = Math.Clamp(core + halo, 0f, 1f);
                int idx = (y * size + x) * 4;
                pixels[idx] = 255;
                pixels[idx + 1] = 255;
                pixels[idx + 2] = 255;
                pixels[idx + 3] = (byte)MathF.Round(alpha * 255f);
            }
        }
        Image img = Image.CreateFromData(size, size, useMipmaps: false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(img);
    }

    // 2x2 (4 distinct high-res variants) 512x512 scorched earth crater atlas with radial blast streaks,
    // charred pit, torn dark-brown soil rim, and directional sunlit rim bevel for perceived 3D depth.
    private static Texture2D CreateCraterTexture()
    {
        const int tileSize = 256;
        const int atlasSize = tileSize * 2;
        byte[] pixels = new byte[atlasSize * atlasSize * 4];
        for (int ty = 0; ty < 2; ty++)
        {
            for (int tx = 0; tx < 2; tx++)
            {
                int variant = ty * 2 + tx;
                float seedX = 9.2f + variant * 13.7f;
                float seedY = 3.4f + variant * 19.3f;
                float rayFreq = 11f + variant * 3f;
                float rayPhase = variant * 1.4f;

                for (int y = 0; y < tileSize; y++)
                {
                    float ny = (y + 0.5f) / tileSize * 2f - 1f;
                    for (int x = 0; x < tileSize; x++)
                    {
                        float nx = (x + 0.5f) / tileSize * 2f - 1f;
                        float r = MathF.Sqrt(nx * nx + ny * ny);
                        float angle = MathF.Atan2(ny, nx);
                        float n1 = Fbm2D(nx * 4.4f + seedX, ny * 4.4f + seedY);
                        float n2 = Fbm2D(nx * 10.5f + seedY, ny * 10.5f + seedX);
                        float rays = 0.5f + 0.5f * MathF.Sin(angle * rayFreq + rayPhase + n1 * 5.2f);
                        float fineRays = 0.5f + 0.5f * MathF.Cos(angle * (rayFreq * 2.1f) - n2 * 4.0f);

                        float warpR = r + (n1 - 0.5f) * 0.14f;
                        float pit = 1f - SmoothStep(0.10f, 0.36f, warpR);
                        float tornRim = SmoothStep(0.24f, 0.42f, warpR) * (1f - SmoothStep(0.46f, 0.72f, warpR));
                        float ejecta = (1f - SmoothStep(0.26f, 0.96f, r)) * (0.32f + 0.48f * rays + 0.20f * fineRays) * (0.45f + 0.55f * n1);
                        float alpha = Math.Clamp(MathF.Max(MathF.Max(pit * 0.94f, tornRim * (0.68f + 0.28f * n2)), ejecta * 0.54f), 0f, 0.92f);

                        // Subtle directional sun relief on the raised crater lip (sun from top-left)
                        float bevel = (nx * 0.55f + ny * 0.65f) * tornRim * 0.085f;
                        float rimFactor = SmoothStep(0.18f, 0.68f, warpR);
                        float dirtGrain = (n2 - 0.5f) * 0.045f;

                        float red = Math.Clamp(0.036f + rimFactor * 0.185f + bevel + dirtGrain, 0.02f, 0.34f);
                        float green = Math.Clamp(0.033f + rimFactor * 0.145f + bevel * 0.88f + dirtGrain * 0.85f, 0.02f, 0.28f);
                        float blue = Math.Clamp(0.030f + rimFactor * 0.100f + bevel * 0.72f + dirtGrain * 0.70f, 0.02f, 0.22f);

                        int idx = ((ty * tileSize + y) * atlasSize + (tx * tileSize + x)) * 4;
                        pixels[idx] = (byte)MathF.Round(red * 255f);
                        pixels[idx + 1] = (byte)MathF.Round(green * 255f);
                        pixels[idx + 2] = (byte)MathF.Round(blue * 255f);
                        pixels[idx + 3] = (byte)MathF.Round(alpha * 255f);
                    }
                }
            }
        }
        Image img = Image.CreateFromData(atlasSize, atlasSize, useMipmaps: false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(img);
    }

    // 4 distinct 256x256 PBR crater Decal texture sets (Albedo + 3D tangent-space Normal + AO/Roughness ORM)
    // so terrain-projected craters drape seamlessly over slopes and catch real directional sunlight.
    private static CraterDecalTextures[] CreateCraterDecalVariants()
    {
        const int size = 256;
        CraterDecalTextures[] variants = new CraterDecalTextures[CraterDecalVariantCount];
        float[] heightField = new float[size * size];

        for (int v = 0; v < CraterDecalVariantCount; v++)
        {
            byte[] albedoPixels = new byte[size * size * 4];
            byte[] normalPixels = new byte[size * size * 4];
            byte[] ormPixels = new byte[size * size * 3];

            float seedX = 11.4f + v * 17.9f;
            float seedY = 5.2f + v * 23.1f;
            float rayFreq = 9f + v * 3f;
            float rayPhase = v * 1.65f;
            float ovalX = 0.94f + (v % 2) * 0.13f;
            float ovalY = 1.06f - (v % 2) * 0.11f;

            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float ex = nx * ovalX;
                    float ey = ny * ovalY;
                    float r = MathF.Sqrt(ex * ex + ey * ey);
                    float angle = MathF.Atan2(ey, ex);

                    float n1 = Fbm2D(nx * 3.8f + seedX, ny * 3.8f + seedY);
                    float n2 = Fbm2D(nx * 10.2f + seedY, ny * 10.2f + seedX);
                    float n3 = Fbm2D(nx * 22.0f + seedX * 0.5f, ny * 22.0f + seedY * 0.5f);
                    float rays = 0.5f + 0.5f * MathF.Sin(angle * rayFreq + rayPhase + n1 * 4.8f);
                    float fineRays = 0.5f + 0.5f * MathF.Cos(angle * (rayFreq * 2.2f) - n2 * 3.6f);

                    float warpR = r + (n1 - 0.5f) * 0.16f + (n2 - 0.5f) * 0.05f;

                    // Real excavated crater profile: concave pit (-1.0) -> raised lumpy turf lip (+0.42) -> flat ground (0.0)
                    float bowl = -(1f - SmoothStep(0.04f, 0.42f, warpR));
                    float lip = SmoothStep(0.26f, 0.46f, warpR) * (1f - SmoothStep(0.48f, 0.72f, warpR));
                    float clodRelief = (n2 - 0.5f) * 0.28f + (n3 - 0.5f) * 0.14f;
                    float radialFurrow = (rays - 0.5f) * 0.12f * (1f - SmoothStep(0.32f, 0.88f, r));
                    float h = bowl * 1.15f + lip * (0.48f + clodRelief) + radialFurrow;
                    heightField[y * size + x] = h;

                    // Mask & feathered outer blend onto grass/dirt
                    float pitMask = 1f - SmoothStep(0.18f, 0.46f, warpR);
                    float rimMask = lip * (0.72f + 0.34f * n2);
                    float ejectaMask = (1f - SmoothStep(0.30f, 0.96f, r)) * (0.24f + 0.52f * rays + 0.24f * fineRays) * (0.38f + 0.62f * n1);
                    float outerFeather = 1f - SmoothStep(0.76f, 0.99f, r);
                    float alpha = Math.Clamp(MathF.Max(MathF.Max(pitMask * 0.96f, rimMask * 0.86f), ejectaMask * 0.56f) * outerFeather, 0f, 0.95f);

                    // Realistic palette: deep charred earth center -> torn dark loam/clay rim -> dusty blasted soil fringe
                    float charBlend = SmoothStep(0.10f, 0.44f, warpR);
                    float soilMix = SmoothStep(0.38f, 0.78f, warpR);
                    float grain = (n3 - 0.5f) * 0.055f + (n2 - 0.5f) * 0.045f;

                    // Charred pit (very dark brown-black)
                    float cR = 0.038f, cG = 0.032f, cB = 0.026f;
                    // Upturned damp loam & torn turf lip
                    float lR = 0.195f, lG = 0.142f, lB = 0.092f;
                    // Outer dusty scorched grass/earth halo
                    float oR = 0.245f, oG = 0.195f, oB = 0.130f;

                    float red = (cR + (lR - cR) * charBlend);
                    float green = (cG + (lG - cG) * charBlend);
                    float blue = (cB + (lB - cB) * charBlend);
                    red = Math.Clamp(red + (oR - red) * soilMix + grain, 0.02f, 0.42f);
                    green = Math.Clamp(green + (oG - green) * soilMix + grain * 0.86f, 0.02f, 0.36f);
                    blue = Math.Clamp(blue + (oB - blue) * soilMix + grain * 0.72f, 0.02f, 0.28f);

                    int p4 = (y * size + x) * 4;
                    albedoPixels[p4] = (byte)MathF.Round(red * 255f);
                    albedoPixels[p4 + 1] = (byte)MathF.Round(green * 255f);
                    albedoPixels[p4 + 2] = (byte)MathF.Round(blue * 255f);
                    albedoPixels[p4 + 3] = (byte)MathF.Round(alpha * 255f);

                    // ORM: deep ambient occlusion inside crater pit, high matte roughness everywhere, zero metallic
                    float ao = Math.Clamp(0.24f + 0.76f * SmoothStep(0.08f, 0.54f, warpR), 0.20f, 1.0f);
                    int p3 = (y * size + x) * 3;
                    ormPixels[p3] = (byte)MathF.Round(ao * 255f);
                    ormPixels[p3 + 1] = 248; // 0.97 roughness (matte soil & ash)
                    ormPixels[p3 + 2] = 0;   // 0.0 metallic
                }
            }

            // Compute tangent-space normal map from crater height field so sun casts real 3D relief across the pit & rim
            for (int y = 0; y < size; y++)
            {
                int ym = Math.Max(0, y - 1);
                int yp = Math.Min(size - 1, y + 1);
                for (int x = 0; x < size; x++)
                {
                    int xm = Math.Max(0, x - 1);
                    int xp = Math.Min(size - 1, x + 1);
                    float dhdx = (heightField[y * size + xp] - heightField[y * size + xm]) * 18.0f;
                    float dhdy = (heightField[yp * size + x] - heightField[ym * size + x]) * 18.0f;
                    Vector3 n = new Vector3(-dhdx, -dhdy, 1.0f).Normalized();

                    int p4 = (y * size + x) * 4;
                    normalPixels[p4] = (byte)MathF.Round(Math.Clamp(n.X * 0.5f + 0.5f, 0f, 1f) * 255f);
                    normalPixels[p4 + 1] = (byte)MathF.Round(Math.Clamp(n.Y * 0.5f + 0.5f, 0f, 1f) * 255f);
                    normalPixels[p4 + 2] = (byte)MathF.Round(Math.Clamp(n.Z * 0.5f + 0.5f, 0f, 1f) * 255f);
                    normalPixels[p4 + 3] = albedoPixels[p4 + 3];
                }
            }

            Image albedoImg = Image.CreateFromData(size, size, useMipmaps: false, Image.Format.Rgba8, albedoPixels);
            Image normalImg = Image.CreateFromData(size, size, useMipmaps: false, Image.Format.Rgba8, normalPixels);
            Image ormImg = Image.CreateFromData(size, size, useMipmaps: false, Image.Format.Rgb8, ormPixels);
            variants[v] = new CraterDecalTextures(
                ImageTexture.CreateFromImage(albedoImg),
                ImageTexture.CreateFromImage(normalImg),
                ImageTexture.CreateFromImage(ormImg));
        }

        return variants;
    }

    private static float Hash2D(int ix, int iy)
    {
        uint h = (uint)(ix * 374761393 + iy * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0x00FFFFFFu) * (1f / 16777216f);
    }

    private static float ValueNoise2D(float x, float y)
    {
        int ix = (int)MathF.Floor(x);
        int iy = (int)MathF.Floor(y);
        float fx = x - ix;
        float fy = y - iy;
        float u = fx * fx * (3f - 2f * fx);
        float v = fy * fy * (3f - 2f * fy);
        float a = Hash2D(ix, iy);
        float b = Hash2D(ix + 1, iy);
        float c = Hash2D(ix, iy + 1);
        float d = Hash2D(ix + 1, iy + 1);
        return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
    }

    private static float Fbm2D(float x, float y)
    {
        float sum = 0f;
        float amp = 0.5f;
        float freq = 1f;
        for (int o = 0; o < 4; o++)
        {
            sum += amp * ValueNoise2D(x * freq, y * freq);
            freq *= 2.03f;
            amp *= 0.5f;
        }
        return sum;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / MathF.Max(1e-5f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static CurveTexture Grow(float start)
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, start));
        curve.AddPoint(new Vector2(1f, 1f));
        return new CurveTexture { Curve = curve };
    }

    private static CurveTexture CreatePlumeScaleCurve()
    {
        // Fast explosive initial expansion (0..0.8s) transitioning into slow billowing drift
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 0.14f));
        curve.AddPoint(new Vector2(0.08f, 0.52f));
        curve.AddPoint(new Vector2(0.35f, 0.84f));
        curve.AddPoint(new Vector2(1f, 1.0f));
        return new CurveTexture { Curve = curve };
    }

    private static CurveTexture CreateContrailScaleCurve()
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 0.08f));
        curve.AddPoint(new Vector2(0.08f, 0.28f));
        curve.AddPoint(new Vector2(0.38f, 0.64f));
        curve.AddPoint(new Vector2(1f, 1.0f));
        return new CurveTexture { Curve = curve };
    }

    private static CurveTexture CreateEjectaJetScaleCurve()
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 0.38f));
        curve.AddPoint(new Vector2(0.22f, 1.0f));
        curve.AddPoint(new Vector2(0.75f, 0.92f));
        curve.AddPoint(new Vector2(1f, 0.45f));
        return new CurveTexture { Curve = curve };
    }

    private static GradientTexture1D CreateEjectaJetRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.18f, 0.65f, 1f],
            Colors =
            [
                new Color(0.95f, 0.88f, 0.78f, 0.92f),
                new Color(0.92f, 0.86f, 0.78f, 0.84f),
                new Color(0.85f, 0.80f, 0.72f, 0.44f),
                new Color(0.80f, 0.76f, 0.68f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static CurveTexture CreateFireballScaleCurve()
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 0.32f));
        curve.AddPoint(new Vector2(0.18f, 1.0f));
        curve.AddPoint(new Vector2(0.58f, 0.80f));
        curve.AddPoint(new Vector2(1f, 0.20f));
        return new CurveTexture { Curve = curve };
    }

    private static CurveTexture CreateDebrisScaleCurve()
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 0.9f));
        curve.AddPoint(new Vector2(0.75f, 1.0f));
        curve.AddPoint(new Vector2(1f, 0.4f));
        return new CurveTexture { Curve = curve };
    }

    private static GradientTexture1D Fade(Color color)
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.18f, 1f],
            Colors = [color, color, new Color(color.R, color.G, color.B, 0f)],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static CurveTexture Shrink(float endScale)
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 1f));
        curve.AddPoint(new Vector2(1f, endScale * 0.3f));
        return new CurveTexture { Curve = curve };
    }

    // Per-particle initial variation ramps so no two puffs in a column share identical monochrome tint.
    private static GradientTexture1D CreateDustVariationRamp()
    {
        Gradient g = new()
        {
            Offsets = [0f, 0.5f, 1f],
            Colors = [new Color(0.84f, 0.80f, 0.72f), new Color(1.0f, 0.98f, 0.94f), new Color(0.74f, 0.68f, 0.58f)],
        };
        return new GradientTexture1D { Gradient = g };
    }

    private static GradientTexture1D CreateSootVariationRamp()
    {
        Gradient g = new()
        {
            Offsets = [0f, 0.5f, 1f],
            Colors = [new Color(0.70f, 0.70f, 0.72f), new Color(1.0f, 1.0f, 1.0f), new Color(0.52f, 0.50f, 0.48f)],
        };
        return new GradientTexture1D { Gradient = g };
    }

    private static GradientTexture1D CreateClodVariationRamp()
    {
        Gradient g = new()
        {
            Offsets = [0f, 0.5f, 1f],
            Colors = [new Color(0.75f, 0.65f, 0.52f), new Color(1.0f, 0.96f, 0.90f), new Color(0.45f, 0.40f, 0.34f)],
        };
        return new GradientTexture1D { Gradient = g };
    }

    private static GradientTexture1D CreateArtilleryPlumeVariationRamp()
    {
        Gradient g = new()
        {
            Offsets = [0f, 0.45f, 1f],
            Colors = [new Color(0.55f, 0.50f, 0.45f), new Color(0.95f, 0.90f, 0.84f), new Color(0.75f, 0.65f, 0.52f)],
        };
        return new GradientTexture1D { Gradient = g };
    }

    private static GradientTexture1D CreateFireRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.25f, 0.65f, 1f],
            Colors =
            [
                new Color(1.9f, 1.35f, 0.46f, 0.82f),
                new Color(1.3f, 0.44f, 0.07f, 0.62f),
                new Color(0.60f, 0.12f, 0.02f, 0.30f),
                new Color(0.10f, 0.03f, 0.01f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static GradientTexture1D CreateExplosionFireRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.14f, 0.44f, 0.80f, 1f],
            Colors =
            [
                new Color(3.2f, 2.35f, 1.05f, 0.90f),
                new Color(2.0f, 0.72f, 0.12f, 0.74f),
                new Color(0.95f, 0.22f, 0.03f, 0.40f),
                new Color(0.28f, 0.06f, 0.02f, 0.12f),
                new Color(0.05f, 0.02f, 0.01f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static GradientTexture1D CreateSparksRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.24f, 0.68f, 1f],
            Colors =
            [
                new Color(3.2f, 2.15f, 0.72f, 0.96f),
                new Color(2.2f, 0.78f, 0.12f, 0.82f),
                new Color(1.05f, 0.24f, 0.03f, 0.38f),
                new Color(0.30f, 0.05f, 0.01f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static GradientTexture1D CreateDebrisRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.72f, 1f],
            Colors =
            [
                new Color(0.22f, 0.17f, 0.12f, 0.96f),
                new Color(0.26f, 0.21f, 0.15f, 0.88f),
                new Color(0.30f, 0.25f, 0.19f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Linear-space propellant backblast ramp (hot orange flash -> pale warm grey exhaust/dust cloud).
    private static GradientTexture1D CreateBackblastRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.06f, 0.24f, 0.64f, 1f],
            Colors =
            [
                new Color(1.05f, 0.52f, 0.16f, 0.88f),
                new Color(0.38f, 0.35f, 0.30f, 0.82f),
                new Color(0.32f, 0.30f, 0.27f, 0.64f),
                new Color(0.28f, 0.27f, 0.25f, 0.28f),
                new Color(0.25f, 0.25f, 0.24f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Linear-space ground-deflected dust bank under rocket backblast.
    private static GradientTexture1D CreateLaunchGroundBankRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.14f, 0.56f, 1f],
            Colors =
            [
                new Color(0.30f, 0.25f, 0.18f, 0.78f),
                new Color(0.28f, 0.24f, 0.18f, 0.66f),
                new Color(0.25f, 0.23f, 0.19f, 0.32f),
                new Color(0.23f, 0.22f, 0.20f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static GradientTexture1D CreateRocketContrailRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.04f, 0.24f, 0.62f, 0.88f, 1f],
            Colors =
            [
                new Color(0.92f, 0.84f, 0.68f, 0.88f),
                new Color(0.76f, 0.75f, 0.72f, 0.78f),
                new Color(0.64f, 0.64f, 0.63f, 0.52f),
                new Color(0.56f, 0.57f, 0.58f, 0.22f),
                new Color(0.50f, 0.52f, 0.54f, 0.08f),
                new Color(0.48f, 0.50f, 0.52f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    private static GradientTexture1D CreateRpgContrailRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.06f, 0.28f, 0.66f, 1f],
            Colors =
            [
                new Color(0.90f, 0.80f, 0.64f, 0.78f),
                new Color(0.68f, 0.67f, 0.65f, 0.62f),
                new Color(0.56f, 0.56f, 0.55f, 0.36f),
                new Color(0.48f, 0.49f, 0.50f, 0.14f),
                new Color(0.45f, 0.47f, 0.48f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Linear-space A-IX-1 RDX HEAT detonation: crisp incandescent ignition rim -> neutral charcoal-black soot puff.
    private static GradientTexture1D CreateHeatSmokeRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.025f, 0.24f, 0.64f, 1f],
            Colors =
            [
                new Color(0.42f, 0.16f, 0.04f, 0.92f),
                new Color(0.018f, 0.018f, 0.019f, 0.94f),
                new Color(0.034f, 0.034f, 0.036f, 0.80f),
                new Color(0.065f, 0.066f, 0.068f, 0.34f),
                new Color(0.095f, 0.096f, 0.100f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Linear-space 122mm HE / heavy earth plume: tight ignition core -> dark scorched ash-earth -> settling dust column.
    private static GradientTexture1D CreateArtilleryPlumeRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.022f, 0.18f, 0.48f, 0.82f, 1f],
            Colors =
            [
                new Color(0.45f, 0.18f, 0.04f, 0.94f),
                new Color(0.026f, 0.024f, 0.022f, 0.94f),
                new Color(0.048f, 0.044f, 0.039f, 0.84f),
                new Color(0.088f, 0.082f, 0.074f, 0.50f),
                new Color(0.130f, 0.125f, 0.118f, 0.18f),
                new Color(0.165f, 0.162f, 0.156f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Tapered flame profile: dense bright core at base tapering cleanly to a sharp tip with zero floating round blobs.
    private static CurveTexture CreateFlameTaperCurve()
    {
        Curve curve = new();
        curve.AddPoint(new Vector2(0f, 0.88f));
        curve.AddPoint(new Vector2(0.22f, 1.08f));
        curve.AddPoint(new Vector2(0.58f, 0.62f));
        curve.AddPoint(new Vector2(0.85f, 0.22f));
        curve.AddPoint(new Vector2(1f, 0.04f));
        return new CurveTexture { Curve = curve };
    }

    // Linear-space oily carbon-black smoke ramp with subtle warm fire-bounce at the base of the plume.
    private static GradientTexture1D CreateSmokeRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.09f, 0.28f, 0.72f, 1f],
            Colors =
            [
                new Color(0.18f, 0.06f, 0.015f, 0.92f),
                new Color(0.013f, 0.012f, 0.012f, 0.95f),
                new Color(0.020f, 0.019f, 0.020f, 0.88f),
                new Color(0.042f, 0.041f, 0.042f, 0.50f),
                new Color(0.068f, 0.068f, 0.072f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Towering intense petroleum/cordite smoke pillar with stronger warm orange fire under-lighting at base.
    private static GradientTexture1D CreateCookOffSmokeRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.12f, 0.30f, 0.76f, 1f],
            Colors =
            [
                new Color(0.30f, 0.10f, 0.022f, 0.95f),
                new Color(0.011f, 0.011f, 0.011f, 0.96f),
                new Color(0.018f, 0.017f, 0.018f, 0.90f),
                new Color(0.038f, 0.038f, 0.040f, 0.54f),
                new Color(0.064f, 0.065f, 0.069f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }

    // Medium-dark grey diesel exhaust/engine smoke for immobilized knocked-out vehicles (clearly lighter than oil fire).
    private static GradientTexture1D CreateLightEngineSmokeRamp()
    {
        Gradient gradient = new()
        {
            Offsets = [0f, 0.28f, 0.72f, 1f],
            Colors =
            [
                new Color(0.058f, 0.058f, 0.056f, 0.70f),
                new Color(0.095f, 0.096f, 0.094f, 0.48f),
                new Color(0.135f, 0.138f, 0.135f, 0.22f),
                new Color(0.17f, 0.17f, 0.17f, 0f),
            ],
        };
        return new GradientTexture1D { Gradient = gradient };
    }
}
