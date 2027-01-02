using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;

namespace DeadGround.Client;

internal partial class CombatEffects : Node3D
{
    public const int MaxTracers = 96;
    public const int MaxMuzzleFlashes = 48;
    public const int MaxSmokePuffs = 224;
    public const int MaxImpacts = 32;
    public const int MaxSparks = 24;
    public const int MaxExplosions = 48;
    public const int MaxShockwaves = 32;
    public const int MaxArtilleryPlumes = 32;
    public const int MaxRockets = 48;
    public const int MaxRpgProjectiles = 16;
    public const int MaxResidues = 64;
    public const int MaxArtilleryCraters = 96;
    public const int MaxPendingImpacts = 16;
    public const int MaxAudioPlayers = 8;
    public const int MaxBlastDust = 6;
    public const int MaxBarrelSmoke = 6;
    public const int MaxRocketBackblasts = 16;
    public const int MaxRpgBackblasts = 8;
    public const int MaxArtilleryBursts = 16;
    public const int MaxImpactSparkBursts = 8;
    public const int MaxHeatImpacts = 12;
    public const int MaxFlashLights = 8;
    public const int MaxShadowFlashLights = 2;
    public const int MaxGuidedMissiles = 32;
    public const int MaxFlares = 96;
    public const int MaxAirbursts = 16;
    public const int EventHistorySize = 256;

    public const float TracerSpeed = 160f;
    public const float TracerLength = 3.2f;
    public const float TracerThickness = 0.28f;
    public const float MinTracerDuration = 0.08f;
    public const float MaxTracerDuration = 0.22f;

    public const float MuzzleFlashLifetime = 0.08f;
    public const float SmokePuffLifetime = 0.40f;
    public const float RocketTrailSmokeLifetime = 1.65f;
    public const float RocketTrailEmitInterval = 0.065f;
    public const float ImpactLifetime = 0.16f;
    public const float SparksLifetime = 0.20f;
    public const float ExplosionLifetime = 0.36f;
    public const float ArtilleryFireballLifetime = 0.16f;
    public const float ShockwaveLifetime = 0.20f;
    public const float HowitzerBrakeJetLifetime = 0.24f;
    public const int MaxHowitzerBrakeJets = 18;
    public const float ArtilleryPlumeLifetime = 4.60f;
    public const float ResidueLifetime = 15.0f;
    public const float ResidueFadeStart = 4.0f;
    public const float ArtilleryCraterLifetime = 240.0f;
    public const float ArtilleryCraterFadeStart = 25.0f;
    // Muzzle blast dust is strongest for a gun close to the ground and fades out above this height.
    public const float BlastDustMaxMuzzleHeight = 3.5f;
    // Shot particles are skipped for events older than this; younger ones are fast-forwarded.
    public const float GunParticlesMaxEventAge = 0.2f;

    private static readonly StringName TracerTintParam = "tracer_tint";
    private static readonly Vector3 CannonTracerTint = new(1.08f, 0.98f, 0.84f);
    private static readonly Vector3 MgTracerTint = new(1.06f, 0.80f, 0.46f);
    private static readonly Vector3 VulcanTracerTint = new(1.95f, 0.62f, 0.14f);
    private static readonly Vector3 VulcanHotTracerTint = new(2.25f, 1.38f, 0.56f);
    private static readonly Vector3 SovietRifleTracerTint = new(0.66f, 1.06f, 0.50f);
    private static readonly Vector3 NatoRifleTracerTint = new(1.12f, 0.56f, 0.34f);

    private readonly HeightMap _map;
    private readonly StaticGeometry? _geometry;
    private readonly GpuParticles3D[] _blastDust = new GpuParticles3D[MaxBlastDust];
    private readonly GpuParticles3D[] _barrelSmoke = new GpuParticles3D[MaxBarrelSmoke];
    private readonly GpuParticles3D[] _rocketBackblasts = new GpuParticles3D[MaxRocketBackblasts];
    private readonly GpuParticles3D[] _rpgBackblasts = new GpuParticles3D[MaxRpgBackblasts];
    private readonly GpuParticles3D[] _rocketLaunchGroundBanks = new GpuParticles3D[MaxRocketBackblasts];
    private readonly GpuParticles3D[] _artilleryFireballs = new GpuParticles3D[MaxArtilleryBursts];
    private readonly GpuParticles3D[] _artillerySparks = new GpuParticles3D[MaxArtilleryBursts];
    private readonly GpuParticles3D[] _artilleryDebris = new GpuParticles3D[MaxArtilleryBursts];
    private readonly GpuParticles3D[] _artilleryEjectaJets = new GpuParticles3D[MaxArtilleryBursts];
    private readonly GpuParticles3D[] _artilleryGroundDustRings = new GpuParticles3D[MaxArtilleryBursts];
    private readonly GpuParticles3D[] _artilleryDirtPlumes = new GpuParticles3D[MaxArtilleryBursts];
    private readonly GpuParticles3D[] _impactSparkBursts = new GpuParticles3D[MaxImpactSparkBursts];
    private readonly GpuParticles3D[] _heatImpactSmokes = new GpuParticles3D[MaxHeatImpacts];
    private readonly GpuParticles3D[] _heatImpactSparks = new GpuParticles3D[MaxHeatImpacts];
    private readonly GpuParticles3D[] _airburstSmokePuffs = new GpuParticles3D[MaxAirbursts];
    private readonly GpuParticles3D[] _airburstShrapnelSparks = new GpuParticles3D[MaxAirbursts];
    private const int MaxWaterSplashes = 24;
    private const int MaxConcreteDust = 12;
    private readonly GpuParticles3D[] _waterSplashPlumes = new GpuParticles3D[MaxWaterSplashes];
    private readonly GpuParticles3D[] _waterSplashSprays = new GpuParticles3D[MaxWaterSplashes];
    private readonly GpuParticles3D[] _concreteDust = new GpuParticles3D[MaxConcreteDust];
    private int _nextWaterSplash;
    private int _nextConcreteDust;
    private readonly TimedLight[] _flashLights = new TimedLight[MaxFlashLights];
    private readonly TimedLight[] _shadowFlashLights = new TimedLight[MaxShadowFlashLights];
    private ShaderMaterial? _smokePuffMaterial;
    private ShaderMaterial? _artilleryPlumeMaterial;
    private int _nextBlastDust;
    private int _nextBarrelSmoke;
    private int _nextRocketBackblast;
    private int _nextRpgBackblast;
    private int _nextArtilleryBurst;
    private int _nextImpactSparkBurst;
    private int _nextHeatImpact;
    private int _nextAirburst;

    public Action<Vector3, float>? OnBlastImpulse { get; set; }

    internal GpuParticles3D[] BlastDust => _blastDust;
    internal GpuParticles3D[] BarrelSmoke => _barrelSmoke;
    internal GpuParticles3D[] RpgBackblasts => _rpgBackblasts;
    internal GpuParticles3D[] ImpactSparkBursts => _impactSparkBursts;
    internal GpuParticles3D[] HeatImpactSmokes => _heatImpactSmokes;
    private readonly uint[] _recentEventIds = new uint[EventHistorySize];
    private int _recentEventIndex;

    private readonly Random _presentationRng = new(42);

    internal struct TimedTracer
    {
        public MeshInstance3D Mesh;
        public Vector3 Origin;
        public Vector3 Target;
        public Vector3 Direction;
        public float TotalDistance;
        public float TotalDuration;
        public float ElapsedTime;
        public float DelayRemaining;
        public float StreakLength;
        public float Thickness;
        public bool Active;
    }

    internal struct TimedMesh
    {
        public MeshInstance3D Mesh;
        public float Lifetime;
        public float MaxLifetime;
        public float DelayRemaining;
        public Vector3 Velocity;
        public float InitialScale;
        public float TargetScale;
        public Vector3 InitialScaleVector;
        public bool Active;
        public bool ScaleDown;
        public bool ScaleUp;
        public bool FadeAlpha;
    }

    internal struct TimedRocket
    {
        public Node3D Root;
        public MeshInstance3D BodyMesh;
        public MeshInstance3D FlameMesh;
        public MeshInstance3D GlowMesh;
        public GpuParticles3D Contrail;
        public System.Numerics.Vector3 Origin;
        public System.Numerics.Vector3 Target;
        public float ApexHeight;
        public float TotalDuration;
        public float ElapsedTime;
        public float SmokeAccumulator;
        public bool IncomingSoundPlayed;
        public bool IsHowitzerShell;
        public bool Active;
    }

    internal struct TimedRpgProjectile
    {
        public Node3D Root;
        public MeshInstance3D WarheadMesh;
        public MeshInstance3D MotorShaftMesh;
        public MeshInstance3D FlameMesh;
        public MeshInstance3D TracerStreakMesh;
        public MeshInstance3D TracerDotMesh;
        public GpuParticles3D Contrail;
        public Vector3 Origin;
        public Vector3 Target;
        public float TotalDistance;
        public float ApexHeight;
        public float TotalDuration;
        public float ElapsedTime;
        public bool IgnitionFlashTriggered;
        public bool Active;
    }

    internal struct TrackedGuidedMissile
    {
        public uint MissileId;
        public Node3D Root;
        public MeshInstance3D BodyMesh;
        public MeshInstance3D FlameMesh;
        public MeshInstance3D GlowMesh;
        public GpuParticles3D Contrail;
        public float TrailLingerRemaining;
        public bool SeenThisFrame;
        public bool Active;
    }

    internal struct TimedFlare
    {
        public Node3D Root;
        public MeshInstance3D CoreMesh;
        public GpuParticles3D SmokeTrail;
        public Vector3 SpawnPosition;
        public Vector3 Velocity;
        public float DelayRemaining;
        public float BurnLifetime;
        public float MaxBurnLifetime;
        public float LingerRemaining;
        public float BaseScale;
        public bool Launched;
        public bool Active;
    }

    private struct TimedLight
    {
        public OmniLight3D Light;
        public float Lifetime;
        public float MaxLifetime;
        public float InitialEnergy;
        public bool Flicker;
        public bool Active;
    }

    private struct TimedDecal
    {
        public Decal Node;
        public float Lifetime;
        public bool Active;
    }

    internal struct PendingImpact
    {
        public Vector3 Target;
        public Vector3 IncomingDirection;
        public HitResult Result;
        public bool IsMachineGun;
        public bool IsRifle;
        public bool IsAntiTankRocket;
        public float DelayRemaining;
        public bool Active;
    }

    internal enum SoundPriority
    {
        TookFire = 1,
        MachineGunBurst = 2,
        Cannon = 3,
        Explosion = 4
    }

    private struct ActiveVoice
    {
        public SoundPriority Priority;
        public float StartTime;
    }

    internal TimedTracer[] Tracers => _tracers;
    internal TimedMesh[] MuzzleFlashes => _muzzleFlashes;
    internal TimedMesh[] HowitzerBrakeJets => _howitzerBrakeJets;
    internal TimedMesh[] SmokePuffs => _smokePuffs;
    internal TimedMesh[] Sparks => _sparks;
    internal TimedMesh[] Impacts => _impacts;
    internal TimedMesh[] Explosions => _explosions;
    internal TimedMesh[] Shockwaves => _shockwaves;
    internal TimedMesh[] ArtilleryPlumes => _artilleryPlumes;
    internal TimedRocket[] Rockets => _rockets;
    internal TimedRpgProjectile[] RpgProjectiles => _rpgProjectiles;
    internal TrackedGuidedMissile[] GuidedMissiles => _guidedMissiles;
    internal TimedFlare[] Flares => _flares;
    internal TimedMesh[] Residues => _residues;
    internal PendingImpact[] PendingImpactsQueue => _pendingImpacts;
    internal AudioStreamPlayer3D[] AudioPlayers => _audioPlayers;

    private readonly TimedTracer[] _tracers = new TimedTracer[MaxTracers];
    private readonly TimedMesh[] _muzzleFlashes = new TimedMesh[MaxMuzzleFlashes];
    private readonly TimedMesh[] _howitzerBrakeJets = new TimedMesh[MaxHowitzerBrakeJets];
    private readonly TimedMesh[] _smokePuffs = new TimedMesh[MaxSmokePuffs];
    private readonly TimedMesh[] _sparks = new TimedMesh[MaxSparks];
    private readonly TimedMesh[] _impacts = new TimedMesh[MaxImpacts];
    private readonly TimedMesh[] _explosions = new TimedMesh[MaxExplosions];
    private readonly TimedMesh[] _shockwaves = new TimedMesh[MaxShockwaves];
    private readonly TimedMesh[] _artilleryPlumes = new TimedMesh[MaxArtilleryPlumes];
    private readonly TimedRocket[] _rockets = new TimedRocket[MaxRockets];
    private readonly TimedRpgProjectile[] _rpgProjectiles = new TimedRpgProjectile[MaxRpgProjectiles];
    private readonly TrackedGuidedMissile[] _guidedMissiles = new TrackedGuidedMissile[MaxGuidedMissiles];
    private readonly TimedFlare[] _flares = new TimedFlare[MaxFlares];
    private readonly TimedMesh[] _residues = new TimedMesh[MaxResidues];
    private readonly TimedDecal[] _artilleryCraters = new TimedDecal[MaxArtilleryCraters];
    private readonly PendingImpact[] _pendingImpacts = new PendingImpact[MaxPendingImpacts];

    private readonly AudioStreamPlayer3D[] _audioPlayers = new AudioStreamPlayer3D[MaxAudioPlayers];
    private readonly ActiveVoice[] _activeVoices = new ActiveVoice[MaxAudioPlayers];
    private readonly AudioListener3D _audioListener;
    private readonly AudioStreamPlayer _warningAudioPlayer;
    private float _warningCooldownRemaining;
    // A few seeds of the same gun report, so a series of shots does not repeat one sample.
    public const int CannonVariantCount = 3;
    private readonly AudioStreamWav[] _cannonVariants = new AudioStreamWav[CannonVariantCount];
    internal AudioStreamWav[] CannonVariants => _cannonVariants;
    public const int MgBurstVariantCount = 3;
    private readonly AudioStreamWav[] _mgBurstVariants = new AudioStreamWav[MgBurstVariantCount];
    internal AudioStreamWav[] MgBurstVariants => _mgBurstVariants;
    public const int VulcanBurstVariantCount = 3;
    private readonly AudioStreamWav[] _vulcanBurstVariants = new AudioStreamWav[VulcanBurstVariantCount];
    internal AudioStreamWav[] VulcanBurstVariants => _vulcanBurstVariants;
    public const int RifleVariantCount = 3;
    private readonly AudioStreamWav[] _rifleVariants = new AudioStreamWav[RifleVariantCount];
    internal AudioStreamWav[] RifleVariants => _rifleVariants;
    public const int Ak74VariantCount = 3;
    private readonly AudioStreamWav[] _ak74Variants = new AudioStreamWav[Ak74VariantCount];
    internal AudioStreamWav[] Ak74Variants => _ak74Variants;
    public const int RpgLaunchVariantCount = 3;
    private readonly AudioStreamWav[] _rpgLaunchVariants = new AudioStreamWav[RpgLaunchVariantCount];
    internal AudioStreamWav[] RpgLaunchVariants => _rpgLaunchVariants;
    public const int RpgImpactVariantCount = 3;
    private readonly AudioStreamWav[] _rpgImpactVariants = new AudioStreamWav[RpgImpactVariantCount];
    internal AudioStreamWav[] RpgImpactVariants => _rpgImpactVariants;
    public const int RocketLaunchVariantCount = 3;
    private readonly AudioStreamWav[] _rocketLaunchVariants = new AudioStreamWav[RocketLaunchVariantCount];
    internal AudioStreamWav[] RocketLaunchVariants => _rocketLaunchVariants;
    public const int ArtilleryImpactVariantCount = 3;
    private readonly AudioStreamWav[] _artilleryImpactVariants = new AudioStreamWav[ArtilleryImpactVariantCount];
    internal AudioStreamWav[] ArtilleryImpactVariants => _artilleryImpactVariants;
    public const int RocketIncomingVariantCount = 3;
    private readonly AudioStreamWav[] _rocketIncomingVariants = new AudioStreamWav[RocketIncomingVariantCount];
    internal AudioStreamWav[] RocketIncomingVariants => _rocketIncomingVariants;
    public const int HowitzerFireVariantCount = 3;
    private readonly AudioStreamWav[] _howitzerFireVariants = new AudioStreamWav[HowitzerFireVariantCount];
    internal AudioStreamWav[] HowitzerFireVariants => _howitzerFireVariants;
    public const int HowitzerIncomingVariantCount = 3;
    private readonly AudioStreamWav[] _howitzerIncomingVariants = new AudioStreamWav[HowitzerIncomingVariantCount];
    internal AudioStreamWav[] HowitzerIncomingVariants => _howitzerIncomingVariants;
    public const int HowitzerImpactVariantCount = 3;
    private readonly AudioStreamWav[] _howitzerImpactVariants = new AudioStreamWav[HowitzerImpactVariantCount];
    internal AudioStreamWav[] HowitzerImpactVariants => _howitzerImpactVariants;
    public const int SamLaunchVariantCount = 3;
    private readonly AudioStreamWav[] _samLaunchVariants = new AudioStreamWav[SamLaunchVariantCount];
    internal AudioStreamWav[] SamLaunchVariants => _samLaunchVariants;
    public const int FlarePopVariantCount = 3;
    private readonly AudioStreamWav[] _flarePopVariants = new AudioStreamWav[FlarePopVariantCount];
    internal AudioStreamWav[] FlarePopVariants => _flarePopVariants;
    public const int AirburstVariantCount = 3;
    private readonly AudioStreamWav[] _airburstVariants = new AudioStreamWav[AirburstVariantCount];
    internal AudioStreamWav[] AirburstVariants => _airburstVariants;
    private AudioStreamWav? _missileWarningAudio;
    internal SoundPriority GetVoicePriority(int index) => _activeVoices[index].Priority;
    private AudioStreamWav? _tookFireAudio;
    private AudioStreamWav? _groundImpactAudio;
    private AudioStreamWav? _explosionAudio;
    private AudioStreamWav? _waterSplashAudio;
    private AudioStreamWav? _pontoonHydraulicAudio;
    private AudioStreamWav? _pontoonBaySplashLatchAudio;
    private AudioStreamWav? _pontoonBreakupAudio;
    internal AudioStreamWav? PontoonHydraulicAudio => _pontoonHydraulicAudio;
    internal AudioStreamWav? PontoonBaySplashLatchAudio => _pontoonBaySplashLatchAudio;
    internal AudioStreamWav? PontoonBreakupAudio => _pontoonBreakupAudio;

    internal AudioStreamWav? TookFireAudio => _tookFireAudio;
    internal AudioStreamWav? GroundImpactAudio => _groundImpactAudio;

    private int _droppedMeshEffectsCount;
    private int _droppedAudioVoicesCount;
    private int _peakEffectsCount;
    private int _totalAudioRequests;

    public int ActiveTracersCount => CountActiveTracers();
    public int ActiveMuzzleFlashesCount => CountActiveMeshPool(_muzzleFlashes);
    public int ActiveHowitzerBrakeJetsCount => CountActiveMeshPool(_howitzerBrakeJets);
    public int ActiveSmokePuffsCount => CountActiveMeshPool(_smokePuffs);
    public int ActiveSparksCount => CountActiveMeshPool(_sparks);
    public int ActiveImpactsCount => CountActiveMeshPool(_impacts);
    public int ActiveExplosionsCount => CountActiveMeshPool(_explosions);
    public int ActiveShockwavesCount => CountActiveMeshPool(_shockwaves);
    public int ActiveArtilleryPlumesCount => CountActiveMeshPool(_artilleryPlumes);
    public int ActiveRocketsCount => CountActiveRockets() + CountActiveRpgProjectiles();
    public int ActiveRpgProjectilesCount => CountActiveRpgProjectiles();
    public int ActiveGuidedMissilesCount => CountActiveGuidedMissiles();
    public int ActiveFlaresCount => CountActiveFlares();
    public int ActiveResiduesCount => CountActiveMeshPool(_residues);
    public int ActiveArtilleryCratersCount => CountActiveDecalPool(_artilleryCraters);
    public int PendingImpactsCount => CountActivePendingImpacts();

    public int ActiveEffectsCount => CalculateActiveEffectsCount();
    public int DroppedMeshEffectsCount => _droppedMeshEffectsCount;
    public int DroppedAudioVoicesCount => _droppedAudioVoicesCount;
    public int DroppedEffectsCount => _droppedMeshEffectsCount + _droppedAudioVoicesCount;
    public int PeakEffectsCount => _peakEffectsCount;
    public int TotalAudioRequests => _totalAudioRequests;

    public CombatEffects(HeightMap map, StaticGeometry? geometry = null)
    {
        _map = map;
        _geometry = geometry;
        InitTracers();
        InitMuzzleFlashes();
        InitHowitzerBrakeJets();
        InitSmokePuffs();
        InitSparks();
        InitImpacts();
        InitExplosions();
        InitShockwaves();
        InitArtilleryPlumes();
        InitRockets();
        InitRpgProjectiles();
        InitGuidedMissiles();
        InitFlares();
        InitResidues();
        InitArtilleryCraters();
        for (int i = 0; i < MaxBlastDust; i++)
        {
            _blastDust[i] = ParticleEffects.CreateBlastDust();
            AddChild(_blastDust[i]);
        }
        for (int i = 0; i < MaxBarrelSmoke; i++)
        {
            _barrelSmoke[i] = ParticleEffects.CreateBarrelSmoke();
            AddChild(_barrelSmoke[i]);
        }
        for (int i = 0; i < MaxRocketBackblasts; i++)
        {
            _rocketBackblasts[i] = ParticleEffects.CreateRocketBackblast();
            AddChild(_rocketBackblasts[i]);
            _rocketLaunchGroundBanks[i] = ParticleEffects.CreateRocketLaunchGroundBankParticles();
            AddChild(_rocketLaunchGroundBanks[i]);
        }
        for (int i = 0; i < MaxRpgBackblasts; i++)
        {
            _rpgBackblasts[i] = ParticleEffects.CreateRpgBackblastParticles();
            AddChild(_rpgBackblasts[i]);
        }
        for (int i = 0; i < MaxArtilleryBursts; i++)
        {
            _artilleryFireballs[i] = ParticleEffects.CreateArtilleryFireballParticles();
            AddChild(_artilleryFireballs[i]);
            _artillerySparks[i] = ParticleEffects.CreateArtillerySparksParticles();
            AddChild(_artillerySparks[i]);
            _artilleryDebris[i] = ParticleEffects.CreateArtilleryDebrisParticles();
            AddChild(_artilleryDebris[i]);
            _artilleryEjectaJets[i] = ParticleEffects.CreateArtilleryEjectaJetsParticles();
            AddChild(_artilleryEjectaJets[i]);
            _artilleryGroundDustRings[i] = ParticleEffects.CreateArtilleryGroundDustRingParticles();
            AddChild(_artilleryGroundDustRings[i]);
            _artilleryDirtPlumes[i] = ParticleEffects.CreateArtilleryDirtPlumeParticles();
            AddChild(_artilleryDirtPlumes[i]);
        }
        for (int i = 0; i < MaxImpactSparkBursts; i++)
        {
            _impactSparkBursts[i] = ParticleEffects.CreateImpactSparksParticles();
            AddChild(_impactSparkBursts[i]);
        }
        for (int i = 0; i < MaxWaterSplashes; i++)
        {
            _waterSplashPlumes[i] = ParticleEffects.CreateWaterSplashPlume();
            AddChild(_waterSplashPlumes[i]);
            _waterSplashSprays[i] = ParticleEffects.CreateWaterSplashSpray();
            AddChild(_waterSplashSprays[i]);
        }
        for (int i = 0; i < MaxConcreteDust; i++)
        {
            _concreteDust[i] = ParticleEffects.CreateConcreteCollapseDust();
            AddChild(_concreteDust[i]);
        }
        for (int i = 0; i < MaxHeatImpacts; i++)
        {
            _heatImpactSmokes[i] = ParticleEffects.CreateHeatImpactSmoke();
            AddChild(_heatImpactSmokes[i]);
            _heatImpactSparks[i] = ParticleEffects.CreateHeatImpactSparks();
            AddChild(_heatImpactSparks[i]);
        }
        for (int i = 0; i < MaxAirbursts; i++)
        {
            _airburstSmokePuffs[i] = ParticleEffects.CreateAirburstSmokePuff();
            AddChild(_airburstSmokePuffs[i]);
            _airburstShrapnelSparks[i] = ParticleEffects.CreateAirburstShrapnelSparks();
            AddChild(_airburstShrapnelSparks[i]);
        }
        InitFlashLights();

        _audioListener = new AudioListener3D { Name = "CombatAudioListener" };
        AddChild(_audioListener);
        _warningAudioPlayer = new AudioStreamPlayer { Name = "MissileWarningPlayer", VolumeDb = -4.0f };
        AddChild(_warningAudioPlayer);
        try
        {
            _audioListener.MakeCurrent();
        }
        catch
        {
            // Headless safe
        }

        InitAudio();
    }

    public void UpdateListener(Vector3 cameraFocus)
    {
        _audioListener.Position = cameraFocus;
    }

    public void ApplyEnvironment(EnvironmentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ParticleEffects.ApplyEnvironment(profile);
        ParticleEffects.ApplyEnvironmentToLitSmokeMaterial(_smokePuffMaterial);
        ParticleEffects.ApplyEnvironmentToLitSmokeMaterial(_artilleryPlumeMaterial);
    }

    private void InitFlashLights()
    {
        for (int i = 0; i < MaxFlashLights; i++)
        {
            OmniLight3D light = new()
            {
                Name = $"CombatFlashLight_{i}",
                LightColor = new Color(1.0f, 0.64f, 0.24f),
                LightEnergy = 0f,
                OmniRange = 24f,
                OmniAttenuation = 1.45f,
                ShadowEnabled = false,
                Visible = false
            };
            AddChild(light);
            _flashLights[i] = new TimedLight { Light = light, Active = false };
        }

        // Dedicated 2-slot DualParaboloid shadow-casting flash lights reserved for heavy artillery,
        // tank main guns, and major detonations so muzzle flashes cast crisp dynamic shadows at low GPU cost.
        for (int i = 0; i < MaxShadowFlashLights; i++)
        {
            OmniLight3D light = new()
            {
                Name = $"CombatShadowFlashLight_{i}",
                LightColor = new Color(1.0f, 0.64f, 0.24f),
                LightEnergy = 0f,
                OmniRange = 32f,
                OmniAttenuation = 1.45f,
                ShadowEnabled = true,
                OmniShadowMode = OmniLight3D.ShadowMode.DualParaboloid,
                ShadowBias = 0.08f,
                ShadowNormalBias = 1.25f,
                ShadowBlur = 2.4f,
                Visible = false
            };
            AddChild(light);
            _shadowFlashLights[i] = new TimedLight { Light = light, Active = false };
        }
    }

    private void InitTracers()
    {
        Shader tracerShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
instance uniform vec3 tracer_tint = vec3(1.0, 1.0, 1.0);
varying vec3 v_local;
void vertex() {
    v_local = VERTEX;
}
void fragment() {
    // On each long side face of the unit box, one of |x| or |y| is 0.5 while the other runs 0..0.5
    // from the streak centerline to its edge; using min(|x|,|y|) lights the entire glowing streak length.
    float edgeDist = min(abs(v_local.x), abs(v_local.y)) * 2.0;
    float radial = 1.0 - clamp(edgeDist, 0.0, 1.0);
    radial = pow(radial, 1.8);
    float along = clamp(0.5 - v_local.z, 0.0, 1.0);
    float tail = pow(along, 0.75);
    float core = pow(radial, 2.2) * pow(along, 0.35);
    // Natural daylight tracer pyrotechnic glow: crisp warm-white core with caliber/faction sheath tint
    vec3 sheath = vec3(1.85, 0.92, 0.34) * tracer_tint;
    vec3 tip = mix(vec3(3.6, 3.25, 2.25), vec3(3.4, 3.4, 2.6) * tracer_tint, 0.32);
    vec3 col = mix(sheath, tip, core);
    ALBEDO = col;
    ALPHA = radial * tail * 0.90;
}
"""
        };
        ShaderMaterial tracerMat = new() { Shader = tracerShader };
        BoxMesh unitBox = new() { Size = new Vector3(1.0f, 1.0f, 1.0f) };
        for (int i = 0; i < MaxTracers; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = unitBox,
                MaterialOverride = tracerMat,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _tracers[i] = new TimedTracer { Mesh = mesh, Active = false };
        }
    }

    private void InitMuzzleFlashes()
    {
        // Multi-lobe anisotropic muzzle-brake flash: tight forward jet + twin lateral brake vents + hot core.
        Shader flashShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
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
    float s = max(scale_vec.x, max(scale_vec.y, scale_vec.z));
    mat_world[0] *= s;
    mat_world[1] *= s;
    mat_world[2] *= s;
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
}
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r = length(p);
    float ang = atan(p.y, p.x);
    // 4-point crisp asymmetric muzzle blast lobes + intense incandescent heart
    float star = 0.58 + 0.42 * pow(abs(cos(ang * 2.0)), 2.8);
    float core = exp(-r * r * 14.0);
    float lobes = exp(-pow(r / max(0.25, star), 2.0) * 4.8) * 0.72;
    float intensity = clamp(core + lobes, 0.0, 1.0);
    vec3 col = mix(vec3(2.5, 0.92, 0.22), vec3(4.2, 3.5, 2.0), clamp(core * 1.4, 0.0, 1.0));
    ALBEDO = col;
    ALPHA = intensity * 0.92;
}
"""
        };
        ShaderMaterial flashMat = new() { Shader = flashShader };
        QuadMesh flashQuad = new() { Size = new Vector2(2.15f, 2.15f) };
        for (int i = 0; i < MaxMuzzleFlashes; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = flashQuad,
                MaterialOverride = flashMat,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _muzzleFlashes[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitHowitzerBrakeJets()
    {
        // Volumetric 3D expanding bell/cloud muzzle-brake blast plume along local -Z (z = 0 at port -> z = -1 at cloud front).
        // Uses a broad, blunt turbulent profile (never sharp conical spikes) paired with dense surrounding cordite smoke.
        Shader jetShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
varying vec3 v_local;
float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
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
void vertex() {
    float along = clamp(-VERTEX.z, 0.0, 1.0);
    float ang = atan(VERTEX.y, VERTEX.x);
    // Chunky cloud-like propellant billow so outer contour reads as boiling fire rather than a geometric cone
    float billow = 0.82 + 0.36 * sin(ang * 4.0 + along * 9.0 + TIME * 36.0) * sin(along * 3.14159);
    float billow2 = 0.92 + 0.16 * cos(ang * 7.0 - along * 13.0 + TIME * 28.0);
    VERTEX.xy *= billow * billow2;
    v_local = VERTEX;
}
void fragment() {
    float along = clamp(-v_local.z, 0.0, 1.0);
    float ang = atan(v_local.y, v_local.x);
    float fresnel = pow(abs(dot(normalize(NORMAL), normalize(VIEW))), 1.35);

    // Chunky multi-octave boiling propellant cloud noise
    vec2 uv = vec2(ang * 1.9, along * 4.2 - TIME * 11.0);
    float n1 = vnoise(uv);
    float n2 = vnoise(uv * 2.4 + vec2(4.1, -TIME * 7.5));
    float turb = n1 * 0.62 + n2 * 0.38;

    float rootCore = exp(-along * along * 11.0);
    float cloudReach = smoothstep(1.0, 0.30 + turb * 0.40, along);
    float edgeMask = smoothstep(0.10, 0.78, fresnel * (0.48 + 0.90 * turb));

    // Warm realistic cordite fire palette (avoids blowing out to a solid white star)
    float heat = clamp(rootCore * 1.15 + (1.0 - along) * turb * 0.68, 0.0, 1.0);
    vec3 outerFire = vec3(1.85, 0.40, 0.05);
    vec3 midFire = vec3(2.95, 1.18, 0.20);
    vec3 hotCore = vec3(4.35, 3.25, 1.65);
    vec3 col = mix(outerFire, midFire, smoothstep(0.18, 0.62, heat));
    col = mix(col, hotCore, smoothstep(0.66, 0.98, heat));

    float alpha = clamp((rootCore * 0.85 + cloudReach * 0.82) * edgeMask, 0.0, 1.0);
    ALBEDO = col;
    ALPHA = alpha * 0.78;
}
"""
        };
        ShaderMaterial jetMat = new() { Shader = jetShader };

        const int radialSegs = 16;
        (float Z, float R)[] profile =
        [
            (0.00f, 0.24f),
            (-0.16f, 0.68f),
            (-0.44f, 0.98f),
            (-0.74f, 1.00f),
            (-0.92f, 0.72f),
            (-1.00f, 0.34f),
        ];

        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);
        for (int ring = 0; ring < profile.Length - 1; ring++)
        {
            (float z0, float r0) = profile[ring];
            (float z1, float r1) = profile[ring + 1];
            for (int seg = 0; seg < radialSegs; seg++)
            {
                float a0 = seg * Mathf.Tau / radialSegs;
                float a1 = (seg + 1) * Mathf.Tau / radialSegs;
                float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
                float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);

                Vector3 p00 = new(c0 * r0, s0 * r0, z0);
                Vector3 p10 = new(c1 * r0, s1 * r0, z0);
                Vector3 p01 = new(c0 * r1, s0 * r1, z1);
                Vector3 p11 = new(c1 * r1, s1 * r1, z1);

                Vector3 n0 = new Vector3(c0, s0, 0f).Normalized();
                Vector3 n1 = new Vector3(c1, s1, 0f).Normalized();

                st.SetNormal(n0); st.AddVertex(p00);
                st.SetNormal(n1); st.AddVertex(p10);
                st.SetNormal(n1); st.AddVertex(p11);

                st.SetNormal(n0); st.AddVertex(p00);
                st.SetNormal(n1); st.AddVertex(p11);
                st.SetNormal(n0); st.AddVertex(p01);
            }
        }
        ArrayMesh jetMesh = st.Commit();

        for (int i = 0; i < MaxHowitzerBrakeJets; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = jetMesh,
                MaterialOverride = jetMat,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _howitzerBrakeJets[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitSmokePuffs()
    {
        // Linear-space warm cordite/dust grey for unshaded volumetric puff quads.
        _smokePuffMaterial = ParticleEffects.CreateLitSmokeQuadMaterial(
            new Color(0.36f, 0.34f, 0.31f),
            maxAlpha: 0.62f);
        QuadMesh smokeQuad = new() { Size = new Vector2(2.4f, 2.4f) };
        for (int i = 0; i < MaxSmokePuffs; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = smokeQuad,
                MaterialOverride = _smokePuffMaterial,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _smokePuffs[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitSparks()
    {
        StandardMaterial3D sparksMat = new()
        {
            AlbedoColor = new Color(3.2f, 1.8f, 0.45f, 0.92f),
            AlbedoTexture = ParticleEffects.HotGlow,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            BillboardKeepScale = true,
            DisableFog = true
        };
        QuadMesh sparksQuad = new() { Size = new Vector2(1.4f, 1.4f) };
        for (int i = 0; i < MaxSparks; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = sparksQuad,
                MaterialOverride = sparksMat,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _sparks[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitImpacts()
    {
        StandardMaterial3D impactMat = new()
        {
            AlbedoColor = new Color(3.6f, 2.2f, 0.72f, 0.94f),
            AlbedoTexture = ParticleEffects.HotGlow,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            BillboardKeepScale = true,
            DisableFog = true
        };
        QuadMesh impactQuad = new() { Size = new Vector2(2.2f, 2.2f) };
        for (int i = 0; i < MaxImpacts; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = impactQuad,
                MaterialOverride = impactMat,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _impacts[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitExplosions()
    {
        // Turbulent vertex-displaced detonation flash (keeps SphereMesh for test compatibility while
        // eliminating any spherical silhouette via 3D boiling displacement, grazing fade, and soft ground blend).
        Shader fireballShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, cull_back, depth_draw_never, fog_disabled;
uniform sampler2D cloud_tex : source_color;
varying float v_disp;
void vertex() {
    vec3 p = VERTEX * 2.5 + vec3(TIME * 5.2, -TIME * 5.8, TIME * 3.9);
    float w1 = sin(p.x * 2.7 + cos(p.y * 3.1)) * cos(p.z * 2.9 - sin(p.x * 2.3));
    float w2 = sin(p.y * 5.5 - p.z * 4.9) * cos(p.x * 5.1 + p.y * 4.1);
    float disp = w1 * 0.46 + w2 * 0.24;
    VERTEX += NORMAL * disp;
    v_disp = disp;
}
void fragment() {
    vec2 uv1 = UV * 3.2 + vec2(TIME * 1.15, -TIME * 1.35);
    vec2 uv2 = UV * 6.4 + vec2(-TIME * 0.85, TIME * 1.05);
    float n1 = texture(cloud_tex, uv1).a;
    float n2 = texture(cloud_tex, uv2).a;
    float shred = n1 * 0.52 + n2 * 0.48;
    float fresnel = pow(clamp(dot(NORMAL, VIEW), 0.0, 1.0), 2.3);
    // High-contrast soot-crusted blackbody tearing: dark black blast soot veins cutting right across blinding fire
    float heat = clamp(fresnel * 0.72 + shred * 0.62 + v_disp * 0.42 - 0.30, 0.0, 1.0);
    vec3 soot = vec3(0.045, 0.038, 0.032);
    vec3 crimson = vec3(1.45, 0.28, 0.04);
    vec3 flame = vec3(2.85, 0.96, 0.16);
    vec3 core = vec3(4.6, 3.8, 2.2);
    vec3 col = mix(soot, crimson, smoothstep(0.24, 0.46, heat));
    col = mix(col, flame, smoothstep(0.46, 0.70, heat));
    col = mix(col, core, smoothstep(0.74, 0.94, heat));

    ALBEDO = col;
    ALPHA = clamp(smoothstep(0.26, 0.62, shred * fresnel + 0.04) * smoothstep(0.02, 0.28, fresnel), 0.0, 0.90);
}
"""
        };
        ShaderMaterial explosionMat = new() { Shader = fireballShader };
        explosionMat.SetShaderParameter("cloud_tex", ParticleEffects.CloudPuff);
        SphereMesh explosionSphere = new() { Radius = 1.6f, Height = 3.2f, RadialSegments = 20, Rings = 14 };
        for (int i = 0; i < MaxExplosions; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = explosionSphere,
                MaterialOverride = explosionMat,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _explosions[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitShockwaves()
    {
        // Ultra-subtle, fleeting earthy pressure-dust veil (no white sci-fi circle; 3D GPU dust ring carries the volume).
        Shader shockShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never;
uniform sampler2D cloud_tex : source_color;
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float ang = atan(p.y, p.x);
    float n1 = texture(cloud_tex, UV * 2.8 + vec2(0.17, 0.31)).a;
    float n2 = texture(cloud_tex, UV * 5.4 - vec2(0.23, 0.11)).a;
    float warp = sin(ang * 5.0 + 0.7) * 0.045 + cos(ang * 9.0 - 1.3) * 0.032 + (n1 - 0.5) * 0.18 + (n2 - 0.5) * 0.08;
    float r = length(p) + warp;
    float dustVeil = smoothstep(0.42, 0.80, r) * (1.0 - smoothstep(0.82, 0.99, r)) * (n1 * n2 * 1.45);

    ALBEDO = vec3(0.52, 0.46, 0.37);
    ALPHA = clamp(dustVeil * 0.14, 0.0, 0.14);
}
"""
        };
        ShaderMaterial shockMat = new() { Shader = shockShader };
        shockMat.SetShaderParameter("cloud_tex", ParticleEffects.CloudPuff);
        QuadMesh shockQuad = new() { Size = new Vector2(2.0f, 2.0f) };
        for (int i = 0; i < MaxShockwaves; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = shockQuad,
                MaterialOverride = shockMat,
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _shockwaves[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitArtilleryPlumes()
    {
        // Linear-space dark earth/soot tint for unshaded volumetric artillery plumes.
        _artilleryPlumeMaterial = ParticleEffects.CreateLitSmokeQuadMaterial(
            new Color(0.068f, 0.056f, 0.044f),
            maxAlpha: 0.80f);
        QuadMesh plumeQuad = new() { Size = new Vector2(3.2f, 3.4f) };
        for (int i = 0; i < MaxArtilleryPlumes; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = plumeQuad,
                MaterialOverride = _artilleryPlumeMaterial,
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _artilleryPlumes[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitRockets()
    {
        StandardMaterial3D bodyMat = new()
        {
            AlbedoColor = new Color(0.22f, 0.25f, 0.19f),
            Roughness = 0.65f,
            Metallic = 0.28f
        };
        Shader flameShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
varying vec3 v_local;
void vertex() {
    v_local = VERTEX;
}
void fragment() {
    float along = clamp(v_local.y + 0.5, 0.0, 1.0);
    float core = pow(along, 2.3);
    // Supersonic solid-rocket Mach shock diamonds pulsing down the exhaust cone
    float shock_diamonds = 0.84 + 0.16 * pow(0.5 + 0.5 * cos(along * 26.0 - TIME * 42.0), 2.0);
    float flicker = (0.90 + 0.10 * sin(TIME * 76.0 + along * 14.0)) * shock_diamonds;
    vec3 col = mix(vec3(2.6, 0.88, 0.16), vec3(5.0, 4.4, 3.0), core) * flicker;
    ALBEDO = col;
    ALPHA = pow(along, 0.82) * 0.92;
}
"""
        };
        ShaderMaterial flameMat = new() { Shader = flameShader };
        StandardMaterial3D glowHaloMat = new()
        {
            AlbedoColor = new Color(3.6f, 2.1f, 0.75f, 0.82f),
            AlbedoTexture = ParticleEffects.HotGlow,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            BillboardKeepScale = true,
            DisableFog = true
        };
        CylinderMesh bodyMesh = new() { TopRadius = 0.11f, BottomRadius = 0.13f, Height = 2.6f, RadialSegments = 8 };
        CylinderMesh flameMesh = new() { TopRadius = 0.22f, BottomRadius = 0.02f, Height = 2.2f, RadialSegments = 10 };
        QuadMesh glowQuad = new() { Size = new Vector2(1.45f, 1.45f) };

        for (int i = 0; i < MaxRockets; i++)
        {
            Node3D root = new() { Name = $"ArtilleryRocket_{i}", Visible = false };
            MeshInstance3D body = new()
            {
                Mesh = bodyMesh,
                MaterialOverride = bodyMat,
                Rotation = new Vector3(Mathf.Pi * 0.5f, 0f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D flame = new()
            {
                Mesh = flameMesh,
                MaterialOverride = flameMat,
                Position = new Vector3(0f, 0f, 2.35f),
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D glow = new()
            {
                Mesh = glowQuad,
                MaterialOverride = glowHaloMat,
                Position = new Vector3(0f, 0f, 1.45f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            GpuParticles3D contrail = ParticleEffects.CreateRocketContrail();
            contrail.Position = new Vector3(0f, 0f, 1.40f);
            root.AddChild(body);
            root.AddChild(flame);
            root.AddChild(glow);
            root.AddChild(contrail);
            AddChild(root);
            _rockets[i] = new TimedRocket
            {
                Root = root,
                BodyMesh = body,
                FlameMesh = flame,
                GlowMesh = glow,
                Contrail = contrail,
                Active = false
            };
        }
    }

    private void InitRpgProjectiles()
    {
        StandardMaterial3D warheadMat = new()
        {
            AlbedoColor = new Color(0.24f, 0.28f, 0.18f),
            Roughness = 0.62f,
            Metallic = 0.25f
        };
        StandardMaterial3D shaftMat = new()
        {
            AlbedoColor = new Color(0.32f, 0.34f, 0.29f),
            Roughness = 0.55f,
            Metallic = 0.42f
        };
        Shader rpgFlameShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
varying vec3 v_local;
void vertex() {
    v_local = VERTEX;
}
void fragment() {
    float along = clamp(v_local.y + 0.5, 0.0, 1.0);
    float core = pow(along, 2.2);
    float flicker = 0.88 + 0.12 * sin(TIME * 94.0 + along * 16.0);
    vec3 col = mix(vec3(2.8, 0.95, 0.18), vec3(5.6, 4.6, 2.8), core) * flicker;
    ALBEDO = col;
    ALPHA = pow(along, 0.85) * 0.92;
}
"""
        };
        ShaderMaterial flameMat = new() { Shader = rpgFlameShader };
        Shader tracerStreakShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
varying vec3 v_local;
void vertex() {
    v_local = VERTEX;
}
void fragment() {
    // v_local.y runs -1.3 (tail) .. +1.3 (head near grenade base)
    float along = clamp((v_local.y + 1.3) / 2.6, 0.0, 1.0);
    float core = pow(along, 2.6);
    float flicker = 0.90 + 0.10 * sin(TIME * 110.0 + along * 20.0);
    vec3 col = mix(vec3(2.4, 0.45, 0.08), vec3(6.8, 5.2, 2.8), core) * flicker;
    ALBEDO = col;
    ALPHA = pow(along, 1.15) * 0.95;
}
"""
        };
        ShaderMaterial tracerStreakMat = new() { Shader = tracerStreakShader };
        StandardMaterial3D tracerDotMat = new()
        {
            AlbedoColor = new Color(5.8f, 2.7f, 0.72f, 0.98f),
            AlbedoTexture = ParticleEffects.HotGlow,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            BillboardKeepScale = true,
            DisableFog = true
        };

        // Authentic PG-7V silhouette: 85 mm conical/ogive HEAT warhead ahead of slender sustainer motor tube
        // plus readable burning base tracer streak and compact sustainer jet flame.
        CylinderMesh warheadMesh = new() { TopRadius = 0.015f, BottomRadius = 0.078f, Height = 0.40f, RadialSegments = 8 };
        CylinderMesh shaftMesh = new() { TopRadius = 0.036f, BottomRadius = 0.026f, Height = 0.62f, RadialSegments = 6 };
        CylinderMesh flameMesh = new() { TopRadius = 0.13f, BottomRadius = 0.015f, Height = 1.15f, RadialSegments = 8 };
        CylinderMesh tracerStreakMesh = new() { TopRadius = 0.11f, BottomRadius = 0.012f, Height = 2.6f, RadialSegments = 8 };
        QuadMesh tracerQuad = new() { Size = new Vector2(0.85f, 0.85f) };

        for (int i = 0; i < MaxRpgProjectiles; i++)
        {
            Node3D root = new() { Name = $"RpgProjectile_{i}", Visible = false };
            MeshInstance3D warhead = new()
            {
                Mesh = warheadMesh,
                MaterialOverride = warheadMat,
                Position = new Vector3(0f, 0f, -0.24f),
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D shaft = new()
            {
                Mesh = shaftMesh,
                MaterialOverride = shaftMat,
                Position = new Vector3(0f, 0f, 0.26f),
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D flame = new()
            {
                Mesh = flameMesh,
                MaterialOverride = flameMat,
                Position = new Vector3(0f, 0f, 0.84f),
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D tracerStreak = new()
            {
                Mesh = tracerStreakMesh,
                MaterialOverride = tracerStreakMat,
                Position = new Vector3(0f, 0f, 1.68f),
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D tracerDot = new()
            {
                Mesh = tracerQuad,
                MaterialOverride = tracerDotMat,
                Position = new Vector3(0f, 0f, 0.56f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            GpuParticles3D contrail = ParticleEffects.CreateRpgContrail();
            contrail.Position = new Vector3(0f, 0f, 0.62f);
            root.AddChild(warhead);
            root.AddChild(shaft);
            root.AddChild(flame);
            root.AddChild(tracerStreak);
            root.AddChild(tracerDot);
            root.AddChild(contrail);
            AddChild(root);
            _rpgProjectiles[i] = new TimedRpgProjectile
            {
                Root = root,
                WarheadMesh = warhead,
                MotorShaftMesh = shaft,
                FlameMesh = flame,
                TracerStreakMesh = tracerStreak,
                TracerDotMesh = tracerDot,
                Contrail = contrail,
                Active = false
            };
        }
    }

    private void InitGuidedMissiles()
    {
        StandardMaterial3D bodyMat = new()
        {
            AlbedoColor = new Color(0.84f, 0.85f, 0.82f),
            Roughness = 0.45f,
            Metallic = 0.25f
        };
        Shader flameShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
varying vec3 v_local;
void vertex() {
    v_local = VERTEX;
}
void fragment() {
    float along = clamp(v_local.y + 0.5, 0.0, 1.0);
    float core = pow(along, 2.0);
    float diamonds = 0.82 + 0.18 * pow(0.5 + 0.5 * cos(along * 28.0 - TIME * 54.0), 2.0);
    float flicker = (0.90 + 0.10 * sin(TIME * 88.0 + along * 16.0)) * diamonds;
    vec3 col = mix(vec3(3.0, 1.15, 0.22), vec3(6.2, 5.4, 3.8), core) * flicker;
    ALBEDO = col;
    ALPHA = pow(along, 0.78) * 0.96;
}
"""
        };
        ShaderMaterial flameMat = new() { Shader = flameShader };
        StandardMaterial3D glowHaloMat = new()
        {
            AlbedoColor = new Color(4.5f, 2.8f, 1.1f, 0.90f),
            AlbedoTexture = ParticleEffects.HotGlow,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            BillboardKeepScale = true,
            DisableFog = true
        };
        CylinderMesh bodyMesh = new() { TopRadius = 0.085f, BottomRadius = 0.105f, Height = 2.35f, RadialSegments = 8 };
        CylinderMesh flameMesh = new() { TopRadius = 0.24f, BottomRadius = 0.02f, Height = 2.6f, RadialSegments = 10 };
        QuadMesh glowQuad = new() { Size = new Vector2(2.4f, 2.4f) };

        for (int i = 0; i < MaxGuidedMissiles; i++)
        {
            Node3D root = new() { Name = $"GuidedMissile_{i}", Visible = false };
            MeshInstance3D body = new()
            {
                Mesh = bodyMesh,
                MaterialOverride = bodyMat,
                Rotation = new Vector3(Mathf.Pi * 0.5f, 0f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D flame = new()
            {
                Mesh = flameMesh,
                MaterialOverride = flameMat,
                Position = new Vector3(0f, 0f, 2.35f),
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            MeshInstance3D glow = new()
            {
                Mesh = glowQuad,
                MaterialOverride = glowHaloMat,
                Position = new Vector3(0f, 0f, 1.35f),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            GpuParticles3D contrail = ParticleEffects.CreateSamContrail();
            contrail.Position = new Vector3(0f, 0f, 1.30f);
            root.AddChild(body);
            root.AddChild(flame);
            root.AddChild(glow);
            root.AddChild(contrail);
            AddChild(root);
            _guidedMissiles[i] = new TrackedGuidedMissile
            {
                Root = root,
                BodyMesh = body,
                FlameMesh = flame,
                GlowMesh = glow,
                Contrail = contrail,
                Active = false
            };
        }
    }

    private void InitFlares()
    {
        // Dazzling incandescent magnesium decoy flare shader: blinding white-gold starburst + flicker.
        Shader flareShader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, fog_disabled;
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
    float s = max(scale_vec.x, max(scale_vec.y, scale_vec.z));
    mat_world[0] *= s;
    mat_world[1] *= s;
    mat_world[2] *= s;
    MODELVIEW_MATRIX = VIEW_MATRIX * mat_world;
}
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r = length(p);
    float ang = atan(p.y, p.x);
    float rays = 0.55 + 0.45 * pow(abs(cos(ang * 3.0 + TIME * 1.4)), 4.0);
    float flicker = 0.88 + 0.12 * sin(TIME * 52.0);
    float core = exp(-r * r * 18.0);
    float halo = exp(-r * r * 3.8) * 0.62 + exp(-pow(r / max(0.22, rays), 2.0) * 6.5) * 0.45;
    float intensity = clamp((core + halo) * flicker, 0.0, 1.0);
    vec3 col = mix(vec3(3.4, 1.85, 0.48), vec3(7.5, 6.9, 5.4), clamp(core * 1.5, 0.0, 1.0));
    ALBEDO = col;
    ALPHA = intensity * 0.96;
}
"""
        };
        ShaderMaterial flareMat = new() { Shader = flareShader };
        QuadMesh flareQuad = new() { Size = new Vector2(3.6f, 3.6f) };

        for (int i = 0; i < MaxFlares; i++)
        {
            Node3D root = new() { Name = $"DecoyFlare_{i}", Visible = false };
            MeshInstance3D core = new()
            {
                Mesh = flareQuad,
                MaterialOverride = flareMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            GpuParticles3D smokeTrail = ParticleEffects.CreateFlareSmokeTrail();
            root.AddChild(core);
            root.AddChild(smokeTrail);
            AddChild(root);
            _flares[i] = new TimedFlare
            {
                Root = root,
                CoreMesh = core,
                SmokeTrail = smokeTrail,
                Active = false
            };
        }
    }

    private void InitResidues()
    {
        ShaderMaterial residueMat = ParticleEffects.CreateCraterMaterial();
        QuadMesh craterQuad = new() { Size = new Vector2(4.4f, 4.4f) };
        for (int i = 0; i < MaxResidues; i++)
        {
            MeshInstance3D mesh = new()
            {
                Mesh = craterQuad,
                MaterialOverride = residueMat,
                Rotation = new Vector3(-Mathf.Pi * 0.5f, 0f, 0f),
                Visible = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(mesh);
            _residues[i] = new TimedMesh { Mesh = mesh, Active = false };
        }
    }

    private void InitArtilleryCraters()
    {
        ParticleEffects.CraterDecalTextures[] variants = ParticleEffects.CraterDecalVariants;
        for (int i = 0; i < MaxArtilleryCraters; i++)
        {
            ParticleEffects.CraterDecalTextures tex = variants[i % variants.Length];
            Decal decal = new()
            {
                Name = $"ArtilleryCraterDecal_{i}",
                TextureAlbedo = tex.Albedo,
                TextureNormal = tex.Normal,
                TextureOrm = tex.Orm,
                AlbedoMix = 1.0f,
                UpperFade = 0.35f,
                LowerFade = 0.35f,
                NormalFade = 0.45f,
                Size = new Vector3(8.5f, 2.4f, 8.5f),
                Modulate = Colors.White,
                Visible = false
            };
            AddChild(decal);
            _artilleryCraters[i] = new TimedDecal { Node = decal, Active = false };
        }
    }

    private void InitAudio()
    {
        for (int i = 0; i < CannonVariantCount; i++)
            _cannonVariants[i] = CannonSound.CreateStream(1337 + i);
        for (int i = 0; i < MgBurstVariantCount; i++)
            _mgBurstVariants[i] = CannonSound.CreateBurstStream(2000 + i * 17);
        for (int i = 0; i < VulcanBurstVariantCount; i++)
            _vulcanBurstVariants[i] = CannonSound.CreateVulcanBurstStream(2500 + i * 23);
        for (int i = 0; i < RifleVariantCount; i++)
            _rifleVariants[i] = CannonSound.CreateRifleStream(3000 + i * 29);
        for (int i = 0; i < Ak74VariantCount; i++)
            _ak74Variants[i] = CannonSound.CreateAk74Stream(3300 + i * 29);
        for (int i = 0; i < RpgLaunchVariantCount; i++)
            _rpgLaunchVariants[i] = CannonSound.CreateRpgLaunchStream(3600 + i * 31);
        for (int i = 0; i < RpgImpactVariantCount; i++)
            _rpgImpactVariants[i] = CannonSound.CreateRpgImpactStream(3900 + i * 37);
        for (int i = 0; i < RocketLaunchVariantCount; i++)
            _rocketLaunchVariants[i] = CannonSound.CreateRocketLaunchStream(4000 + i * 31);
        for (int i = 0; i < ArtilleryImpactVariantCount; i++)
            _artilleryImpactVariants[i] = CannonSound.CreateArtilleryImpactStream(5000 + i * 37);
        for (int i = 0; i < RocketIncomingVariantCount; i++)
            _rocketIncomingVariants[i] = CannonSound.CreateRocketIncomingStream(6000 + i * 41);
        for (int i = 0; i < HowitzerFireVariantCount; i++)
            _howitzerFireVariants[i] = CannonSound.CreateHowitzerFireStream(6300 + i * 43);
        for (int i = 0; i < HowitzerIncomingVariantCount; i++)
            _howitzerIncomingVariants[i] = CannonSound.CreateHowitzerIncomingStream(6600 + i * 47);
        for (int i = 0; i < HowitzerImpactVariantCount; i++)
            _howitzerImpactVariants[i] = CannonSound.CreateHowitzerImpactStream(6900 + i * 53);
        for (int i = 0; i < SamLaunchVariantCount; i++)
            _samLaunchVariants[i] = CannonSound.CreateSamLaunchStream(7000 + i * 43);
        for (int i = 0; i < FlarePopVariantCount; i++)
            _flarePopVariants[i] = CannonSound.CreateFlarePopStream(8000 + i * 47);
        for (int i = 0; i < AirburstVariantCount; i++)
            _airburstVariants[i] = CannonSound.CreateAirburstStream(9000 + i * 53);
        _missileWarningAudio = CannonSound.CreateMissileWarningStream();
        _tookFireAudio = SynthesizeTookFireSound();
        _groundImpactAudio = CannonSound.CreateGroundImpactStream(1337);
        _explosionAudio = SynthesizeExplosionSound();
        _waterSplashAudio = SynthesizeWaterSplashSound();
        _pontoonHydraulicAudio = SynthesizePontoonHydraulicSound();
        _pontoonBaySplashLatchAudio = SynthesizePontoonBaySplashLatchSound();
        _pontoonBreakupAudio = SynthesizePontoonBreakupSound();

        for (int i = 0; i < MaxAudioPlayers; i++)
        {
            AudioStreamPlayer3D player = new()
            {
                MaxDistance = 250f,
                UnitSize = 15f
            };
            AddChild(player);
            _audioPlayers[i] = player;
        }
    }

    private static AudioStreamWav SynthesizeTookFireSound()
    {
        const int sampleRate = 44100;
        const float duration = 0.45f;
        int count = (int)(sampleRate * duration);
        byte[] data = new byte[count * 2];
        Random rand = new(999);

        float lpState = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = (float)i / sampleRate;

            // 1. Ultra-sharp ballistic strike transient (0-10ms)
            float snapEnv = MathF.Exp(-t * 240.0f);
            float snap = (((float)rand.NextDouble() * 2f - 1f) * 0.7f + MathF.Sin(2f * MathF.PI * 1850.0f * t) * 0.5f) * snapEnv;

            // 2. Kinetic mass momentum transfer thud (0-150ms)
            float thudEnv = MathF.Exp(-t * 24.0f);
            float thudFreq = 45.0f + 75.0f * MathF.Exp(-t * 35.0f);
            float thud = MathF.Sin(2f * MathF.PI * thudFreq * t) * thudEnv * 0.9f;

            // 3. Heavy rolled homogeneous armor ringing (inharmonic steel modes)
            float ringEnv = MathF.Exp(-t * 16.0f);
            float ring = (MathF.Sin(2f * MathF.PI * 380.0f * t) * 0.40f +
                          MathF.Sin(2f * MathF.PI * 690.0f * t) * 0.35f +
                          MathF.Sin(2f * MathF.PI * 1280.0f * t) * 0.25f +
                          MathF.Sin(2f * MathF.PI * 2450.0f * t) * 0.15f) * ringEnv;

            // 4. Spall and metal fragment scatter
            float white = (float)rand.NextDouble() * 2f - 1f;
            lpState += (white - lpState) * 0.35f;
            float sizzle = lpState * MathF.Exp(-t * 30.0f) * 0.35f;

            float raw = snap * 1.0f + thud * 1.1f + ring * 0.8f + sizzle * 0.5f;
            float sat = MathF.Tanh(raw * 1.5f) * 0.88f;

            short pcm = (short)(sat * 28000);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false,
            Data = data
        };
    }


    private static AudioStreamWav SynthesizeExplosionSound()
    {
        const int sampleRate = 44100;
        const float duration = 1.8f;
        int count = (int)(sampleRate * duration);
        byte[] data = new byte[count * 2];
        Random rand = new(777);

        float lpState = 0f;
        float lpState2 = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = (float)i / sampleRate;

            // 1. Initial explosive blast wave transient (0-30ms)
            float crackEnv = MathF.Exp(-t * 120.0f);
            float crack = (((float)rand.NextDouble() * 2f - 1f) * 0.8f + MathF.Sin(2f * MathF.PI * 180.0f * MathF.Exp(-t * 60.0f) * t) * 0.6f) * crackEnv;

            // 2. Catastrophic ammo cook-off & fuel fireball roar (20ms - 600ms)
            float roarEnv = MathF.Pow(MathF.Sin(MathF.Min(1.0f, t / 0.05f) * (MathF.PI * 0.5f)), 2f) * MathF.Exp(-t * 5.5f);
            float subRumble = MathF.Sin(2f * MathF.PI * (32.0f + 18.0f * MathF.Exp(-t * 4.0f)) * t);
            float midRumble = MathF.Sin(2f * MathF.PI * (52.0f + 26.0f * MathF.Exp(-t * 6.0f)) * t) * 0.5f;
            float roar = (subRumble + midRumble) * roarEnv;

            // 3. Structural metal tear / shudder
            float shudderEnv = MathF.Exp(-t * 14.0f);
            float shudder = (MathF.Sin(2f * MathF.PI * 120.0f * t) * 0.4f + MathF.Sin(2f * MathF.PI * 280.0f * t) * 0.3f) * shudderEnv;

            // 4. Long rolling shockwave rumble & debris tail (50ms - 1.8s)
            float white = (float)rand.NextDouble() * 2f - 1f;
            float cutoff = MathF.Max(0.012f, 0.16f * MathF.Exp(-t * 2.2f));
            lpState += (white - lpState) * cutoff;
            lpState2 += (lpState - lpState2) * cutoff;

            float tailEnv = MathF.Pow(MathF.Sin(MathF.Min(1.0f, t / 0.07f) * (MathF.PI * 0.5f)), 2f) * MathF.Exp(-t * 2.8f) * 0.8f;
            float tail = lpState2 * tailEnv;

            float raw = crack * 0.95f + roar * 1.3f + shudder * 0.4f + tail * 1.1f;
            float sat = MathF.Tanh(raw * 1.7f) * 0.94f;

            short pcm = (short)(sat * 31000);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false,
            Data = data
        };
    }

    // Procedural hydraulic launch bed & roller release sound for military pontoon bridge carriers.
    private static AudioStreamWav SynthesizePontoonHydraulicSound()
    {
        const int sampleRate = 44100;
        const float duration = 1.65f;
        int count = (int)(sampleRate * duration);
        byte[] data = new byte[count * 2];
        Random rand = new(6101);

        float invSr = 1f / sampleRate;
        float pumpPhase = 0f;
        float subPhase = 0f;
        float lp1 = 0f;
        float lp2 = 0f;
        float hpLp = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = i * invSr;
            float white = (float)rand.NextDouble() * 2f - 1f;

            // 1. Steady hydraulic PTO pump whine sweeping smoothly up as pressure builds, then easing down
            float pumpEnv = MathF.Sin(MathF.Min(1f, t / 0.14f) * (MathF.PI * 0.5f))
                          * MathF.Sin(MathF.Min(1f, MathF.Max(0f, duration - t) / 0.25f) * (MathF.PI * 0.5f));
            float pumpFreq = 132f + 26f * MathF.Sin(MathF.Min(1f, t / 0.9f) * MathF.PI);
            pumpPhase += 2f * MathF.PI * pumpFreq * invSr;
            subPhase += 2f * MathF.PI * (pumpFreq * 0.5f) * invSr;
            float pump = (MathF.Sin(pumpPhase) * 0.45f + MathF.Sin(pumpPhase * 2f) * 0.18f + MathF.Sin(subPhase) * 0.25f) * pumpEnv * 0.28f;

            // 2. Band-passed pressurized hydraulic fluid hiss + roller rumble
            lp1 += (white - lp1) * 0.18f;
            lp2 += (lp1 - lp2) * 0.12f;
            hpLp += (lp2 - hpLp) * 0.035f;
            float oilHiss = (lp2 - hpLp) * pumpEnv * 0.55f;

            // 3. Heavy steel latch release clunk at t=0.18s and cradle stop thump at t=0.92s
            float clunk = 0f;
            if (t >= 0.16f && t < 0.40f)
            {
                float dt = t - 0.16f;
                float env = MathF.Exp(-dt * 28f);
                clunk += (MathF.Sin(2f * MathF.PI * 195f * dt) * 0.50f + MathF.Sin(2f * MathF.PI * 520f * dt) * 0.30f + MathF.Sin(2f * MathF.PI * 1140f * dt) * 0.18f) * env * 0.52f;
            }
            if (t >= 0.90f && t < 1.18f)
            {
                float dt = t - 0.90f;
                float env = MathF.Exp(-dt * 22f);
                clunk += (MathF.Sin(2f * MathF.PI * 140f * dt) * 0.55f + MathF.Sin(2f * MathF.PI * 390f * dt) * 0.28f) * env * 0.44f;
            }

            float sample = Math.Clamp(pump + oilHiss + clunk, -0.95f, 0.95f);
            short pcm = (short)(sample * 32767f);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = data,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false
        };
    }

    // Procedural hollow steel pontoon bay splashdown followed by heavy steel coupling-lock clank.
    private static AudioStreamWav SynthesizePontoonBaySplashLatchSound()
    {
        const int sampleRate = 44100;
        const float duration = 1.25f;
        int count = (int)(sampleRate * duration);
        byte[] data = new byte[count * 2];
        Random rand = new(6202);

        float invSr = 1f / sampleRate;
        float hullPhase = 0f;
        float lp1 = 0f;
        float lp2 = 0f;
        float hpLp = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = i * invSr;
            float white = (float)rand.NextDouble() * 2f - 1f;

            // 1. Hollow steel-barge water slap & buoyant thump (soft attack, damped low resonance)
            float thumpAttack = MathF.Sin(MathF.Min(1f, t / 0.032f) * (MathF.PI * 0.5f));
            float thumpEnv = thumpAttack * MathF.Exp(-t * 7.2f);
            float hullFreq = 68f + 34f * MathF.Exp(-t * 9.0f);
            hullPhase += 2f * MathF.PI * hullFreq * invSr;
            float hullThump = MathF.Sin(hullPhase) * thumpEnv * 0.46f;

            // 2. Warm band-limited river splash spray around unfolding pontoon wings
            lp1 += (white - lp1) * 0.16f;
            lp2 += (lp1 - lp2) * 0.12f;
            hpLp += (lp2 - hpLp) * 0.022f;
            float wash = (lp2 - hpLp) * MathF.Sin(MathF.Min(1f, t / 0.055f) * (MathF.PI * 0.5f)) * MathF.Exp(-t * 2.8f) * 1.95f;

            // 3. Heavy double steel coupling-pin lock CLANK-LATCH at t=0.46s and t=0.56s
            float latch = 0f;
            if (t >= 0.46f && t < 0.78f)
            {
                float dt = t - 0.46f;
                float env = MathF.Exp(-dt * 24f);
                latch += (MathF.Sin(2f * MathF.PI * 410f * dt) * 0.42f +
                          MathF.Sin(2f * MathF.PI * 890f * dt) * 0.34f +
                          MathF.Sin(2f * MathF.PI * 1640f * dt) * 0.20f) * env * 0.58f;
            }
            if (t >= 0.56f && t < 0.90f)
            {
                float dt = t - 0.56f;
                float env = MathF.Exp(-dt * 26f);
                latch += (MathF.Sin(2f * MathF.PI * 530f * dt) * 0.38f +
                          MathF.Sin(2f * MathF.PI * 1120f * dt) * 0.32f +
                          MathF.Sin(2f * MathF.PI * 2180f * dt) * 0.18f) * env * 0.52f;
            }

            float sample = Math.Clamp(hullThump + wash + latch, -0.95f, 0.95f);
            short pcm = (short)(sample * 32767f);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = data,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false
        };
    }

    // Procedural steel-coupling shear groan and compartment flooding surge when a pontoon bridge breaks apart.
    private static AudioStreamWav SynthesizePontoonBreakupSound()
    {
        const int sampleRate = 44100;
        const float duration = 2.05f;
        int count = (int)(sampleRate * duration);
        byte[] data = new byte[count * 2];
        Random rand = new(6303);

        float invSr = 1f / sampleRate;
        float groanPhase1 = 0f;
        float groanPhase2 = 0f;
        float lp1 = 0f;
        float lp2 = 0f;
        float hpLp = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = i * invSr;
            float white = (float)rand.NextDouble() * 2f - 1f;

            // 1. Sharp metallic hinge shear snaps at t=0.02s and t=0.28s
            float shear = 0f;
            if (t >= 0.01f && t < 0.32f)
            {
                float dt = t - 0.01f;
                float env = MathF.Exp(-dt * 18f);
                shear += (MathF.Sin(2f * MathF.PI * 310f * dt) * 0.45f +
                          MathF.Sin(2f * MathF.PI * 740f * dt) * 0.35f +
                          MathF.Sin(2f * MathF.PI * 1490f * dt) * 0.25f) * env * 0.65f;
            }
            if (t >= 0.28f && t < 0.62f)
            {
                float dt = t - 0.28f;
                float env = MathF.Exp(-dt * 16f);
                shear += (MathF.Sin(2f * MathF.PI * 260f * dt) * 0.48f +
                          MathF.Sin(2f * MathF.PI * 635f * dt) * 0.30f) * env * 0.50f;
            }

            // 2. Twisting steel hull stress groan (downward pitch bend)
            float groanEnv = MathF.Sin(MathF.Min(1f, t / 0.12f) * (MathF.PI * 0.5f)) * MathF.Exp(-t * 2.1f);
            float f1 = 165f - 62f * MathF.Min(1f, t / 1.1f);
            float f2 = 248f - 88f * MathF.Min(1f, t / 1.1f);
            groanPhase1 += 2f * MathF.PI * f1 * invSr;
            groanPhase2 += 2f * MathF.PI * f2 * invSr;
            float groan = (MathF.Sin(groanPhase1) * 0.55f + MathF.Sin(groanPhase2) * 0.35f) * groanEnv * 0.34f;

            // 3. Heavy flooding river wash & sinking bubble surge
            lp1 += (white - lp1) * 0.13f;
            lp2 += (lp1 - lp2) * 0.10f;
            hpLp += (lp2 - hpLp) * 0.016f;
            float surgeEnv = MathF.Sin(MathF.Min(1f, MathF.Max(0f, t - 0.08f) / 0.24f) * (MathF.PI * 0.5f))
                           * MathF.Exp(-MathF.Max(0f, t - 0.08f) * 1.15f);
            float surge = (lp2 - hpLp) * surgeEnv * 2.35f;

            float sample = Math.Clamp(shear + groan + surge, -0.95f, 0.95f);
            short pcm = (short)(sample * 32767f);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = data,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false
        };
    }

    // Procedural heavy water splash using proper phase-integrated cavity resonance, rising micro-bubbles,
    // and warm band-limited water wash (no harsh static hiss or phase-chirp artifacts).
    private static AudioStreamWav SynthesizeWaterSplashSound()
    {
        const int sampleRate = 44100;
        const float duration = 1.90f;
        int count = (int)(sampleRate * duration);
        byte[] data = new byte[count * 2];
        Random rand = new(4242);

        // Pre-generate 28 overlapping underwater/surface micro-bubbles with rising pitch (classic wet-water acoustic cue)
        const int bubbleCount = 28;
        float[] bStart = new float[bubbleCount];
        float[] bDur = new float[bubbleCount];
        float[] bFreq0 = new float[bubbleCount];
        float[] bFreq1 = new float[bubbleCount];
        float[] bAmp = new float[bubbleCount];
        float[] bPhase = new float[bubbleCount];
        for (int b = 0; b < bubbleCount; b++)
        {
            bStart[b] = 0.02f + (float)rand.NextDouble() * 0.95f;
            bDur[b] = 0.022f + (float)rand.NextDouble() * 0.055f;
            bFreq0[b] = 180f + (float)rand.NextDouble() * 480f;
            bFreq1[b] = bFreq0[b] * (1.35f + (float)rand.NextDouble() * 0.55f);
            bAmp[b] = (0.045f + (float)rand.NextDouble() * 0.055f) * MathF.Exp(-bStart[b] * 1.4f);
        }

        float invSr = 1f / sampleRate;
        float cavityPhase = 0f;
        float subPhase = 0f;
        float lp1 = 0f;
        float lp2 = 0f;
        float hpLp = 0f;
        float sprayLp = 0f;

        for (int i = 0; i < count; i++)
        {
            float t = i * invSr;
            float white = (float)rand.NextDouble() * 2f - 1f;

            // 1. Deep soft-attack submerged cavity displacement (phase-integrated; no harsh transient)
            float subAttack = MathF.Sin(MathF.Min(1.0f, t / 0.045f) * (MathF.PI * 0.5f));
            float subEnv = subAttack * MathF.Exp(-t * 5.8f);
            float subFreq = 46f + 22f * MathF.Exp(-t * 7.0f);
            subPhase += 2f * MathF.PI * subFreq * invSr;
            float subBody = MathF.Sin(subPhase) * subEnv * 0.52f;

            // Rising cavity "ploop" resonance as the water column collapses inward
            float cavAttack = MathF.Sin(MathF.Min(1.0f, MathF.Max(0f, t - 0.015f) / 0.05f) * (MathF.PI * 0.5f));
            float cavEnv = cavAttack * MathF.Exp(-t * 6.5f);
            float cavFreq = 78f + 95f * (1f - MathF.Exp(-t * 5.5f));
            cavityPhase += 2f * MathF.PI * cavFreq * invSr;
            float cavity = MathF.Sin(cavityPhase) * cavEnv * 0.28f;

            // 2. Warm 2-pole band-passed turbulent water wash (220-1600 Hz; eliminates harsh radio-static hiss)
            lp1 += (white - lp1) * 0.14f;
            lp2 += (lp1 - lp2) * 0.11f;
            hpLp += (lp2 - hpLp) * 0.018f;
            float warmWash = lp2 - hpLp;

            float washAttack = MathF.Sin(MathF.Min(1.0f, t / 0.075f) * (MathF.PI * 0.5f));
            float swellMod = 0.80f + 0.12f * MathF.Sin(2f * MathF.PI * 3.1f * t) + 0.08f * MathF.Sin(2f * MathF.PI * 5.7f * t);
            float washEnv = washAttack * MathF.Exp(-t * 1.95f) * swellMod;
            float wash = warmWash * washEnv * 2.4f;

            // 3. Soft falling-spray rainback curtain (peaking ~0.35s after plunge as geyser drops onto water)
            sprayLp += (white - sprayLp) * 0.26f;
            float sprayBand = sprayLp - lp1;
            float sprayRise = MathF.Sin(MathF.Min(1.0f, MathF.Max(0f, t - 0.12f) / 0.28f) * (MathF.PI * 0.5f));
            float sprayEnv = sprayRise * MathF.Exp(-MathF.Max(0f, t - 0.12f) * 1.65f);
            float spray = sprayBand * sprayEnv * 0.85f;

            // 4. Clustered rising-pitch water bubbles for authentic wet texture
            float bubbles = 0f;
            for (int b = 0; b < bubbleCount; b++)
            {
                float dtB = t - bStart[b];
                if (dtB < 0f || dtB > bDur[b]) continue;
                float uB = dtB / bDur[b];
                float fB = bFreq0[b] + (bFreq1[b] - bFreq0[b]) * (uB * uB);
                bPhase[b] += 2f * MathF.PI * fB * invSr;
                float envB = MathF.Sin(uB * MathF.PI) * (1f - uB * 0.45f);
                bubbles += MathF.Sin(bPhase[b]) * envB * bAmp[b];
            }

            // Smooth end fade over last 120ms to guarantee zero click
            float endFade = t > duration - 0.12f ? Math.Clamp((duration - t) / 0.12f, 0f, 1f) : 1f;
            float raw = (subBody + cavity + wash + spray + bubbles) * endFade;
            float sat = MathF.Tanh(raw * 1.15f) * 0.86f;

            short pcm = (short)(sat * 30000);
            data[i * 2] = (byte)(pcm & 0xFF);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false,
            Data = data
        };
    }

    private void PlaySound(AudioStreamWav? stream, Vector3 position, SoundPriority priority, float maxDistance = 250f, float unitSize = 15f)
    {
        if (stream is null) return;
        _totalAudioRequests++;

        try
        {
            int selectedPlayer = -1;

            for (int i = 0; i < MaxAudioPlayers; i++)
            {
                if (!_audioPlayers[i].Playing)
                {
                    selectedPlayer = i;
                    break;
                }
            }

            if (selectedPlayer == -1)
            {
                int lowestPriorityIdx = -1;
                SoundPriority lowestPrio = SoundPriority.Explosion + 1;
                for (int i = 0; i < MaxAudioPlayers; i++)
                {
                    if (_activeVoices[i].Priority < lowestPrio)
                    {
                        lowestPrio = _activeVoices[i].Priority;
                        lowestPriorityIdx = i;
                    }
                }

                if (lowestPriorityIdx != -1 && lowestPrio < priority)
                {
                    selectedPlayer = lowestPriorityIdx;
                }
                else
                {
                    _droppedAudioVoicesCount++;
                    return;
                }
            }

            AudioStreamPlayer3D player = _audioPlayers[selectedPlayer];
            player.MaxDistance = maxDistance;
            player.UnitSize = unitSize;
            player.Position = position;
            player.Stream = stream;
            player.PitchScale = 0.96f + (float)(_presentationRng.NextDouble() * 0.08);
            player.Play();

            _activeVoices[selectedPlayer] = new ActiveVoice
            {
                Priority = priority,
                StartTime = (float)Godot.Time.GetTicksMsec() / 1000f
            };
        }
        catch
        {
            // Headless dummy audio driver fallback
        }
    }

    public void ProcessEvents(ReadOnlySpan<CombatEventObservation> events, UnitViewSet unitViews, int currentTick = 0, ContactViewSet? contactViews = null)
    {
        for (int i = 0; i < events.Length; i++)
        {
            ref readonly CombatEventObservation ev = ref events[i];
            if (HasSeenEvent(ev.EventId)) continue;
            RecordSeenEvent(ev.EventId);

            float ageSeconds = 0f;
            if (currentTick > 0 && ev.ServerTick > 0 && currentTick >= ev.ServerTick)
            {
                ageSeconds = (currentTick - ev.ServerTick) * 0.05f;
            }

            Vector3 origin = new(ev.Origin.X, ev.Origin.Y, ev.Origin.Z);
            Vector3 target = new(ev.Target.X, ev.Target.Y, ev.Target.Z);
            Vector3 shotDir = (target - origin).LengthSquared() > 0.0001f
                ? (target - origin).Normalized()
                : Vector3.Forward;

            if (ev.Kind == CombatEventKind.ShotFired)
            {
                bool isRifle = WeaponPresentation.IsRifle(ev.PresentationId);
                bool isSovietRifle = WeaponPresentation.IsSovietRifle(ev.PresentationId);
                bool isMg = WeaponPresentation.IsMachineGun(ev.PresentationId);
                bool isRotary = WeaponPresentation.IsRotaryAutocannon(ev.PresentationId);
                bool isRpg = WeaponPresentation.IsAntiTankRocket(ev.PresentationId);
                float distance = origin.DistanceTo(target);
                float flightDuration = isRpg
                    ? ComputeRpgFlightDuration(distance)
                    : (isRotary
                        ? Mathf.Clamp(distance / 260f, 0.14f, 0.62f)
                        : Mathf.Clamp(distance / TracerSpeed, MinTracerDuration, MaxTracerDuration));

                // If entire shot sequence including impact has expired, discard
                if (ageSeconds >= flightDuration + SmokePuffLifetime)
                {
                    continue;
                }

                if (ev.ShooterUnitId.Value != 0 && unitViews.Views.TryGetValue(ev.ShooterUnitId, out UnitView? shooter))
                {
                    if (shooter.IsInfantry && ageSeconds < 0.10f)
                    {
                        shooter.ApplyRecoil(shotDir, isMachineGun: isMg, isRifle: isRifle, isAntiTankRocket: isRpg);
                    }
                    if (shooter.TryGetMuzzleTransformForTarget(target, out Transform3D muzzleXform))
                    {
                        origin = muzzleXform.Origin;
                        if (origin != target)
                        {
                            shotDir = (target - origin).Normalized();
                            distance = origin.DistanceTo(target);
                            if (isRpg)
                            {
                                flightDuration = ComputeRpgFlightDuration(distance);
                            }
                        }
                    }
                    if (!shooter.IsInfantry && ageSeconds < 0.10f)
                    {
                        shooter.ApplyRecoil(shotDir, isMachineGun: isMg, isRifle: isRifle, isAntiTankRocket: isRpg, isRotaryAutocannon: isRotary);
                    }
                }
                else if (contactViews is not null)
                {
                    foreach (ContactView cv in contactViews.Views.Values)
                    {
                        if (cv.Observation.IsCurrent && cv.Root.Position.DistanceTo(new Vector3(origin.X, cv.Root.Position.Y, origin.Z)) < 4.0f)
                        {
                            if (ageSeconds < 0.10f)
                            {
                                cv.SetAiming(true, isRpg ? 1.45f : 0.85f, shotDir);
                            }
                            if (cv.TryGetMuzzleTransformForTarget(target, out Transform3D muzzleXform))
                            {
                                origin = muzzleXform.Origin;
                                if (origin != target)
                                {
                                    shotDir = (target - origin).Normalized();
                                    distance = origin.DistanceTo(target);
                                    if (isRpg)
                                    {
                                        flightDuration = ComputeRpgFlightDuration(distance);
                                    }
                                }
                            }
                            break;
                        }
                    }
                }

                if (isRpg)
                {
                    Vector3 backblastPos = origin - shotDir * 1.35f;
                    if (ageSeconds < MuzzleFlashLifetime * 1.35f)
                    {
                        // Tiny booster pop at tube nose + compact directional venturi backblast flare (never swallows the gunner)
                        SpawnMuzzleFlash(origin, shotDir, isMachineGun: false, isRifle: true, elapsedOffset: ageSeconds * 0.75f);
                        SpawnMuzzleFlash(backblastPos, -shotDir, isMachineGun: true, isRifle: false, elapsedOffset: ageSeconds * 0.65f);
                        SpawnFlashLight(backblastPos, energy: 4.5f, range: 11f, lifetime: 0.10f);
                        if (ageSeconds < 0.12f)
                        {
                            OnBlastImpulse?.Invoke(origin, 0.12f);
                        }
                    }
                    if (ageSeconds < SmokePuffLifetime)
                    {
                        // Characteristic RPG-7V launch signature: brief front pop + directional rear venturi backblast cone
                        SpawnRocketTrailSmoke(origin + shotDir * 0.30f, initialScale: 0.28f, targetScale: 0.95f, lifetime: 1.0f, elapsedOffset: ageSeconds);
                        SpawnRpgBackblastParticles(backblastPos, -shotDir, ageSeconds);
                        SpawnRocketTrailSmoke(backblastPos - shotDir * 0.65f, initialScale: 0.50f, targetScale: 1.75f, lifetime: 1.8f, elapsedOffset: ageSeconds);
                    }
                    if (ageSeconds < flightDuration)
                    {
                        SpawnRpgProjectile(origin, target, distance, flightDuration, ageSeconds);
                        QueuePendingImpact(target, shotDir, ev.Result, flightDuration - ageSeconds, isMachineGun: false, isRifle: false, isAntiTankRocket: true);
                    }
                    else
                    {
                        float hitElapsed = ageSeconds - flightDuration;
                        if (hitElapsed < SmokePuffLifetime)
                        {
                            TriggerRpgImpactFeedback(target, shotDir, ev.Result, hitElapsed);
                        }
                    }
                    if (ageSeconds < 0.20f)
                    {
                        PlaySound(
                            _rpgLaunchVariants[_presentationRng.Next(RpgLaunchVariantCount)],
                            origin,
                            SoundPriority.Cannon,
                            maxDistance: 450f,
                            unitSize: 28f);
                    }
                    continue;
                }

                if (isRotary)
                {
                    // Stroboscopic 7-pulse Vulcan muzzle flash + sustained glow + barrel cordite smoke across the 0.34s burst
                    if (ageSeconds < 0.34f)
                    {
                        for (int f = 0; f < 7; f++)
                        {
                            float flashDelay = f * 0.048f - ageSeconds;
                            float flashElapsed = flashDelay < 0f ? -flashDelay : 0f;
                            float pendingFlashDelay = flashDelay > 0f ? flashDelay : 0f;
                            float pulseScale = 0.85f + (f % 2) * 0.30f;
                            SpawnMuzzleFlash(
                                origin + shotDir * 0.08f,
                                shotDir,
                                isMachineGun: true,
                                isRifle: false,
                                elapsedOffset: flashElapsed,
                                scaleMultiplier: pulseScale,
                                delay: pendingFlashDelay);
                        }
                        SpawnSparks(origin + shotDir * 0.16f, ageSeconds, scaleMultiplier: 0.44f);
                        SpawnFlashLight(origin + shotDir * 0.35f, energy: 7.5f, range: 15f, lifetime: 0.36f, castShadow: false, flicker: true);
                        if (ageSeconds < GunParticlesMaxEventAge)
                        {
                            GpuParticles3D barrelSmoke = _barrelSmoke[_nextBarrelSmoke];
                            _nextBarrelSmoke = (_nextBarrelSmoke + 1) % MaxBarrelSmoke;
                            Basis orient = Basis.Identity;
                            if (shotDir.LengthSquared() > 1e-4f)
                            {
                                Vector3 d = shotDir.Normalized();
                                Vector3 up = MathF.Abs(d.Y) > 0.96f ? Vector3.Right : Vector3.Up;
                                orient = Basis.LookingAt(d, up);
                            }
                            barrelSmoke.Transform = new Transform3D(orient, origin);
                            barrelSmoke.Preprocess = ageSeconds;
                            barrelSmoke.Restart();
                        }
                    }
                }
                else if (ageSeconds < MuzzleFlashLifetime)
                {
                    SpawnMuzzleFlash(origin, shotDir, isMachineGun: isMg, isRifle: isRifle, elapsedOffset: ageSeconds);
                    if (isRifle)
                    {
                        SpawnFlashLight(origin + shotDir * 0.18f, energy: 2.2f, range: 6.5f, lifetime: 0.06f);
                    }
                    else if (isMg)
                    {
                        SpawnFlashLight(origin + shotDir * 0.25f, energy: 4.0f, range: 10f, lifetime: 0.12f, castShadow: false, flicker: true);
                    }
                    else
                    {
                        SpawnFlashLight(origin + shotDir * 0.45f, energy: 11.0f, range: 22f, lifetime: 0.18f, castShadow: true);
                        OnBlastImpulse?.Invoke(origin, 0.16f);
                    }
                }

                if (!isRifle && !isMg && !isRotary && ageSeconds < GunParticlesMaxEventAge)
                {
                    SpawnGunParticles(origin, shotDir, ageSeconds);
                }

                if (!isRifle && !isMg && ageSeconds < SmokePuffLifetime)
                {
                    SpawnSmokePuff(origin, isImpactSmoke: false, ageSeconds, scaleMultiplier: isRotary ? 0.62f : 1.0f);
                }

                if (ageSeconds < flightDuration)
                {
                    if (isRotary)
                    {
                        SpawnVulcanTracerBurst(origin, target, flightDuration, ageSeconds);
                        // Queue 4 staggered 20 mm HEI-T impact bursts across the 0.35s Vulcan hose
                        QueuePendingImpact(target, shotDir, ev.Result, flightDuration - ageSeconds, isMachineGun: true, isRifle: false);
                        QueuePendingImpact(target + new Vector3(0.32f, 0.14f, -0.22f), shotDir, ev.Result, flightDuration - ageSeconds + 0.09f, isMachineGun: true, isRifle: false);
                        QueuePendingImpact(target + new Vector3(-0.28f, 0.24f, 0.26f), shotDir, ev.Result, flightDuration - ageSeconds + 0.19f, isMachineGun: true, isRifle: false);
                        QueuePendingImpact(target + new Vector3(0.18f, -0.10f, 0.34f), shotDir, ev.Result, flightDuration - ageSeconds + 0.29f, isMachineGun: true, isRifle: false);
                    }
                    else if (isMg)
                    {
                        SpawnMachineGunTracerBurst(origin, target, flightDuration, ageSeconds);
                        QueuePendingImpact(target, shotDir, ev.Result, flightDuration - ageSeconds, isMachineGun: true, isRifle: false);
                    }
                    else if (isRifle)
                    {
                        SpawnRifleTracerBurst(origin, target, flightDuration, isSovietRifle ? 0.095f : 0.075f, ageSeconds, isSovietRifle);
                        QueuePendingImpact(target, shotDir, ev.Result, flightDuration - ageSeconds, isMachineGun: false, isRifle: true);
                    }
                    else
                    {
                        SpawnTracer(origin, target, flightDuration, isMachineGun: false, isRifle: false, elapsedOffset: ageSeconds);
                        QueuePendingImpact(target, shotDir, ev.Result, flightDuration - ageSeconds, isMachineGun: false, isRifle: false);
                    }
                }
                else
                {
                    float hitElapsed = ageSeconds - flightDuration;
                    if (hitElapsed < SmokePuffLifetime)
                    {
                        if (ev.Result == HitResult.Deflected)
                        {
                            TriggerRicochetFeedback(target, shotDir, hitElapsed, isMachineGun: isMg || isRifle || isRotary);
                        }
                        else if (ev.Result == HitResult.Miss)
                        {
                            TriggerGroundImpactFeedback(target, hitElapsed, isMachineGun: isMg || isRotary, isRifle: isRifle);
                        }
                        else
                        {
                            TriggerImpactFeedback(target, shotDir, hitElapsed, isMachineGun: isMg || isRotary, isRifle: isRifle);
                        }
                    }
                }

                if (ageSeconds < 0.15f)
                {
                    if (isRotary)
                    {
                        PlaySound(
                            _vulcanBurstVariants[_presentationRng.Next(VulcanBurstVariantCount)],
                            origin,
                            SoundPriority.Cannon,
                            maxDistance: 420f,
                            unitSize: 26f);
                    }
                    else if (isSovietRifle)
                    {
                        PlaySound(_ak74Variants[_presentationRng.Next(Ak74VariantCount)], origin, SoundPriority.MachineGunBurst);
                    }
                    else if (isRifle)
                    {
                        PlaySound(_rifleVariants[_presentationRng.Next(RifleVariantCount)], origin, SoundPriority.MachineGunBurst);
                    }
                    else if (isMg)
                    {
                        PlaySound(_mgBurstVariants[_presentationRng.Next(MgBurstVariantCount)], origin, SoundPriority.MachineGunBurst);
                    }
                    else
                    {
                        PlaySound(_cannonVariants[_presentationRng.Next(CannonVariantCount)], origin, SoundPriority.Cannon);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.UnitDestroyed)
            {
                if (ageSeconds >= ResidueLifetime)
                {
                    continue;
                }

                CancelPendingImpactsNear(target, 3.0f);

                // Infantry units leave no vehicle wreck and produce no vehicle explosion, burning hull, or crater
                if (!IsInfantryVictim(ev, unitViews))
                {
                    WreckDamageArchetype archetype = WreckView.ResolveArchetype(ev.WreckId);
                    Vector3 hullBurstPos = target + new Vector3(0f, 1.55f, 0f);
                    switch (archetype)
                    {
                        case WreckDamageArchetype.Immobilized:
                            // Mobility/engine knockout: dry penetrating flash, directional sparks, and dark smoke at upper hull/deck (no fireball).
                            if (ageSeconds < ImpactLifetime * 1.25f)
                            {
                                SpawnImpact(hullBurstPos, ageSeconds, scaleMultiplier: 0.92f);
                                SpawnSparks(hullBurstPos, ageSeconds, scaleMultiplier: 1.05f);
                                SpawnHeatImpactSparks(hullBurstPos, Vector3.Up, ageSeconds);
                                SpawnHeatImpactSmoke(hullBurstPos, ageSeconds);
                                SpawnSmokePuff(hullBurstPos, isImpactSmoke: true, ageSeconds, scaleMultiplier: 0.90f, lifetimeMultiplier: 1.25f);
                                SpawnFlashLight(hullBurstPos + new Vector3(0f, 0.5f, 0f), energy: 3.4f, range: 14f, lifetime: 0.12f);
                                if (ageSeconds < 0.15f)
                                {
                                    OnBlastImpulse?.Invoke(target, 0.24f);
                                }
                            }
                            SpawnResidue(target, ageSeconds, scaleMultiplier: 0.48f);
                            SpawnArtilleryCrater(target, ageSeconds, baseDiameter: 3.0f);
                            break;

                        case WreckDamageArchetype.CatastrophicCookOff:
                            // Secondary ammunition cook-off: violent tall detonation erupting from turret ring + shockwave & heavy debris.
                            if (ageSeconds < ExplosionLifetime * 1.15f)
                            {
                                SpawnExplosion(hullBurstPos + new Vector3(0f, 0.15f, 0f), ageSeconds, scaleMultiplier: 1.18f, lifetimeMultiplier: 1.15f);
                                SpawnArtilleryBurstParticles(hullBurstPos, ageSeconds, scale: 0.96f);
                                SpawnShockwave(target, ageSeconds);
                                SpawnFlashLight(hullBurstPos + new Vector3(0f, 1.4f, 0f), energy: 16.0f, range: 30f, lifetime: 0.40f, castShadow: true);
                                if (ageSeconds < 0.15f)
                                {
                                    OnBlastImpulse?.Invoke(target, 0.92f);
                                }
                            }
                            SpawnResidue(target, ageSeconds, scaleMultiplier: 0.96f);
                            SpawnArtilleryCrater(target, ageSeconds, baseDiameter: 6.8f);
                            break;

                        case WreckDamageArchetype.InternalFire:
                        default:
                            // Compartment fire ignition: medium blast erupting out of hull deck into burning hatch flames and oily black smoke.
                            if (ageSeconds < ExplosionLifetime)
                            {
                                SpawnExplosion(hullBurstPos - new Vector3(0f, 0.10f, 0f), ageSeconds, scaleMultiplier: 0.72f, lifetimeMultiplier: 0.85f);
                                SpawnArtilleryBurstParticles(hullBurstPos - new Vector3(0f, 0.15f, 0f), ageSeconds, scale: 0.58f);
                                SpawnFlashLight(hullBurstPos + new Vector3(0f, 0.8f, 0f), energy: 10.5f, range: 22f, lifetime: 0.28f, castShadow: true);
                                if (ageSeconds < 0.15f)
                                {
                                    OnBlastImpulse?.Invoke(target, 0.55f);
                                }
                            }
                            SpawnResidue(target, ageSeconds, scaleMultiplier: 0.70f);
                            SpawnArtilleryCrater(target, ageSeconds, baseDiameter: 4.8f);
                            break;
                    }

                    if (ageSeconds < 0.20f)
                    {
                        PlaySound(_explosionAudio, target, SoundPriority.Explosion);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.TookFire)
            {
                if (ageSeconds < SmokePuffLifetime)
                {
                    bool isRifle = WeaponPresentation.IsRifle(ev.PresentationId);
                    bool isMg = WeaponPresentation.IsMachineGun(ev.PresentationId);
                    bool isRpg = WeaponPresentation.IsAntiTankRocket(ev.PresentationId);
                    if (isRpg)
                    {
                        TriggerRpgImpactFeedback(target, shotDir, ev.Result, ageSeconds);
                    }
                    else if (ev.Result == HitResult.Deflected)
                    {
                        TriggerRicochetFeedback(target, shotDir, ageSeconds, isMachineGun: isMg || isRifle);
                    }
                    else if (ev.Result == HitResult.Miss)
                    {
                        TriggerGroundImpactFeedback(target, ageSeconds, isMachineGun: isMg, isRifle: isRifle);
                    }
                    else
                    {
                        TriggerImpactFeedback(target, shotDir, ageSeconds, isMachineGun: isMg, isRifle: isRifle);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.RocketLaunched)
            {
                bool isTubeArtillery = WeaponPresentation.IsTubeArtillery(ev.PresentationId);
                bool isAirRocket = WeaponPresentation.IsUnguidedAirRocket(ev.PresentationId);
                System.Numerics.Vector3 simOrigin = ev.Origin;
                System.Numerics.Vector3 simTarget = ev.Target;
                int flightTicks;
                float apexHeight;
                if (isAirRocket)
                {
                    ArtilleryBallistics.ComputeDirectRocketTrajectory(simOrigin, simTarget, ArtilleryBallistics.DefaultAirRocketSpeed, out flightTicks, out apexHeight);
                }
                else
                {
                    float projSpeed = isTubeArtillery
                        ? ArtilleryBallistics.DefaultHowitzerSpeed
                        : ArtilleryBallistics.DefaultRocketSpeed;
                    ArtilleryBallistics.ComputeTrajectory(simOrigin, simTarget, projSpeed, out flightTicks, out apexHeight);
                }
                float flightDuration = flightTicks * Simulation.TickSeconds;

                if (ageSeconds >= flightDuration + RocketTrailSmokeLifetime)
                {
                    continue;
                }

                Vector3 launchOrigin = origin;
                Vector3 backblastPos = origin - shotDir * 3.0f;
                Basis tubeBasis = Basis.Identity;
                bool hasBackblast = false;
                bool hasMuzzleBasis = false;

                if (ev.ShooterUnitId.Value != 0 && unitViews.Views.TryGetValue(ev.ShooterUnitId, out UnitView? shooter))
                {
                    if (isTubeArtillery)
                    {
                        if (shooter.TryGetMuzzleTransformForTarget(target, out Transform3D muzzleXform))
                        {
                            launchOrigin = muzzleXform.Origin;
                            tubeBasis = muzzleXform.Basis.Orthonormalized();
                            hasMuzzleBasis = true;
                        }
                        if (ageSeconds < 0.15f)
                        {
                            shooter.ApplyHowitzerRecoil(shotDir);
                        }
                    }
                    else if (isAirRocket)
                    {
                        if (shooter.TryGetNextRocketPodTransform(out Transform3D podXform))
                        {
                            launchOrigin = podXform.Origin;
                            tubeBasis = podXform.Basis.Orthonormalized();
                            backblastPos = podXform.Origin + tubeBasis.Z * 2.2f;
                            hasBackblast = true;
                        }
                    }
                    else
                    {
                        if (shooter.TryGetNextLaunchTubeTransform(out Transform3D tubeXform))
                        {
                            launchOrigin = tubeXform.Origin;
                            tubeBasis = tubeXform.Basis.Orthonormalized();
                            // Tube bore faces -Z; rear exhaust backblast exits +Z ~3.2m behind muzzle
                            backblastPos = tubeXform.Origin + tubeBasis.Z * 3.2f;
                            hasBackblast = true;
                        }
                        if (ageSeconds < 0.15f)
                        {
                            shooter.ApplyRocketLaunchRecoil(shotDir);
                        }
                    }
                }

                if (isTubeArtillery)
                {
                    if (!hasMuzzleBasis)
                    {
                        Vector3 fwdDir = shotDir.LengthSquared() > 1e-4f ? shotDir.Normalized() : Vector3.Forward;
                        Vector3 upRef = MathF.Abs(fwdDir.Y) > 0.96f ? Vector3.Right : Vector3.Up;
                        tubeBasis = Basis.LookingAt(fwdDir, upRef);
                    }

                    if (ageSeconds < HowitzerBrakeJetLifetime * 1.4f)
                    {
                        SpawnHowitzerMuzzleBrakeBlast(launchOrigin, tubeBasis, ageSeconds);
                        SpawnMuzzleFlash(launchOrigin + (-tubeBasis.Z) * 0.10f, -tubeBasis.Z, isMachineGun: false, isRifle: false, elapsedOffset: ageSeconds * 0.35f, scaleMultiplier: 0.68f);
                        SpawnFlashLight(launchOrigin + new Vector3(0f, -0.55f, 0f), energy: 13.5f, range: 26f, lifetime: 0.26f, castShadow: true);
                        if (ageSeconds < 0.14f)
                        {
                            OnBlastImpulse?.Invoke(launchOrigin, 0.32f);
                        }
                    }

                    if (ageSeconds < SmokePuffLifetime)
                    {
                        Vector3 fwdAxis = (-tubeBasis.Z).Normalized();
                        Vector3 rightAxis = tubeBasis.X.Normalized();
                        // Dense billowing cordite cloud enveloping the double-baffle muzzle brake and forward bore
                        Vector3 brakeCenter = launchOrigin - fwdAxis * 0.22f;
                        SpawnArtilleryPlume(brakeCenter + rightAxis * 1.45f - fwdAxis * 0.35f, elapsedOffset: ageSeconds, scaleMultiplier: 0.62f);
                        SpawnArtilleryPlume(brakeCenter - rightAxis * 1.45f - fwdAxis * 0.35f, elapsedOffset: ageSeconds, scaleMultiplier: 0.62f);
                        SpawnArtilleryPlume(launchOrigin + fwdAxis * 1.35f, elapsedOffset: ageSeconds, scaleMultiplier: 0.56f);
                        SpawnRocketTrailSmoke(brakeCenter + rightAxis * 2.4f - fwdAxis * 0.65f, initialScale: 1.75f, targetScale: 6.2f, lifetime: 4.8f, elapsedOffset: ageSeconds);
                        SpawnRocketTrailSmoke(brakeCenter - rightAxis * 2.4f - fwdAxis * 0.65f, initialScale: 1.75f, targetScale: 6.2f, lifetime: 4.8f, elapsedOffset: ageSeconds);
                        SpawnRocketTrailSmoke(launchOrigin + fwdAxis * 2.3f, initialScale: 1.45f, targetScale: 5.4f, lifetime: 4.4f, elapsedOffset: ageSeconds);
                    }

                    if (ageSeconds < flightDuration)
                    {
                        System.Numerics.Vector3 visualOrigin = new(launchOrigin.X, launchOrigin.Y, launchOrigin.Z);
                        SpawnRocket(visualOrigin, simTarget, apexHeight, flightDuration, ageSeconds, isHowitzerShell: true);
                    }

                    if (ageSeconds < 0.22f)
                    {
                        PlaySound(
                            _howitzerFireVariants[_presentationRng.Next(HowitzerFireVariantCount)],
                            launchOrigin,
                            SoundPriority.Cannon,
                            maxDistance: 1400f,
                            unitSize: 72f);
                    }
                }
                else
                {
                    if (ageSeconds < MuzzleFlashLifetime * 2.2f)
                    {
                        SpawnMuzzleFlash(launchOrigin, shotDir, isMachineGun: false, isRifle: false, elapsedOffset: ageSeconds * 0.45f);
                        SpawnFlashLight(launchOrigin + new Vector3(0f, 0.5f, 0f), energy: 9.0f, range: 20f, lifetime: 0.22f, castShadow: true);
                        if (ageSeconds < 0.12f)
                        {
                            OnBlastImpulse?.Invoke(launchOrigin, 0.14f);
                        }
                        if (hasBackblast)
                        {
                            SpawnMuzzleFlash(backblastPos, tubeBasis.Z, isMachineGun: false, isRifle: false, elapsedOffset: ageSeconds * 0.45f);
                            SpawnRocketBackblastParticles(backblastPos, tubeBasis, ageSeconds);
                        }
                    }

                    if (ageSeconds < SmokePuffLifetime)
                    {
                        SpawnRocketTrailSmoke(launchOrigin, initialScale: 0.90f, targetScale: 4.0f, lifetime: 3.2f, elapsedOffset: ageSeconds);
                        if (hasBackblast)
                        {
                            SpawnRocketTrailSmoke(backblastPos, initialScale: 1.40f, targetScale: 5.8f, lifetime: 4.8f, elapsedOffset: ageSeconds);
                        }
                    }

                    if (ageSeconds < flightDuration)
                    {
                        System.Numerics.Vector3 visualOrigin = new(launchOrigin.X, launchOrigin.Y, launchOrigin.Z);
                        SpawnRocket(visualOrigin, simTarget, apexHeight, flightDuration, ageSeconds, isHowitzerShell: false);
                    }

                    if (ageSeconds < 0.20f)
                    {
                        PlaySound(
                            _rocketLaunchVariants[_presentationRng.Next(RocketLaunchVariantCount)],
                            launchOrigin,
                            SoundPriority.Cannon,
                            maxDistance: 950f,
                            unitSize: 48f);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.ArtilleryImpact)
            {
                if (ageSeconds >= ArtilleryCraterLifetime)
                {
                    continue;
                }

                bool isTubeArtillery = WeaponPresentation.IsTubeArtillery(ev.PresentationId);
                float impactScale = isTubeArtillery ? 1.48f : 1.0f;

                bool hitWater = IsWaterImpact(target, out float waterY);
                if (hitWater)
                {
                    if (ageSeconds < 2.2f)
                    {
                        SpawnWaterImpact(target, waterY, scale: impactScale * 1.15f, ageSeconds);
                        if (ageSeconds < 0.15f)
                        {
                            OnBlastImpulse?.Invoke(target, isTubeArtillery ? 0.65f : 0.45f);
                        }
                    }
                    if (ageSeconds < 0.25f)
                    {
                        PlaySound(
                            _waterSplashAudio,
                            target,
                            SoundPriority.Explosion,
                            maxDistance: isTubeArtillery ? 1400f : 1150f,
                            unitSize: isTubeArtillery ? 78f : 64f);
                    }
                }
                else
                {
                    if (ageSeconds < ArtilleryFireballLifetime * (isTubeArtillery ? 1.35f : 1.0f))
                    {
                        SpawnArtilleryFireball(target, ageSeconds, scaleMultiplier: impactScale);
                        SpawnArtilleryBurstParticles(target, ageSeconds, scale: impactScale);
                        SpawnFlashLight(
                            target + new Vector3(0f, isTubeArtillery ? 2.2f : 1.8f, 0f),
                            energy: isTubeArtillery ? 18.0f : 13.0f,
                            range: isTubeArtillery ? 32f : 26f,
                            lifetime: isTubeArtillery ? 0.24f : 0.18f,
                            castShadow: true);
                        if (ageSeconds < 0.15f)
                        {
                            OnBlastImpulse?.Invoke(target, isTubeArtillery ? 1.45f : 1.0f);
                        }
                    }

                    if (ageSeconds < ShockwaveLifetime * (isTubeArtillery ? 1.25f : 1.0f))
                    {
                        SpawnShockwave(target, ageSeconds, scaleMultiplier: impactScale);
                    }

                    if (ageSeconds < ArtilleryPlumeLifetime)
                    {
                        SpawnArtilleryPlume(target, ageSeconds, scaleMultiplier: impactScale);
                    }

                    SpawnArtilleryCrater(target, ageSeconds, baseDiameter: isTubeArtillery ? 11.8f : 8.8f);

                    if (ageSeconds < 0.25f)
                    {
                        PlaySound(
                            isTubeArtillery
                                ? _howitzerImpactVariants[_presentationRng.Next(HowitzerImpactVariantCount)]
                                : _artilleryImpactVariants[_presentationRng.Next(ArtilleryImpactVariantCount)],
                            target,
                            SoundPriority.Explosion,
                            maxDistance: isTubeArtillery ? 1600f : 1350f,
                            unitSize: isTubeArtillery ? 88f : 72f);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.MissileLaunched)
            {
                if (ageSeconds >= 2.5f)
                    continue;

                Vector3 launchOrigin = origin;
                Vector3 backblastPos = origin - shotDir * 2.1f;
                Basis tubeBasis = Basis.Identity;
                bool hasBackblast = false;

                bool isAtgm = WeaponPresentation.IsAntiTankGuidedMissile(ev.PresentationId);
                if (ev.ShooterUnitId.Value != 0 && unitViews.Views.TryGetValue(ev.ShooterUnitId, out UnitView? shooter))
                {
                    bool foundOrigin = isAtgm
                        ? shooter.TryGetNextAtgmTransform(out Transform3D tubeXform)
                        : shooter.TryGetNextLaunchTubeTransform(out tubeXform);
                    if (foundOrigin)
                    {
                        launchOrigin = tubeXform.Origin;
                        tubeBasis = tubeXform.Basis.Orthonormalized();
                        backblastPos = tubeXform.Origin + tubeBasis.Z * 2.2f;
                        hasBackblast = true;
                    }
                }
                else if (contactViews is not null)
                {
                    foreach (ContactView cv in contactViews.Views.Values)
                    {
                        if (cv.Observation.IsCurrent && cv.Root.Position.DistanceTo(new Vector3(origin.X, cv.Root.Position.Y, origin.Z)) < 5.0f)
                        {
                            if (cv.TryGetNextLaunchTubeTransform(out Transform3D tubeXform))
                            {
                                launchOrigin = tubeXform.Origin;
                                tubeBasis = tubeXform.Basis.Orthonormalized();
                                backblastPos = tubeXform.Origin + tubeBasis.Z * 2.2f;
                                hasBackblast = true;
                            }
                            break;
                        }
                    }
                }

                if (ageSeconds < MuzzleFlashLifetime * 2.5f)
                {
                    SpawnMuzzleFlash(launchOrigin, shotDir, isMachineGun: false, isRifle: false, elapsedOffset: ageSeconds * 0.45f);
                    SpawnFlashLight(launchOrigin + new Vector3(0f, 1.0f, 0f), energy: 6.2f, range: 28f, lifetime: 0.24f);
                    if (hasBackblast)
                    {
                        SpawnMuzzleFlash(backblastPos, tubeBasis.Z, isMachineGun: false, isRifle: false, elapsedOffset: ageSeconds * 0.45f);
                        SpawnRocketBackblastParticles(backblastPos, tubeBasis, ageSeconds);
                    }
                }

                if (ageSeconds < SmokePuffLifetime)
                {
                    SpawnRocketTrailSmoke(launchOrigin, initialScale: 0.85f, targetScale: 3.6f, lifetime: 2.8f, elapsedOffset: ageSeconds);
                    if (hasBackblast)
                    {
                        SpawnRocketTrailSmoke(backblastPos, initialScale: 1.15f, targetScale: 4.5f, lifetime: 3.8f, elapsedOffset: ageSeconds);
                    }
                }

                if (ageSeconds < 0.25f)
                {
                    PlaySound(
                        _samLaunchVariants[_presentationRng.Next(SamLaunchVariantCount)],
                        launchOrigin,
                        SoundPriority.Cannon,
                        maxDistance: 1200f,
                        unitSize: 60f);
                }
            }
            else if (ev.Kind == CombatEventKind.MissileDetonated)
            {
                if (ageSeconds >= 2.0f)
                    continue;

                bool hit = ev.Result == HitResult.Penetrated;
                bool isAtgm = WeaponPresentation.IsAntiTankGuidedMissile(ev.PresentationId);
                if (isAtgm)
                {
                    SpawnExplosion(target + new Vector3(0f, 0.45f, 0f), ageSeconds, scaleMultiplier: hit ? 1.15f : 0.72f, lifetimeMultiplier: 1.0f);
                    SpawnArtilleryBurstParticles(target, ageSeconds, scale: hit ? 0.72f : 0.45f);
                    SpawnFlashLight(target + new Vector3(0f, 1.4f, 0f), energy: hit ? 12.0f : 6.0f, range: 26f, lifetime: 0.22f);
                    if (ageSeconds < 0.25f)
                    {
                        PlaySound(
                            _artilleryImpactVariants[_presentationRng.Next(ArtilleryImpactVariantCount)],
                            target,
                            SoundPriority.Explosion,
                            maxDistance: 1350f,
                            unitSize: 70f);
                        if (hit)
                        {
                            OnBlastImpulse?.Invoke(target, 0.65f);
                        }
                    }
                }
                else
                {
                    SpawnAirburst(target, hit, ageSeconds);
                    if (ageSeconds < 0.25f)
                    {
                        PlaySound(
                            _airburstVariants[_presentationRng.Next(AirburstVariantCount)],
                            target,
                            SoundPriority.Explosion,
                            maxDistance: 1300f,
                            unitSize: 68f);
                        if (hit)
                        {
                            OnBlastImpulse?.Invoke(target, 0.55f);
                        }
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.BridgeDamaged)
            {
                if (ageSeconds < 1.8f)
                {
                    SpawnExplosion(target + new Vector3(0f, 0.35f, 0f), ageSeconds, scaleMultiplier: 0.95f, lifetimeMultiplier: 0.95f);
                    SpawnArtilleryBurstParticles(target, ageSeconds, scale: 0.65f);
                    SpawnFlashLight(target + new Vector3(0f, 1.2f, 0f), energy: 10.0f, range: 22f, lifetime: 0.20f);
                    if (ageSeconds < 0.20f)
                    {
                        PlaySound(_explosionAudio, target, SoundPriority.Explosion, maxDistance: 1200f, unitSize: 64f);
                        OnBlastImpulse?.Invoke(target, 0.55f);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.BridgeDestroyed)
            {
                if (ageSeconds < 3.5f)
                {
                    Vector3 collapseCenter = target;
                    BridgeStructure? collapsedBridge = null;
                    if (_geometry is not null)
                    {
                        StructureId bid = ev.StructureId;
                        for (int bi = 0; bi < _geometry.Bridges.Count; bi++)
                        {
                            if (_geometry.Bridges[bi].Id == bid)
                            {
                                collapsedBridge = _geometry.Bridges[bi];
                                break;
                            }
                        }
                    }

                    if (collapsedBridge is not null)
                    {
                        System.Numerics.Vector2 mid = collapsedBridge.Center;
                        collapseCenter = new Vector3(mid.X, collapsedBridge.MidHeight, mid.Y);
                        Vector3 dir3 = new(collapsedBridge.Direction.X, 0f, collapsedBridge.Direction.Y);
                        Vector3 side3 = new(-dir3.Z, 0f, dir3.X);
                        float spanHalf = collapsedBridge.Length >= 200f ? 45f : collapsedBridge.Length * 0.34f;
                        float midHalf = spanHalf * 0.50f;

                        // Stage 1 (t = 0.00s): center demolition flash/sparks/debris (NO dark brown dirt blob!)
                        // + uniform billowing pale-grey concrete dust across the entire 90m span.
                        SpawnArtilleryFireball(collapseCenter, ageSeconds, scaleMultiplier: 1.75f);
                        SpawnBridgeDemolitionBurst(collapseCenter, ageSeconds, scale: 1.50f);
                        SpawnConcreteDust(collapseCenter, scale: 1.85f, ageSeconds);
                        SpawnShockwave(collapseCenter, ageSeconds, scaleMultiplier: 1.80f);
                        SpawnFlashLight(collapseCenter + new Vector3(0f, 3.2f, 0f), energy: 24.0f, range: 52f, lifetime: 0.40f, castShadow: true);

                        // Both fractured concrete piers erupt with pale-grey pulverized cement dust & secondary blast sparks
                        Vector3 pierWest = collapseCenter - dir3 * spanHalf;
                        Vector3 pierEast = collapseCenter + dir3 * spanHalf;
                        SpawnArtilleryFireball(pierWest, ageSeconds, scaleMultiplier: 1.05f);
                        SpawnBridgeDemolitionBurst(pierWest, ageSeconds, scale: 0.95f);
                        SpawnConcreteDust(pierWest, scale: 1.55f, ageSeconds);
                        SpawnArtilleryFireball(pierEast, ageSeconds, scaleMultiplier: 1.05f);
                        SpawnBridgeDemolitionBurst(pierEast, ageSeconds, scale: 0.95f);
                        SpawnConcreteDust(pierEast, scale: 1.55f, ageSeconds);

                        // Uniform rolling light-grey concrete dust curtain enveloping both cracking deck halves
                        SpawnConcreteDust(collapseCenter - dir3 * midHalf - side3 * 2.5f, scale: 1.60f, ageSeconds);
                        SpawnConcreteDust(collapseCenter + dir3 * midHalf + side3 * 2.5f, scale: 1.60f, ageSeconds);
                        SpawnConcreteDust(collapseCenter - dir3 * (midHalf * 0.45f) + side3 * 3.0f, scale: 1.50f, ageSeconds);
                        SpawnConcreteDust(collapseCenter + dir3 * (midHalf * 0.45f) - side3 * 3.0f, scale: 1.50f, ageSeconds);

                        // Initial center water geyser beneath the crown break (full slab & arch splash waves follow in Stages 2 & 3)
                        if (_geometry!.HasWaterSurface &&
                            _geometry.IsPointInWater(mid, supportSurface: 0))
                        {
                            float waterY = _geometry.WaterSurfaceLevel;
                            SpawnWaterImpact(collapseCenter, waterY, scale: 1.85f, ageSeconds);
                        }
                    }
                    else
                    {
                        // Dynamic pontoon bridge destruction: blast fireballs, shrapnel sparks,
                        // shockwave, and river water geysers around the impact center.
                        SpawnArtilleryFireball(collapseCenter, ageSeconds, scaleMultiplier: 1.55f);
                        SpawnBridgeDemolitionBurst(collapseCenter, ageSeconds, scale: 1.35f);
                        SpawnShockwave(collapseCenter, ageSeconds, scaleMultiplier: 1.45f);
                        SpawnFlashLight(collapseCenter + new Vector3(0f, 2.4f, 0f), energy: 20.0f, range: 44f, lifetime: 0.35f, castShadow: true);
                        if (_geometry is { HasWaterSurface: true })
                        {
                            float waterY = _geometry.WaterSurfaceLevel;
                            SpawnWaterImpact(collapseCenter, waterY, scale: 1.75f, ageSeconds);
                        }
                    }

                    if (ageSeconds < 0.25f)
                    {
                        PlaySound(
                            _howitzerImpactVariants[_presentationRng.Next(HowitzerImpactVariantCount)],
                            collapseCenter,
                            SoundPriority.Explosion,
                            maxDistance: 1800f,
                            unitSize: 96f);
                        OnBlastImpulse?.Invoke(collapseCenter, 1.55f);
                    }
                }
            }
            else if (ev.Kind == CombatEventKind.FlaresDeployed)
            {
                if (ageSeconds >= 3.2f)
                    continue;

                // Target carries encoded (velX, headingRad, velZ) for exact FlareBallistics sync with server
                float headingRad = ev.Target.Y;
                System.Numerics.Vector2 aircraftVel2D = new(ev.Target.X, ev.Target.Z);
                SpawnFlareBurst(ev.Origin, headingRad, aircraftVel2D, ageSeconds);

                if (ageSeconds < 0.30f)
                {
                    PlaySound(
                        _flarePopVariants[_presentationRng.Next(FlarePopVariantCount)],
                        origin,
                        SoundPriority.Cannon,
                        maxDistance: 1100f,
                        unitSize: 55f);
                }
            }
        }
    }

    private static readonly Lazy<UnitCatalog> LazyColdWarCatalog = new(() => ColdWarContent.LoadCatalog());

    private static bool IsInfantryVictim(CombatEventObservation ev, UnitViewSet? unitViews)
    {
        UnitCatalog? catalog = unitViews?.Catalog ?? UnitViewSet.GetDefaultCatalog();
        if (catalog != null && ev.PresentationId < catalog.Units.Length)
        {
            if (string.Equals(catalog.Units[ev.PresentationId].Classification, "infantry", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        UnitCatalog cwCatalog = LazyColdWarCatalog.Value;
        if (ev.PresentationId < cwCatalog.Units.Length)
        {
            if (string.Equals(cwCatalog.Units[ev.PresentationId].Classification, "infantry", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal void EmitCqbWindowBurst(Vector3 windowPos, Vector3 outNormal, bool isGrenadeFlash, bool isSovietBurst)
    {
        Vector3 dir = outNormal.LengthSquared() > 1e-4f ? outNormal.Normalized() : Vector3.Back;
        if (isGrenadeFlash)
        {
            SpawnImpact(windowPos + dir * 0.15f, 0f, scaleMultiplier: 0.95f);
            SpawnSparks(windowPos + dir * 0.15f, 0f, scaleMultiplier: 0.95f);
            SpawnSmokePuff(windowPos + dir * 0.35f, isImpactSmoke: true, 0f, scaleMultiplier: 0.95f, lifetimeMultiplier: 1.55f);
            SpawnFlashLight(windowPos + dir * 0.25f, energy: 7.5f, range: 20f, lifetime: 0.20f);
            if (_rpgImpactVariants.Length > 0)
            {
                PlaySound(_rpgImpactVariants[_presentationRng.Next(_rpgImpactVariants.Length)], windowPos, SoundPriority.Cannon, maxDistance: 170f, unitSize: 9f);
            }
            return;
        }

        SpawnMuzzleFlash(windowPos, dir, isMachineGun: true, isRifle: false);
        SpawnSparks(windowPos + dir * 0.10f, 0f, scaleMultiplier: 0.48f);
        SpawnFlashLight(windowPos + dir * 0.20f, energy: 3.4f, range: 12f, lifetime: 0.12f);
        SpawnSmokePuff(windowPos + dir * 0.25f, isImpactSmoke: true, 0f, scaleMultiplier: 0.55f, lifetimeMultiplier: 1.35f);
        if (isSovietBurst && _ak74Variants.Length > 0)
        {
            PlaySound(_ak74Variants[_presentationRng.Next(_ak74Variants.Length)], windowPos, SoundPriority.MachineGunBurst, maxDistance: 210f, unitSize: 11f);
        }
        else if (_rifleVariants.Length > 0)
        {
            PlaySound(_rifleVariants[_presentationRng.Next(_rifleVariants.Length)], windowPos, SoundPriority.MachineGunBurst, maxDistance: 210f, unitSize: 11f);
        }
    }

    internal void SpawnDirectShot(Vector3 origin, Vector3 target)
    {
        Vector3 shotDir = (target - origin).LengthSquared() > 0.0001f
            ? (target - origin).Normalized()
            : Vector3.Forward;

        float distance = origin.DistanceTo(target);
        float flightDuration = Mathf.Clamp(distance / TracerSpeed, MinTracerDuration, MaxTracerDuration);

        SpawnMuzzleFlash(origin, shotDir);
        SpawnSmokePuff(origin, isImpactSmoke: false);
        SpawnGunParticles(origin, shotDir);
        SpawnTracer(origin, target, flightDuration);
        QueuePendingImpact(target, shotDir, HitResult.Penetrated, flightDuration);
        PlaySound(_cannonVariants[_presentationRng.Next(CannonVariantCount)], origin, SoundPriority.Cannon);
    }

    // Ground dust from the muzzle blast and gun gas drifting from the barrel. Presentation only.
    private void SpawnGunParticles(Vector3 muzzle, Vector3 shotDir, float ageSeconds = 0f)
    {
        Vector3 flat = new(shotDir.X, 0f, shotDir.Z);
        flat = flat.LengthSquared() > 0.0001f ? flat.Normalized() : Vector3.Forward;
        Basis facing = Basis.LookingAt(flat, Vector3.Up);

        float ground = _map.GetHeight(muzzle.X, muzzle.Z);
        if (_geometry is not null && _geometry.Bridges.Count > 0)
        {
            System.Numerics.Vector2 muzzle2D = new(muzzle.X, muzzle.Z);
            for (int b = 0; b < _geometry.Bridges.Count; b++)
            {
                BridgeStructure bridge = _geometry.Bridges[b];
                if (bridge.Contains(muzzle2D))
                {
                    float bridgeH = bridge.GetHeight(muzzle2D);
                    if (MathF.Abs(muzzle.Y - bridgeH) < BlastDustMaxMuzzleHeight)
                    {
                        ground = bridgeH;
                        break;
                    }
                }
            }
        }
        float strength = Mathf.Clamp(1f - (muzzle.Y - ground) / BlastDustMaxMuzzleHeight, 0f, 1f);
        if (strength > 0.05f)
        {
            GpuParticles3D dust = _blastDust[_nextBlastDust];
            _nextBlastDust = (_nextBlastDust + 1) % MaxBlastDust;
            dust.Transform = new Transform3D(facing, new Vector3(muzzle.X, ground + 1.0f, muzzle.Z) - flat * 0.6f);
            dust.AmountRatio = 0.35f + 0.65f * strength;
            dust.Preprocess = ageSeconds;
            dust.Restart();
        }

        GpuParticles3D smoke = _barrelSmoke[_nextBarrelSmoke];
        _nextBarrelSmoke = (_nextBarrelSmoke + 1) % MaxBarrelSmoke;
        smoke.Transform = new Transform3D(facing, muzzle);
        smoke.Preprocess = ageSeconds;
        smoke.Restart();
    }

    private void TriggerRpgImpactFeedback(Vector3 position, Vector3 incomingDir, HitResult result, float elapsedOffset = 0f)
    {
        if (elapsedOffset >= SmokePuffLifetime)
        {
            return;
        }

        if (IsWaterImpact(position, out float waterY))
        {
            SpawnWaterImpact(position, waterY, scale: 0.95f, elapsedOffset);
            if (elapsedOffset < 0.24f)
            {
                PlaySound(
                    _rpgImpactVariants[_presentationRng.Next(RpgImpactVariantCount)],
                    position,
                    SoundPriority.Explosion,
                    maxDistance: 520f,
                    unitSize: 32f);
            }
            return;
        }

        // Authentic 85 mm PG-7V HEAT warhead detonation (730 g A-IX-1 RDX):
        // - Razor-sharp, blinding, compact flash (~2 m, ~0.18 s) rather than a huge fuel-tank fireball
        // - High-velocity directional spray of incandescent copper/steel spall sparks off the impact face
        // - Snappy dark charcoal-gray RDX soot cloud (plus dirt fountain on ground miss)
        SpawnExplosion(position, elapsedOffset, scaleMultiplier: 0.42f, lifetimeMultiplier: 0.50f);
        SpawnImpact(position, elapsedOffset);
        SpawnSparks(position, elapsedOffset);
        SpawnFlashLight(position + new Vector3(0f, 1.0f, 0f), energy: 8.8f, range: 26f, lifetime: 0.13f);

        if (elapsedOffset < 0.24f)
        {
            Vector3 sprayDir = incomingDir.LengthSquared() > 1e-4f ? -incomingDir.Normalized() : Vector3.Up;
            SpawnHeatImpactSmoke(position, elapsedOffset);
            SpawnHeatImpactSparks(position, result == HitResult.Miss ? Vector3.Up : sprayDir, elapsedOffset);
            OnBlastImpulse?.Invoke(position, 0.34f);

            if (result == HitResult.Miss)
            {
                int burstIdx = _nextArtilleryBurst;
                _nextArtilleryBurst = (_nextArtilleryBurst + 1) % MaxArtilleryBursts;
                Vector3 groundPos = position + new Vector3(0f, 0.20f, 0f);

                GpuParticles3D ejecta = _artilleryEjectaJets[burstIdx];
                ejecta.Position = groundPos;
                ejecta.Scale = Vector3.One * 0.48f;
                ejecta.Preprocess = elapsedOffset;
                ejecta.Restart();

                GpuParticles3D debris = _artilleryDebris[burstIdx];
                debris.Position = groundPos;
                debris.Scale = Vector3.One * 0.48f;
                debris.AmountRatio = 0.50f;
                debris.Preprocess = elapsedOffset;
                debris.Restart();

                SpawnResidue(position, elapsedOffset, scaleMultiplier: 0.38f);
            }
            else if (result == HitResult.Deflected)
            {
                TriggerRicochetFeedback(position, incomingDir, elapsedOffset, isMachineGun: false);
            }
            PlaySound(
                _rpgImpactVariants[_presentationRng.Next(RpgImpactVariantCount)],
                position,
                SoundPriority.Explosion,
                maxDistance: 520f,
                unitSize: 32f);
        }
    }

    private void SpawnHeatImpactSmoke(Vector3 position, float ageSeconds)
    {
        int idx = _nextHeatImpact;
        _nextHeatImpact = (_nextHeatImpact + 1) % MaxHeatImpacts;
        GpuParticles3D smoke = _heatImpactSmokes[idx];
        smoke.Position = position + new Vector3(0f, 0.35f, 0f);
        smoke.Preprocess = ageSeconds;
        smoke.Restart();
    }

    private void SpawnHeatImpactSparks(Vector3 position, Vector3 sprayDir, float ageSeconds)
    {
        int idx = _nextHeatImpact;
        GpuParticles3D sparks = _heatImpactSparks[idx];
        Vector3 spawnPos = position + new Vector3(0f, 0.25f, 0f);
        Basis orient = Basis.Identity;
        if (sprayDir.LengthSquared() > 1e-4f)
        {
            Vector3 d = sprayDir.Normalized();
            Vector3 up = MathF.Abs(d.Y) > 0.96f ? Vector3.Right : Vector3.Up;
            orient = Basis.LookingAt(d, up);
        }
        sparks.Transform = new Transform3D(orient, spawnPos);
        sparks.Preprocess = ageSeconds;
        sparks.Restart();
    }

    private void TriggerImpactFeedback(
        Vector3 position,
        Vector3 incomingDir,
        float elapsedOffset = 0f,
        bool isMachineGun = false,
        bool isRifle = false)
    {
        if (elapsedOffset >= SmokePuffLifetime)
        {
            return;
        }

        if (IsWaterImpact(position, out float waterY))
        {
            float splashScale = isRifle ? 0.32f : (isMachineGun ? 0.62f : 1.10f);
            SpawnWaterImpact(position, waterY, scale: splashScale, elapsedOffset);
            if (elapsedOffset < 0.1f)
            {
                PlaySound(_tookFireAudio, position, SoundPriority.TookFire);
            }
            return;
        }

        Vector3 sprayDir = incomingDir.LengthSquared() > 1e-4f
            ? (-incomingDir.Normalized() + Vector3.Up * 0.35f).Normalized()
            : Vector3.Up;

        if (isRifle)
        {
            // Small arms hit: crisp tiny flash/spark and minimal dry dust puff (no explosion light or large cloud).
            SpawnImpact(position, elapsedOffset, scaleMultiplier: 0.28f);
            SpawnSparks(position, elapsedOffset, scaleMultiplier: 0.34f);
            if (elapsedOffset < 0.08f)
            {
                SpawnImpactSparkBurst(position, sprayDir, elapsedOffset, scale: 0.42f, amountRatio: 0.25f);
            }
            SpawnSmokePuff(position, isImpactSmoke: true, elapsedOffset, scaleMultiplier: 0.32f, lifetimeMultiplier: 0.58f);
        }
        else if (isMachineGun)
        {
            // Heavy MG hit (12.7-14.5 mm): snappy metallic spark cone, modest local flash, compact dust puff.
            SpawnImpact(position, elapsedOffset, scaleMultiplier: 0.56f);
            SpawnSparks(position, elapsedOffset, scaleMultiplier: 0.64f);
            if (elapsedOffset < 0.08f)
            {
                SpawnImpactSparkBurst(position, sprayDir, elapsedOffset, scale: 0.68f, amountRatio: 0.55f);
            }
            SpawnFlashLight(position + new Vector3(0f, 0.55f, 0f), energy: 1.8f, range: 9f, lifetime: 0.08f);
            SpawnSmokePuff(position, isImpactSmoke: true, elapsedOffset, scaleMultiplier: 0.54f, lifetimeMultiplier: 0.75f);
        }
        else
        {
            // Tank cannon non-lethal armor hit: unmistakable bright strike and spall cone without a vehicle-kill fireball.
            SpawnImpact(position, elapsedOffset, scaleMultiplier: 1.0f);
            SpawnSparks(position, elapsedOffset, scaleMultiplier: 1.0f);
            if (elapsedOffset < 0.10f)
            {
                SpawnImpactSparkBurst(position, sprayDir, elapsedOffset, scale: 1.0f, amountRatio: 1.0f);
            }
            SpawnFlashLight(position + new Vector3(0f, 0.8f, 0f), energy: 4.8f, range: 18f, lifetime: 0.14f);
            SpawnSmokePuff(position, isImpactSmoke: true, elapsedOffset, scaleMultiplier: 0.92f, lifetimeMultiplier: 1.0f);
        }

        if (elapsedOffset < 0.1f)
        {
            PlaySound(_tookFireAudio, position, SoundPriority.TookFire);
        }
    }

    internal void TriggerGroundImpactFeedback(
        Vector3 position,
        float elapsedOffset = 0f,
        bool isMachineGun = false,
        bool isRifle = false)
    {
        if (IsWaterImpact(position, out float waterY))
        {
            if (elapsedOffset < 1.8f)
            {
                float splashScale = isRifle ? 0.30f : (isMachineGun ? 0.58f : 1.05f);
                SpawnWaterImpact(position, waterY, scale: splashScale, elapsedOffset);
            }
            return;
        }
        if (elapsedOffset >= SmokePuffLifetime)
        {
            return;
        }

        float puffScale = isRifle ? 0.30f : (isMachineGun ? 0.52f : 1.0f);
        float puffLife = isRifle ? 0.55f : (isMachineGun ? 0.75f : 1.0f);
        SpawnSmokePuff(position, isImpactSmoke: true, elapsedOffset, scaleMultiplier: puffScale, lifetimeMultiplier: puffLife);
        if (elapsedOffset < 0.22f)
        {
            if (isRifle)
            {
                // Small crisp dry dirt puff for rifle misses
                GpuParticles3D dust = _blastDust[_nextBlastDust];
                _nextBlastDust = (_nextBlastDust + 1) % MaxBlastDust;
                dust.Transform = new Transform3D(Basis.Identity, position + new Vector3(0f, 0.20f, 0f));
                dust.AmountRatio = 0.14f;
                dust.Preprocess = elapsedOffset;
                dust.Restart();
            }
            else if (isMachineGun)
            {
                // Medium soil kickup for heavy machine gun misses
                int burstIdx = _nextArtilleryBurst;
                _nextArtilleryBurst = (_nextArtilleryBurst + 1) % MaxArtilleryBursts;
                GpuParticles3D debris = _artilleryDebris[burstIdx];
                debris.Position = position + new Vector3(0f, 0.2f, 0f);
                debris.Scale = Vector3.One * 0.36f;
                debris.AmountRatio = 0.24f;
                debris.Preprocess = elapsedOffset;
                debris.Restart();

                GpuParticles3D dust = _blastDust[_nextBlastDust];
                _nextBlastDust = (_nextBlastDust + 1) % MaxBlastDust;
                dust.Transform = new Transform3D(Basis.Identity, position + new Vector3(0f, 0.35f, 0f));
                dust.AmountRatio = 0.34f;
                dust.Preprocess = elapsedOffset;
                dust.Restart();
            }
            else
            {
                // High-energy tank cannon ground miss: tall dry earth ejecta plume, clods, dust skirt, and scorch mark
                int burstIdx = _nextArtilleryBurst;
                _nextArtilleryBurst = (_nextArtilleryBurst + 1) % MaxArtilleryBursts;
                Vector3 groundPos = position + new Vector3(0f, 0.25f, 0f);

                GpuParticles3D ejecta = _artilleryEjectaJets[burstIdx];
                ejecta.Position = groundPos;
                ejecta.Scale = Vector3.One * 0.62f;
                ejecta.Preprocess = elapsedOffset;
                ejecta.Restart();

                GpuParticles3D debris = _artilleryDebris[burstIdx];
                debris.Position = groundPos;
                debris.Scale = Vector3.One * 0.72f;
                debris.AmountRatio = 0.62f;
                debris.Preprocess = elapsedOffset;
                debris.Restart();

                GpuParticles3D dirt = _artilleryDirtPlumes[burstIdx];
                dirt.Position = groundPos;
                dirt.Scale = Vector3.One * 0.62f;
                dirt.AmountRatio = 0.65f;
                dirt.Preprocess = elapsedOffset;
                dirt.Restart();

                GpuParticles3D dust = _blastDust[_nextBlastDust];
                _nextBlastDust = (_nextBlastDust + 1) % MaxBlastDust;
                dust.Transform = new Transform3D(Basis.Identity, position + new Vector3(0f, 0.45f, 0f));
                dust.AmountRatio = 0.72f;
                dust.Preprocess = elapsedOffset;
                dust.Restart();

                SpawnFlashLight(position + new Vector3(0f, 0.9f, 0f), energy: 4.5f, range: 18f, lifetime: 0.14f);
                SpawnResidue(position, elapsedOffset, scaleMultiplier: 0.36f);
            }
        }
        if (elapsedOffset < 0.1f)
        {
            PlaySound(_groundImpactAudio, position, isRifle ? SoundPriority.TookFire : SoundPriority.MachineGunBurst);
        }
    }

    internal void TriggerRicochetFeedback(Vector3 position, Vector3 incomingDir, float elapsedOffset = 0f, bool isMachineGun = false)
    {
        if (elapsedOffset >= SparksLifetime)
        {
            return;
        }

        // Reflect glancingly upward, laterally, and slightly back off the struck armor face so sparks
        // and the deflected tracer skim outward into open air instead of clipping into the target hull.
        Vector3 flatIncoming = new Vector3(incomingDir.X, 0f, incomingDir.Z);
        Vector3 lateral = flatIncoming.LengthSquared() > 0.0001f
            ? new Vector3(-flatIncoming.Z, 0f, flatIncoming.X).Normalized()
            : Vector3.Right;

        float lateralSign = _presentationRng.NextDouble() < 0.5 ? -1f : 1f;
        float lateralMag = 0.48f + (float)_presentationRng.NextDouble() * 0.28f;
        Vector3 bounceDir = (-incomingDir * 0.22f + Vector3.Up * 0.72f + lateral * (lateralSign * lateralMag)).Normalized();
        Vector3 ricochetTarget = position + bounceDir * (isMachineGun ? 11.0f : 17.0f);

        SpawnSparks(position, elapsedOffset, scaleMultiplier: isMachineGun ? 0.64f : 1.05f);
        if (elapsedOffset < 0.08f)
        {
            SpawnImpactSparkBurst(
                position,
                bounceDir,
                elapsedOffset,
                scale: isMachineGun ? 0.62f : 1.0f,
                amountRatio: isMachineGun ? 0.65f : 1.0f);
        }
        SpawnTracer(position, ricochetTarget, 0.14f, isMachineGun: isMachineGun, elapsedOffset: elapsedOffset);
    }

    private bool HasSeenEvent(uint id)
    {
        for (int i = 0; i < _recentEventIds.Length; i++)
        {
            if (_recentEventIds[i] == id) return true;
        }
        return false;
    }

    private void RecordSeenEvent(uint id)
    {
        _recentEventIds[_recentEventIndex] = id;
        _recentEventIndex = (_recentEventIndex + 1) % _recentEventIds.Length;
    }

    private void SpawnMuzzleFlash(
        Vector3 position,
        Vector3 direction,
        bool isMachineGun = false,
        bool isRifle = false,
        float elapsedOffset = 0f,
        float scaleMultiplier = 1.0f,
        float delay = 0f)
    {
        float remainingLifetime = MuzzleFlashLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_muzzleFlashes, MaxMuzzleFlashes);
        ref TimedMesh tm = ref _muzzleFlashes[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = MuzzleFlashLifetime;
        tm.DelayRemaining = delay;
        tm.Velocity = Vector3.Zero;
        tm.ScaleDown = true;
        tm.ScaleUp = false;
        tm.FadeAlpha = false;
        tm.InitialScaleVector = (isRifle
            ? new Vector3(0.08f, 0.08f, 0.16f)
            : (isMachineGun ? new Vector3(0.22f, 0.22f, 0.45f) : new Vector3(0.5f, 0.5f, 1.1f))) * scaleMultiplier;
        tm.Mesh.Position = position;
        float factor = MathF.Max(0.01f, remainingLifetime / MuzzleFlashLifetime);
        if (direction != Vector3.Zero)
        {
            Vector3 up = MathF.Abs(direction.Normalized().Y) > 0.96f ? Vector3.Right : Vector3.Up;
            tm.Mesh.LookAt(position + direction, up);
        }
        tm.Mesh.Scale = tm.InitialScaleVector * factor;
        tm.Mesh.Transparency = 0f;
        tm.Mesh.Visible = delay <= 0f;
    }

    private void SpawnHowitzerMuzzleBrakeBlast(Vector3 muzzlePos, Basis muzzleBasis, float elapsedOffset)
    {
        Vector3 fwdDir = (-muzzleBasis.Z).Normalized();
        Vector3 rightDir = muzzleBasis.X.Normalized();
        // Double-baffle 155 mm muzzle brake vents high-pressure propellant gas in wide cloud fans sideways & slightly aft
        Vector3 leftJetDir = (-rightDir * 0.95f - fwdDir * 0.31f).Normalized();
        Vector3 rightJetDir = (rightDir * 0.95f - fwdDir * 0.31f).Normalized();

        Vector3 brakeCenter = muzzlePos - fwdDir * 0.22f;
        // Offset each jet root cleanly to its physical bore / lateral baffle port so additive plumes
        // never stack into a blown-out white blob at the center of the muzzle brake.
        SpawnHowitzerBrakeJet(muzzlePos + fwdDir * 0.14f, fwdDir, radius: 0.40f, length: 2.55f, elapsedOffset: elapsedOffset);
        SpawnHowitzerBrakeJet(brakeCenter - rightDir * 0.30f, leftJetDir, radius: 0.68f, length: 3.30f, elapsedOffset: elapsedOffset);
        SpawnHowitzerBrakeJet(brakeCenter + rightDir * 0.30f, rightJetDir, radius: 0.68f, length: 3.30f, elapsedOffset: elapsedOffset);

        // Hot propellant sparks + billowing barrel smoke right at the muzzle brake (no blown-out center fireball)
        int burstIdx = _nextArtilleryBurst;
        _nextArtilleryBurst = (_nextArtilleryBurst + 1) % MaxArtilleryBursts;
        GpuParticles3D muzzleSparks = _artillerySparks[burstIdx];
        muzzleSparks.Position = brakeCenter;
        muzzleSparks.Scale = Vector3.One * 0.72f;
        muzzleSparks.Preprocess = elapsedOffset;
        muzzleSparks.Restart();

        GpuParticles3D barrelSmoke = _barrelSmoke[_nextBarrelSmoke];
        _nextBarrelSmoke = (_nextBarrelSmoke + 1) % MaxBarrelSmoke;
        barrelSmoke.Transform = new Transform3D(muzzleBasis, muzzlePos);
        barrelSmoke.Preprocess = elapsedOffset;
        barrelSmoke.Restart();

        // Concussive 155 mm muzzle blast wave sweeping dust outward across the ground beneath the barrel
        float groundY = _map.GetHeight(muzzlePos.X, muzzlePos.Z);
        Vector3 groundUnderMuzzle = new(muzzlePos.X, groundY, muzzlePos.Z);
        SpawnShockwave(groundUnderMuzzle, elapsedOffset, scaleMultiplier: 0.78f);

        GpuParticles3D groundRing = _artilleryGroundDustRings[burstIdx];
        groundRing.Position = groundUnderMuzzle + new Vector3(0f, 0.22f, 0f);
        groundRing.Scale = Vector3.One * 0.95f;
        groundRing.Preprocess = elapsedOffset;
        groundRing.Restart();

        int bankIdx = _nextRocketBackblast;
        _nextRocketBackblast = (_nextRocketBackblast + 1) % MaxRocketBackblasts;
        GpuParticles3D bank = _rocketLaunchGroundBanks[bankIdx];
        bank.Position = groundUnderMuzzle + new Vector3(0f, 0.35f, 0f);
        bank.Preprocess = elapsedOffset;
        bank.Restart();

        // Heavy radial ground dust kickup right under the 155 mm barrel
        GpuParticles3D dust = _blastDust[_nextBlastDust];
        _nextBlastDust = (_nextBlastDust + 1) % MaxBlastDust;
        dust.Position = groundUnderMuzzle + new Vector3(0f, 0.15f, 0f);
        dust.Preprocess = elapsedOffset;
        dust.Restart();
    }

    private void SpawnHowitzerBrakeJet(Vector3 origin, Vector3 direction, float radius, float length, float elapsedOffset)
    {
        float remainingLifetime = HowitzerBrakeJetLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_howitzerBrakeJets, MaxHowitzerBrakeJets);
        ref TimedMesh tm = ref _howitzerBrakeJets[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = HowitzerBrakeJetLifetime;
        tm.Velocity = direction * 3.8f;
        tm.ScaleDown = true;
        tm.ScaleUp = false;
        tm.FadeAlpha = true;
        tm.InitialScale = 1f;
        tm.InitialScaleVector = new Vector3(radius, radius, length);

        float t = elapsedOffset / HowitzerBrakeJetLifetime;
        float factor = MathF.Max(0.01f, 1f - t);
        tm.Mesh.Position = origin + tm.Velocity * elapsedOffset;
        Vector3 up = MathF.Abs(direction.Y) > 0.96f ? Vector3.Right : Vector3.Up;
        tm.Mesh.LookAt(tm.Mesh.Position + direction, up);
        tm.Mesh.Scale = tm.InitialScaleVector * factor;
        tm.Mesh.Transparency = Mathf.Clamp(t * t, 0f, 1f);
        tm.Mesh.Visible = true;
    }

    private void SpawnSmokePuff(
        Vector3 position,
        bool isImpactSmoke = false,
        float elapsedOffset = 0f,
        float scaleMultiplier = 1.0f,
        float lifetimeMultiplier = 1.0f)
    {
        float maxLife = SmokePuffLifetime * lifetimeMultiplier;
        float remainingLifetime = maxLife - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_smokePuffs, MaxSmokePuffs);
        ref TimedMesh tm = ref _smokePuffs[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = maxLife;
        tm.Velocity = isImpactSmoke ? new Vector3(0, 1.2f * scaleMultiplier, 0) : new Vector3(0, 0.7f * scaleMultiplier, 0);
        tm.ScaleDown = false;
        tm.ScaleUp = true;
        tm.FadeAlpha = true;
        tm.InitialScale = (isImpactSmoke ? 0.65f : 0.55f) * scaleMultiplier;
        tm.TargetScale = (isImpactSmoke ? 2.2f : 1.7f) * scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        tm.Mesh.Position = position + tm.Velocity * elapsedOffset;
        tm.Mesh.Scale = Vector3.One * tm.InitialScale;
        tm.Mesh.Transparency = 0f;
        tm.Mesh.Visible = true;
    }

    private static void CalculateTracerSegment(
        Vector3 origin, Vector3 target, Vector3 direction, float totalDistance,
        float streakLength, float alpha,
        out Vector3 mid, out float segLen, out Vector3 front)
    {
        front = origin + direction * (alpha * totalDistance);
        Vector3 back = front - direction * streakLength;

        if ((back - origin).Dot(direction) < 0f)
        {
            back = origin;
        }
        if ((front - target).Dot(direction) > 0f)
        {
            front = target;
        }

        Vector3 segment = front - back;
        segLen = segment.Length();
        mid = (front + back) * 0.5f;
    }

    private void SpawnVulcanTracerBurst(Vector3 origin, Vector3 target, float flightDuration, float elapsedOffset)
    {
        // High-density 24-round rapid-fire 20 mm HEI-T Vulcan bullet hose (dense Gatling fire stream)
        const int burstRounds = 24;
        const float roundSpacingSeconds = 0.014f;

        Vector3 dir = target - origin;
        float dist = dir.Length();
        if (dist < 0.1f) return;
        Vector3 fwd = dir / dist;
        Vector3 upRef = MathF.Abs(fwd.Y) > 0.96f ? Vector3.Right : Vector3.Up;
        Vector3 side = fwd.Cross(upRef).Normalized();
        Vector3 perpUp = side.Cross(fwd).Normalized();
        float spreadRadius = Mathf.Clamp(dist * 0.013f, 0.50f, 2.80f);

        for (int r = 0; r < burstRounds; r++)
        {
            float startDelay = r * roundSpacingSeconds - elapsedOffset;
            float roundElapsed = startDelay < 0f ? -startDelay : 0f;
            float pendingDelay = startDelay > 0f ? startDelay : 0f;

            // Rotary barrel-ring origin offset so rounds visibly emerge around the spinning 6-barrel circle
            float barrelAngle = r * (Mathf.Tau / 6.0f);
            Vector3 roundOrigin = origin + (side * MathF.Cos(barrelAngle) + perpUp * MathF.Sin(barrelAngle)) * 0.085f;

            Vector3 roundTarget = target;
            if (r > 0)
            {
                float sx = ((float)_presentationRng.NextDouble() * 2f - 1f) * spreadRadius;
                float sy = ((float)_presentationRng.NextDouble() * 2f - 1f) * (spreadRadius * 0.78f);
                roundTarget = target + side * sx + perpUp * sy;
            }

            // Slight velocity jitter breaks up robotic equal spacing into a living Gatling fire hose
            float jitteredDuration = flightDuration * (0.94f + (float)_presentationRng.NextDouble() * 0.12f);

            SpawnTracer(
                roundOrigin,
                roundTarget,
                jitteredDuration,
                isMachineGun: false,
                isRifle: false,
                elapsedOffset: roundElapsed,
                delay: pendingDelay,
                isSovietRifle: false,
                isRotaryAutocannon: true,
                isHotVulcanRound: (r % 3) == 0);
        }
    }

    private void SpawnMachineGunTracerBurst(Vector3 origin, Vector3 target, float flightDuration, float elapsedOffset)
    {
        // Emit a crisp 3-round staggered tracer stream so machine-gun fire reads unmistakably
        // in both close-up and tactical views across helicopters, APCs, recon vehicles, and mounts.
        const int burstRounds = 3;
        const float roundSpacingSeconds = 0.055f;

        Vector3 dir = target - origin;
        float dist = dir.Length();
        if (dist < 0.1f) return;
        Vector3 fwd = dir / dist;
        Vector3 upRef = MathF.Abs(fwd.Y) > 0.96f ? Vector3.Right : Vector3.Up;
        Vector3 side = fwd.Cross(upRef).Normalized();
        Vector3 perpUp = side.Cross(fwd).Normalized();
        float spreadRadius = Mathf.Clamp(dist * 0.008f, 0.35f, 1.4f);

        for (int r = 0; r < burstRounds; r++)
        {
            float startDelay = r * roundSpacingSeconds - elapsedOffset;
            float roundElapsed = startDelay < 0f ? -startDelay : 0f;
            float pendingDelay = startDelay > 0f ? startDelay : 0f;

            Vector3 roundTarget = target;
            if (r > 0)
            {
                float sx = ((float)_presentationRng.NextDouble() * 2f - 1f) * spreadRadius;
                float sy = ((float)_presentationRng.NextDouble() * 2f - 1f) * (spreadRadius * 0.65f);
                roundTarget = target + side * sx + perpUp * sy;
            }

            SpawnTracer(
                origin,
                roundTarget,
                flightDuration,
                isMachineGun: true,
                isRifle: false,
                elapsedOffset: roundElapsed,
                delay: pendingDelay);
        }
    }

    private void SpawnRifleTracerBurst(
        Vector3 origin,
        Vector3 target,
        float flightDuration,
        float roundSpacingSeconds,
        float elapsedOffset,
        bool isSovietRifle = false)
    {
        // Tight 3-round infantry rifle burst synchronized with the procedural AK-74 / M16A1 audio cadence.
        const int burstRounds = 3;
        Vector3 dir = target - origin;
        float dist = dir.Length();
        if (dist < 0.1f) return;
        Vector3 fwd = dir / dist;
        Vector3 upRef = MathF.Abs(fwd.Y) > 0.96f ? Vector3.Right : Vector3.Up;
        Vector3 side = fwd.Cross(upRef).Normalized();
        Vector3 perpUp = side.Cross(fwd).Normalized();
        float spreadRadius = Mathf.Clamp(dist * 0.004f, 0.12f, 0.60f);

        for (int r = 0; r < burstRounds; r++)
        {
            float startDelay = r * roundSpacingSeconds - elapsedOffset;
            float roundElapsed = startDelay < 0f ? -startDelay : 0f;
            float pendingDelay = startDelay > 0f ? startDelay : 0f;

            Vector3 roundTarget = target;
            if (r > 0)
            {
                float sx = ((float)_presentationRng.NextDouble() * 2f - 1f) * spreadRadius;
                float sy = ((float)_presentationRng.NextDouble() * 2f - 1f) * (spreadRadius * 0.55f);
                roundTarget = target + side * sx + perpUp * sy;
            }

            SpawnTracer(
                origin,
                roundTarget,
                flightDuration,
                isMachineGun: false,
                isRifle: true,
                elapsedOffset: roundElapsed,
                delay: pendingDelay,
                isSovietRifle: isSovietRifle);
        }
    }

    private void SpawnTracer(
        Vector3 origin,
        Vector3 target,
        float flightDuration,
        bool isMachineGun = false,
        bool isRifle = false,
        float elapsedOffset = 0f,
        float delay = 0f,
        bool isSovietRifle = false,
        bool isRotaryAutocannon = false,
        bool isHotVulcanRound = false)
    {
        float distance = origin.DistanceTo(target);
        if (distance < 0.1f) return;
        if (elapsedOffset >= flightDuration) return;

        int idx = AcquireTracerSlot();
        ref TimedTracer tracer = ref _tracers[idx];
        tracer.Active = true;
        tracer.Origin = origin;
        tracer.Target = target;
        tracer.TotalDistance = distance;
        tracer.Direction = (target - origin) / distance;
        tracer.TotalDuration = flightDuration;
        tracer.ElapsedTime = elapsedOffset;
        tracer.DelayRemaining = delay;
        tracer.Thickness = isRotaryAutocannon
            ? TracerThickness * (isHotVulcanRound ? 0.88f : 0.72f)
            : (isRifle ? TracerThickness * 0.35f : (isMachineGun ? TracerThickness * 0.48f : TracerThickness));
        tracer.StreakLength = isRotaryAutocannon
            ? Mathf.Min(isHotVulcanRound ? 4.8f : 3.6f, distance * 0.45f)
            : (isRifle ? Mathf.Min(0.9f, distance * 0.8f) : (isMachineGun ? Mathf.Min(2.4f, distance * 0.8f) : Mathf.Min(TracerLength, distance * 0.8f)));

        Vector3 tint = isRotaryAutocannon
            ? (isHotVulcanRound ? VulcanHotTracerTint : VulcanTracerTint)
            : (isRifle
                ? (isSovietRifle ? SovietRifleTracerTint : NatoRifleTracerTint)
                : (isMachineGun ? MgTracerTint : CannonTracerTint));
        tracer.Mesh.SetInstanceShaderParameter(TracerTintParam, tint);

        if (delay > 0f)
        {
            tracer.Mesh.Visible = false;
            return;
        }

        float alpha = elapsedOffset / flightDuration;
        CalculateTracerSegment(
            origin, target, tracer.Direction, distance, tracer.StreakLength, alpha,
            out Vector3 mid, out float segLen, out Vector3 front);

        tracer.Mesh.Position = mid;
        tracer.Mesh.LookAt(front + tracer.Direction * 5f, Vector3.Up);
        tracer.Mesh.Scale = new Vector3(tracer.Thickness, tracer.Thickness, Mathf.Max(0.1f, segLen));
        tracer.Mesh.Visible = true;
    }

    private void QueuePendingImpact(Vector3 target, Vector3 incomingDirection, HitResult result, float delay, bool isMachineGun = false, bool isRifle = false, bool isAntiTankRocket = false)
    {
        int idx = AcquirePendingImpactSlot();
        ref PendingImpact pi = ref _pendingImpacts[idx];
        pi.Active = true;
        pi.Target = target;
        pi.IncomingDirection = incomingDirection;
        pi.Result = result;
        pi.IsMachineGun = isMachineGun;
        pi.IsRifle = isRifle;
        pi.IsAntiTankRocket = isAntiTankRocket;
        pi.DelayRemaining = delay;
    }

    private void CancelPendingImpactsNear(Vector3 position, float radius)
    {
        float rSq = radius * radius;
        for (int i = 0; i < MaxPendingImpacts; i++)
        {
            if (_pendingImpacts[i].Active && _pendingImpacts[i].Target.DistanceSquaredTo(position) <= rSq)
            {
                _pendingImpacts[i].Active = false;
            }
        }
    }

    private void SpawnSparks(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f)
    {
        float remainingLifetime = SparksLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_sparks, MaxSparks);
        ref TimedMesh tm = ref _sparks[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = SparksLifetime;
        tm.Velocity = new Vector3(0, 2.0f * scaleMultiplier, 0);
        tm.ScaleDown = true;
        tm.ScaleUp = false;
        tm.FadeAlpha = false;
        tm.InitialScale = scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        tm.Mesh.Position = position + tm.Velocity * elapsedOffset;
        tm.Mesh.Scale = Vector3.One * scaleMultiplier;
        tm.Mesh.Transparency = 0f;
        tm.Mesh.Visible = true;
    }

    private bool IsWaterImpact(Vector3 worldPos, out float waterY)
    {
        if (_geometry is not null &&
            _geometry.HasWaterSurface &&
            worldPos.Y <= _geometry.WaterSurfaceLevel + 1.1f &&
            _geometry.IsPointInWater(new System.Numerics.Vector2(worldPos.X, worldPos.Z), supportSurface: 0))
        {
            waterY = _geometry.WaterSurfaceLevel;
            return true;
        }
        waterY = worldPos.Y;
        return false;
    }

    private void SpawnConcreteDust(Vector3 position, float scale, float ageSeconds)
    {
        if (ageSeconds >= 5.5f)
            return;

        int idx = _nextConcreteDust;
        _nextConcreteDust = (_nextConcreteDust + 1) % MaxConcreteDust;
        float clampedScale = Math.Clamp(scale, 0.4f, 2.2f);

        GpuParticles3D dust = _concreteDust[idx];
        dust.Position = position + new Vector3(0f, 0.55f, 0f);
        dust.Scale = Vector3.One * clampedScale;
        dust.AmountRatio = Math.Clamp(0.55f + clampedScale * 0.30f, 0.45f, 1.0f);
        dust.Preprocess = ageSeconds;
        dust.Restart();
    }

    internal void SpawnBridgeCollapseWaterPlumes(Vector3 posA, Vector3 posB, Vector3 midPos, Vector3 axisX, int waveStage)
    {
        float waterY = _geometry is not null && _geometry.HasWaterSurface ? _geometry.WaterSurfaceLevel : posA.Y;
        Vector3 dir = axisX.LengthSquared() > 0.001f ? axisX.Normalized() : Vector3.Right;

        if (waveStage == 0)
        {
            // Wave 1: plunging deck slabs & crown slam into the river -> dense splash curtain + pale concrete dust + heavy water splash sound
            SpawnWaterImpact(posA, waterY, scale: 1.95f, ageSeconds: 0f);
            SpawnWaterImpact(posA + dir * 7.5f, waterY, scale: 1.70f, ageSeconds: 0f);
            SpawnWaterImpact(midPos, waterY, scale: 2.00f, ageSeconds: 0f);
            SpawnWaterImpact(posB, waterY, scale: 1.85f, ageSeconds: 0f);
            SpawnWaterImpact(posB - dir * 7.5f, waterY, scale: 1.65f, ageSeconds: 0f);

            // Pale concrete dust rolling off both snapped piers as the deck tears away
            SpawnConcreteDust(posA - dir * 10.0f + new Vector3(0f, 1.8f, 0f), scale: 1.35f, ageSeconds: 0f);
            SpawnConcreteDust(posB + dir * 10.0f + new Vector3(0f, 1.8f, 0f), scale: 1.35f, ageSeconds: 0f);
            OnBlastImpulse?.Invoke(midPos, 0.35f);
            PlaySound(_waterSplashAudio, midPos, SoundPriority.Explosion, maxDistance: 1200f, unitSize: 75f);
        }
        else if (waveStage == 1)
        {
            // Wave 2: West steel arch haunch settles sideways downstream (South) into the river -> water splash only (zero bomb sound/ring!)
            SpawnWaterImpact(posA - dir * 7.5f, waterY, scale: 1.65f, ageSeconds: 0f);
            SpawnWaterImpact(posA + dir * 5.0f, waterY, scale: 1.85f, ageSeconds: 0f);
            OnBlastImpulse?.Invoke(posA, 0.24f);
            PlaySound(_waterSplashAudio, posA, SoundPriority.Explosion, maxDistance: 1100f, unitSize: 68f);
        }
        else
        {
            // Wave 3: East steel arch haunch settles sideways upstream (North) into the river -> water splash only
            SpawnWaterImpact(posB + dir * 7.5f, waterY, scale: 1.60f, ageSeconds: 0f);
            SpawnWaterImpact(posB - dir * 5.0f, waterY, scale: 1.80f, ageSeconds: 0f);
            OnBlastImpulse?.Invoke(posB, 0.22f);
            PlaySound(_waterSplashAudio, posB, SoundPriority.Explosion, maxDistance: 1100f, unitSize: 68f);
        }
    }

    internal void PlayPontoonHydraulicLaunch(Vector3 worldPos)
    {
        PlaySound(_pontoonHydraulicAudio, worldPos, SoundPriority.MachineGunBurst, maxDistance: 520f, unitSize: 36f);
    }

    internal void SpawnPontoonWaterSplash(Vector3 worldPos, float scale = 0.85f, bool playAudio = true)
    {
        float waterY = _geometry is { HasWaterSurface: true } ? _geometry.WaterSurfaceLevel : worldPos.Y;
        SpawnWaterImpact(worldPos, waterY, scale, ageSeconds: 0f);
        if (playAudio)
        {
            PlaySound(_pontoonBaySplashLatchAudio ?? _waterSplashAudio, new Vector3(worldPos.X, waterY, worldPos.Z), SoundPriority.MachineGunBurst, maxDistance: 680f, unitSize: 44f);
        }
    }

    internal void SpawnPontoonDestructionBurst(Vector3 start, Vector3 end, float waterY)
    {
        Vector3 span = end - start;
        float len = span.Length();
        if (len < 1f) return;
        Vector3 dir = span / len;
        Vector3 mid = (start + end) * 0.5f;

        SpawnArtilleryFireball(mid + new Vector3(0f, 0.4f, 0f), 0f, scaleMultiplier: 1.45f);
        SpawnBridgeDemolitionBurst(mid + new Vector3(0f, 0.3f, 0f), 0f, scale: 1.30f);
        SpawnShockwave(mid + new Vector3(0f, 0.25f, 0f), 0f, scaleMultiplier: 1.50f);
        SpawnFlashLight(mid + new Vector3(0f, 2.8f, 0f), energy: 22.0f, range: 48f, lifetime: 0.38f, castShadow: true);

        int splashSamples = Math.Clamp((int)MathF.Round(len / 18f), 3, 6);
        for (int i = 0; i < splashSamples; i++)
        {
            float t = (i + 0.5f) / splashSamples;
            Vector3 p = start.Lerp(end, t);
            SpawnWaterImpact(p, waterY, scale: i == splashSamples / 2 ? 1.85f : 1.35f, ageSeconds: 0f);
            if (i % 2 == 1)
            {
                SpawnArtilleryFireball(p + dir * 1.5f + new Vector3(0f, 0.35f, 0f), 0f, scaleMultiplier: 0.95f);
            }
        }

        PlaySound(_pontoonBreakupAudio ?? _waterSplashAudio, mid, SoundPriority.Explosion, maxDistance: 1200f, unitSize: 75f);
        OnBlastImpulse?.Invoke(mid, 0.85f);
    }

    private void SpawnWaterImpact(Vector3 position, float waterY, float scale, float ageSeconds)
    {
        int idx = _nextWaterSplash;
        _nextWaterSplash = (_nextWaterSplash + 1) % MaxWaterSplashes;

        Vector3 surfacePos = new(position.X, waterY + 0.08f, position.Z);
        float clampedScale = Math.Clamp(scale, 0.25f, 2.2f);
        Vector3 s = Vector3.One * clampedScale;

        GpuParticles3D plume = _waterSplashPlumes[idx];
        plume.Position = surfacePos;
        plume.Scale = s;
        plume.AmountRatio = Math.Clamp(0.45f + clampedScale * 0.45f, 0.35f, 1.0f);
        plume.Preprocess = ageSeconds;
        plume.Restart();

        GpuParticles3D spray = _waterSplashSprays[idx];
        spray.Position = surfacePos;
        spray.Scale = s;
        spray.AmountRatio = Math.Clamp(0.45f + clampedScale * 0.45f, 0.35f, 1.0f);
        spray.Preprocess = ageSeconds;
        spray.Restart();
    }

    private void SpawnImpact(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f)
    {
        if (IsWaterImpact(position, out float waterY))
        {
            if (elapsedOffset < 1.6f)
            {
                SpawnWaterImpact(position, waterY, scale: Math.Clamp(scaleMultiplier * 0.72f, 0.28f, 1.35f), elapsedOffset);
            }
            return;
        }

        float remainingLifetime = ImpactLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_impacts, MaxImpacts);
        ref TimedMesh tm = ref _impacts[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = ImpactLifetime;
        tm.Velocity = Vector3.Zero;
        tm.ScaleDown = true;
        tm.ScaleUp = false;
        tm.FadeAlpha = false;
        tm.InitialScale = scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        tm.Mesh.Position = position;
        tm.Mesh.Scale = Vector3.One * scaleMultiplier;
        tm.Mesh.Transparency = 0f;
        tm.Mesh.Visible = true;
    }

    private void SpawnExplosion(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f, float lifetimeMultiplier = 1.0f)
    {
        if (IsWaterImpact(position, out float waterY))
        {
            if (elapsedOffset < 1.8f)
            {
                SpawnWaterImpact(position, waterY, scale: Math.Clamp(scaleMultiplier * 0.95f, 0.35f, 1.8f), elapsedOffset);
            }
            return;
        }

        float maxLife = ExplosionLifetime * lifetimeMultiplier;
        float remainingLifetime = maxLife - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_explosions, MaxExplosions);
        ref TimedMesh tm = ref _explosions[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = maxLife;
        tm.Velocity = new Vector3(0, 0.9f * scaleMultiplier, 0);
        tm.ScaleDown = false;
        tm.ScaleUp = true;
        tm.FadeAlpha = true;
        tm.InitialScale = 0.55f * scaleMultiplier;
        tm.TargetScale = 2.15f * scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        tm.Mesh.Position = position + tm.Velocity * elapsedOffset;
        float t = elapsedOffset / maxLife;
        float factor = Mathf.Lerp(tm.InitialScale, tm.TargetScale, t);
        tm.Mesh.Scale = Vector3.One * factor;
        tm.Mesh.Transparency = t;
        tm.Mesh.Visible = true;
    }

    private void SpawnResidue(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f)
    {
        float remainingLifetime = ResidueLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_residues, MaxResidues);
        ref TimedMesh tm = ref _residues[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = ResidueLifetime;
        tm.Velocity = Vector3.Zero;
        tm.ScaleDown = false;
        tm.ScaleUp = false;
        tm.FadeAlpha = false;
        tm.InitialScaleVector = Vector3.Zero;

        float groundY = position.Y + 0.03f;
        tm.Mesh.Position = new Vector3(position.X, groundY, position.Z);
        tm.Mesh.Rotation = new Vector3(-Mathf.Pi * 0.5f, (float)(_presentationRng.NextDouble() * Mathf.Tau), 0f);
        tm.Mesh.Scale = new Vector3(scaleMultiplier, scaleMultiplier, 1f);
        if (remainingLifetime < ResidueFadeStart)
        {
            float fadeRatio = remainingLifetime / ResidueFadeStart;
            tm.Mesh.Transparency = 1f - fadeRatio;
        }
        else
        {
            tm.Mesh.Transparency = 0f;
        }
        tm.Mesh.Visible = true;
    }

    private void SpawnArtilleryCrater(Vector3 position, float elapsedOffset = 0f, float baseDiameter = 8.8f)
    {
        float remainingLifetime = ArtilleryCraterLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireArtilleryCraterSlot();
        ref TimedDecal crater = ref _artilleryCraters[idx];
        crater.Active = true;
        crater.Lifetime = remainingLifetime;

        float groundY = _map.GetHeight(position.X, position.Z);
        float jitter = 0.86f + (float)_presentationRng.NextDouble() * 0.30f;
        float diameter = baseDiameter * jitter;

        crater.Node.Position = new Vector3(position.X, groundY, position.Z);
        crater.Node.Rotation = new Vector3(0f, (float)(_presentationRng.NextDouble() * Mathf.Tau), 0f);
        crater.Node.Size = new Vector3(diameter, 2.4f, diameter);
        if (remainingLifetime < ArtilleryCraterFadeStart)
        {
            float alpha = Math.Clamp(remainingLifetime / ArtilleryCraterFadeStart, 0f, 1f);
            crater.Node.Modulate = new Color(1f, 1f, 1f, alpha);
        }
        else
        {
            crater.Node.Modulate = Colors.White;
        }
        crater.Node.Visible = true;
    }

    private int AcquireArtilleryCraterSlot()
    {
        for (int i = 0; i < MaxArtilleryCraters; i++)
        {
            if (!_artilleryCraters[i].Active) return i;
        }

        int oldestIdx = 0;
        float minLifetime = float.MaxValue;
        for (int i = 0; i < MaxArtilleryCraters; i++)
        {
            if (_artilleryCraters[i].Lifetime < minLifetime)
            {
                minLifetime = _artilleryCraters[i].Lifetime;
                oldestIdx = i;
            }
        }
        return oldestIdx;
    }

    private void SpawnRocketTrailSmoke(
        Vector3 position,
        float initialScale = 0.55f,
        float targetScale = 2.6f,
        float lifetime = RocketTrailSmokeLifetime,
        float elapsedOffset = 0f)
    {
        float remainingLifetime = lifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_smokePuffs, MaxSmokePuffs);
        ref TimedMesh tm = ref _smokePuffs[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = lifetime;
        tm.Velocity = new Vector3(0f, 0.85f, 0f);
        tm.ScaleDown = false;
        tm.ScaleUp = true;
        tm.FadeAlpha = true;
        tm.InitialScale = initialScale;
        tm.TargetScale = targetScale;
        tm.InitialScaleVector = Vector3.Zero;
        float t = elapsedOffset / lifetime;
        tm.Mesh.Position = position + tm.Velocity * elapsedOffset;
        tm.Mesh.Scale = Vector3.One * Mathf.Lerp(initialScale, targetScale, t);
        tm.Mesh.Transparency = Mathf.Clamp(t, 0f, 1f);
        tm.Mesh.Visible = true;
    }

    private void SpawnArtilleryFireball(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f)
    {
        float maxLife = ArtilleryFireballLifetime * (scaleMultiplier > 1.1f ? 1.35f : 1.0f);
        float remainingLifetime = maxLife - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_explosions, MaxExplosions);
        ref TimedMesh tm = ref _explosions[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = maxLife;
        tm.Velocity = new Vector3(0f, 1.3f * scaleMultiplier, 0f);
        tm.ScaleDown = false;
        tm.ScaleUp = true;
        tm.FadeAlpha = true;
        tm.InitialScale = 0.36f * scaleMultiplier;
        tm.TargetScale = 1.65f * scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        float t = elapsedOffset / maxLife;
        tm.Mesh.Position = position + new Vector3(0f, 0.55f * scaleMultiplier, 0f) + tm.Velocity * elapsedOffset;
        tm.Mesh.Scale = Vector3.One * Mathf.Lerp(tm.InitialScale, tm.TargetScale, t);
        tm.Mesh.Transparency = Mathf.Clamp(t, 0f, 1f);
        tm.Mesh.Visible = true;
    }

    private void SpawnShockwave(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f)
    {
        float maxLife = ShockwaveLifetime * (scaleMultiplier > 1.1f ? 1.25f : 1.0f);
        float remainingLifetime = maxLife - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_shockwaves, MaxShockwaves);
        ref TimedMesh tm = ref _shockwaves[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = maxLife;
        tm.Velocity = Vector3.Zero;
        tm.ScaleDown = false;
        tm.ScaleUp = true;
        tm.FadeAlpha = true;
        tm.InitialScale = 1.8f * scaleMultiplier;
        tm.TargetScale = 24.0f * scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        float t = elapsedOffset / maxLife;
        float radius = Mathf.Lerp(tm.InitialScale, tm.TargetScale, t);
        tm.Mesh.Position = new Vector3(position.X, position.Y + 0.35f, position.Z);
        tm.Mesh.Scale = new Vector3(radius, radius, 1f);
        tm.Mesh.Transparency = Mathf.Clamp(t, 0f, 1f);
        tm.Mesh.Visible = true;
    }

    private void SpawnRocketBackblastParticles(Vector3 backblastPos, Basis tubeBasis, float ageSeconds)
    {
        int idx = _nextRocketBackblast;
        _nextRocketBackblast = (_nextRocketBackblast + 1) % MaxRocketBackblasts;

        // Fire rear exhaust along the true 3D elevated tube axis (+Z angles backward and DOWN into the dirt)
        GpuParticles3D blast = _rocketBackblasts[idx];
        blast.Transform = new Transform3D(tubeBasis, backblastPos);
        blast.Preprocess = ageSeconds;
        blast.Restart();

        // Project the downward exhaust jet onto the terrain behind the truck and bloom a lingering ground dust/smoke bank
        Vector3 rearDir = tubeBasis.Z.Normalized();
        float groundAtBreech = _map.GetHeight(backblastPos.X, backblastPos.Z);
        float dropDist = rearDir.Y < -0.15f
            ? Math.Clamp((backblastPos.Y - groundAtBreech) / (-rearDir.Y), 2.0f, 11.0f)
            : 5.0f;
        Vector3 hitEst = backblastPos + rearDir * dropDist;
        float groundY = _map.GetHeight(hitEst.X, hitEst.Z);
        Vector3 groundHit = new(hitEst.X, groundY + 0.35f, hitEst.Z);

        GpuParticles3D bank = _rocketLaunchGroundBanks[idx];
        bank.Position = groundHit;
        bank.Preprocess = ageSeconds;
        bank.Restart();
    }

    // Structural demolition burst: flash, steel sparks, and flying debris chunks WITHOUT muddy brown earth plumes.
    private void SpawnBridgeDemolitionBurst(Vector3 position, float ageSeconds, float scale)
    {
        int idx = _nextArtilleryBurst;
        _nextArtilleryBurst = (_nextArtilleryBurst + 1) % MaxArtilleryBursts;

        Vector3 burstPos = position + new Vector3(0f, 0.45f, 0f);
        Vector3 s = Vector3.One * scale;

        GpuParticles3D fireball = _artilleryFireballs[idx];
        fireball.Position = burstPos;
        fireball.Scale = s;
        fireball.Preprocess = ageSeconds;
        fireball.Restart();

        GpuParticles3D sparks = _artillerySparks[idx];
        sparks.Position = burstPos;
        sparks.Scale = s;
        sparks.Preprocess = ageSeconds;
        sparks.Restart();

        GpuParticles3D debris = _artilleryDebris[idx];
        debris.Position = burstPos;
        debris.Scale = s;
        debris.AmountRatio = 1.0f;
        debris.Preprocess = ageSeconds;
        debris.Restart();
    }

    private void SpawnArtilleryBurstParticles(Vector3 position, float ageSeconds, float scale)
    {
        int idx = _nextArtilleryBurst;
        _nextArtilleryBurst = (_nextArtilleryBurst + 1) % MaxArtilleryBursts;

        Vector3 burstPos = position + new Vector3(0f, 0.45f, 0f);
        Vector3 s = Vector3.One * scale;

        GpuParticles3D fireball = _artilleryFireballs[idx];
        fireball.Position = burstPos;
        fireball.Scale = s;
        fireball.Preprocess = ageSeconds;
        fireball.Restart();

        GpuParticles3D sparks = _artillerySparks[idx];
        sparks.Position = burstPos;
        sparks.Scale = s;
        sparks.Preprocess = ageSeconds;
        sparks.Restart();

        GpuParticles3D debris = _artilleryDebris[idx];
        debris.Position = burstPos;
        debris.Scale = s;
        debris.AmountRatio = 1.0f;
        debris.Preprocess = ageSeconds;
        debris.Restart();

        GpuParticles3D ejectaJets = _artilleryEjectaJets[idx];
        ejectaJets.Position = burstPos;
        ejectaJets.Scale = s;
        ejectaJets.Preprocess = ageSeconds;
        ejectaJets.Restart();

        GpuParticles3D groundRing = _artilleryGroundDustRings[idx];
        groundRing.Position = position + new Vector3(0f, 0.25f, 0f);
        groundRing.Scale = s;
        groundRing.Preprocess = ageSeconds;
        groundRing.Restart();

        GpuParticles3D dirt = _artilleryDirtPlumes[idx];
        dirt.Position = burstPos;
        dirt.Scale = s;
        dirt.Preprocess = ageSeconds;
        dirt.Restart();
    }

    private void SpawnRpgBackblastParticles(Vector3 backblastPos, Vector3 exhaustDir, float ageSeconds)
    {
        int idx = _nextRpgBackblast;
        _nextRpgBackblast = (_nextRpgBackblast + 1) % MaxRpgBackblasts;
        GpuParticles3D blast = _rpgBackblasts[idx];
        Basis orient = Basis.Identity;
        if (exhaustDir.LengthSquared() > 1e-4f)
        {
            Vector3 d = exhaustDir.Normalized();
            Vector3 up = MathF.Abs(d.Y) > 0.96f ? Vector3.Right : Vector3.Up;
            orient = Basis.LookingAt(d, up);
        }
        blast.Transform = new Transform3D(orient, backblastPos);
        blast.Preprocess = ageSeconds;
        blast.Restart();
    }

    private void SpawnImpactSparkBurst(
        Vector3 position,
        Vector3 normalDir,
        float ageSeconds,
        float scale = 1.0f,
        float amountRatio = 1.0f)
    {
        GpuParticles3D burst = _impactSparkBursts[_nextImpactSparkBurst];
        _nextImpactSparkBurst = (_nextImpactSparkBurst + 1) % MaxImpactSparkBursts;
        Basis orient = Basis.Identity;
        if (normalDir.LengthSquared() > 1e-4f)
        {
            Vector3 d = normalDir.Normalized();
            Vector3 up = MathF.Abs(d.Y) > 0.96f ? Vector3.Right : Vector3.Up;
            orient = Basis.LookingAt(d, up);
        }
        burst.Transform = new Transform3D(orient.Scaled(Vector3.One * scale), position);
        burst.AmountRatio = Math.Clamp(amountRatio, 0.1f, 1.0f);
        burst.Preprocess = ageSeconds;
        burst.Restart();
    }

    private void SpawnFlashLight(
        Vector3 position,
        float energy,
        float range,
        float lifetime,
        bool castShadow = false,
        bool flicker = false)
    {
        TimedLight[] pool = castShadow ? _shadowFlashLights : _flashLights;
        int selected = -1;
        float minRemaining = float.MaxValue;
        for (int i = 0; i < pool.Length; i++)
        {
            if (!pool[i].Active)
            {
                selected = i;
                break;
            }
            if (pool[i].Lifetime < minRemaining)
            {
                minRemaining = pool[i].Lifetime;
                selected = i;
            }
        }
        if (selected < 0) return;

        ref TimedLight tl = ref pool[selected];
        tl.Active = true;
        tl.Lifetime = lifetime;
        tl.MaxLifetime = lifetime;
        tl.InitialEnergy = energy;
        tl.Flicker = flicker;
        tl.Light.Position = position;
        tl.Light.OmniRange = range;
        tl.Light.LightEnergy = energy;
        tl.Light.Visible = true;
    }

    private void SpawnArtilleryPlume(Vector3 position, float elapsedOffset = 0f, float scaleMultiplier = 1.0f)
    {
        float remainingLifetime = ArtilleryPlumeLifetime - elapsedOffset;
        if (remainingLifetime <= 0f) return;

        int idx = AcquireMeshSlot(_artilleryPlumes, MaxArtilleryPlumes);
        ref TimedMesh tm = ref _artilleryPlumes[idx];
        tm.Active = true;
        tm.Lifetime = remainingLifetime;
        tm.MaxLifetime = ArtilleryPlumeLifetime;
        tm.Velocity = new Vector3(0f, 1.1f * scaleMultiplier, 0f);
        tm.ScaleDown = false;
        tm.ScaleUp = true;
        tm.FadeAlpha = true;
        tm.InitialScale = 0.85f * scaleMultiplier;
        tm.TargetScale = 2.6f * scaleMultiplier;
        tm.InitialScaleVector = Vector3.Zero;
        float t = elapsedOffset / ArtilleryPlumeLifetime;
        tm.Mesh.Position = position + new Vector3(0f, 0.8f * scaleMultiplier, 0f) + tm.Velocity * elapsedOffset;
        tm.Mesh.Scale = Vector3.One * Mathf.Lerp(tm.InitialScale, tm.TargetScale, t);
        tm.Mesh.Transparency = Mathf.Clamp(t, 0f, 1f);
        tm.Mesh.Visible = true;
    }

    private void SpawnRocket(
        System.Numerics.Vector3 origin,
        System.Numerics.Vector3 target,
        float apexHeight,
        float flightDuration,
        float elapsedOffset = 0f,
        bool isHowitzerShell = false)
    {
        if (elapsedOffset >= flightDuration) return;

        int idx = AcquireRocketSlot();
        ref TimedRocket rocket = ref _rockets[idx];
        rocket.Active = true;
        rocket.Origin = origin;
        rocket.Target = target;
        rocket.ApexHeight = apexHeight;
        rocket.TotalDuration = flightDuration;
        rocket.ElapsedTime = elapsedOffset;
        rocket.SmokeAccumulator = 0f;
        rocket.IsHowitzerShell = isHowitzerShell;
        rocket.IncomingSoundPlayed = (flightDuration - elapsedOffset) < 0.45f;
        rocket.Root.Scale = isHowitzerShell ? new Vector3(0.75f, 0.75f, 0.65f) : Vector3.One;

        PositionRocket(ref rocket);
        rocket.BodyMesh.Visible = true;
        rocket.Root.Visible = true;
        rocket.Contrail.AmountRatio = isHowitzerShell ? 0.24f : 1.0f;
        rocket.Contrail.Emitting = true;
    }

    private static void PositionRocket(ref TimedRocket rocket)
    {
        float t = Mathf.Clamp(rocket.ElapsedTime / rocket.TotalDuration, 0f, 1f);
        ArtilleryBallistics.SamplePositionAndTangent(
            rocket.Origin,
            rocket.Target,
            rocket.ApexHeight,
            t,
            out System.Numerics.Vector3 pos,
            out System.Numerics.Vector3 tangent);

        Vector3 gPos = new(pos.X, pos.Y, pos.Z);
        Vector3 gDir = new(tangent.X, tangent.Y, tangent.Z);
        rocket.Root.Position = gPos;
        if (gDir.LengthSquared() > 1e-6f)
        {
            Vector3 up = MathF.Abs(gDir.Y) > 0.96f ? Vector3.Right : Vector3.Up;
            rocket.Root.LookAt(gPos + gDir, up);
        }

        if (rocket.IsHowitzerShell)
        {
            // Spin-stabilized 155 mm ballistic artillery shell has no rocket sustainer motor flame.
            rocket.FlameMesh.Visible = false;
            rocket.GlowMesh.Visible = false;
            return;
        }

        // 9M22U boosts cleanly during the first ~26% of flight then coasts ballistically.
        const float burnEnd = 0.26f;
        const float taperEnd = 0.32f;
        bool motorBurning = t < taperEnd;
        rocket.FlameMesh.Visible = motorBurning;
        rocket.GlowMesh.Visible = motorBurning;
        if (motorBurning)
        {
            float burnFade = t <= burnEnd
                ? 1.0f
                : Math.Clamp(1.0f - (t - burnEnd) / (taperEnd - burnEnd), 0f, 1f);
            float flicker = (0.86f + 0.28f * MathF.Sin(rocket.ElapsedTime * 68f)) * burnFade;
            rocket.FlameMesh.Scale = new Vector3(0.70f + 0.30f * burnFade, MathF.Max(0.05f, flicker), 0.70f + 0.30f * burnFade);
            rocket.GlowMesh.Scale = Vector3.One * MathF.Max(0.05f, (0.90f + 0.22f * flicker) * burnFade);
        }
    }

    // Authentic PG-7V 3-phase flight profile (Soviet RPG-7V firing tables):
    // 1. Booster kick (0..11.5 m, 0..0.10 s): constant 115 m/s with sustainer OFF to protect the gunner.
    // 2. Sustainer motor burn (0.10..0.65 s, ~11.5..124 m): sharp ignition pop, accelerates 115 -> 294 m/s.
    // 3. Ballistic coast (>0.65 s): motor out, base tracer stays lit, gentle drag deceleration to impact.
    internal const float RpgBoosterSpeed = 115f;
    internal const float RpgSafetyCoastDistance = 11.5f;
    internal const float RpgSustainerIgniteTime = RpgSafetyCoastDistance / RpgBoosterSpeed; // 0.10 s
    internal const float RpgSustainerBurnDuration = 0.55f;
    internal const float RpgSustainerEndTime = RpgSustainerIgniteTime + RpgSustainerBurnDuration; // 0.65 s
    internal const float RpgPeakSpeed = 294f;
    private const float RpgSustainerAccel = (RpgPeakSpeed - RpgBoosterSpeed) / RpgSustainerBurnDuration;
    private const float RpgBurnDistance = 0.5f * (RpgBoosterSpeed + RpgPeakSpeed) * RpgSustainerBurnDuration;
    private const float RpgBurnEndDistance = RpgSafetyCoastDistance + RpgBurnDistance; // ~123.975 m
    private const float RpgCoastDrag = 95f;
    private const float RpgCoastFloorSpeed = 180f;
    private const float RpgCoastDragDuration = (RpgPeakSpeed - RpgCoastFloorSpeed) / RpgCoastDrag;
    private const float RpgCoastDragDistance = 0.5f * (RpgPeakSpeed + RpgCoastFloorSpeed) * RpgCoastDragDuration;

    internal static float ComputeRpgFlightDuration(float distance)
    {
        if (distance <= 0.5f) return 0.04f;
        if (distance <= RpgSafetyCoastDistance)
        {
            return MathF.Max(0.04f, distance / RpgBoosterSpeed);
        }
        if (distance <= RpgBurnEndDistance)
        {
            float rem = distance - RpgSafetyCoastDistance;
            float u = (-RpgBoosterSpeed + MathF.Sqrt(RpgBoosterSpeed * RpgBoosterSpeed + 2f * RpgSustainerAccel * rem)) / RpgSustainerAccel;
            return RpgSustainerIgniteTime + u;
        }
        float coastRem = distance - RpgBurnEndDistance;
        if (coastRem <= RpgCoastDragDistance)
        {
            float disc = MathF.Max(0f, RpgPeakSpeed * RpgPeakSpeed - 2f * RpgCoastDrag * coastRem);
            float w = (RpgPeakSpeed - MathF.Sqrt(disc)) / RpgCoastDrag;
            return RpgSustainerEndTime + w;
        }
        return RpgSustainerEndTime + RpgCoastDragDuration + (coastRem - RpgCoastDragDistance) / RpgCoastFloorSpeed;
    }

    internal static float SampleRpgDistance(float elapsedSeconds)
    {
        if (elapsedSeconds <= 0f) return 0f;
        if (elapsedSeconds <= RpgSustainerIgniteTime)
        {
            return RpgBoosterSpeed * elapsedSeconds;
        }
        if (elapsedSeconds <= RpgSustainerEndTime)
        {
            float u = elapsedSeconds - RpgSustainerIgniteTime;
            return RpgSafetyCoastDistance + RpgBoosterSpeed * u + 0.5f * RpgSustainerAccel * u * u;
        }
        float w = elapsedSeconds - RpgSustainerEndTime;
        if (w <= RpgCoastDragDuration)
        {
            return RpgBurnEndDistance + RpgPeakSpeed * w - 0.5f * RpgCoastDrag * w * w;
        }
        return RpgBurnEndDistance + RpgCoastDragDistance + RpgCoastFloorSpeed * (w - RpgCoastDragDuration);
    }

    private void SpawnRpgProjectile(Vector3 origin, Vector3 target, float distance, float flightDuration, float elapsedOffset)
    {
        if (elapsedOffset >= flightDuration) return;

        int idx = AcquireRpgProjectileSlot();
        ref TimedRpgProjectile rpg = ref _rpgProjectiles[idx];
        rpg.Active = true;
        rpg.Origin = origin;
        rpg.Target = target;
        rpg.TotalDistance = MathF.Max(0.5f, distance);
        // Flat direct-fire PG-7V ordinate: ~0.09 m at 100 m, ~0.36 m at 200 m, ~0.80 m at 300 m
        float rangeNorm = Math.Clamp(distance / 300f, 0f, 1.15f);
        rpg.ApexHeight = MathF.Min(0.85f, rangeNorm * rangeNorm * 0.80f);
        rpg.TotalDuration = flightDuration;
        rpg.ElapsedTime = elapsedOffset;
        rpg.IgnitionFlashTriggered = elapsedOffset >= RpgSustainerIgniteTime;

        PositionRpgProjectile(ref rpg);
        rpg.WarheadMesh.Visible = true;
        rpg.MotorShaftMesh.Visible = true;
        rpg.TracerStreakMesh.Visible = true;
        rpg.TracerDotMesh.Visible = true;
        rpg.Root.Visible = true;
    }

    private void PositionRpgProjectile(ref TimedRpgProjectile rpg)
    {
        float distNow = SampleRpgDistance(rpg.ElapsedTime);
        float s = Math.Clamp(distNow / rpg.TotalDistance, 0f, 1f);
        float sNext = Math.Clamp(SampleRpgDistance(rpg.ElapsedTime + 0.015f) / rpg.TotalDistance, s + 0.001f, 1f);

        Vector3 pos = rpg.Origin.Lerp(rpg.Target, s);
        pos.Y += 4f * rpg.ApexHeight * s * (1f - s);

        Vector3 nextPos = rpg.Origin.Lerp(rpg.Target, sNext);
        nextPos.Y += 4f * rpg.ApexHeight * sNext * (1f - sNext);

        Vector3 dir = nextPos - pos;
        if (dir.LengthSquared() < 1e-6f)
        {
            dir = rpg.Target - rpg.Origin;
        }
        rpg.Root.Position = pos;
        if (dir.LengthSquared() > 1e-6f)
        {
            Vector3 gDir = dir.Normalized();
            Vector3 up = MathF.Abs(gDir.Y) > 0.96f ? Vector3.Right : Vector3.Up;
            rpg.Root.LookAt(pos + gDir, up);
        }

        float t = rpg.ElapsedTime;
        bool inSustainerBurn = t >= RpgSustainerIgniteTime && t < RpgSustainerEndTime;
        if (inSustainerBurn && !rpg.IgnitionFlashTriggered)
        {
            rpg.IgnitionFlashTriggered = true;
            Vector3 fwdDir = dir.LengthSquared() > 1e-6f ? dir.Normalized() : Vector3.Forward;
            // Mid-air sustainer motor ignition signature at ~11.5 m downrange
            SpawnMuzzleFlash(pos, -fwdDir, isMachineGun: true, isRifle: false);
            SpawnFlashLight(pos, energy: 4.4f, range: 15f, lifetime: 0.09f);
            SpawnRocketTrailSmoke(pos, initialScale: 0.45f, targetScale: 1.65f, lifetime: 1.8f);
        }

        if (inSustainerBurn)
        {
            float sinceIgnite = t - RpgSustainerIgniteTime;
            float ignitionPulse = sinceIgnite < 0.055f ? (1.55f - 0.55f * (sinceIgnite / 0.055f)) : 1.0f;
            float burnoutFade = t > RpgSustainerEndTime - 0.06f
                ? Math.Clamp((RpgSustainerEndTime - t) / 0.06f, 0f, 1f)
                : 1.0f;
            float flicker = (0.88f + 0.22f * MathF.Sin(t * 92f)) * ignitionPulse * burnoutFade;
            rpg.FlameMesh.Visible = true;
            rpg.FlameMesh.Scale = new Vector3(0.85f + 0.25f * ignitionPulse, MathF.Max(0.12f, flicker), 0.85f + 0.25f * ignitionPulse);
            rpg.TracerStreakMesh.Visible = true;
            rpg.TracerStreakMesh.Scale = new Vector3(1.15f, 1.08f * ignitionPulse, 1.15f);
            rpg.TracerDotMesh.Scale = Vector3.One * (1.25f * ignitionPulse);
            rpg.Contrail.AmountRatio = Math.Clamp(burnoutFade, 0.20f, 1.0f);
            rpg.Contrail.Emitting = true;
        }
        else
        {
            // Phase 1 (0..11.5 m booster coast) & Phase 3 (ballistic coast > 124 m):
            // Sustainer flame and contrail OFF, while the bright PG-7V base tracer streak stays clearly visible.
            rpg.FlameMesh.Visible = false;
            rpg.TracerStreakMesh.Visible = true;
            float streakLenScale = t < RpgSustainerIgniteTime ? 0.48f : 0.65f;
            rpg.TracerStreakMesh.Scale = new Vector3(0.75f, streakLenScale, 0.75f);
            rpg.TracerDotMesh.Scale = Vector3.One * (t < RpgSustainerIgniteTime ? 0.78f : 0.72f);
            rpg.Contrail.Emitting = false;
        }
    }

    private int AcquireRpgProjectileSlot()
    {
        for (int i = 0; i < MaxRpgProjectiles; i++)
        {
            if (!_rpgProjectiles[i].Active) return i;
        }

        _droppedMeshEffectsCount++;
        int oldestIdx = 0;
        float maxElapsed = -1f;
        for (int i = 0; i < MaxRpgProjectiles; i++)
        {
            if (_rpgProjectiles[i].ElapsedTime > maxElapsed)
            {
                maxElapsed = _rpgProjectiles[i].ElapsedTime;
                oldestIdx = i;
            }
        }
        return oldestIdx;
    }

    private int AcquireRocketSlot()
    {
        for (int i = 0; i < MaxRockets; i++)
        {
            if (!_rockets[i].Active) return i;
        }

        _droppedMeshEffectsCount++;
        int oldestIdx = 0;
        float maxElapsed = -1f;
        for (int i = 0; i < MaxRockets; i++)
        {
            if (_rockets[i].ElapsedTime > maxElapsed)
            {
                maxElapsed = _rockets[i].ElapsedTime;
                oldestIdx = i;
            }
        }
        return oldestIdx;
    }

    private int AcquireMeshSlot(TimedMesh[] pool, int max)
    {
        for (int i = 0; i < max; i++)
        {
            if (!pool[i].Active) return i;
        }

        _droppedMeshEffectsCount++;
        int oldestIdx = 0;
        float minLifetime = float.MaxValue;
        for (int i = 0; i < max; i++)
        {
            if (pool[i].Lifetime < minLifetime)
            {
                minLifetime = pool[i].Lifetime;
                oldestIdx = i;
            }
        }
        return oldestIdx;
    }

    private int AcquireTracerSlot()
    {
        for (int i = 0; i < MaxTracers; i++)
        {
            if (!_tracers[i].Active) return i;
        }

        _droppedMeshEffectsCount++;
        int oldestIdx = 0;
        float maxElapsed = -1f;
        for (int i = 0; i < MaxTracers; i++)
        {
            if (_tracers[i].ElapsedTime > maxElapsed)
            {
                maxElapsed = _tracers[i].ElapsedTime;
                oldestIdx = i;
            }
        }
        return oldestIdx;
    }

    private int AcquirePendingImpactSlot()
    {
        for (int i = 0; i < MaxPendingImpacts; i++)
        {
            if (!_pendingImpacts[i].Active) return i;
        }

        _droppedMeshEffectsCount++;
        int oldestIdx = 0;
        float minDelay = float.MaxValue;
        for (int i = 0; i < MaxPendingImpacts; i++)
        {
            if (_pendingImpacts[i].DelayRemaining < minDelay)
            {
                minDelay = _pendingImpacts[i].DelayRemaining;
                oldestIdx = i;
            }
        }
        return oldestIdx;
    }

    public void Clear()
    {
        System.Array.Clear(_recentEventIds, 0, _recentEventIds.Length);
        _recentEventIndex = 0;

        for (int i = 0; i < MaxTracers; i++)
        {
            _tracers[i].Active = false;
            _tracers[i].DelayRemaining = 0f;
            _tracers[i].Mesh.Visible = false;
        }
        for (int i = 0; i < MaxRockets; i++)
        {
            _rockets[i].Active = false;
            _rockets[i].Contrail.Emitting = false;
            _rockets[i].Root.Visible = false;
        }
        for (int i = 0; i < MaxRpgProjectiles; i++)
        {
            _rpgProjectiles[i].Active = false;
            _rpgProjectiles[i].Contrail.Emitting = false;
            _rpgProjectiles[i].Root.Visible = false;
        }
        for (int i = 0; i < MaxFlashLights; i++)
        {
            _flashLights[i].Active = false;
            _flashLights[i].Flicker = false;
            _flashLights[i].Light.Visible = false;
            _flashLights[i].Light.LightEnergy = 0f;
        }
        for (int i = 0; i < MaxShadowFlashLights; i++)
        {
            _shadowFlashLights[i].Active = false;
            _shadowFlashLights[i].Flicker = false;
            _shadowFlashLights[i].Light.Visible = false;
            _shadowFlashLights[i].Light.LightEnergy = 0f;
        }
        for (int i = 0; i < MaxPendingImpacts; i++)
        {
            _pendingImpacts[i].Active = false;
        }

        ResetPool(_muzzleFlashes);
        ResetPool(_howitzerBrakeJets);
        ResetPool(_smokePuffs);
        ResetPool(_sparks);
        ResetPool(_impacts);
        ResetPool(_explosions);
        ResetPool(_shockwaves);
        ResetPool(_artilleryPlumes);
        ResetPool(_residues);
        for (int i = 0; i < MaxArtilleryCraters; i++)
        {
            _artilleryCraters[i].Active = false;
            _artilleryCraters[i].Node.Visible = false;
            _artilleryCraters[i].Node.Modulate = Colors.White;
        }
        StopAndResetParticles(_blastDust);
        StopAndResetParticles(_barrelSmoke);
        StopAndResetParticles(_rocketBackblasts);
        StopAndResetParticles(_rpgBackblasts);
        StopAndResetParticles(_rocketLaunchGroundBanks);
        StopAndResetParticles(_artilleryFireballs);
        StopAndResetParticles(_artillerySparks);
        StopAndResetParticles(_artilleryDebris);
        StopAndResetParticles(_artilleryEjectaJets);
        StopAndResetParticles(_artilleryGroundDustRings);
        StopAndResetParticles(_artilleryDirtPlumes);
        StopAndResetParticles(_impactSparkBursts);
        StopAndResetParticles(_heatImpactSmokes);
        StopAndResetParticles(_heatImpactSparks);
        StopAndResetParticles(_airburstSmokePuffs);
        StopAndResetParticles(_airburstShrapnelSparks);
        StopAndResetParticles(_waterSplashPlumes);
        StopAndResetParticles(_waterSplashSprays);
        StopAndResetParticles(_concreteDust);

        for (int i = 0; i < MaxGuidedMissiles; i++)
        {
            _guidedMissiles[i].Active = false;
            _guidedMissiles[i].MissileId = 0;
            _guidedMissiles[i].TrailLingerRemaining = 0f;
            _guidedMissiles[i].SeenThisFrame = false;
            _guidedMissiles[i].Root.Visible = false;
            _guidedMissiles[i].BodyMesh.Visible = false;
            _guidedMissiles[i].FlameMesh.Visible = false;
            _guidedMissiles[i].GlowMesh.Visible = false;
            _guidedMissiles[i].Contrail.Emitting = false;
        }
        for (int i = 0; i < MaxFlares; i++)
        {
            _flares[i].Active = false;
            _flares[i].Launched = false;
            _flares[i].DelayRemaining = 0f;
            _flares[i].BurnLifetime = 0f;
            _flares[i].LingerRemaining = 0f;
            _flares[i].Root.Visible = false;
            _flares[i].CoreMesh.Visible = false;
            _flares[i].SmokeTrail.Emitting = false;
        }
        if (_warningAudioPlayer.Playing)
            _warningAudioPlayer.Stop();
        _warningCooldownRemaining = 0f;

        for (int i = 0; i < MaxAudioPlayers; i++)
        {
            if (_audioPlayers[i].Playing)
            {
                _audioPlayers[i].Stop();
            }
            _audioPlayers[i].Stream = null;
            _activeVoices[i] = default;
        }
    }

    public void ResetCounters()
    {
        _droppedMeshEffectsCount = 0;
        _droppedAudioVoicesCount = 0;
        _peakEffectsCount = CalculateActiveEffectsCount();
        _totalAudioRequests = 0;
    }

    private static void StopAndResetParticles(GpuParticles3D[] pool)
    {
        for (int i = 0; i < pool.Length; i++)
        {
            GpuParticles3D p = pool[i];
            p.Preprocess = 0f;
            p.Restart();
            p.Emitting = false;
        }
    }

    private static void ResetPool(TimedMesh[] pool)
    {
        for (int i = 0; i < pool.Length; i++)
        {
            pool[i].Active = false;
            pool[i].DelayRemaining = 0f;
            pool[i].Mesh.Visible = false;
            pool[i].InitialScaleVector = Vector3.Zero;
            pool[i].Velocity = Vector3.Zero;
            pool[i].Mesh.Transparency = 0f;
        }
    }

    public void Update(double delta)
    {
        float dt = (float)delta;

        UpdateTracers(dt);
        UpdateRockets(dt);
        UpdateRpgProjectiles(dt);
        UpdateFlares(dt);
        UpdateMeshPool(_muzzleFlashes, dt);
        UpdateMeshPool(_howitzerBrakeJets, dt);
        UpdateMeshPool(_smokePuffs, dt);
        UpdateMeshPool(_sparks, dt);
        UpdateMeshPool(_impacts, dt);
        UpdateMeshPool(_explosions, dt);
        UpdateShockwavePool(dt);
        UpdateMeshPool(_artilleryPlumes, dt);
        UpdateResiduePool(dt);
        UpdateArtilleryCraterPool(dt);
        UpdateFlashLights(dt);

        // Update pending impacts after existing mesh pools so newly spawned effects are not aged in the same frame
        UpdatePendingImpacts(dt);

        int currentActive = CalculateActiveEffectsCount();
        if (currentActive > _peakEffectsCount)
        {
            _peakEffectsCount = currentActive;
        }
    }

    private void UpdateTracers(float dt)
    {
        for (int i = 0; i < MaxTracers; i++)
        {
            ref TimedTracer tracer = ref _tracers[i];
            if (!tracer.Active) continue;

            if (tracer.DelayRemaining > 0f)
            {
                tracer.DelayRemaining -= dt;
                if (tracer.DelayRemaining > 0f)
                {
                    tracer.Mesh.Visible = false;
                    continue;
                }
                tracer.ElapsedTime += -tracer.DelayRemaining;
                tracer.DelayRemaining = 0f;
            }
            else
            {
                tracer.ElapsedTime += dt;
            }

            if (tracer.ElapsedTime >= tracer.TotalDuration)
            {
                tracer.Active = false;
                tracer.Mesh.Visible = false;
                continue;
            }

            float alpha = tracer.ElapsedTime / tracer.TotalDuration;
            CalculateTracerSegment(
                tracer.Origin, tracer.Target, tracer.Direction, tracer.TotalDistance,
                tracer.StreakLength, alpha,
                out Vector3 mid, out float segLen, out Vector3 front);

            tracer.Mesh.Position = mid;
            if (segLen > 0.001f)
            {
                tracer.Mesh.LookAt(front + tracer.Direction * 5f, Vector3.Up);
            }
            tracer.Mesh.Scale = new Vector3(tracer.Thickness, tracer.Thickness, Mathf.Max(0.1f, segLen));
            tracer.Mesh.Visible = true;
        }
    }

    private void UpdatePendingImpacts(float dt)
    {
        for (int i = 0; i < MaxPendingImpacts; i++)
        {
            ref PendingImpact pi = ref _pendingImpacts[i];
            if (!pi.Active) continue;

            pi.DelayRemaining -= dt;
            if (pi.DelayRemaining <= 0f)
            {
                float overshoot = -pi.DelayRemaining;
                pi.Active = false;
                if (pi.IsAntiTankRocket)
                {
                    TriggerRpgImpactFeedback(pi.Target, pi.IncomingDirection, pi.Result, overshoot);
                }
                else if (pi.Result == HitResult.Deflected)
                {
                    TriggerRicochetFeedback(pi.Target, pi.IncomingDirection, overshoot, isMachineGun: pi.IsMachineGun || pi.IsRifle);
                }
                else if (pi.Result == HitResult.Miss)
                {
                    TriggerGroundImpactFeedback(pi.Target, overshoot, isMachineGun: pi.IsMachineGun, isRifle: pi.IsRifle);
                }
                else
                {
                    TriggerImpactFeedback(pi.Target, pi.IncomingDirection, overshoot, isMachineGun: pi.IsMachineGun, isRifle: pi.IsRifle);
                }
            }
        }
    }

    private static void UpdateMeshPool(TimedMesh[] pool, float dt)
    {
        for (int i = 0; i < pool.Length; i++)
        {
            ref TimedMesh tm = ref pool[i];
            if (!tm.Active) continue;

            if (tm.DelayRemaining > 0f)
            {
                tm.DelayRemaining -= dt;
                if (tm.DelayRemaining > 0f) continue;
                tm.Lifetime += tm.DelayRemaining;
                tm.DelayRemaining = 0f;
                if (tm.Lifetime <= 0f)
                {
                    tm.Active = false;
                    tm.Mesh.Visible = false;
                    tm.InitialScaleVector = Vector3.Zero;
                    continue;
                }
                tm.Mesh.Visible = true;
            }
            else
            {
                tm.Lifetime -= dt;
                if (tm.Lifetime <= 0f)
                {
                    tm.Active = false;
                    tm.Mesh.Visible = false;
                    tm.InitialScaleVector = Vector3.Zero;
                    continue;
                }
            }

            if (tm.Velocity != Vector3.Zero)
            {
                tm.Mesh.Position += tm.Velocity * dt;
            }

            float t = 1f - (tm.Lifetime / tm.MaxLifetime);

            if (tm.ScaleDown)
            {
                float factor = MathF.Max(0.01f, 1f - t);
                if (tm.InitialScaleVector != Vector3.Zero)
                {
                    tm.Mesh.Scale = tm.InitialScaleVector * factor;
                }
                else
                {
                    tm.Mesh.Scale = Vector3.One * (tm.InitialScale * factor);
                }
            }
            else if (tm.ScaleUp)
            {
                float factor = Mathf.Lerp(tm.InitialScale, tm.TargetScale, t);
                tm.Mesh.Scale = Vector3.One * factor;
            }

            if (tm.FadeAlpha)
            {
                tm.Mesh.Transparency = t;
            }
        }
    }

    private void UpdateResiduePool(float dt)
    {
        for (int i = 0; i < MaxResidues; i++)
        {
            ref TimedMesh residue = ref _residues[i];
            if (!residue.Active) continue;

            residue.Lifetime -= dt;
            if (residue.Lifetime <= 0f)
            {
                residue.Active = false;
                residue.Mesh.Visible = false;
                continue;
            }

            if (residue.Lifetime < ResidueFadeStart)
            {
                float fadeRatio = residue.Lifetime / ResidueFadeStart;
                residue.Mesh.Transparency = 1f - fadeRatio;
            }
            else
            {
                residue.Mesh.Transparency = 0f;
            }
        }
    }

    private void UpdateArtilleryCraterPool(float dt)
    {
        for (int i = 0; i < MaxArtilleryCraters; i++)
        {
            ref TimedDecal crater = ref _artilleryCraters[i];
            if (!crater.Active) continue;

            crater.Lifetime -= dt;
            if (crater.Lifetime <= 0f)
            {
                crater.Active = false;
                crater.Node.Visible = false;
                crater.Node.Modulate = Colors.White;
                continue;
            }

            if (crater.Lifetime < ArtilleryCraterFadeStart)
            {
                float alpha = Math.Clamp(crater.Lifetime / ArtilleryCraterFadeStart, 0f, 1f);
                crater.Node.Modulate = new Color(1f, 1f, 1f, alpha);
            }
        }
    }

    private static int CountActiveDecalPool(TimedDecal[] pool)
    {
        int count = 0;
        for (int i = 0; i < pool.Length; i++)
        {
            if (pool[i].Active) count++;
        }
        return count;
    }

    private int CountActiveTracers()
    {
        int count = 0;
        for (int i = 0; i < MaxTracers; i++)
        {
            if (_tracers[i].Active) count++;
        }
        return count;
    }

    private static int CountActiveMeshPool(TimedMesh[] pool)
    {
        int count = 0;
        for (int i = 0; i < pool.Length; i++)
        {
            if (pool[i].Active) count++;
        }
        return count;
    }

    private int CountActivePendingImpacts()
    {
        int count = 0;
        for (int i = 0; i < MaxPendingImpacts; i++)
        {
            if (_pendingImpacts[i].Active) count++;
        }
        return count;
    }

    private int CalculateActiveEffectsCount()
    {
        return CountActiveTracers() +
               CountActiveRockets() +
               CountActiveRpgProjectiles() +
               CountActiveGuidedMissiles() +
               CountActiveFlares() +
               CountActiveMeshPool(_muzzleFlashes) +
               CountActiveMeshPool(_howitzerBrakeJets) +
               CountActiveMeshPool(_smokePuffs) +
               CountActiveMeshPool(_sparks) +
               CountActiveMeshPool(_impacts) +
               CountActiveMeshPool(_explosions) +
               CountActiveMeshPool(_shockwaves) +
               CountActiveMeshPool(_artilleryPlumes) +
               CountActiveMeshPool(_residues) +
               CountActiveDecalPool(_artilleryCraters) +
               CountActivePendingImpacts();
    }

    private void UpdateRockets(float dt)
    {
        for (int i = 0; i < MaxRockets; i++)
        {
            ref TimedRocket rocket = ref _rockets[i];
            if (!rocket.Active) continue;

            rocket.ElapsedTime += dt;
            if (rocket.ElapsedTime >= rocket.TotalDuration)
            {
                rocket.Active = false;
                rocket.Contrail.Emitting = false;
                rocket.BodyMesh.Visible = false;
                rocket.FlameMesh.Visible = false;
                rocket.GlowMesh.Visible = false;
                continue;
            }

            PositionRocket(ref rocket);

            float remaining = rocket.TotalDuration - rocket.ElapsedTime;
            float incomingDuration = rocket.IsHowitzerShell
                ? CannonSound.HowitzerIncomingDuration
                : CannonSound.RocketIncomingDuration;
            if (!rocket.IncomingSoundPlayed && remaining <= incomingDuration && remaining > 0.40f)
            {
                rocket.IncomingSoundPlayed = true;
                Vector3 targetPos = new(rocket.Target.X, rocket.Target.Y, rocket.Target.Z);
                if (_audioListener.Position.DistanceSquaredTo(targetPos) <= 680f * 680f)
                {
                    PlaySound(
                        rocket.IsHowitzerShell
                            ? _howitzerIncomingVariants[_presentationRng.Next(HowitzerIncomingVariantCount)]
                            : _rocketIncomingVariants[_presentationRng.Next(RocketIncomingVariantCount)],
                        targetPos,
                        SoundPriority.TookFire,
                        maxDistance: 780f,
                        unitSize: 48f);
                }
            }

            float t = rocket.ElapsedTime / rocket.TotalDuration;
            if (rocket.IsHowitzerShell)
            {
                // Brief subtle white ballistic shock-vapor trail immediately out of the muzzle
                if (t < 0.22f)
                {
                    rocket.Contrail.AmountRatio = Math.Clamp(0.26f * (1f - t / 0.22f) + 0.08f, 0.08f, 0.28f);
                    rocket.Contrail.Emitting = true;
                }
                else
                {
                    rocket.Contrail.Emitting = false;
                }
                continue;
            }
            const float contrailFullEnd = 0.28f;
            const float contrailFadeEnd = 0.34f;
            if (t < contrailFullEnd)
            {
                rocket.Contrail.AmountRatio = 1.0f;
                rocket.Contrail.Emitting = true;
            }
            else if (t < contrailFadeEnd)
            {
                // Brief thinning smolder tail immediately after propellant exhaustion
                float wisp = 1.0f - (t - contrailFullEnd) / (contrailFadeEnd - contrailFullEnd);
                rocket.Contrail.AmountRatio = Math.Clamp(0.18f + 0.82f * wisp, 0.12f, 1.0f);
                rocket.Contrail.Emitting = true;
            }
            else
            {
                rocket.Contrail.Emitting = false;
            }
        }
    }

    private void UpdateRpgProjectiles(float dt)
    {
        for (int i = 0; i < MaxRpgProjectiles; i++)
        {
            ref TimedRpgProjectile rpg = ref _rpgProjectiles[i];
            if (!rpg.Active) continue;

            rpg.ElapsedTime += dt;
            if (rpg.ElapsedTime >= rpg.TotalDuration)
            {
                rpg.Active = false;
                rpg.Contrail.Emitting = false;
                rpg.WarheadMesh.Visible = false;
                rpg.MotorShaftMesh.Visible = false;
                rpg.FlameMesh.Visible = false;
                rpg.TracerStreakMesh.Visible = false;
                rpg.TracerDotMesh.Visible = false;
                continue;
            }

            PositionRpgProjectile(ref rpg);
        }
    }

    private void UpdateShockwavePool(float dt)
    {
        for (int i = 0; i < MaxShockwaves; i++)
        {
            ref TimedMesh tm = ref _shockwaves[i];
            if (!tm.Active) continue;

            tm.Lifetime -= dt;
            if (tm.Lifetime <= 0f)
            {
                tm.Active = false;
                tm.Mesh.Visible = false;
                continue;
            }

            float t = 1f - (tm.Lifetime / tm.MaxLifetime);
            // Rapid initial blast wave expansion with smooth deceleration
            float eased = 1f - (1f - t) * (1f - t);
            float radius = Mathf.Lerp(tm.InitialScale, tm.TargetScale, eased);
            tm.Mesh.Scale = new Vector3(radius, radius, 1f);
            tm.Mesh.Transparency = Mathf.Clamp(t * t, 0f, 1f);
        }
    }

    private void UpdateFlashLights(float dt)
    {
        UpdateFlashLightPool(_flashLights, dt);
        UpdateFlashLightPool(_shadowFlashLights, dt);
    }

    private static void UpdateFlashLightPool(TimedLight[] pool, float dt)
    {
        for (int i = 0; i < pool.Length; i++)
        {
            ref TimedLight tl = ref pool[i];
            if (!tl.Active) continue;

            tl.Lifetime -= dt;
            if (tl.Lifetime <= 0f)
            {
                tl.Active = false;
                tl.Flicker = false;
                tl.Light.Visible = false;
                tl.Light.LightEnergy = 0f;
                continue;
            }

            float ratio = tl.Lifetime / tl.MaxLifetime;
            float env = ratio * (0.35f + 0.65f * ratio);
            if (tl.Flicker)
            {
                float elapsed = tl.MaxLifetime - tl.Lifetime;
                float strobe = 0.56f + 0.44f * MathF.Sin(elapsed * 26.0f * Mathf.Tau);
                env *= strobe;
            }
            tl.Light.LightEnergy = tl.InitialEnergy * env;
        }
    }

    private int CountActiveRockets()
    {
        int count = 0;
        for (int i = 0; i < MaxRockets; i++)
        {
            if (_rockets[i].Active) count++;
        }
        return count;
    }

    private int CountActiveRpgProjectiles()
    {
        int count = 0;
        for (int i = 0; i < MaxRpgProjectiles; i++)
        {
            if (_rpgProjectiles[i].Active) count++;
        }
        return count;
    }

    private int CountActiveGuidedMissiles()
    {
        int count = 0;
        for (int i = 0; i < MaxGuidedMissiles; i++)
        {
            if (_guidedMissiles[i].Active && _guidedMissiles[i].MissileId != 0) count++;
        }
        return count;
    }

    private int CountActiveFlares()
    {
        int count = 0;
        for (int i = 0; i < MaxFlares; i++)
        {
            if (_flares[i].Active && (_flares[i].DelayRemaining > 0f || _flares[i].BurnLifetime > 0f)) count++;
        }
        return count;
    }

    /// <summary>
    /// Synchronizes pooled 3D guided missiles with authoritative replicated state using
    /// smooth ClientReplica interpolation. Zero steady-state allocations.
    /// </summary>
    public void SyncGuidedMissiles(ClientReplica replica, double renderTick, float dt)
    {
        for (int i = 0; i < MaxGuidedMissiles; i++)
        {
            _guidedMissiles[i].SeenThisFrame = false;
        }

        ReadOnlySpan<GuidedMissileObservation> missiles = replica.Missiles;
        for (int m = 0; m < missiles.Length; m++)
        {
            uint id = missiles[m].MissileId;
            if (id == 0) continue;

            if (!replica.SampleMissilePose(id, renderTick, out System.Numerics.Vector3 simPos, out System.Numerics.Vector3 simVel, out GuidedMissileFlags flags))
                continue;

            int slot = FindOrAllocateGuidedMissileSlot(id);
            if (slot < 0)
            {
                _droppedMeshEffectsCount++;
                continue;
            }

            ref TrackedGuidedMissile tracked = ref _guidedMissiles[slot];
            bool isNew = !tracked.Active || tracked.MissileId != id;
            tracked.MissileId = id;
            tracked.Active = true;
            tracked.SeenThisFrame = true;
            tracked.TrailLingerRemaining = 4.6f;

            Vector3 pos = new(simPos.X, simPos.Y, simPos.Z);
            Vector3 vel = new(simVel.X, simVel.Y, simVel.Z);
            tracked.Root.Visible = true;
            tracked.Root.Position = pos;
            if (vel.LengthSquared() > 0.25f)
            {
                Vector3 fwd = vel.Normalized();
                Vector3 up = MathF.Abs(fwd.Y) > 0.96f ? Vector3.Right : Vector3.Up;
                tracked.Root.LookAt(pos + fwd * 12f, up);
            }

            bool burning = (flags & GuidedMissileFlags.MotorBurning) != 0;
            tracked.BodyMesh.Visible = true;
            tracked.FlameMesh.Visible = burning;
            tracked.GlowMesh.Visible = burning;
            tracked.Contrail.AmountRatio = burning ? 1.0f : 0.35f;
            if (isNew)
            {
                tracked.Contrail.Restart();
            }
            tracked.Contrail.Emitting = true;
        }

        // Let contrails of finished/detonated missiles drift and fade naturally before recycling
        for (int i = 0; i < MaxGuidedMissiles; i++)
        {
            ref TrackedGuidedMissile tracked = ref _guidedMissiles[i];
            if (!tracked.Active || tracked.SeenThisFrame)
                continue;

            tracked.MissileId = 0;
            tracked.BodyMesh.Visible = false;
            tracked.FlameMesh.Visible = false;
            tracked.GlowMesh.Visible = false;
            tracked.Contrail.Emitting = false;
            tracked.TrailLingerRemaining -= dt;
            if (tracked.TrailLingerRemaining <= 0f)
            {
                tracked.Active = false;
                tracked.Root.Visible = false;
            }
        }
    }

    private int FindOrAllocateGuidedMissileSlot(uint missileId)
    {
        int freeSlot = -1;
        int lingeringSlot = -1;
        float lowestLinger = float.MaxValue;
        for (int i = 0; i < MaxGuidedMissiles; i++)
        {
            if (_guidedMissiles[i].Active && _guidedMissiles[i].MissileId == missileId)
                return i;
            if (!_guidedMissiles[i].Active && freeSlot < 0)
                freeSlot = i;
            else if (_guidedMissiles[i].Active && _guidedMissiles[i].MissileId == 0 &&
                     _guidedMissiles[i].TrailLingerRemaining < lowestLinger)
            {
                lowestLinger = _guidedMissiles[i].TrailLingerRemaining;
                lingeringSlot = i;
            }
        }
        return freeSlot >= 0 ? freeSlot : lingeringSlot;
    }

    public void UpdateMissileWarningAudio(ClientReplica replica, float dt)
    {
        if (_warningCooldownRemaining > 0f)
        {
            _warningCooldownRemaining = MathF.Max(0f, _warningCooldownRemaining - dt);
        }

        bool anyWarning = false;
        ReadOnlySpan<OwnUnitObservation> units = replica.OwnUnits;
        for (int i = 0; i < units.Length; i++)
        {
            if ((units[i].CountermeasureFlags & CountermeasureFlags.MissileWarning) != 0)
            {
                anyWarning = true;
                break;
            }
        }

        if (anyWarning && _warningCooldownRemaining <= 0f && _missileWarningAudio is not null)
        {
            _warningCooldownRemaining = 1.45f;
            try
            {
                _warningAudioPlayer.Stream = _missileWarningAudio;
                _warningAudioPlayer.Play();
            }
            catch
            {
                // Headless dummy audio fallback
            }
        }
    }

    private void SpawnAirburst(Vector3 pos, bool hitTarget, float ageSeconds)
    {
        float scale = hitTarget ? 1.15f : 0.85f;
        if (ageSeconds < 0.22f)
        {
            SpawnExplosion(pos, ageSeconds);
            SpawnFlashLight(pos, energy: hitTarget ? 9.5f : 6.8f, range: 44f, lifetime: 0.22f);
        }

        int slot = _nextAirburst;
        _nextAirburst = (_nextAirburst + 1) % MaxAirbursts;

        GpuParticles3D puff = _airburstSmokePuffs[slot];
        puff.Position = pos;
        puff.Scale = Vector3.One * scale;
        puff.Restart();
        puff.Emitting = true;

        if (ageSeconds < 0.30f)
        {
            GpuParticles3D shrap = _airburstShrapnelSparks[slot];
            shrap.Position = pos;
            shrap.Scale = Vector3.One * scale;
            shrap.Restart();
            shrap.Emitting = true;
        }
    }

    private void SpawnFlareBurst(
        System.Numerics.Vector3 burstOrigin,
        float headingRad,
        System.Numerics.Vector2 aircraftVel2D,
        float ageSeconds)
    {
        Vector3 originG = new(burstOrigin.X, burstOrigin.Y, burstOrigin.Z);
        if (ageSeconds < 0.35f)
        {
            SpawnFlashLight(originG + new Vector3(0f, -1.5f, 0f), energy: 7.5f, range: 36f, lifetime: 0.72f);
        }

        // Eject 4 staggered twin-cartridge M130 pairs (8 flares) using shared FlareBallistics
        // so visual flare positions match server-authoritative decoy tracking to the meter.
        for (int f = 0; f < FlareBallistics.FlaresPerBurst; f++)
        {
            int slot = FindAvailableFlareSlot();
            if (slot < 0)
            {
                _droppedMeshEffectsCount++;
                break;
            }

            FlareBallistics.ComputeFlareLaunch(
                burstOrigin,
                headingRad,
                aircraftVel2D,
                f,
                out float delaySec,
                out System.Numerics.Vector3 simSpawnPos,
                out System.Numerics.Vector3 simVel,
                out float maxBurn);

            float remainingDelay = delaySec - ageSeconds;
            float elapsedBurn = 0f;
            if (remainingDelay < 0f)
            {
                elapsedBurn = -remainingDelay;
                remainingDelay = 0f;
            }

            float remainingBurn = maxBurn - elapsedBurn;
            if (remainingBurn <= 0.05f) continue;

            // Step forward if this cartridge already ejected slightly before this client frame
            if (elapsedBurn > 0f)
            {
                int steps = Math.Max(1, (int)MathF.Ceiling(elapsedBurn / Simulation.TickSeconds));
                float stepDt = elapsedBurn / steps;
                for (int s = 0; s < steps; s++)
                {
                    float gY = _map.GetHeight(simSpawnPos.X, simSpawnPos.Z);
                    FlareBallistics.StepFlare(ref simSpawnPos, ref simVel, stepDt, gY);
                }
            }

            Vector3 spawnPos = new(simSpawnPos.X, simSpawnPos.Y, simSpawnPos.Z);
            Vector3 velocity = new(simVel.X, simVel.Y, simVel.Z);

            ref TimedFlare flare = ref _flares[slot];
            flare.Active = true;
            flare.SpawnPosition = spawnPos;
            flare.Velocity = velocity;
            flare.DelayRemaining = remainingDelay;
            flare.MaxBurnLifetime = maxBurn;
            flare.BurnLifetime = remainingBurn;
            flare.LingerRemaining = 2.7f;
            flare.BaseScale = 0.90f + (f % 3) * 0.12f;

            if (remainingDelay <= 0f)
            {
                flare.Launched = true;
                flare.Root.Visible = true;
                flare.Root.Position = spawnPos;
                flare.CoreMesh.Visible = true;
                flare.CoreMesh.Scale = Vector3.One * flare.BaseScale;
                flare.SmokeTrail.Restart();
                flare.SmokeTrail.Emitting = true;
            }
            else
            {
                flare.Launched = false;
                flare.Root.Visible = false;
                flare.CoreMesh.Visible = false;
                flare.SmokeTrail.Emitting = false;
            }
        }
    }

    private int FindAvailableFlareSlot()
    {
        int lingeringSlot = -1;
        float lowestLinger = float.MaxValue;
        for (int i = 0; i < MaxFlares; i++)
        {
            if (!_flares[i].Active) return i;
            if (_flares[i].Launched && _flares[i].BurnLifetime <= 0f && _flares[i].LingerRemaining < lowestLinger)
            {
                lowestLinger = _flares[i].LingerRemaining;
                lingeringSlot = i;
            }
        }
        return lingeringSlot;
    }

    private void UpdateFlares(float dt)
    {
        for (int i = 0; i < MaxFlares; i++)
        {
            ref TimedFlare flare = ref _flares[i];
            if (!flare.Active) continue;

            if (!flare.Launched)
            {
                flare.DelayRemaining -= dt;
                if (flare.DelayRemaining > 0f)
                    continue;

                flare.DelayRemaining = 0f;
                flare.Launched = true;
                flare.Root.Visible = true;
                flare.Root.Position = flare.SpawnPosition;
                flare.CoreMesh.Visible = true;
                flare.CoreMesh.Scale = Vector3.One * flare.BaseScale;
                flare.SmokeTrail.Restart();
                flare.SmokeTrail.Emitting = true;
                if (i % 2 == 0)
                {
                    SpawnFlashLight(flare.SpawnPosition, energy: 5.5f, range: 28f, lifetime: 0.18f);
                }
            }

            if (flare.BurnLifetime > 0f)
            {
                flare.BurnLifetime -= dt;
                System.Numerics.Vector3 simPos = new(flare.Root.Position.X, flare.Root.Position.Y, flare.Root.Position.Z);
                System.Numerics.Vector3 simVel = new(flare.Velocity.X, flare.Velocity.Y, flare.Velocity.Z);
                float groundY = _map.GetHeight(simPos.X, simPos.Z);
                FlareBallistics.StepFlare(ref simPos, ref simVel, dt, groundY);
                flare.Root.Position = new Vector3(simPos.X, simPos.Y, simPos.Z);
                flare.Velocity = new Vector3(simVel.X, simVel.Y, simVel.Z);

                float ratio = Math.Clamp(flare.BurnLifetime / flare.MaxBurnLifetime, 0f, 1f);
                float pulse = 0.88f + 0.16f * MathF.Sin((flare.MaxBurnLifetime - flare.BurnLifetime) * 34f + i);
                float scale = flare.BaseScale * (0.45f + 0.55f * MathF.Sqrt(ratio)) * pulse;
                flare.CoreMesh.Scale = Vector3.One * scale;

                if (flare.BurnLifetime <= 0f)
                {
                    flare.CoreMesh.Visible = false;
                    flare.SmokeTrail.Emitting = false;
                }
            }
            else
            {
                flare.LingerRemaining -= dt;
                if (flare.LingerRemaining <= 0f)
                {
                    flare.Active = false;
                    flare.Launched = false;
                    flare.Root.Visible = false;
                }
            }
        }
    }
}
