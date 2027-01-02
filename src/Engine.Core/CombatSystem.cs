using System.Numerics;

namespace DeadGround.Engine;

/// <summary>
/// Server-authoritative direct-fire combat system.
/// Handles target validation, stationary firing constraints, line-of-sight obstruction,
/// tick-based reload, ammo consumption, single-application damage, deterministic unit destruction,
/// and knowledge-filtered presentation events.
/// Strictly allocation-free during simulation ticks.
/// </summary>
public readonly record struct CombatKillRecord(
    int Tick,
    EntityId KillerId,
    ushort KillerDefinition,
    int KillerOwner,
    EntityId VictimId,
    ushort VictimDefinition,
    int VictimOwner,
    float ShotDistance);

public sealed class CombatSystem : ISimulationSystem, IRandomStreamsAware
{
    public const int DefaultMaxEventsPerPlayer = 64;
    public const float RangeToleranceMargin = 0.5f;
    public const float TurretAlignmentTolerance = 0.05f;
    public const int TargetRecentlyMovedWindowTicks = 20;
    public const float TargetMovedRangingResetDistance = 10.0f;
    public const float MinHitProbability = 0.02f;
    public const float MaxHitProbability = 0.98f;
    public const float AutoFireSwitchHysteresis = 140f;

    private readonly StaticGeometry _geometry;
    private readonly DestinationEvaluator _destinationEvaluator;
    private readonly IUnitCombatCatalog _combatCatalog;
    private readonly IUnitPerceptionCatalog _perceptionCatalog;
    private readonly DetectionSystem _detection;
    private readonly NavigationSystem? _navigation;
    private FlightSystem? _flight;
    private BuildingDestructionSystem? _buildingDestruction;
    private BridgeDestructionSystem? _bridgeDestruction;
    private GarrisonSystem? _garrison;
    private readonly LineOfSightContext _losContext;
    private readonly StructureSplashResult[] _splashStructureResults = new StructureSplashResult[WorldState.MaxDestructibleStructures];
    private readonly BridgeSplashResult[] _splashBridgeResults = new BridgeSplashResult[16];
    private readonly GarrisonCasualty[] _garrisonCasualtyBuffer = new GarrisonCasualty[BuildingGarrisonProfile.MaxOccupantsPerStructure];
    private DeterministicRandom? _combatRandom;
    private int _currentTick;

    private DeterministicRandom CombatRandom =>
        _combatRandom ?? throw new InvalidOperationException("CombatSystem random stream is not initialized.");

    public DeterministicRandom RandomStream => CombatRandom;

    public void InitializeRandomStreams(IRandomStreamProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _combatRandom = provider.GetStream(RandomDomain.Combat);
    }

    private readonly int _maxUnits;
    private readonly int _maxSides;
    private readonly int _maxEventsPerPlayer;

    private readonly EntityId[] _destroyedBuffer;
    private int _destroyedCount;
    private readonly EntityId[] _crashSplashKilledBuffer;

    private readonly CombatKillRecord[] _kills = new CombatKillRecord[256];
    private int _killCount;

    public int KillCount => _killCount;
    public ReadOnlySpan<CombatKillRecord> Kills => _kills.AsSpan(0, _killCount);

    public int FirstShotTick { get; private set; } = -1;
    public float FirstShotDistance { get; private set; } = -1f;

    private readonly CombatEventObservation[] _playerEvents;
    private readonly int[] _playerEventCount;
    private readonly long[] _playerEventOverflow;
    private readonly bool[] _admittedPlayers;

    private uint _nextEventId = 1;

    public int TotalShotsFired { get; private set; }
    public int TotalDamageApplied { get; private set; }
    public int TotalUnitsDestroyed { get; private set; }
    public int ActiveAttackersCount { get; private set; }

    public CombatSystem(
        StaticGeometry geometry,
        IUnitCombatCatalog combatCatalog,
        IUnitPerceptionCatalog perceptionCatalog,
        DetectionSystem detection,
        NavigationSystem? navigation = null,
        int maxUnits = 1024,
        int maxSides = Simulation.MaxPlayers,
        int maxEventsPerPlayer = DefaultMaxEventsPerPlayer,
        DeterministicRandom? combatRandom = null,
        FlightSystem? flight = null,
        BuildingDestructionSystem? buildingDestruction = null,
        BridgeDestructionSystem? bridgeDestruction = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(combatCatalog);
        ArgumentNullException.ThrowIfNull(perceptionCatalog);
        ArgumentNullException.ThrowIfNull(detection);

        _geometry = geometry;
        _combatCatalog = combatCatalog;
        _perceptionCatalog = perceptionCatalog;
        _detection = detection;
        _navigation = navigation;
        _flight = flight;
        _buildingDestruction = buildingDestruction;
        SetBridgeDestructionSystem(bridgeDestruction);
        _maxUnits = maxUnits;
        _maxSides = maxSides;
        _maxEventsPerPlayer = maxEventsPerPlayer;
        _combatRandom = combatRandom;

        _destinationEvaluator = new DestinationEvaluator(geometry);
        _losContext = new LineOfSightContext(geometry.Structures.Count);
        if (geometry.VegetationZones.Count > 0)
        {
            _losContext.EnsureVegetationCapacity(
                Math.Max(64, geometry.VegetationZones.Count * 2),
                Math.Max(16, geometry.VegetationZones.Count * 2),
                geometry.VegetationClearings.Count);
        }
        _destroyedBuffer = new EntityId[maxUnits];
        _crashSplashKilledBuffer = new EntityId[maxUnits];
        _playerEvents = new CombatEventObservation[maxSides * maxEventsPerPlayer];
        _playerEventCount = new int[maxSides];
        _playerEventOverflow = new long[maxSides];
        _admittedPlayers = new bool[maxSides];
        Array.Fill(_admittedPlayers, true);
    }

    internal void SetFlightSystem(FlightSystem? flight) => _flight = flight;
    internal void SetBuildingDestructionSystem(BuildingDestructionSystem? buildingDestruction) =>
        _buildingDestruction = buildingDestruction;

    public void SetGarrisonSystem(GarrisonSystem? garrison) =>
        _garrison = garrison;

    public static bool CanEngageTargetAltitude(WeaponDefinition weapon, WorldState world, EntityId targetId)
    {
        if (world.IsCrashing(targetId))
            return false;

        if (world.IsAirborne(targetId))
        {
            float altitude = world.GetUnitAltitude(targetId);
            if (altitude > FlightSystem.MinCrashAltitude)
            {
                return weapon.CanTargetAir && altitude <= weapon.MaxAirTargetAltitude;
            }
        }

        return !weapon.AirTargetsOnly;
    }

    /// <summary>
    /// Validates and executes an explicit attack order from a client targeting a ContactId.
    /// Never accepts enemy EntityIds from a client.
    /// </summary>
    private void OrderUnitToMove(int player, EntityId unitId, Vector2 destination, WorldState world)
    {
        if (world.IsGarrisoned(unitId))
            return;

        if (_flight is not null && world.IsAircraft(unitId))
        {
            _flight.OrderMove(world, unitId, destination, finalFacing: null, landOnArrival: false, _currentTick);
            return;
        }

        if (_navigation is not null)
        {
            _navigation.EnqueueCommand(player, new MoveCommand(0, 0, unitId, destination), world);
        }
        else
        {
            world.SetMoveTarget(player, unitId, destination);
        }
    }

    private void StopUnitMovement(UnitState unit, WorldState world)
    {
        if (_flight is not null && world.IsAircraft(unit.Id))
        {
            _flight.HoldPosition(world, unit.Id);
            return;
        }

        world.UpdateUnitNavigation(unit.Id, unit.Position, unit.Position, false);
        _navigation?.ClearUnit(unit.Id);
    }

    public bool HasLineOfSightToTarget(UnitState attacker, WeaponDefinition weapon, UnitState targetUnit, out Vector3 hitPoint, out Vector3 muzzlePos) =>
        HasLineOfSightToTarget(attacker, weapon, targetUnit, attackerAltitude: 0f, targetAltitude: 0f, out hitPoint, out muzzlePos);

    public bool HasLineOfSightToTarget(UnitState attacker, WeaponDefinition weapon, UnitState targetUnit, WorldState world, out Vector3 hitPoint, out Vector3 muzzlePos)
    {
        if (_garrison is not null && (world.IsGarrisoned(attacker.Id) || world.IsGarrisoned(targetUnit.Id)))
        {
            if (_garrison.AreInSameGarrison(world, attacker.Id, targetUnit.Id, out StructureId sharedStructure) &&
                _garrison.TryGetCqbShotPoints(world, sharedStructure, attacker.Id, targetUnit.Id, _currentTick, out muzzlePos, out hitPoint))
            {
                return true;
            }

            if (!_garrison.TryGetElevatedPoint(world, attacker.Id, targetUnit.Position, out muzzlePos))
            {
                float attackerGroundY = world.GetSurfaceHeight(_geometry, attacker.Position, attacker.SupportSurface) + world.GetUnitAltitude(attacker.Id);
                muzzlePos = new Vector3(attacker.Position.X, attackerGroundY + weapon.MuzzleHeight, attacker.Position.Y);
            }

            if (_garrison.TryGetElevatedPoint(world, targetUnit.Id, attacker.Position, out Vector3 garrisonTargetPt))
            {
                if (_geometry.IsLineOfSightClear(muzzlePos, garrisonTargetPt, _losContext, out _))
                {
                    hitPoint = garrisonTargetPt;
                    return true;
                }
                hitPoint = Vector3.Zero;
                return false;
            }

            float targetGroundY = world.GetSurfaceHeight(_geometry, targetUnit.Position, targetUnit.SupportSurface) + world.GetUnitAltitude(targetUnit.Id);
            if (_perceptionCatalog.TryGetProfile(targetUnit.Definition, out UnitPerceptionProfile tp) &&
                tp.TargetPoints is { RelativeHeights.Length: > 0 } pts)
            {
                for (int p = pts.RelativeHeights.Length - 1; p >= 0; p--)
                {
                    Vector3 testPoint = new(targetUnit.Position.X, targetGroundY + pts.RelativeHeights[p], targetUnit.Position.Y);
                    if (_geometry.IsLineOfSightClear(muzzlePos, testPoint, _losContext, out _))
                    {
                        hitPoint = testPoint;
                        return true;
                    }
                }
                hitPoint = Vector3.Zero;
                return false;
            }

            Vector3 fallbackPt = new(targetUnit.Position.X, targetGroundY + 1.5f, targetUnit.Position.Y);
            if (_geometry.IsLineOfSightClear(muzzlePos, fallbackPt, _losContext, out _))
            {
                hitPoint = fallbackPt;
                return true;
            }
            hitPoint = Vector3.Zero;
            return false;
        }

        return HasLineOfSightToTargetCore(
            attacker,
            weapon,
            targetUnit,
            world.GetUnitAltitude(attacker.Id),
            world.GetUnitAltitude(targetUnit.Id),
            world,
            out hitPoint,
            out muzzlePos);
    }

    public bool HasLineOfSightToTarget(
        UnitState attacker,
        WeaponDefinition weapon,
        UnitState targetUnit,
        float attackerAltitude,
        float targetAltitude,
        out Vector3 hitPoint,
        out Vector3 muzzlePos) =>
        HasLineOfSightToTargetCore(attacker, weapon, targetUnit, attackerAltitude, targetAltitude, null, out hitPoint, out muzzlePos);

    private bool HasLineOfSightToTargetCore(
        UnitState attacker,
        WeaponDefinition weapon,
        UnitState targetUnit,
        float attackerAltitude,
        float targetAltitude,
        WorldState? world,
        out Vector3 hitPoint,
        out Vector3 muzzlePos)
    {
        float attackerGroundY = (world is not null
            ? world.GetSurfaceHeight(_geometry, attacker.Position, attacker.SupportSurface)
            : _geometry.GetSurfaceHeight(attacker.Position, attacker.SupportSurface)) + attackerAltitude;
        muzzlePos = new Vector3(attacker.Position.X, attackerGroundY + weapon.MuzzleHeight, attacker.Position.Y);

        float targetGroundY = (world is not null
            ? world.GetSurfaceHeight(_geometry, targetUnit.Position, targetUnit.SupportSurface)
            : _geometry.GetSurfaceHeight(targetUnit.Position, targetUnit.SupportSurface)) + targetAltitude;
        hitPoint = Vector3.Zero;

        if (_perceptionCatalog.TryGetProfile(targetUnit.Definition, out UnitPerceptionProfile targetPerception) &&
            targetPerception.TargetPoints is { RelativeHeights.Length: > 0 } points)
        {
            for (int p = points.RelativeHeights.Length - 1; p >= 0; p--)
            {
                Vector3 testPoint = new(targetUnit.Position.X, targetGroundY + points.RelativeHeights[p], targetUnit.Position.Y);
                if (_geometry.IsLineOfSightClear(muzzlePos, testPoint, _losContext, out _))
                {
                    hitPoint = testPoint;
                    return true;
                }
            }
            return false;
        }

        Vector3 fallbackTarget = new(targetUnit.Position.X, targetGroundY + 1.5f, targetUnit.Position.Y);
        if (_geometry.IsLineOfSightClear(muzzlePos, fallbackTarget, _losContext, out _))
        {
            hitPoint = fallbackTarget;
            return true;
        }

        return false;
    }

    public float ComputeVisibleShare(UnitState attacker, UnitState targetUnit) =>
        ComputeVisibleShare(attacker, targetUnit, attackerAltitude: 0f, targetAltitude: 0f);

    public float ComputeVisibleShare(UnitState attacker, UnitState targetUnit, WorldState world)
    {
        if (_garrison is not null && (world.IsGarrisoned(attacker.Id) || world.IsGarrisoned(targetUnit.Id)))
        {
            if (_garrison.AreInSameGarrison(world, attacker.Id, targetUnit.Id, out _))
            {
                return 1.0f;
            }

            if (!_garrison.TryGetElevatedPoint(world, attacker.Id, targetUnit.Position, out Vector3 muzzlePos))
            {
                float attackerGroundY = world.GetSurfaceHeight(_geometry, attacker.Position, attacker.SupportSurface) + world.GetUnitAltitude(attacker.Id);
                float muzzleHeight = 1.8f;
                if (_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile ap) && ap.Weapon is not null)
                    muzzleHeight = ap.Weapon.MuzzleHeight;
                muzzlePos = new Vector3(attacker.Position.X, attackerGroundY + muzzleHeight, attacker.Position.Y);
            }

            if (_garrison.TryGetElevatedPoint(world, targetUnit.Id, attacker.Position, out Vector3 garrisonTargetPt))
            {
                // Cover protection for garrisoned troops is applied once via CoverDamageMultiplier
                // (no double penalty on hit probability).
                return _geometry.IsLineOfSightClear(muzzlePos, garrisonTargetPt, _losContext, out _) ? 1.0f : 0f;
            }

            float targetGroundY = world.GetSurfaceHeight(_geometry, targetUnit.Position, targetUnit.SupportSurface) + world.GetUnitAltitude(targetUnit.Id);
            if (_perceptionCatalog.TryGetProfile(targetUnit.Definition, out UnitPerceptionProfile tp) &&
                tp.TargetPoints is { RelativeHeights.Length: > 0 } pts)
            {
                int visibleCount = 0;
                for (int p = 0; p < pts.RelativeHeights.Length; p++)
                {
                    Vector3 testPoint = new(targetUnit.Position.X, targetGroundY + pts.RelativeHeights[p], targetUnit.Position.Y);
                    if (_geometry.IsLineOfSightClear(muzzlePos, testPoint, _losContext, out _))
                        visibleCount++;
                }
                return (float)visibleCount / pts.RelativeHeights.Length;
            }

            Vector3 fallbackPt = new(targetUnit.Position.X, targetGroundY + 1.5f, targetUnit.Position.Y);
            return _geometry.IsLineOfSightClear(muzzlePos, fallbackPt, _losContext, out _) ? 1.0f : 0.0f;
        }

        return ComputeVisibleShareCore(attacker, targetUnit, world.GetUnitAltitude(attacker.Id), world.GetUnitAltitude(targetUnit.Id), world);
    }

    public float ComputeVisibleShare(UnitState attacker, UnitState targetUnit, float attackerAltitude, float targetAltitude) =>
        ComputeVisibleShareCore(attacker, targetUnit, attackerAltitude, targetAltitude, null);

    private float ComputeVisibleShareCore(UnitState attacker, UnitState targetUnit, float attackerAltitude, float targetAltitude, WorldState? world)
    {
        float attackerGroundY = (world is not null
            ? world.GetSurfaceHeight(_geometry, attacker.Position, attacker.SupportSurface)
            : _geometry.GetSurfaceHeight(attacker.Position, attacker.SupportSurface)) + attackerAltitude;
        float muzzleHeight = 1.8f;
        if (_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile attackerProfile) &&
            attackerProfile.Weapon is not null)
        {
            muzzleHeight = attackerProfile.Weapon.MuzzleHeight;
        }
        Vector3 muzzlePos = new(attacker.Position.X, attackerGroundY + muzzleHeight, attacker.Position.Y);

        float targetGroundY = (world is not null
            ? world.GetSurfaceHeight(_geometry, targetUnit.Position, targetUnit.SupportSurface)
            : _geometry.GetSurfaceHeight(targetUnit.Position, targetUnit.SupportSurface)) + targetAltitude;
        if (_perceptionCatalog.TryGetProfile(targetUnit.Definition, out UnitPerceptionProfile targetPerception) &&
            targetPerception.TargetPoints is { RelativeHeights.Length: > 0 } points)
        {
            int visibleCount = 0;
            for (int p = 0; p < points.RelativeHeights.Length; p++)
            {
                Vector3 testPoint = new(targetUnit.Position.X, targetGroundY + points.RelativeHeights[p], targetUnit.Position.Y);
                if (_geometry.IsLineOfSightClear(muzzlePos, testPoint, _losContext, out _))
                {
                    visibleCount++;
                }
            }
            return (float)visibleCount / points.RelativeHeights.Length;
        }

        Vector3 fallbackTarget = new(targetUnit.Position.X, targetGroundY + 1.5f, targetUnit.Position.Y);
        return _geometry.IsLineOfSightClear(muzzlePos, fallbackTarget, _losContext, out _) ? 1.0f : 0.0f;
    }

    public static float CalculateHitProbability(
        WeaponDefinition weapon,
        float distance,
        float visibleShare,
        bool isTargetMoving,
        int consecutiveShots,
        bool isAttackerMoving = false)
    {
        if (visibleShare <= 0f) return 0f;
        if (isAttackerMoving && !weapon.CanFireOnMove) return 0f;

        float baseAccuracy = weapon.GetAccuracyAt(distance);
        float prob = baseAccuracy * visibleShare;
        if (isTargetMoving)
        {
            prob -= weapon.TargetMovementPenalty;
        }
        if (isAttackerMoving)
        {
            prob *= weapon.MovingAccuracyMultiplier;
        }
        else
        {
            float bonus = MathF.Min(weapon.MaxRangingBonus, consecutiveShots * weapon.RangingBonus);
            prob += bonus;
        }
        return Math.Clamp(prob, MinHitProbability, MaxHitProbability);
    }

    public Vector3 CalculateMissImpactPoint(
        Vector3 muzzlePos,
        Vector2 attackerPos,
        Vector2 targetPos,
        float targetRadius,
        WeaponDefinition weapon,
        uint targetSupportSurface = 0,
        float targetAltitude = 0f,
        Vector3? aimedHitPoint = null,
        bool isAttackerMoving = false)
    {
        Vector2 lineOfFire = targetPos - attackerPos;
        float lineLen = lineOfFire.Length();
        Vector2 fireDir = lineLen > 0.0001f ? lineOfFire / lineLen : Vector2.UnitX;
        Vector2 lateralDir = new(-fireDir.Y, fireDir.X);

        float mils = weapon.DispersionMils > 0f ? weapon.DispersionMils : 3.0f;
        float effectiveMils = isAttackerMoving ? mils * 2.25f : mils;
        // 1 mil is 1 meter lateral/vertical displacement per 1,000 meters range
        float dispersionMeters = MathF.Max(0.75f, lineLen * (effectiveMils / 1000f));
        float forwardSign = (CombatRandom.Next(10) < 6) ? 1f : -1f;

        // Ensure impact point is strictly outside target radius
        float minForward = targetRadius + 0.4f;
        float maxForward = MathF.Max(minForward + 1.0f, dispersionMeters * (isAttackerMoving ? 1.85f : 1.45f));
        float forwardDist = minForward + (float)CombatRandom.NextDouble() * (maxForward - minForward);

        float lateralMax = MathF.Max(0.75f, dispersionMeters * (isAttackerMoving ? 0.65f : 0.45f));
        float lateralDist = ((float)CombatRandom.NextDouble() * 2f - 1f) * lateralMax;

        Vector2 miss2D = targetPos + fireDir * (forwardSign * forwardDist) + lateralDir * lateralDist;
        uint surfaceAtMiss = 0;
        if (targetSupportSurface > 0 && _geometry.TryGetBridge(targetSupportSurface, out BridgeStructure? targetBridge))
        {
            if (targetBridge is not null && targetBridge.Contains(miss2D))
            {
                surfaceAtMiss = targetSupportSurface;
            }
        }
        float groundY = _geometry.GetSurfaceHeight(miss2D, surfaceAtMiss);
        float missY = targetAltitude > FlightSystem.MinCrashAltitude
            ? MathF.Max(groundY, groundY + targetAltitude + ((float)CombatRandom.NextDouble() * 2f - 1f) * MathF.Min(4.0f, lateralMax))
            : groundY;
        Vector3 miss3D = new(miss2D.X, missY, miss2D.Y);

        // For ground overshoots (long/wide shots), trace along the aimed elevation past low intervening
        // cover (such as collapsed rubble) before descending onto the ground behind the target.
        if (forwardSign > 0f && aimedHitPoint.HasValue && targetAltitude <= FlightSystem.MinCrashAltitude)
        {
            Vector3 passPoint = new(
                targetPos.X + lateralDir.X * lateralDist,
                aimedHitPoint.Value.Y,
                targetPos.Y + lateralDir.Y * lateralDist);
            LineOfSightResult approachLos = _geometry.CheckLineOfFire(muzzlePos, passPoint, _losContext);
            if (!approachLos.IsClear)
            {
                return approachLos.HitPoint;
            }

            LineOfSightResult descendLos = _geometry.CheckLineOfFire(passPoint, miss3D, _losContext);
            return !descendLos.IsClear ? descendLos.HitPoint : miss3D;
        }

        LineOfSightResult los = _geometry.CheckLineOfFire(muzzlePos, miss3D, _losContext);
        return !los.IsClear ? los.HitPoint : miss3D;
    }

    public static int GetTargetClassPriority(ContactClassification classification) => classification switch
    {
        ContactClassification.Tank => 0,
        ContactClassification.Artillery => 1,
        ContactClassification.AntiAir => 1,
        ContactClassification.Apc => 2,
        ContactClassification.Helicopter => 3,
        ContactClassification.Recon => 4,
        ContactClassification.Infantry => 5,
        _ => 6
    };

    private static bool IsAllowedForAutoFire(WeaponDefinition weapon, ContactClassification classification)
    {
        // Anti-tank rockets and ATGMs carry limited shaped-charge warheads and conserve them for
        // vehicles and helicopters during autonomous fire; explicit orders still obey.
        if ((weapon.IsAntiTankRocket || weapon.IsAntiTankGuidedMissile) && classification == ContactClassification.Infantry)
        {
            return false;
        }
        return true;
    }

    private static bool EnsureSecondaryAmmoInitialized(in UnitCombatProfile profile, ref WorldState.CombatState cs)
    {
        if (!profile.HasSecondaryWeapons || cs.SecondaryAmmoInitialized)
            return false;

        cs.SecondaryAmmo1 = profile.GetWeaponSlot(1)?.AmmoCapacity ?? 0;
        cs.SecondaryAmmo2 = profile.GetWeaponSlot(2)?.AmmoCapacity ?? 0;
        cs.SecondaryReload1 = 0;
        cs.SecondaryReload2 = 0;
        cs.SecondaryAmmoInitialized = true;
        return true;
    }

    private static int GetSlotAmmo(in WorldState.CombatState cs, int slot) => slot switch
    {
        0 => cs.Ammunition,
        1 => cs.SecondaryAmmo1,
        2 => cs.SecondaryAmmo2,
        _ => 0
    };

    private static int GetSlotReload(in WorldState.CombatState cs, int slot) => slot switch
    {
        0 => cs.ReloadTicksRemaining,
        1 => cs.SecondaryReload1,
        2 => cs.SecondaryReload2,
        _ => 0
    };

    private static void ConsumeSlotAmmoAndStartReload(ref WorldState.CombatState cs, int slot, int consumed, int reloadTicks)
    {
        switch (slot)
        {
            case 0:
                cs.Ammunition = Math.Max(0, cs.Ammunition - consumed);
                cs.ReloadTicksRemaining = reloadTicks;
                break;
            case 1:
                cs.SecondaryAmmo1 = Math.Max(0, cs.SecondaryAmmo1 - consumed);
                cs.SecondaryReload1 = reloadTicks;
                break;
            case 2:
                cs.SecondaryAmmo2 = Math.Max(0, cs.SecondaryAmmo2 - consumed);
                cs.SecondaryReload2 = reloadTicks;
                break;
        }
        cs.ActiveWeaponSlot = (byte)slot;
    }

    private static bool HasAnyAmmo(in WorldState.CombatState cs, in UnitCombatProfile profile)
    {
        int count = profile.WeaponSlotCount;
        for (int s = 0; s < count; s++)
        {
            if (GetSlotAmmo(in cs, s) > 0)
                return true;
        }
        return false;
    }

    private static bool CanAnyWeaponEngageTargetAltitude(in UnitCombatProfile profile, WorldState world, EntityId targetId)
    {
        int count = profile.WeaponSlotCount;
        for (int s = 0; s < count; s++)
        {
            WeaponDefinition? w = profile.GetWeaponSlot(s);
            if (w is not null && !w.IsIndirectFire && CanEngageTargetAltitude(w, world, targetId))
                return true;
        }
        return false;
    }

    private static float ScoreWeaponSlotForTarget(
        WeaponDefinition weapon,
        ContactClassification classification,
        float distance,
        bool isExplicitOrder,
        bool isReady)
    {
        float score = 100f;
        if (weapon.IsAntiTankGuidedMissile)
        {
            score = classification switch
            {
                ContactClassification.Tank => 620f,
                ContactClassification.AntiAir => distance > 900f ? 520f : 380f,
                ContactClassification.Artillery => distance > 900f ? 500f : 360f,
                ContactClassification.Apc => distance > 900f ? 480f : 320f,
                ContactClassification.Command => distance > 900f ? 450f : 300f,
                ContactClassification.Infantry => isExplicitOrder ? 40f : -1000f,
                _ => distance > 900f ? 320f : 180f
            };
        }
        else if (weapon.IsUnguidedAirRocket)
        {
            score = classification switch
            {
                ContactClassification.Infantry => 520f,
                ContactClassification.AntiAir => 440f,
                ContactClassification.Artillery => 440f,
                ContactClassification.Apc => 420f,
                ContactClassification.Recon => 420f,
                ContactClassification.Command => 400f,
                ContactClassification.Tank => 260f,
                _ => 340f
            };
        }
        else
        {
            // Nose rotary gun / autocannon / machine gun
            score = classification switch
            {
                ContactClassification.Helicopter => 560f,
                ContactClassification.Infantry => 410f,
                ContactClassification.Recon => 390f,
                ContactClassification.Apc => 310f,
                ContactClassification.AntiAir => 280f,
                ContactClassification.Tank => 90f,
                _ => 240f
            };
        }

        if (isReady)
            score += 65f;
        return score;
    }

    private bool TrySelectWeaponForTarget(
        UnitState attacker,
        in UnitCombatProfile profile,
        in WorldState.CombatState cs,
        ContactObservation contact,
        UnitState targetUnit,
        float distance,
        bool isExplicitOrder,
        bool requireInRange,
        WorldState world,
        out int bestSlot,
        out WeaponDefinition bestWeapon)
    {
        bestSlot = 0;
        bestWeapon = profile.Weapon!;
        if (!profile.HasSecondaryWeapons)
        {
            if (requireInRange)
            {
                if (distance > bestWeapon.Range + RangeToleranceMargin)
                    return false;
                if (bestWeapon.IsGuidedMissile && distance < bestWeapon.MinRange)
                    return false;
            }
            return CanEngageTargetAltitude(bestWeapon, world, targetUnit.Id);
        }

        int slotCount = profile.WeaponSlotCount;
        float bestScore = float.NegativeInfinity;
        int chosen = -1;
        WeaponDefinition? chosenWeapon = null;

        for (int s = 0; s < slotCount; s++)
        {
            WeaponDefinition? w = profile.GetWeaponSlot(s);
            if (w is null || w.IsIndirectFire)
                continue;
            if (GetSlotAmmo(in cs, s) <= 0)
                continue;
            if (!CanEngageTargetAltitude(w, world, targetUnit.Id))
                continue;

            if (!isExplicitOrder)
            {
                if (!IsAllowedForAutoFire(w, contact.Classification))
                    continue;
                if (attacker.Moving && !w.CanFireOnMove)
                    continue;
                if (!CanPenetrateObservedContact(attacker.Position, w, contact, _combatCatalog))
                    continue;
            }

            if (requireInRange)
            {
                if (distance > w.Range + RangeToleranceMargin)
                    continue;
                if ((w.IsGuidedMissile || w.IsUnguidedAirRocket) && distance < w.MinRange)
                    continue;
            }

            float score = ScoreWeaponSlotForTarget(w, contact.Classification, distance, isExplicitOrder, GetSlotReload(in cs, s) == 0);
            if (score > bestScore)
            {
                bestScore = score;
                chosen = s;
                chosenWeapon = w;
            }
        }

        if (chosen >= 0 && chosenWeapon is not null)
        {
            bestSlot = chosen;
            bestWeapon = chosenWeapon;
            return true;
        }
        return false;
    }

    private static bool TrySelectWeaponForAttackGround(
        in UnitCombatProfile profile,
        in WorldState.CombatState cs,
        bool hasTargetStructure,
        float distance,
        out int bestSlot,
        out WeaponDefinition bestWeapon)
    {
        bestSlot = 0;
        bestWeapon = profile.Weapon!;
        if (!profile.HasSecondaryWeapons)
        {
            if (hasTargetStructure && bestWeapon.StructuralDamage <= 0)
                return false;
            if (distance >= 0f && bestWeapon.MinRange > 0f && distance < bestWeapon.MinRange)
                return false;
            return !bestWeapon.IsIndirectFire && !bestWeapon.AirTargetsOnly && cs.Ammunition > 0;
        }

        int slotCount = profile.WeaponSlotCount;
        float bestScore = float.NegativeInfinity;
        int chosen = -1;
        WeaponDefinition? chosenWeapon = null;

        for (int s = 0; s < slotCount; s++)
        {
            WeaponDefinition? w = profile.GetWeaponSlot(s);
            if (w is null || w.IsIndirectFire || w.AirTargetsOnly)
                continue;
            if (GetSlotAmmo(in cs, s) <= 0)
                continue;
            if (hasTargetStructure && w.StructuralDamage <= 0)
                continue;
            if (distance >= 0f && w.MinRange > 0f && distance < w.MinRange)
                continue;

            float score = w.IsUnguidedAirRocket ? 520f : (w.IsAntiTankGuidedMissile ? 180f : 320f);
            if (GetSlotReload(in cs, s) == 0)
                score += 40f;
            if (score > bestScore)
            {
                bestScore = score;
                chosen = s;
                chosenWeapon = w;
            }
        }

        if (chosen >= 0 && chosenWeapon is not null)
        {
            bestSlot = chosen;
            bestWeapon = chosenWeapon;
            return true;
        }
        return false;
    }

    private static bool HasActiveOpticalMissileInFlight(WorldState world, EntityId shooterId)
    {
        int count = world.GuidedMissileCount;
        for (int i = 0; i < count; i++)
        {
            ref readonly GuidedMissileState m = ref world.GetGuidedMissileRef(i);
            if (m.ShooterId == shooterId && m.Guidance == MissileGuidanceKind.Optical)
                return true;
        }
        return false;
    }

    private static void TurnAirborneHullToward(ref WorldState.CombatState cs, Vector2 attackerPos, Vector2 targetPos, float yawRateDegPerSec = 65f)
    {
        Vector2 delta = targetPos - attackerPos;
        if (delta.LengthSquared() < 0.0001f)
            return;

        float desiredYaw = NormalizeYaw(MathF.Atan2(-delta.X, -delta.Y));
        float maxStep = (yawRateDegPerSec * (MathF.PI / 180f)) * Simulation.TickSeconds;
        float arc = ShorterArcDelta(cs.HullHeading, desiredYaw);
        if (MathF.Abs(arc) <= maxStep)
            cs.HullHeading = desiredYaw;
        else
            cs.HullHeading = NormalizeYaw(cs.HullHeading + MathF.Sign(arc) * maxStep);
    }

    private static float GetBaseTargetThreatScore(WeaponDefinition weapon, ContactClassification classification)
    {
        if (weapon.AirTargetsOnly)
        {
            return 1000f;
        }

        if (weapon.IsAntiTankRocket)
        {
            return classification switch
            {
                ContactClassification.Tank => 1200f,
                ContactClassification.Apc => 950f,
                ContactClassification.Artillery => 880f,
                ContactClassification.AntiAir => 880f,
                ContactClassification.Recon => 720f,
                ContactClassification.Helicopter => 640f,
                ContactClassification.Infantry => 100f,
                _ => 300f
            };
        }

        return classification switch
        {
            ContactClassification.Tank => 1000f,
            ContactClassification.Artillery => 820f,
            ContactClassification.AntiAir => 820f,
            ContactClassification.Apc => 640f,
            ContactClassification.Helicopter => 540f,
            ContactClassification.Recon => 420f,
            ContactClassification.Infantry => 300f,
            _ => 200f
        };
    }

    private static void CountAlliedCommitmentsOnTarget(
        WorldState world,
        int owner,
        EntityId excludeAttackerId,
        EntityId targetEntityId,
        out int alliedAttackers,
        out int alliedMissilesInFlight)
    {
        alliedAttackers = 0;
        alliedMissilesInFlight = 0;

        int unitCount = world.Count;
        for (int i = 0; i < unitCount; i++)
        {
            UnitState other = world.GetUnitAt(i);
            if (other.Owner != owner || other.Id == excludeAttackerId)
                continue;
            if (world.IsContained(other.Id) || world.IsCrashing(other.Id) || world.IsSlung(other.Id))
                continue;
            if (world.TryGetCombatState(other.Id, out WorldState.CombatState otherCs) &&
                otherCs.TargetEntityId == targetEntityId &&
                otherCs.Status != AttackExecutionStatus.None &&
                otherCs.Status != AttackExecutionStatus.NoAmmo)
            {
                alliedAttackers++;
            }
        }

        ReadOnlySpan<GuidedMissileState> missiles = world.GuidedMissiles;
        for (int m = 0; m < missiles.Length; m++)
        {
            ref readonly GuidedMissileState missile = ref missiles[m];
            if (missile.Owner == owner &&
                !missile.Decoyed &&
                missile.TargetId == targetEntityId)
            {
                alliedMissilesInFlight++;
            }
        }
    }

    private float ComputeAutoFireTargetScore(
        UnitState attacker,
        WeaponDefinition weapon,
        in WorldState.CombatState cs,
        ContactObservation candidate,
        EntityId candidateEntityId,
        float distance,
        WorldState world)
    {
        float score = GetBaseTargetThreatScore(weapon, candidate.Classification);

        // Emergency close-quarters priority: enemies inside the same contested building section
        // always take immediate precedence over distant outside targets
        if (_garrison is not null && _garrison.AreInSameGarrison(world, attacker.Id, candidateEntityId, out _))
        {
            score += 1200f;
        }

        // Quadratic close-range urgency so close threats outrank distant targets
        float normDist = Math.Clamp(distance / MathF.Max(1f, weapon.Range), 0f, 1f);
        float proximity = 1f - normDist;
        score += proximity * proximity * 320f;

        // Mild turret alignment preference to avoid unnecessary 180-degree swings
        Vector2 dir = candidate.Position - attacker.Position;
        if (dir.LengthSquared() > 0.0001f)
        {
            float desiredYaw = MathF.Atan2(-dir.X, -dir.Y);
            float yawDelta = MathF.Abs(ShorterArcDelta(cs.TurretYaw, desiredYaw));
            score += (1f - yawDelta / MathF.PI) * 45f;
        }

        // Anti-overkill distribution across allied units and in-flight guided missiles (own-side data only)
        CountAlliedCommitmentsOnTarget(
            world,
            attacker.Owner,
            attacker.Id,
            candidateEntityId,
            out int alliedAttackers,
            out int alliedMissilesInFlight);

        if (weapon.IsGuidedMissile)
        {
            score -= 280f * alliedAttackers;
            score -= 420f * alliedMissilesInFlight;
        }
        else
        {
            score -= 45f * Math.Min(3, alliedAttackers);
        }

        return score;
    }

    public static float NormalizeYaw(float yaw)
    {
        yaw = MathF.IEEERemainder(yaw, MathF.Tau);
        if (yaw <= -MathF.PI) yaw += MathF.Tau;
        if (yaw > MathF.PI) yaw -= MathF.Tau;
        return yaw;
    }

    public static float ShorterArcDelta(float fromYaw, float toYaw)
    {
        return MathF.IEEERemainder(toYaw - fromYaw, MathF.Tau);
    }

    public static bool IsTurretAligned(float currentYaw, Vector2 attackerPos, Vector2 targetPos)
    {
        Vector2 dir = targetPos - attackerPos;
        if (dir.LengthSquared() < 0.0001f) return true;
        float desiredYaw = MathF.Atan2(-dir.X, -dir.Y);
        float delta = ShorterArcDelta(currentYaw, desiredYaw);
        return MathF.Abs(delta) <= TurretAlignmentTolerance;
    }

    private static void TurnTurret(ref WorldState.CombatState cs, Vector2 attackerPos, Vector2 targetPos, float traverseRateDegPerSec)
    {
        Vector2 dir = targetPos - attackerPos;
        if (dir.LengthSquared() < 0.0001f) return;
        TurnTurretTo(ref cs, MathF.Atan2(-dir.X, -dir.Y), traverseRateDegPerSec);
    }

    // Infantry has no independent turret: aiming while stationary rotates the soldier's body toward the target.
    private static void TurnWeaponToward(
        ref WorldState.CombatState cs,
        in UnitCombatProfile profile,
        bool isMoving,
        Vector2 attackerPos,
        Vector2 targetPos)
    {
        TurnTurret(ref cs, attackerPos, targetPos, profile.TurretTraverseRate);
        if (!profile.LeavesWreck && !isMoving)
        {
            cs.HullHeading = cs.TurretYaw;
        }
    }

    // With nothing to aim at, the gunner lays the gun back over the front of the hull.
    private static void ReturnTurretToFront(ref WorldState.CombatState cs, float traverseRateDegPerSec) =>
        TurnTurretTo(ref cs, cs.HullHeading, traverseRateDegPerSec);

    private static void TurnTurretTo(ref WorldState.CombatState cs, float desiredYaw, float traverseRateDegPerSec)
    {
        if (traverseRateDegPerSec <= 0f)
        {
            cs.TurretYaw = NormalizeYaw(desiredYaw);
            return;
        }

        float maxTurnPerTick = (traverseRateDegPerSec * (MathF.PI / 180f)) * Simulation.TickSeconds;
        float delta = ShorterArcDelta(cs.TurretYaw, desiredYaw);
        if (MathF.Abs(delta) <= maxTurnPerTick)
        {
            cs.TurretYaw = NormalizeYaw(desiredYaw);
        }
        else
        {
            cs.TurretYaw = NormalizeYaw(cs.TurretYaw + MathF.Sign(delta) * maxTurnPerTick);
        }
    }

    public static ArmorSide DetermineHitSide(Vector2 attackerPos, Vector2 targetPos, float targetHullHeading, in UnitArmor armor)
    {
        Vector2 toShooter = attackerPos - targetPos;
        if (toShooter.LengthSquared() < 0.0001f)
        {
            return ArmorSide.Front;
        }
        float incomingBearing = MathF.Atan2(-toShooter.X, -toShooter.Y);
        float relAngle = MathF.Abs(ShorterArcDelta(targetHullHeading, incomingBearing));

        if (relAngle <= armor.FrontSectorHalfAngle)
        {
            return ArmorSide.Front;
        }
        if (relAngle >= MathF.PI - armor.RearSectorHalfAngle)
        {
            return ArmorSide.Rear;
        }
        return ArmorSide.Side;
    }

    public static float GetArmorThickness(in UnitArmor armor, ArmorSide side) => side switch
    {
        ArmorSide.Front => armor.Front,
        ArmorSide.Side => armor.Side,
        ArmorSide.Rear => armor.Rear,
        _ => armor.Side
    };

    public static bool CanPenetrateObservedContact(
        Vector2 attackerPos,
        WeaponDefinition weapon,
        in ContactObservation contact,
        IUnitCombatCatalog catalog)
    {
        if (weapon.IsGuidedMissile)
            return true;
        if (!catalog.TryGetProfile(contact.Type, out UnitCombatProfile targetProfile))
            return true;

        Vector2 shotDir = contact.Position - attackerPos;
        float distSq = shotDir.LengthSquared();
        if (distSq < 0.0001f)
            return weapon.GetPenetrationAt(0f) > targetProfile.Armor.Front;

        float dist = MathF.Sqrt(distSq);
        ArmorSide hitSide = DetermineHitSide(attackerPos, contact.Position, contact.HullHeading, targetProfile.Armor);
        float armorThickness = GetArmorThickness(targetProfile.Armor, hitSide);
        float penetration = weapon.GetPenetrationAt(dist);
        return penetration > armorThickness;
    }

    /// <summary>
    /// Checks whether an observed contact is eligible for auto-fire engagement by the attacker.
    /// Evaluates attacker weapon existence, ammunition, stance, distance, aspect penetration against
    /// observed catalog armor, line of sight, and visible share.
    /// </summary>
    public bool IsContactEligibleForAutoFire(
        UnitState attacker,
        WeaponDefinition weapon,
        in WorldState.CombatState cs,
        in ContactObservation contact,
        SideContactTracker tracker,
        WorldState world)
    {
        if (cs.Stance == FireStance.HoldFire || cs.Ammunition <= 0 || world.IsCrashing(attacker.Id))
        {
            return false;
        }

        if (contact.State != ContactState.Current)
        {
            return false;
        }

        if (!tracker.TryGetBoundEntity(contact.Id, out EntityId candidateEntityId) ||
            !world.TryGetUnit(candidateEntityId, out UnitState candidateUnit) ||
            !world.AreHostile(attacker.Owner, candidateUnit.Owner))
        {
            return false;
        }

        if (!CanEngageTargetAltitude(weapon, world, candidateEntityId))
        {
            return false;
        }

        if (!IsAllowedForAutoFire(weapon, contact.Classification))
        {
            return false;
        }

        if (cs.Stance == FireStance.ReturnFire &&
            (cs.LastTookFireAttacker.Value == 0 || candidateEntityId.Value != cs.LastTookFireAttacker.Value))
        {
            return false;
        }

        float distToCandidate = Vector2.Distance(attacker.Position, candidateUnit.Position);
        if (distToCandidate > weapon.Range + RangeToleranceMargin)
        {
            return false;
        }

        if (!CanPenetrateObservedContact(attacker.Position, weapon, contact, _combatCatalog))
        {
            return false;
        }

        if (!HasLineOfSightToTarget(attacker, weapon, candidateUnit, world, out _, out _))
        {
            return false;
        }

        if (ComputeVisibleShare(attacker, candidateUnit, world) <= 0f)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Checks whether an attacker observing contacts has at least one target eligible for auto-fire engagement.
    /// </summary>
    public bool HasEligibleAutoFireTarget(
        UnitState attacker,
        WeaponDefinition weapon,
        in WorldState.CombatState cs,
        SideContactTracker tracker,
        WorldState world)
    {
        ReadOnlySpan<ContactObservation> contacts = tracker.Contacts;
        for (int c = 0; c < contacts.Length; c++)
        {
            if (IsContactEligibleForAutoFire(attacker, weapon, cs, contacts[c], tracker, world))
            {
                return true;
            }
        }
        return false;
    }

    public void OnUnitStanceChanged(EntityId unitId, FireStance stance, WorldState world)
    {
        if (!world.TryGetCombatState(unitId, out WorldState.CombatState cs))
            return;

        if (!cs.HasAttackOrder && stance == FireStance.HoldFire)
        {
            cs.TargetContactId = default;
            cs.TargetEntityId = default;
            cs.Status = AttackExecutionStatus.None;
            world.SetCombatState(unitId, cs);
        }
        else if (!cs.HasAttackOrder && stance == FireStance.ReturnFire && cs.TargetEntityId.Value != 0)
        {
            if (cs.LastTookFireAttacker.Value == 0 || cs.TargetEntityId.Value != cs.LastTookFireAttacker.Value)
            {
                cs.TargetContactId = default;
                cs.TargetEntityId = default;
                cs.Status = AttackExecutionStatus.None;
                world.SetCombatState(unitId, cs);
            }
        }
    }

    private void TryPursueTarget(int tick, UnitState attacker, Vector2 targetPos, ref WorldState.CombatState cs, WorldState world)
    {
        if (world.IsGarrisoned(attacker.Id))
        {
            return;
        }

        float distToTarget = Vector2.Distance(attacker.Position, targetPos);
        if (distToTarget <= 1.0f)
        {
            return;
        }

        bool hasPreviousDestination = cs.PursuitDestination != Vector2.Zero;
        float destinationMoved = hasPreviousDestination ? Vector2.Distance(cs.PursuitDestination, targetPos) : float.MaxValue;
        bool targetMovedSignificantly = destinationMoved > 3.0f;

        PathRequestStatus navStatus = _navigation?.GetUnitStatus(attacker.Id) ?? PathRequestStatus.None;
        bool isUnreachable = navStatus is PathRequestStatus.InvalidDestination or PathRequestStatus.NoPath;

        if (isUnreachable && !targetMovedSignificantly)
        {
            // Stop retrying after an InvalidDestination or NoPath result until the target moves.
            return;
        }

        if (navStatus is PathRequestStatus.Searching or PathRequestStatus.Pending && !targetMovedSignificantly)
        {
            return;
        }

        if (attacker.Moving && !targetMovedSignificantly)
        {
            return;
        }

        if (!targetMovedSignificantly && cs.LastPursuitRequestTick >= 0 && (tick - cs.LastPursuitRequestTick) < Simulation.TickRate)
        {
            return;
        }

        OrderUnitToMove(attacker.Owner, attacker.Id, targetPos, world);
        cs.PursuitDestination = targetPos;
        cs.LastPursuitRequestTick = tick;
    }

    /// <summary>
    /// Validates and executes an attack order from a client targeting a ContactId.
    /// Orders out of range are accepted; the unit drives into range and fires.
    /// Never accepts enemy EntityIds from a client.
    /// </summary>
    public bool TryExecuteAttackOrder(int player, AttackCommand command, WorldState world)
    {
        if (player < 1 || player > _maxSides || command.Sequence == 0 || command.Target.Value == 0)
            return false;

        // Attacker ownership validation
        if (!world.TryGetUnit(command.Unit, out UnitState attacker) || attacker.Owner != player ||
            world.IsContained(command.Unit) || world.IsCrashing(command.Unit) || world.IsSlung(command.Unit))
            return false;

        // Verify attacker has an operational direct-fire weapon
        if (!_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile attackerProfile) ||
            attackerProfile.Weapon is null ||
            attackerProfile.Weapon.IsIndirectFire)
        {
            return false;
        }

        // Contact validation: must be a currently observed ContactId belonging to this player's knowledge
        SideContactTracker tracker = _detection.GetTracker(player);
        if (!tracker.TryGetContact(command.Target, out ContactObservation contact) ||
            contact.State != ContactState.Current)
        {
            return false;
        }

        // Resolve internal truth link on the server only
        if (!tracker.TryGetBoundEntity(command.Target, out EntityId targetEntityId))
            return false;

        if (!world.TryGetUnit(targetEntityId, out UnitState targetUnit) || !world.AreHostile(player, targetUnit.Owner) ||
            world.IsContained(targetEntityId) || !CanAnyWeaponEngageTargetAltitude(attackerProfile, world, targetEntityId))
            return false;

        SyncSmokeContext();

        world.TryGetCombatState(command.Unit, out WorldState.CombatState csInit);
        EnsureSecondaryAmmoInitialized(in attackerProfile, ref csInit);

        // Select best weapon for this target to determine stand-off range
        float dist = Vector2.Distance(attacker.Position, targetUnit.Position);
        WeaponDefinition chosenWeapon = attackerProfile.Weapon;
        if (TrySelectWeaponForTarget(attacker, in attackerProfile, in csInit, contact, targetUnit, dist, isExplicitOrder: true, requireInRange: true, world, out _, out WeaponDefinition inRangeWeapon))
        {
            chosenWeapon = inRangeWeapon;
        }
        else if (TrySelectWeaponForTarget(attacker, in attackerProfile, in csInit, contact, targetUnit, dist, isExplicitOrder: true, requireInRange: false, world, out _, out WeaponDefinition bestOverall))
        {
            chosenWeapon = bestOverall;
        }

        // Grounded attack helicopters take off before engaging
        bool isGroundedAttackHeli = attackerProfile.HasSecondaryWeapons && world.IsAircraft(attacker.Id) && !world.IsAirborne(attacker.Id);
        bool withinWeaponDist = dist <= chosenWeapon.Range + RangeToleranceMargin &&
                                (!chosenWeapon.IsGuidedMissile || dist >= chosenWeapon.MinRange);
        bool inRange = !isGroundedAttackHeli && withinWeaponDist;
        bool hasClearShot = inRange && HasLineOfSightToTarget(attacker, chosenWeapon, targetUnit, world, out _, out _);

        if (inRange && hasClearShot)
        {
            StopUnitMovement(attacker, world);
        }
        else if (isGroundedAttackHeli && withinWeaponDist && _flight is not null &&
                 world.TryGetFlightState(attacker.Id, out WorldState.UnitFlightState fsTakeOff))
        {
            _flight.OrderHelicopter(world, new HelicopterCommand(0, _currentTick, command.Unit, HelicopterOrderKind.TakeOff, fsTakeOff.DesiredBand), _currentTick);
        }
        else
        {
            OrderUnitToMove(player, command.Unit, contact.Position, world);
        }

        // Apply validated attack order
        if (world.TryGetCombatState(command.Unit, out WorldState.CombatState cs))
        {
            EnsureSecondaryAmmoInitialized(in attackerProfile, ref cs);
            cs.HasAttackOrder = true;
            cs.HasAttackGroundOrder = false;
            cs.AttackGroundTarget = default;
            cs.AttackGroundStructureId = default;
            cs.RocketSalvoRemaining = 0;
            cs.RocketSalvoCooldownTicks = 0;
            cs.RocketSalvoTarget = default;
            cs.TargetContactId = command.Target;
            cs.TargetEntityId = targetEntityId;
            cs.Status = hasClearShot ? AttackExecutionStatus.Aiming : (inRange ? AttackExecutionStatus.Obstructed : AttackExecutionStatus.OutOfRange);
            cs.PursuitDestination = (inRange && hasClearShot) ? Vector2.Zero : contact.Position;
            cs.LastPursuitRequestTick = -1;
            world.SetCombatState(command.Unit, cs);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Validates own-unit and own-weapon preconditions for an AttackGroundCommand at enqueue time
    /// without inspecting hidden enemy or unobserved structure state.
    /// </summary>
    public bool CanEnqueueAttackGround(int player, AttackGroundCommand command, WorldState world)
    {
        if (player < 1 || command.Sequence == 0)
            return false;

        if (!float.IsFinite(command.TargetPoint.X) ||
            !float.IsFinite(command.TargetPoint.Y) ||
            !float.IsFinite(command.TargetPoint.Z))
            return false;

        Vector2 target2D = new(command.TargetPoint.X, command.TargetPoint.Z);
        if (!world.Map.Contains(target2D))
            return false;

        if (!world.TryGetUnit(command.Unit, out UnitState attacker) || attacker.Owner != player ||
            world.IsContained(command.Unit) || world.IsCrashing(command.Unit) || world.IsSlung(command.Unit))
            return false;

        if (!_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile profile) ||
            profile.Weapon is null ||
            profile.Weapon.IsIndirectFire ||
            profile.Weapon.AirTargetsOnly)
            return false;

        if (!world.TryGetCombatState(command.Unit, out WorldState.CombatState cs))
            return false;

        EnsureSecondaryAmmoInitialized(in profile, ref cs);
        float enqueueDist = Vector2.Distance(attacker.Position, target2D);
        if (!TrySelectWeaponForAttackGround(in profile, in cs, command.TargetStructure != default, enqueueDist, out _, out _))
            return false;

        return true;
    }

    public bool TryOrderAttackGround(int player, AttackGroundCommand command, WorldState world)
    {
        if (player < 1 || command.Sequence == 0)
            return false;

        if (!float.IsFinite(command.TargetPoint.X) ||
            !float.IsFinite(command.TargetPoint.Y) ||
            !float.IsFinite(command.TargetPoint.Z))
            return false;

        Vector2 target2D = new(command.TargetPoint.X, command.TargetPoint.Z);
        if (!world.Map.Contains(target2D))
            return false;

        if (!world.TryGetUnit(command.Unit, out UnitState attacker) || attacker.Owner != player ||
            world.IsContained(command.Unit) || world.IsCrashing(command.Unit) || world.IsSlung(command.Unit))
            return false;

        if (!_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile profile) ||
            profile.Weapon is null ||
            profile.Weapon.IsIndirectFire ||
            profile.Weapon.AirTargetsOnly)
            return false;

        if (!world.TryGetCombatState(command.Unit, out WorldState.CombatState csCheck))
            return false;
        EnsureSecondaryAmmoInitialized(in profile, ref csCheck);
        float initialDist = Vector2.Distance(attacker.Position, target2D);
        if (!TrySelectWeaponForAttackGround(in profile, in csCheck, command.TargetStructure != default, initialDist, out _, out WeaponDefinition weapon))
            return false;

        Vector3 targetPoint = command.TargetPoint;
        StructureId targetStructure = command.TargetStructure;
        if (targetStructure != default)
        {
            // Weapons without structural damage cannot be ordered to demolish buildings
            if (weapon.StructuralDamage <= 0)
                return false;

            if (world.TryGetDestructibleStructure(targetStructure, out DestructibleStructureState st))
            {
                // Respect fog of war: only reject or clamp by what this player actually knows
                float knownMaxY = st.Max.Y;
                if (_detection.TryGetKnownStructure(player, targetStructure, out StructureObservation known))
                {
                    if (known.FloorsStanding == 0)
                        return false;
                    knownMaxY = StructureDestructionMath.ComputeCurrentHeight(
                        st.Min.Y,
                        st.Max.Y,
                        in st.Profile,
                        known.FloorsStanding);
                }

                targetPoint = new Vector3(
                    Math.Clamp(targetPoint.X, st.Min.X, st.Max.X),
                    Math.Clamp(targetPoint.Y, st.Min.Y + 0.25f, MathF.Max(st.Min.Y + 0.25f, knownMaxY - 0.1f)),
                    Math.Clamp(targetPoint.Z, st.Min.Z, st.Max.Z));
                target2D = new Vector2(targetPoint.X, targetPoint.Z);
            }
            else if (world.TryGetBridgeState(targetStructure, out BridgeRuntimeState brState))
            {
                if (_detection.TryGetKnownBridge(player, targetStructure, out BridgeObservation knownBr) &&
                    knownBr.State == BridgeDamageState.Destroyed)
                {
                    return false;
                }
                if (world.TryGetBridgeGeometry(targetStructure, out BridgeStructure bridge))
                {
                    Vector2 clamped2D = BridgeDestructionSystem.ClosestPointOnBridge2D(bridge, target2D);
                    targetPoint = new Vector3(clamped2D.X, bridge.GetHeight(clamped2D) + 0.15f, clamped2D.Y);
                    target2D = clamped2D;
                }
            }
            else if (!_geometry.TryGetStructureIndex(targetStructure, out _))
            {
                targetStructure = default;
            }
        }

        SyncSmokeContext();
        float dist = Vector2.Distance(attacker.Position, target2D);
        bool isGroundedAttackHeli = profile.HasSecondaryWeapons && world.IsAircraft(attacker.Id) && !world.IsAirborne(attacker.Id);
        bool withinWeaponDist = dist <= weapon.Range + RangeToleranceMargin && dist >= weapon.MinRange;
        bool inRange = !isGroundedAttackHeli && withinWeaponDist;
        bool hasClearShot = inRange && HasLineOfFireToPoint(attacker, weapon, targetPoint, targetStructure, world, out _, out _);

        if (inRange && hasClearShot)
        {
            if (attacker.Moving)
            {
                StopUnitMovement(attacker, world);
            }
        }
        else if (isGroundedAttackHeli && withinWeaponDist && _flight is not null &&
                 world.TryGetFlightState(attacker.Id, out WorldState.UnitFlightState fsAgTakeOff))
        {
            _flight.OrderHelicopter(world, new HelicopterCommand(0, _currentTick, command.Unit, HelicopterOrderKind.TakeOff, fsAgTakeOff.DesiredBand), _currentTick);
        }
        else
        {
            OrderUnitToMove(player, command.Unit, target2D, world);
        }

        if (!world.SetAttackGroundOrder(command.Unit, targetPoint, targetStructure))
            return false;

        if (world.TryGetCombatState(command.Unit, out WorldState.CombatState cs))
        {
            cs.Status = hasClearShot
                ? AttackExecutionStatus.Aiming
                : (inRange ? AttackExecutionStatus.Obstructed : AttackExecutionStatus.OutOfRange);
            cs.PursuitDestination = (inRange && hasClearShot) ? Vector2.Zero : target2D;
            cs.LastPursuitRequestTick = -1;
            world.SetCombatState(command.Unit, cs);
            return true;
        }

        return false;
    }

    private void SyncSmokeContext()
    {
        if (_detection.SmokeSystem is not null)
        {
            _detection.SmokeSystem.CopyActiveVolumesTo(_losContext);
        }
        else
        {
            _losContext.SetSmokeVolumes(null, 0);
        }

        if (_buildingDestruction is not null)
        {
            _buildingDestruction.CopyHeightOverridesTo(_losContext);
        }
        else
        {
            _losContext.SetStructureMaxYOverrides(null, 0);
        }
    }

    public void Update(WorldState world, int tick)
    {
        _currentTick = tick;
        ActiveAttackersCount = 0;
        _destroyedCount = 0;
        SyncSmokeContext();

        int unitCount = world.Count;

        // Step 1: Advance reload timers and resolve weapons fire / pursuit / auto-fire
        for (int i = 0; i < unitCount; i++)
        {
            UnitState attacker = world.GetUnitAt(i);
            if (world.IsContained(attacker.Id) || world.IsCrashing(attacker.Id) || world.IsSlung(attacker.Id)) continue;
            if (!_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile profile) ||
                profile.Weapon is null)
            {
                continue;
            }

            if (!world.TryGetCombatState(attacker.Id, out WorldState.CombatState cs))
                continue;

            WeaponDefinition weapon = profile.Weapon;
            bool secondaryInitializedNow = EnsureSecondaryAmmoInitialized(in profile, ref cs);

            // Tick-based reload decrement across primary and secondary weapon slots
            if (cs.ReloadTicksRemaining > 0)
            {
                cs.ReloadTicksRemaining--;
                if (weapon.IsIndirectFire)
                {
                    world.SetCombatState(attacker.Id, cs);
                }
            }
            if (cs.SecondaryReload1 > 0)
                cs.SecondaryReload1--;
            if (cs.SecondaryReload2 > 0)
                cs.SecondaryReload2--;

            if (secondaryInitializedNow)
                world.SetCombatState(attacker.Id, cs);

            if (weapon.IsIndirectFire)
            {
                continue;
            }

            // Step any active staggered air-to-ground rocket ripple salvo (UB-32A-24 / Hydra pods)
            if (cs.RocketSalvoRemaining > 0)
            {
                StepAirRocketSalvo(tick, attacker, in profile, ref cs, world);
            }

            // Grounded multi-weapon attack helicopters cannot fire air-to-ground ordnance until airborne
            if (profile.HasSecondaryWeapons && world.IsAircraft(attacker.Id) && !world.IsAirborne(attacker.Id))
            {
                if (cs.HasAttackOrder || cs.HasAttackGroundOrder)
                {
                    if (_flight is not null &&
                        world.TryGetFlightState(attacker.Id, out WorldState.UnitFlightState fsGround) &&
                        fsGround.Phase == FlightPhase.Ground)
                    {
                        _flight.OrderHelicopter(world, new HelicopterCommand(0, tick, attacker.Id, HelicopterOrderKind.TakeOff, fsGround.DesiredBand), tick);
                    }
                    cs.Status = AttackExecutionStatus.OutOfRange;
                }
                else
                {
                    cs.Status = AttackExecutionStatus.None;
                }
                world.SetCombatState(attacker.Id, cs);
                continue;
            }

            if (cs.HasAttackOrder)
            {
                ActiveAttackersCount++;

                SideContactTracker tracker = _detection.GetTracker(attacker.Owner);

                // Check 1: Has contact expired/removed?
                if (!tracker.TryGetContact(cs.TargetContactId, out ContactObservation contact))
                {
                    cs.HasAttackOrder = false;
                    cs.TargetContactId = default;
                    cs.TargetEntityId = default;
                    cs.Status = AttackExecutionStatus.None;
                    cs.PursuitDestination = Vector2.Zero;
                    cs.LastPursuitRequestTick = -1;
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }

                // Check 2: Is contact LastKnown?
                if (contact.State != ContactState.Current)
                {
                    TurnWeaponToward(ref cs, in profile, attacker.Moving, attacker.Position, contact.Position);
                    cs.Status = AttackExecutionStatus.TargetLost;
                    TryPursueTarget(tick, attacker, contact.Position, ref cs, world);
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }

                // Contact is Current: re-resolve bound entity
                if (!tracker.TryGetBoundEntity(cs.TargetContactId, out EntityId targetEntityId) ||
                    !world.TryGetUnit(targetEntityId, out UnitState targetUnit) ||
                    !world.AreHostile(attacker.Owner, targetUnit.Owner) ||
                    !CanAnyWeaponEngageTargetAltitude(profile, world, targetEntityId))
                {
                    cs.HasAttackOrder = false;
                    cs.TargetContactId = default;
                    cs.TargetEntityId = default;
                    cs.Status = AttackExecutionStatus.None;
                    cs.PursuitDestination = Vector2.Zero;
                    cs.LastPursuitRequestTick = -1;
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }

                cs.TargetEntityId = targetEntityId;
                TurnWeaponToward(ref cs, in profile, attacker.Moving, attacker.Position, targetUnit.Position);
                if (profile.HasSecondaryWeapons && world.IsAircraft(attacker.Id) && !attacker.Moving)
                {
                    TurnAirborneHullToward(ref cs, attacker.Position, targetUnit.Position);
                }

                float dist = Vector2.Distance(attacker.Position, targetUnit.Position);

                // Pick best weapon slot for this target (or single primary weapon for standard units)
                int activeSlot = 0;
                WeaponDefinition activeWeapon = weapon;
                bool hasEligibleInRange = TrySelectWeaponForTarget(
                    attacker, in profile, in cs, contact, targetUnit, dist,
                    isExplicitOrder: true, requireInRange: true, world,
                    out int selSlot, out WeaponDefinition selWeapon);
                if (hasEligibleInRange)
                {
                    activeSlot = selSlot;
                    activeWeapon = selWeapon;
                }
                else if (profile.HasSecondaryWeapons && !HasAnyAmmo(in cs, in profile))
                {
                    cs.Status = AttackExecutionStatus.NoAmmo;
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }

                // Check if within weapon range
                if (hasEligibleInRange &&
                    dist <= activeWeapon.Range + RangeToleranceMargin &&
                    (!activeWeapon.IsGuidedMissile || dist >= activeWeapon.MinRange))
                {
                    if (HasLineOfSightToTarget(attacker, activeWeapon, targetUnit, world, out Vector3 hitPoint, out Vector3 muzzlePos))
                    {
                        if (activeWeapon.IsGuidedMissile || WeaponPresentation.IsRotaryAutocannon(activeWeapon.PresentationId))
                        {
                            UpdateGuidedLauncherPitch(world, attacker.Id, muzzlePos, hitPoint);
                        }
                        // Within range and clear line of sight: stop moving and engage
                        if (attacker.Moving)
                        {
                            StopUnitMovement(attacker, world);
                            attacker = world.GetUnitAt(i);
                        }

                        cs.PursuitDestination = Vector2.Zero;
                        cs.LastPursuitRequestTick = -1;
                        cs.ActiveWeaponSlot = (byte)activeSlot;

                        if (GetSlotAmmo(in cs, activeSlot) <= 0)
                        {
                            cs.Status = AttackExecutionStatus.NoAmmo;
                            world.SetCombatState(attacker.Id, cs);
                            continue;
                        }

                        if (GetSlotReload(in cs, activeSlot) > 0 ||
                            (activeWeapon.IsAntiTankGuidedMissile && activeWeapon.GuidanceKind == MissileGuidanceKind.Optical &&
                             HasActiveOpticalMissileInFlight(world, attacker.Id)))
                        {
                            cs.Status = AttackExecutionStatus.Aiming;
                            world.SetCombatState(attacker.Id, cs);
                            continue;
                        }

                        bool aligned = (activeWeapon.IsAntiTankGuidedMissile || activeWeapon.IsUnguidedAirRocket) && world.IsAircraft(attacker.Id)
                            ? IsTurretAligned(cs.HullHeading, attacker.Position, targetUnit.Position)
                            : IsTurretAligned(cs.TurretYaw, attacker.Position, targetUnit.Position);
                        if (!aligned)
                        {
                            cs.Status = AttackExecutionStatus.Aiming;
                            world.SetCombatState(attacker.Id, cs);
                            continue;
                        }

                        float visibleShare = ComputeVisibleShare(attacker, targetUnit, world);
                        if (visibleShare <= 0f)
                        {
                            cs.Status = AttackExecutionStatus.Obstructed;
                            TryPursueTarget(tick, attacker, contact.Position, ref cs, world);
                            world.SetCombatState(attacker.Id, cs);
                            continue;
                        }

                        // Fire shot!
                        ExecuteShot(tick, attacker, activeWeapon, targetUnit, muzzlePos, hitPoint, ref cs, world, activeSlot);
                        continue;
                    }
                    else
                    {
                        // Obstructed line of sight: drive toward contact position
                        cs.Status = AttackExecutionStatus.Obstructed;
                        TryPursueTarget(tick, attacker, contact.Position, ref cs, world);
                        world.SetCombatState(attacker.Id, cs);
                        continue;
                    }
                }
                else
                {
                    // Out of range: drive toward contact position
                    cs.Status = AttackExecutionStatus.OutOfRange;
                    TryPursueTarget(tick, attacker, contact.Position, ref cs, world);
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }
            }
            else if (cs.HasAttackGroundOrder)
            {
                ActiveAttackersCount++;
                ProcessAttackGroundOrder(tick, i, attacker, profile, weapon, ref cs, world);
                continue;
            }
            else
            {
                // Unit has NO attack order: evaluate Auto-Fire
                SideContactTracker tracker = _detection.GetTracker(attacker.Owner);

                // Target retention
                bool targetRetained = false;
                Vector3 currentHitPoint = Vector3.Zero;
                Vector3 currentMuzzlePos = Vector3.Zero;
                ContactObservation retainedContact = default;
                int activeSlot = 0;
                WeaponDefinition activeWeapon = weapon;

                if (cs.Stance != FireStance.HoldFire && cs.TargetContactId.Value != 0 && cs.TargetEntityId.Value != 0)
                {
                    if (tracker.TryGetContact(cs.TargetContactId, out ContactObservation currentContact) &&
                        currentContact.State == ContactState.Current &&
                        tracker.TryGetBoundEntity(cs.TargetContactId, out EntityId boundId) &&
                        boundId.Value == cs.TargetEntityId.Value &&
                        world.TryGetUnit(cs.TargetEntityId, out UnitState currentTargetUnit) &&
                        world.AreHostile(attacker.Owner, currentTargetUnit.Owner) &&
                        (cs.Stance != FireStance.ReturnFire || (cs.LastTookFireAttacker.Value != 0 && cs.TargetEntityId.Value == cs.LastTookFireAttacker.Value)))
                    {
                        float retDist = Vector2.Distance(attacker.Position, currentTargetUnit.Position);
                        bool slotOk = profile.HasSecondaryWeapons
                            ? TrySelectWeaponForTarget(attacker, in profile, in cs, currentContact, currentTargetUnit, retDist, isExplicitOrder: false, requireInRange: true, world, out activeSlot, out activeWeapon)
                            : (CanEngageTargetAltitude(weapon, world, cs.TargetEntityId) &&
                               IsAllowedForAutoFire(weapon, currentContact.Classification) &&
                               retDist <= weapon.Range + RangeToleranceMargin &&
                               (!weapon.IsGuidedMissile || retDist >= weapon.MinRange) &&
                               CanPenetrateObservedContact(attacker.Position, weapon, currentContact, _combatCatalog));

                        if (slotOk && HasLineOfSightToTarget(attacker, activeWeapon, currentTargetUnit, world, out currentHitPoint, out currentMuzzlePos))
                        {
                            targetRetained = true;
                            retainedContact = currentContact;
                        }
                    }
                }
                if (!targetRetained && cs.TargetContactId.Value != 0)
                {
                    cs.TargetContactId = default;
                    cs.TargetEntityId = default;
                    cs.Status = AttackExecutionStatus.None;
                    cs.HasSwitchedTargetThisReload = false;
                }

                bool canAnyMoveFire = profile.HasSecondaryWeapons
                    ? (weapon.CanFireOnMove || (profile.GetWeaponSlot(1)?.CanFireOnMove == true) || (profile.GetWeaponSlot(2)?.CanFireOnMove == true))
                    : weapon.CanFireOnMove;
                if (cs.Stance == FireStance.HoldFire || (attacker.Moving && !canAnyMoveFire))
                {
                    // Units on HoldFire or with unstabilized weapons cannot fire while moving.
                    // A unit driving off keeps its gun on the target it was engaging while valid;
                    // otherwise the gun returns over the front.
                    if (targetRetained && world.TryGetUnit(cs.TargetEntityId, out UnitState watched))
                        TurnWeaponToward(ref cs, in profile, attacker.Moving, attacker.Position, watched.Position);
                    else
                        ReturnTurretToFront(ref cs, profile.TurretTraverseRate);
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }

                // Auto-fire target selection and threat/overkill-aware re-evaluation
                bool anySlotReady = profile.HasSecondaryWeapons
                    ? ((cs.ReloadTicksRemaining == 0 && cs.Ammunition > 0) ||
                       (cs.SecondaryReload1 == 0 && cs.SecondaryAmmo1 > 0) ||
                       (cs.SecondaryReload2 == 0 && cs.SecondaryAmmo2 > 0))
                    : (cs.ReloadTicksRemaining == 0 && cs.Ammunition > 0);
                bool shouldScan = !targetRetained
                    ? anySlotReady
                    : (anySlotReady && !cs.HasSwitchedTargetThisReload);

                if (!targetRetained && !shouldScan)
                {
                    ReturnTurretToFront(ref cs, profile.TurretTraverseRate);
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }

                if (shouldScan)
                {
                    float currentScore = float.NegativeInfinity;
                    if (targetRetained)
                    {
                        float retainedDist = Vector2.Distance(attacker.Position, retainedContact.Position);
                        currentScore = ComputeAutoFireTargetScore(
                            attacker, activeWeapon, in cs, retainedContact, cs.TargetEntityId, retainedDist, world);
                    }

                    float bestScore = targetRetained ? currentScore + AutoFireSwitchHysteresis : float.NegativeInfinity;
                    ContactId bestContactId = default;
                    EntityId bestEntityId = default;
                    Vector3 bestHit = Vector3.Zero;
                    Vector3 bestMuzzle = Vector3.Zero;
                    Vector2 bestCandidatePos = Vector2.Zero;
                    int bestSlotFound = activeSlot;
                    WeaponDefinition bestWeaponFound = activeWeapon;

                    ReadOnlySpan<ContactObservation> contacts = tracker.Contacts;
                    for (int c = 0; c < contacts.Length; c++)
                    {
                        ContactObservation candidate = contacts[c];
                        if (candidate.State != ContactState.Current)
                            continue;

                        if (targetRetained && candidate.Id == cs.TargetContactId)
                            continue;

                        if (!tracker.TryGetBoundEntity(candidate.Id, out EntityId candidateEntityId) ||
                            !world.TryGetUnit(candidateEntityId, out UnitState candidateUnit) ||
                            !world.AreHostile(attacker.Owner, candidateUnit.Owner))
                        {
                            continue;
                        }

                        if (cs.Stance == FireStance.ReturnFire && (cs.LastTookFireAttacker.Value == 0 || candidateEntityId.Value != cs.LastTookFireAttacker.Value))
                            continue;

                        float distToCandidate = Vector2.Distance(attacker.Position, candidateUnit.Position);
                        int candSlot = 0;
                        WeaponDefinition candWeapon = weapon;
                        if (profile.HasSecondaryWeapons)
                        {
                            if (!TrySelectWeaponForTarget(attacker, in profile, in cs, candidate, candidateUnit, distToCandidate, isExplicitOrder: false, requireInRange: true, world, out candSlot, out candWeapon))
                                continue;
                        }
                        else
                        {
                            if (!CanEngageTargetAltitude(weapon, world, candidateEntityId))
                                continue;
                            if (!IsAllowedForAutoFire(weapon, candidate.Classification))
                                continue;
                            if (distToCandidate > weapon.Range + RangeToleranceMargin)
                                continue;
                            if (weapon.IsGuidedMissile && distToCandidate < weapon.MinRange)
                                continue;
                            if (!CanPenetrateObservedContact(attacker.Position, weapon, candidate, _combatCatalog))
                                continue;
                        }

                        if (!HasLineOfSightToTarget(attacker, candWeapon, candidateUnit, world, out Vector3 candHit, out Vector3 candMuzzle))
                            continue;

                        if (ComputeVisibleShare(attacker, candidateUnit, world) <= 0f)
                            continue;

                        float score = ComputeAutoFireTargetScore(
                            attacker, candWeapon, in cs, candidate, candidateEntityId, distToCandidate, world);

                        bool isBetter = score > bestScore + 0.001f ||
                            (bestContactId.Value != 0 && MathF.Abs(score - bestScore) <= 0.001f && candidate.Id.Value < bestContactId.Value);

                        if (isBetter)
                        {
                            bestContactId = candidate.Id;
                            bestEntityId = candidateEntityId;
                            bestScore = score;
                            bestHit = candHit;
                            bestMuzzle = candMuzzle;
                            bestCandidatePos = candidateUnit.Position;
                            bestSlotFound = candSlot;
                            bestWeaponFound = candWeapon;
                        }
                    }

                    if (bestContactId.Value != 0)
                    {
                        if (targetRetained)
                        {
                            cs.HasSwitchedTargetThisReload = true;
                        }
                        cs.TargetContactId = bestContactId;
                        cs.TargetEntityId = bestEntityId;
                        cs.Status = AttackExecutionStatus.Aiming;
                        targetRetained = true;
                        currentHitPoint = bestHit;
                        currentMuzzlePos = bestMuzzle;
                        activeSlot = bestSlotFound;
                        activeWeapon = bestWeaponFound;
                        if (bestEntityId != cs.LastTargetEntityId)
                        {
                            cs.ConsecutiveShotsOnTarget = 0;
                            cs.LastTargetEntityId = bestEntityId;
                            cs.LastTargetPosition = bestCandidatePos;
                        }
                    }
                }

                if (targetRetained)
                {
                    ActiveAttackersCount++;
                    world.TryGetUnit(cs.TargetEntityId, out UnitState targetUnit);
                    TurnWeaponToward(ref cs, in profile, attacker.Moving, attacker.Position, targetUnit.Position);
                    if (profile.HasSecondaryWeapons && world.IsAircraft(attacker.Id) && !attacker.Moving)
                    {
                        TurnAirborneHullToward(ref cs, attacker.Position, targetUnit.Position);
                    }
                    if (activeWeapon.IsGuidedMissile || WeaponPresentation.IsRotaryAutocannon(activeWeapon.PresentationId))
                    {
                        UpdateGuidedLauncherPitch(world, attacker.Id, currentMuzzlePos, currentHitPoint);
                    }

                    cs.ActiveWeaponSlot = (byte)activeSlot;

                    if (GetSlotAmmo(in cs, activeSlot) <= 0)
                    {
                        cs.Status = AttackExecutionStatus.NoAmmo;
                        world.SetCombatState(attacker.Id, cs);
                        continue;
                    }

                    if (GetSlotReload(in cs, activeSlot) > 0 ||
                        (activeWeapon.IsAntiTankGuidedMissile && activeWeapon.GuidanceKind == MissileGuidanceKind.Optical &&
                         HasActiveOpticalMissileInFlight(world, attacker.Id)))
                    {
                        cs.Status = AttackExecutionStatus.Aiming;
                        world.SetCombatState(attacker.Id, cs);
                        continue;
                    }

                    bool aligned = (activeWeapon.IsAntiTankGuidedMissile || activeWeapon.IsUnguidedAirRocket) && world.IsAircraft(attacker.Id)
                        ? (attacker.Moving
                            ? MathF.Abs(ShorterArcDelta(cs.HullHeading, NormalizeYaw(MathF.Atan2(-(targetUnit.Position.X - attacker.Position.X), -(targetUnit.Position.Y - attacker.Position.Y))))) <= 0.45f
                            : IsTurretAligned(cs.HullHeading, attacker.Position, targetUnit.Position))
                        : IsTurretAligned(cs.TurretYaw, attacker.Position, targetUnit.Position);
                    if (!aligned)
                    {
                        cs.Status = AttackExecutionStatus.Aiming;
                        world.SetCombatState(attacker.Id, cs);
                        continue;
                    }

                    float visibleShare = ComputeVisibleShare(attacker, targetUnit, world);
                    if (visibleShare <= 0f)
                    {
                        cs.Status = AttackExecutionStatus.Obstructed;
                        world.SetCombatState(attacker.Id, cs);
                        continue;
                    }

                    // Fire auto-fire shot!
                    ExecuteShot(tick, attacker, activeWeapon, targetUnit, currentMuzzlePos, currentHitPoint, ref cs, world, activeSlot);
                    continue;
                }
                else
                {
                    ReturnTurretToFront(ref cs, profile.TurretTraverseRate);
                    if (weapon.IsGuidedMissile || WeaponPresentation.IsRotaryAutocannon(weapon.PresentationId))
                    {
                        UpdateGuidedLauncherPitch(world, attacker.Id, Vector3.Zero, null);
                    }
                    world.SetCombatState(attacker.Id, cs);
                    continue;
                }
            }
        }

        // Step 2: Deterministic destruction pass
        if (_destroyedCount > 0)
        {
            if (_destroyedCount > 1)
            {
                for (int i = 1; i < _destroyedCount; i++)
                {
                    EntityId key = _destroyedBuffer[i];
                    int j = i - 1;
                    while (j >= 0 && _destroyedBuffer[j].Value > key.Value)
                    {
                        _destroyedBuffer[j + 1] = _destroyedBuffer[j];
                        j--;
                    }
                    _destroyedBuffer[j + 1] = key;
                }
            }

            for (int d = 0; d < _destroyedCount; d++)
            {
                EntityId destroyedId = _destroyedBuffer[d];
                if (world.IsContainer(destroyedId) && world.GetPassengerCount(destroyedId) > 0)
                {
                    HandleContainerDestruction(destroyedId, world, tick);
                }
                world.RemoveUnit(destroyedId);
                _navigation?.ClearUnit(destroyedId);
                _detection.NotifyEntityDestroyed(destroyedId);

                // Cancel attack orders on any surviving units whose observable contact was retired
                for (int u = 0; u < world.Count; u++)
                {
                    UnitState survivor = world.GetUnitAt(u);
                    if (world.TryGetCombatState(survivor.Id, out WorldState.CombatState survivorCs) &&
                        survivorCs.TargetEntityId.Value != 0 &&
                        survivorCs.TargetEntityId.Value == destroyedId.Value)
                    {
                        SideContactTracker survivorTracker = _detection.GetTracker(survivor.Owner);
                        if (!survivorTracker.TryGetContact(survivorCs.TargetContactId, out _))
                        {
                            // Contact was observed and retired: clear order immediately
                            if (survivorCs.HasAttackOrder)
                            {
                                survivorCs.HasAttackOrder = false;
                                world.UpdateUnitNavigation(survivor.Id, survivor.Position, survivor.Position, false);
                                _navigation?.ClearUnit(survivor.Id);
                            }
                            survivorCs.TargetContactId = default;
                            survivorCs.TargetEntityId = default;
                            survivorCs.Status = AttackExecutionStatus.None;
                            survivorCs.PursuitDestination = Vector2.Zero;
                            survivorCs.LastPursuitRequestTick = -1;
                            world.SetCombatState(survivor.Id, survivorCs);
                        }
                        else
                        {
                            // Contact remains observable (e.g. LastKnown): retain uncertainty and do not leak
                            // death through public order state. Invalidate cached truth link.
                            survivorCs.TargetEntityId = default;
                            survivorCs.Status = AttackExecutionStatus.TargetLost;
                            world.SetCombatState(survivor.Id, survivorCs);
                        }
                    }
                }
            }
        }
    }

    private void ExecuteShot(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        UnitState targetUnit,
        Vector3 muzzlePos,
        Vector3 hitPoint,
        ref WorldState.CombatState cs,
        WorldState world,
        int weaponSlot = 0)
    {
        int slotAmmo = GetSlotAmmo(in cs, weaponSlot);
        if (slotAmmo <= 0)
        {
            cs.Status = AttackExecutionStatus.NoAmmo;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        if (weapon.IsUnguidedAirRocket)
        {
            ExecuteAirRocketSalvoStart(tick, attacker, weapon, hitPoint, ref cs, world, weaponSlot);
            return;
        }

        int burstRounds = Math.Max(1, weapon.RoundsPerBurst);
        int roundsFired = Math.Min(slotAmmo, burstRounds);
        if (roundsFired <= 0)
        {
            cs.Status = AttackExecutionStatus.NoAmmo;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        // 0. Visible share calculation from muzzle height
        float visibleShare = ComputeVisibleShare(attacker, targetUnit, world);
        if (visibleShare <= 0f)
        {
            return;
        }

        if (weapon.IsGuidedMissile)
        {
            ExecuteGuidedMissileLaunch(tick, attacker, weapon, targetUnit, muzzlePos, hitPoint, ref cs, world, weaponSlot);
            return;
        }

        ConsumeSlotAmmoAndStartReload(ref cs, weaponSlot, roundsFired, weapon.ReloadDurationTicks);
        cs.HasSwitchedTargetThisReload = false;
        cs.Status = AttackExecutionStatus.Aiming;
        world.RecordUnitFired(attacker.Id, tick);

        TotalShotsFired++;

        // 1. Ranging bonus calculation (no static ranging while firing on the move)
        bool isAttackerMoving = attacker.Moving;
        if (isAttackerMoving)
        {
            cs.ConsecutiveShotsOnTarget = 0;
        }
        else if (targetUnit.Id.Value != 0 && targetUnit.Id == cs.LastTargetEntityId)
        {
            float targetMovedDistance = Vector2.Distance(targetUnit.Position, cs.LastTargetPosition);
            if (targetMovedDistance > TargetMovedRangingResetDistance)
            {
                cs.ConsecutiveShotsOnTarget = 0;
            }
        }
        else
        {
            cs.ConsecutiveShotsOnTarget = 0;
        }

        int currentRangingCount = cs.ConsecutiveShotsOnTarget;

        // Advance ranging for next shot at this target only when firing stationary
        if (!isAttackerMoving)
        {
            cs.ConsecutiveShotsOnTarget++;
        }
        cs.LastTargetEntityId = targetUnit.Id;
        cs.LastTargetPosition = targetUnit.Position;
        if (_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile atkProfile) && !atkProfile.LeavesWreck)
        {
            Vector2 shotDir2D = targetUnit.Position - attacker.Position;
            if (shotDir2D.LengthSquared() >= 0.0001f)
            {
                float shotYaw = NormalizeYaw(MathF.Atan2(-shotDir2D.X, -shotDir2D.Y));
                cs.TurretYaw = shotYaw;
                cs.HullHeading = shotYaw;
            }
        }
        world.SetCombatState(attacker.Id, cs);

        // 2. Target movement check
        bool isTargetMoving = targetUnit.Moving;
        if (world.TryGetCombatState(targetUnit.Id, out WorldState.CombatState victimCs))
        {
            if (victimCs.LastMovedTick >= 0 && (tick - victimCs.LastMovedTick) <= TargetRecentlyMovedWindowTicks)
            {
                isTargetMoving = true;
            }
        }

        // 4. Hit probability calculation
        float shotDistance = Vector2.Distance(attacker.Position, targetUnit.Position);
        if (FirstShotTick < 0)
        {
            FirstShotTick = tick;
            FirstShotDistance = shotDistance;
        }

        bool sameGarrisonCqb = _garrison is not null &&
            _garrison.AreInSameGarrison(world, attacker.Id, targetUnit.Id, out _);
        float hitProb = CalculateHitProbability(
            weapon,
            shotDistance,
            visibleShare,
            isTargetMoving,
            currentRangingCount,
            isAttackerMoving);
        if (sameGarrisonCqb)
        {
            // Room-to-room cover, interior walls, and blind doorways reduce direct hit rate so indoor CQB
            // unfolds over several seconds of sustained bursts rather than instant point-blank deletion.
            hitProb *= _garrison!.GetCqbHitChanceMultiplier(world, attacker.Id, targetUnit.Id);
        }
        if (_geometry.IsPointInWater(attacker.Position, attacker.SupportSurface))
        {
            // Unstabilized hydrodynamic bobbing reduces weapon accuracy while swimming across water.
            hitProb = Math.Clamp(hitProb * 0.65f, MinHitProbability, MaxHitProbability);
        }

        // 5. Roll from combat random stream
        float roll = (float)CombatRandom.NextDouble();
        bool hits = roll < hitProb;

        UnitArmor targetArmor = default;
        float targetRadius = 1.0f;
        if (_combatCatalog.TryGetProfile(targetUnit.Definition, out UnitCombatProfile targetProfile))
        {
            targetArmor = targetProfile.Armor;
            if (targetProfile.Radius > 0f)
            {
                targetRadius = targetProfile.Radius;
            }
        }

        Vector3 impactPoint;
        HitResult hitResult;
        bool isDestroyed = false;

        if (hits)
        {
            impactPoint = hitPoint;
            float targetHullHeading = 0f;
            if (world.TryGetCombatState(targetUnit.Id, out victimCs))
            {
                targetHullHeading = victimCs.HullHeading;
            }

            ArmorSide hitSide = DetermineHitSide(attacker.Position, targetUnit.Position, targetHullHeading, targetArmor);
            float armorThickness = GetArmorThickness(targetArmor, hitSide);
            float penetration = weapon.GetPenetrationAt(shotDistance);
            bool penetrates = penetration > armorThickness;

            if (penetrates)
            {
                int rawDamage = Math.Max(1, (weapon.Damage * roundsFired) / burstRounds);
                float coverMult = _garrison is not null
                    ? (_garrison.AreInSameGarrison(world, attacker.Id, targetUnit.Id, out _)
                        ? _garrison.GetCqbDamageMultiplier(world, attacker.Id, targetUnit.Id)
                        : _garrison.GetIncomingCoverDamageMultiplier(world, targetUnit.Id))
                    : 1.0f;
                int damageToApply = Math.Max(1, (int)MathF.Round(rawDamage * coverMult));
                world.ApplyDamage(targetUnit.Id, damageToApply, out isDestroyed);
                TotalDamageApplied += damageToApply;
                hitResult = HitResult.Penetrated;
            }
            else
            {
                hitResult = HitResult.Deflected;
            }
        }
        else
        {
            // Miss: for room-to-room CQB keep impact on the contested floor; otherwise compute dispersed outdoor point
            if (_garrison is not null && _garrison.AreInSameGarrison(world, attacker.Id, targetUnit.Id, out _))
            {
                impactPoint = hitPoint;
            }
            else
            {
                impactPoint = CalculateMissImpactPoint(
                    muzzlePos,
                    attacker.Position,
                    targetUnit.Position,
                    targetRadius,
                    weapon,
                    targetUnit.SupportSurface,
                    world.GetUnitAltitude(targetUnit.Id),
                    hitPoint,
                    isAttackerMoving);
            }
            hitResult = HitResult.Miss;
        }

        // Record TookFire attribution in server memory for ReturnFire stance
        if (world.TryGetCombatState(targetUnit.Id, out victimCs))
        {
            victimCs.LastTookFireAttacker = attacker.Id;
            victimCs.LastTookFireTick = tick;
            world.SetCombatState(targetUnit.Id, victimCs);
        }

        // Record knowledge-filtered ShotFired / TookFire presentation event
        RecordShotEvent(
            tick,
            weapon.PresentationId,
            attacker.Id,
            attacker.Owner,
            muzzlePos,
            targetUnit.Id,
            targetUnit.Owner,
            impactPoint,
            hitResult);

        if (weapon.IsAntiTankRocket && weapon.SplashRadius > 0f)
        {
            ApplyDirectFireSplashDamage(
                tick,
                attacker,
                weapon,
                impactPoint,
                hits ? targetUnit.Id : default,
                shotDistance,
                world);
        }

        if (isDestroyed)
        {
            if (_flight is not null &&
                _flight.TryBeginCrash(world, targetUnit.Id, attacker.Id, attacker.Definition, attacker.Owner, shotDistance))
            {
                return;
            }

            bool alreadyDestroyed = false;
            for (int d = 0; d < _destroyedCount; d++)
            {
                if (_destroyedBuffer[d].Value == targetUnit.Id.Value)
                {
                    alreadyDestroyed = true;
                    break;
                }
            }

            if (!alreadyDestroyed)
            {
                TotalUnitsDestroyed++;
                bool leavesWreck = true;
                if (_combatCatalog is not null && _combatCatalog.TryGetProfile(targetUnit.Definition, out UnitCombatProfile victimProfile))
                {
                    leavesWreck = victimProfile.LeavesWreck;
                }

                WreckState wreck = default;
                if (leavesWreck)
                {
                    wreck = world.AddWreck(
                        targetUnit.Definition,
                        targetUnit.Position,
                        targetUnit.SupportSurface,
                        victimCs.HullHeading,
                        victimCs.TurretYaw,
                        tick,
                        targetUnit.Owner);
                }

                RecordDestroyedEvent(
                    tick,
                    targetUnit.Definition,
                    targetUnit.Id,
                    targetUnit.Owner,
                    targetUnit.Position,
                    targetUnit.SupportSurface,
                    wreck.Id);

                if (leavesWreck)
                {
                    _detection.NotifyWreckCreated(wreck, targetUnit.Owner, targetUnit.Id);
                }

                if (_destroyedCount < _destroyedBuffer.Length)
                {
                    _destroyedBuffer[_destroyedCount++] = targetUnit.Id;
                }

                if (_killCount < _kills.Length)
                {
                    _kills[_killCount++] = new CombatKillRecord(
                        tick,
                        attacker.Id,
                        attacker.Definition,
                        attacker.Owner,
                        targetUnit.Id,
                        targetUnit.Definition,
                        targetUnit.Owner,
                        shotDistance);
                }
            }
        }
    }

    public const int DefaultContainerDestructionDamage = 50;

    public void DestroyUnit(EntityId unitId, WorldState world, int tick)
    {
        if (!world.TryGetUnit(unitId, out UnitState u)) return;
        bool leavesWreck = true;
        if (_combatCatalog is not null && _combatCatalog.TryGetProfile(u.Definition, out UnitCombatProfile victimProfile))
        {
            leavesWreck = victimProfile.LeavesWreck;
        }

        world.TryGetCombatState(u.Id, out WorldState.CombatState cs);
        WreckState wreck = default;
        if (leavesWreck)
        {
            wreck = world.AddWreck(
                u.Definition,
                u.Position,
                u.SupportSurface,
                cs.HullHeading,
                cs.TurretYaw,
                tick,
                u.Owner);
            _detection.NotifyWreckCreated(wreck, u.Owner, u.Id);
        }

        RecordDestroyedEvent(
            tick,
            u.Definition,
            u.Id,
            u.Owner,
            u.Position,
            u.SupportSurface,
            wreck.Id);

        if (world.IsContainer(unitId) && world.GetPassengerCount(unitId) > 0)
        {
            HandleContainerDestruction(unitId, world, tick);
        }
        world.RemoveUnit(unitId);
        _navigation?.ClearUnit(unitId);
        _detection.NotifyEntityDestroyed(unitId);

        for (int i = 0; i < world.Count; i++)
        {
            UnitState survivor = world.GetUnitAt(i);
            if (world.TryGetCombatState(survivor.Id, out WorldState.CombatState survivorCs) &&
                survivorCs.TargetEntityId.Value != 0 &&
                survivorCs.TargetEntityId.Value == unitId.Value)
            {
                if (survivorCs.HasAttackOrder)
                {
                    survivorCs = survivorCs with
                    {
                        HasAttackOrder = false,
                        TargetEntityId = default,
                        TargetContactId = default
                    };
                    world.UpdateUnitNavigation(survivor.Id, survivor.Position, survivor.Position, false);
                    _navigation?.ClearUnit(survivor.Id);
                }
                else
                {
                    survivorCs = survivorCs with
                    {
                        TargetEntityId = default,
                        TargetContactId = default
                    };
                }
                world.SetCombatState(survivor.Id, survivorCs);
            }
        }
    }

    public void ResolveHelicopterCrashImpact(
        WorldState world,
        int tick,
        EntityId unitId,
        ushort definition,
        int owner,
        Vector2 impactPosition,
        float heading,
        in FlightProfile profile,
        in WorldState.UnitFlightState flightState)
    {
        if (!world.TryGetUnit(unitId, out UnitState u))
            return;

        TotalUnitsDestroyed++;
        bool leavesWreck = true;
        if (_combatCatalog is not null && _combatCatalog.TryGetProfile(definition, out UnitCombatProfile victimProfile))
        {
            leavesWreck = victimProfile.LeavesWreck;
        }

        WreckState wreck = default;
        if (leavesWreck)
        {
            wreck = world.AddWreck(
                definition,
                impactPosition,
                supportSurface: 0,
                heading,
                turretYaw: 0f,
                tick,
                owner);
            _detection.NotifyWreckCreated(wreck, owner, unitId);
        }

        RecordDestroyedEvent(
            tick,
            definition,
            unitId,
            owner,
            impactPosition,
            targetSupportSurface: 0,
            wreck.Id);

        if (flightState.CrashKillerId.Value != 0 && _killCount < _kills.Length)
        {
            _kills[_killCount++] = new CombatKillRecord(
                tick,
                flightState.CrashKillerId,
                flightState.CrashKillerDefinition,
                flightState.CrashKillerOwner,
                unitId,
                definition,
                owner,
                flightState.CrashShotDistance);
        }

        if (world.IsContainer(unitId) && world.GetPassengerCount(unitId) > 0)
        {
            int crashPassengerDamage = Math.Max(200, profile.CrashSplashDamage * 3);
            HandleContainerDestruction(unitId, world, tick, damageOverride: crashPassengerDamage);
        }

        // Destroy any externally slung cargo vehicle on crash impact
        if (flightState.SlingLoadId != default && world.TryGetUnit(flightState.SlingLoadId, out UnitState slungUnit))
        {
            float slungHeading = world.TryGetCombatState(slungUnit.Id, out WorldState.CombatState slungCs) ? slungCs.HullHeading : heading;
            float slungTurret = slungCs.TurretYaw;
            world.AddWreck(slungUnit.Definition, impactPosition, 0, slungHeading, slungTurret, tick, slungUnit.Owner);
            if (world.IsContainer(slungUnit.Id) && world.GetPassengerCount(slungUnit.Id) > 0)
            {
                HandleContainerDestruction(slungUnit.Id, world, tick, damageOverride: 200);
            }
            _navigation?.ClearUnit(slungUnit.Id);
            world.RemoveUnit(slungUnit.Id);
            TotalUnitsDestroyed++;
        }

        // Apply crash explosion splash damage to nearby ground units
        int splashKilledCount = 0;
        if (profile.CrashSplashRadius > 0f && profile.CrashSplashDamage > 0)
        {
            float radiusSq = profile.CrashSplashRadius * profile.CrashSplashRadius;
            for (int i = 0; i < world.Count; i++)
            {
                UnitState candidate = world.GetUnitAt(i);
                if (candidate.Id == unitId || world.IsContained(candidate.Id) || world.IsAirborne(candidate.Id))
                    continue;

                float distSq = Vector2.DistanceSquared(impactPosition, candidate.Position);
                if (distSq > radiusSq)
                    continue;

                float dist = MathF.Sqrt(distSq);
                float falloff = Math.Clamp(1f - (dist / profile.CrashSplashRadius) * 0.65f, 0.35f, 1f);
                int splashDamage = Math.Max(1, (int)MathF.Round(profile.CrashSplashDamage * falloff));
                world.ApplyDamage(candidate.Id, splashDamage, out bool killed);
                TotalDamageApplied += splashDamage;
                if (killed && splashKilledCount < _crashSplashKilledBuffer.Length)
                {
                    _crashSplashKilledBuffer[splashKilledCount++] = candidate.Id;
                }
            }
        }

        world.RemoveUnit(unitId);
        _navigation?.ClearUnit(unitId);
        _detection.NotifyEntityDestroyed(unitId);

        for (int i = 0; i < world.Count; i++)
        {
            UnitState survivor = world.GetUnitAt(i);
            if (world.TryGetCombatState(survivor.Id, out WorldState.CombatState survivorCs) &&
                survivorCs.TargetEntityId.Value != 0 &&
                survivorCs.TargetEntityId.Value == unitId.Value)
            {
                if (survivorCs.HasAttackOrder)
                {
                    survivorCs = survivorCs with
                    {
                        HasAttackOrder = false,
                        TargetEntityId = default,
                        TargetContactId = default
                    };
                    StopUnitMovement(survivor, world);
                }
                else
                {
                    survivorCs = survivorCs with
                    {
                        TargetEntityId = default,
                        TargetContactId = default
                    };
                }
                world.SetCombatState(survivor.Id, survivorCs);
            }
        }

        for (int k = 0; k < splashKilledCount; k++)
        {
            if (world.TryGetUnit(_crashSplashKilledBuffer[k], out _))
            {
                TotalUnitsDestroyed++;
                DestroyUnit(_crashSplashKilledBuffer[k], world, tick);
            }
        }
    }

    private static void UpdateGuidedLauncherPitch(
        WorldState world,
        EntityId unitId,
        Vector3 muzzlePos,
        Vector3? targetPos)
    {
        if (!world.TryGetArtilleryState(unitId, out WorldState.UnitArtilleryState art))
            return;

        // Idle alert search pitch (+12 deg) when no air target is tracked; otherwise aim at target
        const float minPitchRad = -5f * MathF.PI / 180f;
        const float maxPitchRad = 80f * MathF.PI / 180f;
        const float idlePitchRad = 12f * MathF.PI / 180f;
        const float maxStepRad = (55f * MathF.PI / 180f) * Simulation.TickSeconds;

        float desiredPitch = idlePitchRad;
        if (targetPos.HasValue)
        {
            Vector3 delta = targetPos.Value - muzzlePos;
            float horizDist = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
            if (horizDist > 0.5f)
            {
                desiredPitch = Math.Clamp(MathF.Atan2(delta.Y, horizDist), minPitchRad, maxPitchRad);
            }
        }

        float diff = desiredPitch - art.GunPitchRad;
        float nextPitch = MathF.Abs(diff) <= maxStepRad
            ? desiredPitch
            : art.GunPitchRad + MathF.Sign(diff) * maxStepRad;

        if (MathF.Abs(nextPitch - art.GunPitchRad) > 1e-5f)
        {
            art.GunPitchRad = nextPitch;
            world.SetArtilleryState(unitId, art);
        }
    }

    private void ExecuteGuidedMissileLaunch(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        UnitState targetUnit,
        Vector3 muzzlePos,
        Vector3 hitPoint,
        ref WorldState.CombatState cs,
        WorldState world,
        int weaponSlot = 0)
    {
        ConsumeSlotAmmoAndStartReload(ref cs, weaponSlot, 1, weapon.ReloadDurationTicks);
        cs.HasSwitchedTargetThisReload = false;
        cs.Status = AttackExecutionStatus.Aiming;
        cs.LastTargetEntityId = targetUnit.Id;
        cs.LastTargetPosition = targetUnit.Position;
        if (_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile atkProfile) && !atkProfile.LeavesWreck)
        {
            Vector2 shotDir2D = targetUnit.Position - attacker.Position;
            if (shotDir2D.LengthSquared() >= 0.0001f)
            {
                float shotYaw = NormalizeYaw(MathF.Atan2(-shotDir2D.X, -shotDir2D.Y));
                cs.TurretYaw = shotYaw;
                cs.HullHeading = shotYaw;
            }
        }
        byte sideToggle = cs.RocketSalvoPodToggle;
        cs.RocketSalvoPodToggle = (byte)(sideToggle == 0 ? 1 : 0);
        world.SetCombatState(attacker.Id, cs);
        world.RecordUnitFired(attacker.Id, tick);

        TotalShotsFired++;
        float shotDistance = Vector2.Distance(attacker.Position, targetUnit.Position);
        if (FirstShotTick < 0)
        {
            FirstShotTick = tick;
            FirstShotDistance = shotDistance;
        }

        Vector3 launchOrigin;
        if (weapon.IsAntiTankGuidedMissile && world.IsAircraft(attacker.Id))
        {
            // Launch alternating left/right wingtip ATGM rails cleanly along hull orientation
            float lateralSign = sideToggle == 0 ? -1f : 1f;
            float rightX = MathF.Cos(cs.HullHeading);
            float rightZ = -MathF.Sin(cs.HullHeading);
            launchOrigin = muzzlePos + new Vector3(rightX * (3.2f * lateralSign), -0.35f, rightZ * (3.2f * lateralSign));
        }
        else
        {
            // Launch cleanly above the Strela-10 / Chaparral canister rack toward the target
            launchOrigin = muzzlePos + new Vector3(0f, 1.35f, 0f);
        }
        Vector3 toTarget = hitPoint - launchOrigin;
        float dist3D = toTarget.Length();
        Vector3 launchDir = dist3D > 0.1f ? toTarget / dist3D : new Vector3(-MathF.Sin(cs.HullHeading), -0.05f, -MathF.Cos(cs.HullHeading));
        launchDir = Vector3.Normalize(launchDir);

        float speed = weapon.ProjectileSpeed > 1f ? weapon.ProjectileSpeed : 135f;
        float maxTurnRad = (weapon.MissileMaxTurnRateDegPerSec > 0f ? weapon.MissileMaxTurnRateDegPerSec : 52f) * MathF.PI / 180f;
        float fuzeRadius = weapon.MissileProximityFuzeRadius > 0.5f ? weapon.MissileProximityFuzeRadius : 11f;
        int maxFlightTicks = weapon.MissileMaxFlightTicks > 0 ? weapon.MissileMaxFlightTicks : 320;
        int motorBurnTicks = weapon.MissileMotorBurnTicks > 0 ? weapon.MissileMotorBurnTicks : 150;

        GuidedMissileState missile = new()
        {
            Owner = attacker.Owner,
            ShooterId = attacker.Id,
            ShooterDefinition = attacker.Definition,
            TargetId = targetUnit.Id,
            PresentationId = weapon.PresentationId,
            Guidance = weapon.GuidanceKind != MissileGuidanceKind.None ? weapon.GuidanceKind : MissileGuidanceKind.Infrared,
            Position = launchOrigin,
            Velocity = launchDir * speed,
            Speed = speed,
            MaxTurnRateRadPerSec = maxTurnRad,
            Damage = weapon.Damage,
            SplashRadius = weapon.SplashRadius,
            ProximityFuzeRadius = fuzeRadius,
            IrCountermeasureResistance = Math.Clamp(weapon.IrCountermeasureResistance, 0f, 1f),
            LaunchedTick = tick,
            MaxFlightTicks = maxFlightTicks,
            MotorBurnTicks = motorBurnTicks,
            Decoyed = false,
            DecoyTargetPos = Vector3.Zero,
            FlareEvaluatedBurstTick = -10000,
            Penetration = weapon.GetPenetrationAt(shotDistance),
            StructuralDamage = weapon.StructuralDamage
        };

        if (world.TryAddGuidedMissile(missile, out _))
        {
            RecordMissileLaunchedEvent(
                tick,
                weapon.PresentationId,
                attacker.Id,
                attacker.Owner,
                targetUnit.Id,
                targetUnit.Owner,
                launchOrigin,
                hitPoint);
        }
    }

    private void ExecuteAirRocketSalvoStart(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        Vector3 targetPoint,
        ref WorldState.CombatState cs,
        WorldState world,
        int weaponSlot)
    {
        int avail = GetSlotAmmo(in cs, weaponSlot);
        int salvo = Math.Min(avail, Math.Max(1, weapon.SalvoCount));
        if (salvo <= 0)
        {
            cs.Status = AttackExecutionStatus.NoAmmo;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        // Fire first rocket immediately and queue remaining ripple rockets across subsequent ticks
        ConsumeSlotAmmoAndStartReload(ref cs, weaponSlot, 1, weapon.ReloadDurationTicks);
        cs.HasSwitchedTargetThisReload = false;
        cs.Status = AttackExecutionStatus.Aiming;
        cs.RocketSalvoRemaining = salvo - 1;
        cs.RocketSalvoCooldownTicks = Math.Max(1, weapon.SalvoIntervalTicks);
        cs.RocketSalvoTarget = targetPoint;
        world.RecordUnitFired(attacker.Id, tick);

        FireSingleAirRocket(tick, attacker, weapon, targetPoint, ref cs, world);
        world.SetCombatState(attacker.Id, cs);
    }

    private void ExecuteAttackGroundMissileLaunch(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        Vector3 muzzlePos,
        Vector3 impactPoint,
        StructureId targetStructure,
        ref WorldState.CombatState cs,
        WorldState world,
        int weaponSlot)
    {
        ConsumeSlotAmmoAndStartReload(ref cs, weaponSlot, 1, weapon.ReloadDurationTicks);
        cs.HasSwitchedTargetThisReload = false;
        cs.Status = GetSlotAmmo(in cs, weaponSlot) <= 0 ? AttackExecutionStatus.NoAmmo : AttackExecutionStatus.Aiming;
        byte sideToggle = cs.RocketSalvoPodToggle;
        cs.RocketSalvoPodToggle = (byte)(sideToggle == 0 ? 1 : 0);
        world.SetCombatState(attacker.Id, cs);
        world.RecordUnitFired(attacker.Id, tick);

        TotalShotsFired++;
        float shotDistance = Vector2.Distance(attacker.Position, new Vector2(impactPoint.X, impactPoint.Z));
        if (FirstShotTick < 0)
        {
            FirstShotTick = tick;
            FirstShotDistance = shotDistance;
        }

        Vector3 launchOrigin;
        if (weapon.IsAntiTankGuidedMissile && world.IsAircraft(attacker.Id))
        {
            float lateralSign = sideToggle == 0 ? -1f : 1f;
            float rightX = MathF.Cos(cs.HullHeading);
            float rightZ = -MathF.Sin(cs.HullHeading);
            launchOrigin = muzzlePos + new Vector3(rightX * (3.2f * lateralSign), -0.35f, rightZ * (3.2f * lateralSign));
        }
        else
        {
            launchOrigin = muzzlePos + new Vector3(0f, 1.35f, 0f);
        }

        Vector3 toTarget = impactPoint - launchOrigin;
        float dist3D = toTarget.Length();
        Vector3 launchDir = dist3D > 0.1f ? toTarget / dist3D : new Vector3(-MathF.Sin(cs.HullHeading), -0.05f, -MathF.Cos(cs.HullHeading));
        launchDir = Vector3.Normalize(launchDir);

        float speed = weapon.ProjectileSpeed > 1f ? weapon.ProjectileSpeed : 135f;
        float maxTurnRad = (weapon.MissileMaxTurnRateDegPerSec > 0f ? weapon.MissileMaxTurnRateDegPerSec : 52f) * MathF.PI / 180f;
        float fuzeRadius = weapon.MissileProximityFuzeRadius > 0.5f ? weapon.MissileProximityFuzeRadius : 2.5f;
        int maxFlightTicks = weapon.MissileMaxFlightTicks > 0 ? weapon.MissileMaxFlightTicks : 320;
        int motorBurnTicks = weapon.MissileMotorBurnTicks > 0 ? weapon.MissileMotorBurnTicks : 150;

        GuidedMissileState missile = new()
        {
            Owner = attacker.Owner,
            ShooterId = attacker.Id,
            ShooterDefinition = attacker.Definition,
            TargetId = default,
            TargetStructureId = targetStructure,
            StaticTargetPos = impactPoint,
            PresentationId = weapon.PresentationId,
            Guidance = weapon.GuidanceKind != MissileGuidanceKind.None ? weapon.GuidanceKind : MissileGuidanceKind.Optical,
            Position = launchOrigin,
            Velocity = launchDir * speed,
            Speed = speed,
            MaxTurnRateRadPerSec = maxTurnRad,
            Damage = weapon.Damage,
            SplashRadius = weapon.SplashRadius,
            ProximityFuzeRadius = fuzeRadius,
            IrCountermeasureResistance = Math.Clamp(weapon.IrCountermeasureResistance, 0f, 1f),
            LaunchedTick = tick,
            MaxFlightTicks = maxFlightTicks,
            MotorBurnTicks = motorBurnTicks,
            Decoyed = false,
            DecoyTargetPos = Vector3.Zero,
            FlareEvaluatedBurstTick = -10000,
            Penetration = weapon.GetPenetrationAt(shotDistance),
            StructuralDamage = weapon.StructuralDamage
        };

        if (world.TryAddGuidedMissile(missile, out _))
        {
            RecordMissileLaunchedEvent(
                tick,
                weapon.PresentationId,
                attacker.Id,
                attacker.Owner,
                default,
                0,
                launchOrigin,
                impactPoint);
        }
    }

    private void StepAirRocketSalvo(
        int tick,
        UnitState attacker,
        in UnitCombatProfile profile,
        ref WorldState.CombatState cs,
        WorldState world)
    {
        if (cs.Stance == FireStance.HoldFire ||
            world.IsCrashing(attacker.Id) ||
            (world.IsAircraft(attacker.Id) && !world.IsAirborne(attacker.Id)))
        {
            cs.RocketSalvoRemaining = 0;
            cs.RocketSalvoCooldownTicks = 0;
            cs.RocketSalvoTarget = default;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        if (cs.RocketSalvoCooldownTicks > 0)
        {
            cs.RocketSalvoCooldownTicks--;
            if (cs.RocketSalvoCooldownTicks > 0)
            {
                world.SetCombatState(attacker.Id, cs);
                return;
            }
        }

        int rocketSlot = -1;
        WeaponDefinition? rocketWeapon = null;
        for (int s = 0; s < profile.WeaponSlotCount; s++)
        {
            WeaponDefinition? w = profile.GetWeaponSlot(s);
            if (w is not null && w.IsUnguidedAirRocket)
            {
                rocketSlot = s;
                rocketWeapon = w;
                break;
            }
        }

        if (rocketWeapon is null || GetSlotAmmo(in cs, rocketSlot) <= 0)
        {
            cs.RocketSalvoRemaining = 0;
            cs.RocketSalvoCooldownTicks = 0;
            cs.RocketSalvoTarget = default;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        // Unguided rockets always fire at the snapshot ground aim point captured at salvo start
        // (never peeks hidden TargetEntityId position) and abort if out of range or forward firing arc.
        Vector3 aimPt = cs.RocketSalvoTarget;
        Vector2 aim2D = new(aimPt.X, aimPt.Z);
        float aimDist = Vector2.Distance(attacker.Position, aim2D);
        float desiredYaw = NormalizeYaw(MathF.Atan2(-(aim2D.X - attacker.Position.X), -(aim2D.Y - attacker.Position.Y)));
        bool withinArc = MathF.Abs(ShorterArcDelta(cs.HullHeading, desiredYaw)) <= 0.55f;
        if (aimDist < rocketWeapon.MinRange || aimDist > rocketWeapon.Range + RangeToleranceMargin || !withinArc)
        {
            cs.RocketSalvoRemaining = 0;
            cs.RocketSalvoCooldownTicks = 0;
            cs.RocketSalvoTarget = default;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        // Consume 1 rocket without resetting the main salvo reload cooldown
        switch (rocketSlot)
        {
            case 0: cs.Ammunition = Math.Max(0, cs.Ammunition - 1); break;
            case 1: cs.SecondaryAmmo1 = Math.Max(0, cs.SecondaryAmmo1 - 1); break;
            case 2: cs.SecondaryAmmo2 = Math.Max(0, cs.SecondaryAmmo2 - 1); break;
        }
        cs.RocketSalvoRemaining--;
        cs.RocketSalvoCooldownTicks = cs.RocketSalvoRemaining > 0 ? Math.Max(1, rocketWeapon.SalvoIntervalTicks) : 0;
        if (cs.RocketSalvoRemaining == 0)
        {
            cs.RocketSalvoTarget = default;
        }
        world.RecordUnitFired(attacker.Id, tick);

        FireSingleAirRocket(tick, attacker, rocketWeapon, aimPt, ref cs, world);
        world.SetCombatState(attacker.Id, cs);
    }

    private void FireSingleAirRocket(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        Vector3 aimTarget,
        ref WorldState.CombatState cs,
        WorldState world)
    {
        float u = (float)CombatRandom.NextDouble();
        float radialFactor = 0.45f * (MathF.Sqrt(u) + u);
        float dispRadius = weapon.DispersionRadius > 0.5f ? weapon.DispersionRadius : 10f;
        if (attacker.Moving)
            dispRadius *= 1.25f;
        float radius = dispRadius * radialFactor;
        float angle = (float)(CombatRandom.NextDouble() * Math.Tau);

        float margin = MathF.Min(2f, MathF.Min(world.Map.Width, world.Map.Depth) * 0.1f);
        Vector2 impact2D = new(
            Math.Clamp(aimTarget.X + MathF.Cos(angle) * radius, margin, MathF.Max(margin, world.Map.Width - margin)),
            Math.Clamp(aimTarget.Z + MathF.Sin(angle) * radius, margin, MathF.Max(margin, world.Map.Depth - margin)));
        float impactY = _geometry.GetSurfaceHeight(impact2D, supportSurface: 0);
        Vector3 target3D = new(impact2D.X, impactY, impact2D.Y);

        // Alternate port/starboard wing pod launch position
        float lateralSign = cs.RocketSalvoPodToggle == 0 ? -1f : 1f;
        cs.RocketSalvoPodToggle = (byte)(cs.RocketSalvoPodToggle == 0 ? 1 : 0);
        float rightX = MathF.Cos(cs.HullHeading);
        float rightZ = -MathF.Sin(cs.HullHeading);
        float launchGroundY = world.GetSurfaceHeight(_geometry, attacker.Position, attacker.SupportSurface);
        float alt = world.GetUnitAltitude(attacker.Id);
        Vector3 origin3D = new(
            attacker.Position.X + rightX * (1.95f * lateralSign),
            launchGroundY + alt + weapon.MuzzleHeight,
            attacker.Position.Y + rightZ * (1.95f * lateralSign));

        ArtilleryBallistics.ComputeDirectRocketTrajectory(origin3D, target3D, weapon.ProjectileSpeed, out int flightTicks, out _);

        RocketProjectileState projectile = new(
            attacker.Id,
            attacker.Definition,
            attacker.Owner,
            weapon.PresentationId,
            origin3D,
            target3D,
            tick,
            tick + flightTicks,
            weapon.Damage,
            weapon.SplashRadius,
            weapon.GetPenetrationAt(Vector2.Distance(attacker.Position, impact2D)),
            weapon.StructuralDamage);

        if (world.TryAddArtilleryProjectile(in projectile))
        {
            TotalShotsFired++;
            if (FirstShotTick < 0)
            {
                FirstShotTick = tick;
                FirstShotDistance = Vector2.Distance(attacker.Position, impact2D);
            }
            RecordRocketLaunchedEvent(tick, weapon.PresentationId, attacker.Id, attacker.Owner, origin3D, target3D);
        }
    }

    private void RecordMissileLaunchedEvent(
        int tick,
        ushort presentationId,
        EntityId shooterId,
        int shooterOwner,
        EntityId targetId,
        int targetOwner,
        Vector3 origin,
        Vector3 target)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == shooterOwner)
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.MissileLaunched,
                    presentationId,
                    origin,
                    target,
                    shooterId,
                    HitResult.None);
                AppendEvent(p, ev);
            }
            else if (_detection.IsEntityObservedBy(p, shooterId))
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.MissileLaunched,
                    presentationId,
                    origin,
                    target,
                    default,
                    HitResult.None);
                AppendEvent(p, ev);
            }
        }
    }

    public void RecordFlaresDeployedEvent(
        WorldState world,
        int tick,
        EntityId unitId,
        ushort definition,
        Vector3 origin,
        Vector3 encodedVelocityAndHeading)
    {
        if (!world.TryGetUnit(unitId, out UnitState unit))
            return;

        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == unit.Owner)
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.FlaresDeployed,
                    definition,
                    origin,
                    encodedVelocityAndHeading,
                    unitId,
                    HitResult.None);
                AppendEvent(p, ev);
            }
            else if (_detection.IsEntityObservedBy(p, unitId))
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.FlaresDeployed,
                    definition,
                    origin,
                    encodedVelocityAndHeading,
                    default,
                    HitResult.None);
                AppendEvent(p, ev);
            }
        }
    }

    public void ResolveMissileDetonation(WorldState world, int tick, GuidedMissileState missile, bool hitTarget)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        HitResult result = hitTarget ? HitResult.Penetrated : HitResult.Miss;
        Vector3 detOrigin = missile.Position - (missile.Velocity.LengthSquared() > 1f
            ? Vector3.Normalize(missile.Velocity) * 6f
            : Vector3.Zero);

        for (int p = 1; p <= _maxSides; p++)
        {
            bool visible = (p == missile.Owner);
            if (!visible && missile.TargetId.Value != 0 && world.TryGetUnit(missile.TargetId, out UnitState targetCheck))
            {
                visible = (p == targetCheck.Owner) || _detection.IsEntityObservedBy(p, missile.TargetId);
            }
            if (!visible)
            {
                // Airborne missile detonations are bright and audible across nearby units
                Vector2 det2D = new(missile.Position.X, missile.Position.Z);
                const float HearRadiusSq = 650f * 650f;
                for (int i = 0; i < world.Count; i++)
                {
                    UnitState u = world.GetUnitAt(i);
                    if (u.Owner == p && !world.IsContained(u.Id) &&
                        Vector2.DistanceSquared(u.Position, det2D) <= HearRadiusSq)
                    {
                        visible = true;
                        break;
                    }
                }
            }

            if (visible)
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.MissileDetonated,
                    missile.PresentationId,
                    detOrigin,
                    missile.Position,
                    default,
                    result);
                AppendEvent(p, ev);
            }
        }

        // Apply structural damage when a guided missile with StructuralDamage hits a building or bridge
        if (missile.StructuralDamage > 0 && missile.TargetStructureId != default)
        {
            if (_buildingDestruction is not null && world.TryGetDestructibleStructure(missile.TargetStructureId, out _))
            {
                if (_buildingDestruction.ApplyDirectHit(
                        world,
                        tick,
                        missile.TargetStructureId,
                        missile.Position,
                        missile.StructuralDamage,
                        out _,
                        out byte floorsLost,
                        out bool sectionFullyCollapsed))
                {
                    RecordStructureImpactEvent(
                        tick,
                        missile.PresentationId,
                        missile.ShooterId,
                        missile.Owner,
                        missile.TargetStructureId,
                        detOrigin,
                        missile.Position,
                        floorsLost > 0 && !sectionFullyCollapsed,
                        sectionFullyCollapsed,
                        world);

                    ApplyGarrisonStructuralCasualties(
                        world,
                        tick,
                        missile.TargetStructureId,
                        missile.StructuralDamage,
                        floorsLost,
                        sectionFullyCollapsed,
                        immediateRemoval: false);
                }
            }
            else if (_bridgeDestruction is not null && world.TryGetBridgeState(missile.TargetStructureId, out _))
            {
                if (_bridgeDestruction.ApplyDirectHit(
                        world,
                        tick,
                        missile.TargetStructureId,
                        missile.Position,
                        missile.StructuralDamage,
                        out _,
                        out bool bridgeDestroyed))
                {
                    RecordBridgeImpactEvent(
                        tick,
                        missile.PresentationId,
                        missile.ShooterId,
                        missile.Owner,
                        missile.TargetStructureId,
                        detOrigin,
                        missile.Position,
                        bridgeDestroyed,
                        world);
                }
            }
        }

        // Apply radial blast splash for missiles with SplashRadius (e.g. ATGM HEAT warhead on ground or vehicle impact)
        if (missile.SplashRadius > 0f && WeaponPresentation.IsAntiTankGuidedMissile(missile.PresentationId))
        {
            Vector2 det2D = new(missile.Position.X, missile.Position.Z);
            float splashR = missile.SplashRadius;
            float splashRSq = splashR * splashR;
            for (int uIdx = world.Count - 1; uIdx >= 0; uIdx--)
            {
                UnitState candidate = world.GetUnitAt(uIdx);
                if (candidate.Id == missile.TargetId && hitTarget)
                    continue;
                if (world.IsContained(candidate.Id) || world.IsCrashing(candidate.Id) || world.IsAirborne(candidate.Id))
                    continue;
                float dSq = Vector2.DistanceSquared(candidate.Position, det2D);
                if (dSq > splashRSq)
                    continue;

                float dist = MathF.Sqrt(dSq);
                float falloff = Math.Clamp(1f - dist / splashR, 0.15f, 1f);
                // HEAT blast is lethal to soft infantry/unarmored targets but reduced against heavy armor
                float armorScale = 1f;
                if (_combatCatalog.TryGetProfile(candidate.Definition, out UnitCombatProfile candProfile) &&
                    candProfile.Armor.Side > 12f)
                {
                    armorScale = 0.25f;
                }
                int splashDmg = Math.Max(1, (int)MathF.Round(missile.Damage * 0.45f * falloff * armorScale));
                world.ApplyDamage(candidate.Id, splashDmg, out bool splashKilled);
                TotalDamageApplied += splashDmg;
                if (world.TryGetCombatState(candidate.Id, out WorldState.CombatState candCs))
                {
                    candCs.LastTookFireTick = tick;
                    candCs.LastTookFireAttacker = missile.ShooterId;
                    world.SetCombatState(candidate.Id, candCs);
                }
                if (splashKilled)
                {
                    TotalUnitsDestroyed++;
                    if (missile.ShooterId.Value != 0 && _killCount < _kills.Length)
                    {
                        _kills[_killCount++] = new CombatKillRecord(
                            tick,
                            missile.ShooterId,
                            missile.ShooterDefinition,
                            missile.Owner,
                            candidate.Id,
                            candidate.Definition,
                            candidate.Owner,
                            dist);
                    }
                    DestroyUnit(candidate.Id, world, tick);
                }
            }
        }

        if (!hitTarget || missile.TargetId.Value == 0)
            return;

        if (!world.TryGetUnit(missile.TargetId, out UnitState victim) ||
            world.IsContained(victim.Id) ||
            world.IsCrashing(victim.Id))
        {
            return;
        }

        // For anti-tank guided missiles, validate HEAT penetration against actual target aspect armor
        if (WeaponPresentation.IsAntiTankGuidedMissile(missile.PresentationId) &&
            missile.Penetration > 0f &&
            _combatCatalog.TryGetProfile(victim.Definition, out UnitCombatProfile victimProfile))
        {
            float victimHeading = world.TryGetCombatState(victim.Id, out WorldState.CombatState vCsArmor) ? vCsArmor.HullHeading : 0f;
            ArmorSide aspect = DetermineHitSide(new Vector2(detOrigin.X, detOrigin.Z), victim.Position, victimHeading, victimProfile.Armor);
            float armorMm = GetArmorThickness(victimProfile.Armor, aspect);
            if (missile.Penetration < armorMm)
            {
                return;
            }
        }

        int damage = Math.Max(1, missile.Damage);
        world.ApplyDamage(victim.Id, damage, out bool killed);
        TotalDamageApplied += damage;

        if (world.TryGetCombatState(victim.Id, out WorldState.CombatState victimCs))
        {
            victimCs.LastTookFireTick = tick;
            victimCs.LastTookFireAttacker = missile.ShooterId;
            world.SetCombatState(victim.Id, victimCs);
        }

        if (!killed)
            return;

        float shotDistance = Vector2.Distance(
            new Vector2(detOrigin.X, detOrigin.Z),
            victim.Position);

        if (_flight is not null && world.IsAirborne(victim.Id) &&
            _flight.TryBeginCrash(
                world,
                victim.Id,
                missile.ShooterId,
                missile.ShooterDefinition,
                missile.Owner,
                shotDistance))
        {
            return;
        }

        TotalUnitsDestroyed++;
        if (missile.ShooterId.Value != 0 && _killCount < _kills.Length)
        {
            _kills[_killCount++] = new CombatKillRecord(
                tick,
                missile.ShooterId,
                missile.ShooterDefinition,
                missile.Owner,
                victim.Id,
                victim.Definition,
                victim.Owner,
                shotDistance);
        }
        DestroyUnit(victim.Id, world, tick);
    }

    public void RecordRocketLaunchedEvent(
        int tick,
        ushort presentationId,
        EntityId shooterId,
        int shooterOwner,
        Vector3 origin,
        Vector3 target)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        TotalShotsFired++;
        if (FirstShotTick < 0)
        {
            FirstShotTick = tick;
            FirstShotDistance = Vector2.Distance(new Vector2(origin.X, origin.Z), new Vector2(target.X, target.Z));
        }

        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == shooterOwner)
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.RocketLaunched,
                    presentationId,
                    origin,
                    target,
                    shooterId,
                    HitResult.None);
                AppendEvent(p, ev);
            }
            else if (_detection.IsEntityObservedBy(p, shooterId))
            {
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.RocketLaunched,
                    presentationId,
                    origin,
                    target,
                    default,
                    HitResult.None);
                AppendEvent(p, ev);
            }
        }
    }

    public void ResolveArtilleryImpact(WorldState world, int tick, RocketProjectileState projectile)
    {
        Vector2 impact2D = new(projectile.Target.X, projectile.Target.Z);
        float splashRadius = MathF.Max(1f, projectile.SplashRadius);
        float splashRadiusSq = splashRadius * splashRadius;
        int splashKilledCount = 0;

        for (int i = 0; i < world.Count; i++)
        {
            UnitState candidate = world.GetUnitAt(i);
            if (world.IsContained(candidate.Id) || world.IsCrashing(candidate.Id) || world.IsGarrisoned(candidate.Id))
                continue;

            float altitude = world.GetUnitAltitude(candidate.Id);
            if (altitude > splashRadius * 0.8f)
                continue;

            float distSq = Vector2.DistanceSquared(impact2D, candidate.Position);
            if (distSq > splashRadiusSq)
                continue;

            float dist = MathF.Sqrt(distSq);
            float radialFalloff = Math.Clamp(1f - (dist / splashRadius) * 0.78f, 0.22f, 1f);

            float armorMultiplier = 1f;
            if (_combatCatalog.TryGetProfile(candidate.Definition, out UnitCombatProfile targetProfile))
            {
                float topOrSideArmor = MathF.Min(targetProfile.Armor.Side, targetProfile.Armor.Rear);
                if (topOrSideArmor > projectile.Penetration)
                {
                    // Heavy armor resists outer fragments, while near top-deck hits and heavy concussive blasts inflict real damage
                    if (dist <= 6.5f)
                        armorMultiplier = 0.75f;
                    else if (dist <= splashRadius * 0.70f)
                        armorMultiplier = 0.36f;
                    else
                        armorMultiplier = 0.15f;
                }
                else if (topOrSideArmor > 0f)
                {
                    // Light armor (APC/recon): lethal at close range, moderate fragmentation damage farther out
                    armorMultiplier = dist <= splashRadius * 0.45f ? 0.90f : 0.55f;
                }
            }

            if (armorMultiplier <= 0f)
                continue;

            int damage = Math.Max(1, (int)MathF.Round(projectile.Damage * radialFalloff * armorMultiplier));
            world.ApplyDamage(candidate.Id, damage, out bool killed);
            TotalDamageApplied += damage;

            if (killed && splashKilledCount < _crashSplashKilledBuffer.Length)
            {
                _crashSplashKilledBuffer[splashKilledCount++] = candidate.Id;
            }
        }

        RecordArtilleryImpactEvent(tick, projectile.PresentationId, projectile.ShooterOwner, projectile.Origin, projectile.Target, world);

        if (_buildingDestruction is not null && projectile.StructuralDamage > 0)
        {
            int affected = _buildingDestruction.ApplySplashDamage(
                world,
                tick,
                projectile.Target,
                splashRadius,
                projectile.StructuralDamage,
                _splashStructureResults);

            for (int s = 0; s < affected; s++)
            {
                StructureSplashResult sr = _splashStructureResults[s];
                RecordStructureImpactEvent(
                    tick,
                    projectile.PresentationId,
                    default,
                    projectile.ShooterOwner,
                    sr.Id,
                    projectile.Origin,
                    sr.ImpactPoint,
                    sr.FloorsLost > 0 && !sr.SectionCollapsed,
                    sr.SectionCollapsed,
                    world);

                ApplyGarrisonStructuralCasualties(
                    world,
                    tick,
                    sr.Id,
                    projectile.StructuralDamage,
                    sr.FloorsLost,
                    sr.SectionCollapsed,
                    immediateRemoval: true);
            }
        }

        if (_bridgeDestruction is not null && projectile.StructuralDamage > 0)
        {
            int affectedBridges = _bridgeDestruction.ApplySplashDamage(
                world,
                tick,
                projectile.Target,
                splashRadius,
                projectile.StructuralDamage,
                _splashBridgeResults);

            for (int b = 0; b < affectedBridges; b++)
            {
                BridgeSplashResult br = _splashBridgeResults[b];
                RecordBridgeImpactEvent(
                    tick,
                    projectile.PresentationId,
                    default,
                    projectile.ShooterOwner,
                    br.Id,
                    projectile.Origin,
                    br.ImpactPoint,
                    br.Destroyed,
                    world);
            }
        }

        float shotDistance = Vector2.Distance(
            new Vector2(projectile.Origin.X, projectile.Origin.Z),
            impact2D);

        for (int k = 0; k < splashKilledCount; k++)
        {
            EntityId victimId = _crashSplashKilledBuffer[k];
            if (!world.TryGetUnit(victimId, out UnitState victim))
                continue;

            if (_flight is not null && world.IsAirborne(victimId) &&
                _flight.TryBeginCrash(
                    world,
                    victimId,
                    projectile.ShooterId,
                    projectile.ShooterDefinition,
                    projectile.ShooterOwner,
                    shotDistance))
            {
                continue;
            }

            TotalUnitsDestroyed++;
            if (projectile.ShooterId.Value != 0 && _killCount < _kills.Length)
            {
                _kills[_killCount++] = new CombatKillRecord(
                    tick,
                    projectile.ShooterId,
                    projectile.ShooterDefinition,
                    projectile.ShooterOwner,
                    victim.Id,
                    victim.Definition,
                    victim.Owner,
                    shotDistance);
            }
            DestroyUnit(victimId, world, tick);
        }
    }

    private void RecordArtilleryImpactEvent(
        int tick,
        ushort presentationId,
        int shooterOwner,
        Vector3 origin,
        Vector3 impactPoint,
        WorldState world)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        Vector2 impact2D = new(impactPoint.X, impactPoint.Z);
        const float HearBlastRadiusSq = 350f * 350f;

        for (int p = 1; p <= _maxSides; p++)
        {
            bool visible = (p == shooterOwner);
            if (!visible)
            {
                for (int i = 0; i < world.Count; i++)
                {
                    UnitState u = world.GetUnitAt(i);
                    if (u.Owner == p && !world.IsContained(u.Id) &&
                        Vector2.DistanceSquared(u.Position, impact2D) <= HearBlastRadiusSq)
                    {
                        visible = true;
                        break;
                    }
                }
            }

            if (visible)
            {
                // Never disclose hidden launcher origin to non-owner sides
                Vector3 eventOrigin = p == shooterOwner ? origin : impactPoint;
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.ArtilleryImpact,
                    presentationId,
                    eventOrigin,
                    impactPoint,
                    default,
                    HitResult.None);
                AppendEvent(p, ev);
            }
        }
    }

    private void HandleContainerDestruction(EntityId transportId, WorldState world, int tick, int? damageOverride = null)
    {
        if (!world.TryGetUnit(transportId, out UnitState transport)) return;
        ReadOnlySpan<EntityId> passengers = world.GetPassengers(transportId);
        if (passengers.Length == 0) return;

        Span<EntityId> buffer = stackalloc EntityId[passengers.Length];
        passengers.CopyTo(buffer);

        Span<EntityId> survivors = stackalloc EntityId[buffer.Length];
        int survivorCount = 0;

        int destructionDamage = damageOverride ?? DefaultContainerDestructionDamage;
        if (!damageOverride.HasValue && _combatCatalog is not null && _combatCatalog.TryGetProfile(transport.Definition, out UnitCombatProfile transProfile))
        {
            destructionDamage = transProfile.ContainerDestructionDamage;
        }

        for (int p = 0; p < buffer.Length; p++)
        {
            EntityId pId = buffer[p];
            world.ApplyDamage(pId, destructionDamage, out bool killed);
            if (killed)
            {
                if (world.TryGetUnit(pId, out UnitState deadPassenger))
                {
                    TotalUnitsDestroyed++;
                    RecordDestroyedEvent(
                        tick,
                        deadPassenger.Definition,
                        deadPassenger.Id,
                        deadPassenger.Owner,
                        deadPassenger.Position,
                        deadPassenger.SupportSurface,
                        default);
                    world.RemoveUnit(pId);
                    _navigation?.ClearUnit(pId);
                    _detection.NotifyEntityDestroyed(pId);
                }
            }
            else
            {
                survivors[survivorCount++] = pId;
            }
        }

        if (survivorCount > 0)
        {
            Span<Vector2> placedPositions = stackalloc Vector2[survivorCount];
            Span<bool> placedSuccess = stackalloc bool[survivorCount];

            PassengerDistribution.Distribute(
                world,
                _destinationEvaluator,
                transportId,
                transport.Position,
                transport.SupportSurface,
                survivors.Slice(0, survivorCount),
                placedPositions,
                placedSuccess,
                _navigation?.Catalog);

            for (int s = 0; s < survivorCount; s++)
            {
                EntityId sId = survivors[s];
                if (placedSuccess[s])
                {
                    world.Disembark(transportId, sId, placedPositions[s], transport.SupportSurface);
                }
                else
                {
                    world.ApplyDamage(sId, 9999, out _);
                    if (world.TryGetUnit(sId, out UnitState killedUnit))
                    {
                        TotalUnitsDestroyed++;
                        RecordDestroyedEvent(
                            tick,
                            killedUnit.Definition,
                            killedUnit.Id,
                            killedUnit.Owner,
                            killedUnit.Position,
                            killedUnit.SupportSurface,
                            default);
                        world.RemoveUnit(sId);
                        _navigation?.ClearUnit(sId);
                        _detection.NotifyEntityDestroyed(sId);
                    }
                }
            }
        }
    }

    private void RecordShotEvent(
        int tick,
        ushort presentationId,
        EntityId attackerId,
        int attackerOwner,
        Vector3 muzzlePos,
        EntityId targetId,
        int targetOwner,
        Vector3 hitPoint,
        HitResult result = HitResult.None)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == attackerOwner)
            {
                // Attacker owner always sees own shot with shooter unit ID for recoil
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.ShotFired,
                    presentationId,
                    muzzlePos,
                    hitPoint,
                    attackerId,
                    result);
                AppendEvent(p, ev);
            }
            else if (p == targetOwner)
            {
                // Target owner sees shot if attacker is currently observed by target owner.
                // Do not expose enemy shooter EntityId to opponents.
                if (_detection.IsEntityObservedBy(p, attackerId))
                {
                    CombatEventObservation ev = new(
                        eventId,
                        tick,
                        CombatEventKind.ShotFired,
                        presentationId,
                        muzzlePos,
                        hitPoint,
                        default,
                        result);
                    AppendEvent(p, ev);
                }
                else
                {
                    // Attacker is hidden from target owner: send TookFire event with victim hit point
                    // and coarse incoming bearing. Never disclose shooter EntityId or exact coordinates.
                    Vector3 delta = muzzlePos - hitPoint;
                    float angle = MathF.Atan2(delta.Z, delta.X);
                    // Quantize bearing into 16 discrete sectors (22.5 degrees each / PI/8)
                    float sectorSize = MathF.PI / 8f;
                    float coarseAngle = MathF.Round(angle / sectorSize) * sectorSize;
                    float coarseDistance = 50.0f;
                    Vector3 coarseOrigin = new(
                        hitPoint.X + MathF.Cos(coarseAngle) * coarseDistance,
                        hitPoint.Y,
                        hitPoint.Z + MathF.Sin(coarseAngle) * coarseDistance);

                    CombatEventObservation tookFire = new(
                        eventId,
                        tick,
                        CombatEventKind.TookFire,
                        presentationId,
                        coarseOrigin,
                        hitPoint,
                        default,
                        result);
                    AppendEvent(p, tookFire);
                }
            }
            else
            {
                // Bystander player only sees shot if both attacker and target are currently observed
                if (_detection.IsEntityObservedBy(p, attackerId) && _detection.IsEntityObservedBy(p, targetId))
                {
                    CombatEventObservation ev = new(
                        eventId,
                        tick,
                        CombatEventKind.ShotFired,
                        presentationId,
                        muzzlePos,
                        hitPoint,
                        default,
                        result);
                    AppendEvent(p, ev);
                }
            }
        }
    }

    private void RecordDestroyedEvent(
        int tick,
        ushort definition,
        EntityId targetId,
        int targetOwner,
        Vector2 targetPos,
        uint targetSupportSurface = 0,
        WreckId wreckId = default)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        float groundY = _geometry.GetSurfaceHeight(targetPos, targetSupportSurface);
        Vector3 targetPos3D = new(targetPos.X, groundY, targetPos.Y);

        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == targetOwner)
            {
                // Victim owner always receives own destruction notification with exact definition
                CombatEventObservation ev = new(
                    eventId,
                    tick,
                    CombatEventKind.UnitDestroyed,
                    definition,
                    Vector3.Zero,
                    targetPos3D,
                    wreckId);
                AppendEvent(p, ev);
            }
            else
            {
                // Opponent only receives destruction notification if target is currently observed
                if (_detection.IsEntityObservedBy(p, targetId))
                {
                    ushort oppPresId = 0;
                    if (_detection.TryGetContactByEntity(p, targetId, out ContactObservation contact) &&
                        contact.Classification != ContactClassification.Unknown)
                    {
                        oppPresId = definition;
                    }

                    CombatEventObservation ev = new(
                        eventId,
                        tick,
                        CombatEventKind.UnitDestroyed,
                        oppPresId,
                        Vector3.Zero,
                        targetPos3D,
                        wreckId);
                    AppendEvent(p, ev);
                }
            }
        }
    }

    private void AppendEvent(int player, CombatEventObservation ev)
    {
        int sideIndex = player - 1;
        if (sideIndex < 0 || sideIndex >= _maxSides || !_admittedPlayers[sideIndex]) return;

        int count = _playerEventCount[sideIndex];
        if (count < _maxEventsPerPlayer)
        {
            _playerEvents[sideIndex * _maxEventsPerPlayer + count] = ev;
            _playerEventCount[sideIndex] = count + 1;
        }
        else
        {
            _playerEventOverflow[sideIndex]++;
        }
    }

    /// <summary>
    /// Returns the pending combat presentation events for a player without clearing them.
    /// Free of side effects: multiple calls return the same events.
    /// Strictly allocation-free.
    /// </summary>
    public ReadOnlySpan<CombatEventObservation> GetEvents(int player)
    {
        int sideIndex = player - 1;
        if (sideIndex < 0 || sideIndex >= _maxSides) return [];

        int count = _playerEventCount[sideIndex];
        return new ReadOnlySpan<CombatEventObservation>(_playerEvents, sideIndex * _maxEventsPerPlayer, count);
    }

    /// <summary>
    /// Acknowledges and drops up to count events after successful network transmission.
    /// </summary>
    public void AcknowledgeEvents(int player, int count)
    {
        int sideIndex = player - 1;
        if (sideIndex < 0 || sideIndex >= _maxSides || count <= 0) return;

        int currentCount = _playerEventCount[sideIndex];
        if (count >= currentCount)
        {
            _playerEventCount[sideIndex] = 0;
            return;
        }

        int remaining = currentCount - count;
        int baseOffset = sideIndex * _maxEventsPerPlayer;
        Array.Copy(_playerEvents, baseOffset + count, _playerEvents, baseOffset, remaining);
        _playerEventCount[sideIndex] = remaining;
    }

    /// <summary>
    /// Clears any pending events for a player (used on disconnect / reconnect).
    /// </summary>
    public void ResetPlayer(int player)
    {
        int sideIndex = player - 1;
        if (sideIndex >= 0 && sideIndex < _maxSides)
        {
            _playerEventCount[sideIndex] = 0;
        }
    }

    public void SetPlayerAdmitted(int player, bool admitted)
    {
        int sideIndex = player - 1;
        if (sideIndex >= 0 && sideIndex < _maxSides)
        {
            _admittedPlayers[sideIndex] = admitted;
            if (!admitted)
            {
                _playerEventCount[sideIndex] = 0;
            }
        }
    }

    public bool IsPlayerAdmitted(int player)
    {
        int sideIndex = player - 1;
        return sideIndex >= 0 && sideIndex < _maxSides && _admittedPlayers[sideIndex];
    }

    /// <summary>
    /// Reads and clears the pending combat presentation events for a player.
    /// </summary>
    public ReadOnlySpan<CombatEventObservation> DrainEvents(int player, Span<CombatEventObservation> destination)
    {
        int sideIndex = player - 1;
        if (sideIndex < 0 || sideIndex >= _maxSides) return [];

        int count = _playerEventCount[sideIndex];
        int copyCount = Math.Min(count, destination.Length);
        int baseOffset = sideIndex * _maxEventsPerPlayer;

        for (int i = 0; i < copyCount; i++)
        {
            destination[i] = _playerEvents[baseOffset + i];
        }

        AcknowledgeEvents(player, copyCount);
        return destination[..copyCount];
    }

    public int GetPendingEventCount(int player)
    {
        int sideIndex = player - 1;
        if (sideIndex < 0 || sideIndex >= _maxSides) return 0;
        return _playerEventCount[sideIndex];
    }

    private void ProcessAttackGroundOrder(
        int tick,
        int unitIndex,
        UnitState attacker,
        UnitCombatProfile profile,
        WeaponDefinition weapon,
        ref WorldState.CombatState cs,
        WorldState world)
    {
        StructureId targetStructure = cs.AttackGroundStructureId;
        Vector3 targetPoint = cs.AttackGroundTarget;

        // Respect fog of war: only auto-clear or adjust aim height based on what the attacker's side knows
        if (targetStructure != default &&
            world.TryGetDestructibleStructure(targetStructure, out DestructibleStructureState st) &&
            _detection.TryGetKnownStructure(attacker.Owner, targetStructure, out StructureObservation known))
        {
            if (known.FloorsStanding == 0)
            {
                cs.HasAttackGroundOrder = false;
                cs.AttackGroundTarget = default;
                cs.AttackGroundStructureId = default;
                cs.Status = AttackExecutionStatus.None;
                cs.PursuitDestination = Vector2.Zero;
                cs.LastPursuitRequestTick = -1;
                world.SetCombatState(attacker.Id, cs);
                return;
            }

            // Clamp aim height to known standing floors if upper floors collapsed
            float knownMaxY = StructureDestructionMath.ComputeCurrentHeight(
                st.Min.Y,
                st.Max.Y,
                in st.Profile,
                known.FloorsStanding);
            if (targetPoint.Y > knownMaxY - 0.1f)
            {
                targetPoint = new Vector3(
                    targetPoint.X,
                    MathF.Max(st.Min.Y + 0.25f, knownMaxY - 0.35f),
                    targetPoint.Z);
                cs.AttackGroundTarget = targetPoint;
            }
        }
        else if (targetStructure != default &&
                 world.TryGetBridgeState(targetStructure, out _) &&
                 _detection.TryGetKnownBridge(attacker.Owner, targetStructure, out BridgeObservation knownBridge) &&
                 knownBridge.State == BridgeDamageState.Destroyed)
        {
            cs.HasAttackGroundOrder = false;
            cs.AttackGroundTarget = default;
            cs.AttackGroundStructureId = default;
            cs.Status = AttackExecutionStatus.None;
            cs.PursuitDestination = Vector2.Zero;
            cs.LastPursuitRequestTick = -1;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        Vector2 target2D = new(targetPoint.X, targetPoint.Z);
        TurnWeaponToward(ref cs, in profile, attacker.Moving, attacker.Position, target2D);
        if (profile.HasSecondaryWeapons && world.IsAircraft(attacker.Id) && !attacker.Moving)
        {
            TurnAirborneHullToward(ref cs, attacker.Position, target2D);
        }

        int agSlot = 0;
        WeaponDefinition agWeapon = weapon;
        float dist = Vector2.Distance(attacker.Position, target2D);
        if (profile.HasSecondaryWeapons)
        {
            if (!TrySelectWeaponForAttackGround(in profile, in cs, targetStructure != default, dist, out agSlot, out agWeapon))
            {
                cs.Status = AttackExecutionStatus.NoAmmo;
                world.SetCombatState(attacker.Id, cs);
                return;
            }
        }

        if (dist > agWeapon.Range + RangeToleranceMargin)
        {
            cs.Status = AttackExecutionStatus.OutOfRange;
            TryPursueTarget(tick, attacker, target2D, ref cs, world);
            world.SetCombatState(attacker.Id, cs);
            return;
        }
        if (agWeapon.MinRange > 0f && dist < agWeapon.MinRange)
        {
            cs.Status = AttackExecutionStatus.OutOfRange;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        if (!HasLineOfFireToPoint(attacker, agWeapon, targetPoint, targetStructure, world, out Vector3 impactPoint, out Vector3 muzzlePos))
        {
            cs.Status = AttackExecutionStatus.Obstructed;
            TryPursueTarget(tick, attacker, target2D, ref cs, world);
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        if (attacker.Moving)
        {
            StopUnitMovement(attacker, world);
            attacker = world.GetUnitAt(unitIndex);
        }

        cs.PursuitDestination = Vector2.Zero;
        cs.LastPursuitRequestTick = -1;
        cs.ActiveWeaponSlot = (byte)agSlot;

        if (GetSlotAmmo(in cs, agSlot) <= 0)
        {
            cs.Status = AttackExecutionStatus.NoAmmo;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        bool agAligned = (agWeapon.IsUnguidedAirRocket || agWeapon.IsAntiTankGuidedMissile) && world.IsAircraft(attacker.Id)
            ? IsTurretAligned(cs.HullHeading, attacker.Position, target2D)
            : IsTurretAligned(cs.TurretYaw, attacker.Position, target2D);
        if (GetSlotReload(in cs, agSlot) > 0 || !agAligned ||
            (agWeapon.IsAntiTankGuidedMissile && agWeapon.GuidanceKind == MissileGuidanceKind.Optical &&
             HasActiveOpticalMissileInFlight(world, attacker.Id)))
        {
            cs.Status = AttackExecutionStatus.Aiming;
            world.SetCombatState(attacker.Id, cs);
            return;
        }

        if (agWeapon.IsUnguidedAirRocket)
        {
            ExecuteAirRocketSalvoStart(tick, attacker, agWeapon, impactPoint, ref cs, world, agSlot);
            return;
        }

        if (agWeapon.IsGuidedMissile)
        {
            ExecuteAttackGroundMissileLaunch(tick, attacker, agWeapon, muzzlePos, impactPoint, targetStructure, ref cs, world, agSlot);
            return;
        }

        ExecuteAttackGroundShot(tick, attacker, agWeapon, muzzlePos, impactPoint, targetStructure, ref cs, world, agSlot);
    }

    private bool HasLineOfFireToPoint(
        UnitState attacker,
        WeaponDefinition weapon,
        Vector3 targetPoint,
        StructureId targetStructure,
        WorldState world,
        out Vector3 impactPoint,
        out Vector3 muzzlePos)
    {
        if (_garrison is null || !_garrison.TryGetElevatedPoint(world, attacker.Id, new Vector2(targetPoint.X, targetPoint.Z), out muzzlePos))
        {
            float attackerGround = world.GetSurfaceHeight(_geometry, attacker.Position, attacker.SupportSurface);
            float attackerAlt = world.GetUnitAltitude(attacker.Id);
            muzzlePos = new Vector3(attacker.Position.X, attackerGround + attackerAlt + weapon.MuzzleHeight, attacker.Position.Y);
        }
        impactPoint = targetPoint;

        LineOfSightResult lof = _geometry.CheckLineOfFire(muzzlePos, targetPoint, _losContext, out _);
        if (lof.IsClear)
        {
            return true;
        }

        if (targetStructure != default &&
            lof.ObstructionKind == ObstructionKind.Structure &&
            lof.ObstructingStructureId == targetStructure)
        {
            impactPoint = lof.HitPoint;
            return true;
        }

        return false;
    }

    private void ExecuteAttackGroundShot(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        Vector3 muzzlePos,
        Vector3 impactPoint,
        StructureId targetStructure,
        ref WorldState.CombatState cs,
        WorldState world,
        int weaponSlot = 0)
    {
        ConsumeSlotAmmoAndStartReload(ref cs, weaponSlot, 1, weapon.ReloadDurationTicks);
        cs.Status = GetSlotAmmo(in cs, weaponSlot) <= 0 ? AttackExecutionStatus.NoAmmo : AttackExecutionStatus.Aiming;
        if (_combatCatalog.TryGetProfile(attacker.Definition, out UnitCombatProfile atkProfile) && !atkProfile.LeavesWreck)
        {
            Vector2 shotDir2D = new(impactPoint.X - attacker.Position.X, impactPoint.Z - attacker.Position.Y);
            if (shotDir2D.LengthSquared() >= 0.0001f)
            {
                float shotYaw = NormalizeYaw(MathF.Atan2(-shotDir2D.X, -shotDir2D.Y));
                cs.TurretYaw = shotYaw;
                cs.HullHeading = shotYaw;
            }
        }
        world.RecordUnitFired(attacker.Id, tick);

        TotalShotsFired++;
        if (FirstShotTick < 0)
        {
            FirstShotTick = tick;
            FirstShotDistance = Vector3.Distance(muzzlePos, impactPoint);
        }

        // Record knowledge-filtered ShotFired event for client tracer/muzzle presentation
        uint shotEventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;
        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == attacker.Owner)
            {
                AppendEvent(p, new CombatEventObservation(
                    shotEventId,
                    tick,
                    CombatEventKind.ShotFired,
                    weapon.PresentationId,
                    muzzlePos,
                    impactPoint,
                    attacker.Id,
                    HitResult.Penetrated));
            }
            else if (_detection.IsEntityObservedBy(p, attacker.Id))
            {
                AppendEvent(p, new CombatEventObservation(
                    shotEventId,
                    tick,
                    CombatEventKind.ShotFired,
                    weapon.PresentationId,
                    muzzlePos,
                    impactPoint,
                    default,
                    HitResult.Penetrated));
            }
        }

        if (_buildingDestruction is not null && targetStructure != default && weapon.StructuralDamage > 0 &&
            world.TryGetDestructibleStructure(targetStructure, out _))
        {
            if (_buildingDestruction.ApplyDirectHit(
                    world,
                    tick,
                    targetStructure,
                    impactPoint,
                    weapon.StructuralDamage,
                    out _,
                    out byte floorsLost,
                    out bool sectionFullyCollapsed))
            {
                RecordStructureImpactEvent(
                    tick,
                    weapon.PresentationId,
                    attacker.Id,
                    attacker.Owner,
                    targetStructure,
                    muzzlePos,
                    impactPoint,
                    floorsLost > 0 && !sectionFullyCollapsed,
                    sectionFullyCollapsed,
                    world);

                ApplyGarrisonStructuralCasualties(
                    world,
                    tick,
                    targetStructure,
                    weapon.StructuralDamage,
                    floorsLost,
                    sectionFullyCollapsed,
                    immediateRemoval: false);

                if (sectionFullyCollapsed &&
                    world.TryGetDestructibleStructure(targetStructure, out DestructibleStructureState collapsedSt) &&
                    _detection.IsStructureObservedBy(attacker.Owner, in collapsedSt, world))
                {
                    cs.HasAttackGroundOrder = false;
                    cs.AttackGroundTarget = default;
                    cs.AttackGroundStructureId = default;
                    cs.Status = cs.Ammunition <= 0 ? AttackExecutionStatus.NoAmmo : AttackExecutionStatus.None;
                }
            }
        }
        else if (_bridgeDestruction is not null && targetStructure != default && weapon.StructuralDamage > 0 &&
                 world.TryGetBridgeState(targetStructure, out _))
        {
            if (_bridgeDestruction.ApplyDirectHit(
                    world,
                    tick,
                    targetStructure,
                    impactPoint,
                    weapon.StructuralDamage,
                    out _,
                    out bool bridgeDestroyed))
            {
                RecordBridgeImpactEvent(
                    tick,
                    weapon.PresentationId,
                    attacker.Id,
                    attacker.Owner,
                    targetStructure,
                    muzzlePos,
                    impactPoint,
                    bridgeDestroyed,
                    world);

                if (bridgeDestroyed && _detection.IsBridgeObservedBy(attacker.Owner, targetStructure, world))
                {
                    cs.HasAttackGroundOrder = false;
                    cs.AttackGroundTarget = default;
                    cs.AttackGroundStructureId = default;
                    cs.Status = cs.Ammunition <= 0 ? AttackExecutionStatus.NoAmmo : AttackExecutionStatus.None;
                }
            }
        }
        else if (targetStructure == default)
        {
            if (_bridgeDestruction is not null && weapon.StructuralDamage > 0)
            {
                float splashR = MathF.Max(weapon.SplashRadius, 4.5f);
                int hitBridges = _bridgeDestruction.ApplySplashDamage(
                    world,
                    tick,
                    impactPoint,
                    splashR,
                    weapon.StructuralDamage,
                    _splashBridgeResults);
                for (int b = 0; b < hitBridges; b++)
                {
                    BridgeSplashResult br = _splashBridgeResults[b];
                    RecordBridgeImpactEvent(
                        tick,
                        weapon.PresentationId,
                        attacker.Id,
                        attacker.Owner,
                        br.Id,
                        muzzlePos,
                        br.ImpactPoint,
                        br.Destroyed,
                        world);
                }
            }

            // Pure ground-point AttackGround fires a single shot and returns the unit to normal auto-fire
            cs.HasAttackGroundOrder = false;
            cs.AttackGroundTarget = default;
            cs.AttackGroundStructureId = default;
            cs.Status = cs.Ammunition <= 0 ? AttackExecutionStatus.NoAmmo : AttackExecutionStatus.None;
        }

        if (weapon.IsAntiTankRocket && weapon.SplashRadius > 0f)
        {
            ApplyDirectFireSplashDamage(
                tick,
                attacker,
                weapon,
                impactPoint,
                directTargetId: default,
                Vector3.Distance(muzzlePos, impactPoint),
                world);
        }

        world.SetCombatState(attacker.Id, cs);
    }

    private void ApplyDirectFireSplashDamage(
        int tick,
        UnitState attacker,
        WeaponDefinition weapon,
        Vector3 impactPoint,
        EntityId directTargetId,
        float shotDistance,
        WorldState world)
    {
        float radius = weapon.SplashRadius;
        float radiusSq = radius * radius;
        Vector2 impact2D = new(impactPoint.X, impactPoint.Z);

        int unitCount = world.Count;
        for (int i = 0; i < unitCount; i++)
        {
            UnitState candidate = world.GetUnitAt(i);
            if (candidate.Id == directTargetId || candidate.Id == attacker.Id)
                continue;
            if (!world.TryGetCombatState(candidate.Id, out WorldState.CombatState candCs) || candCs.CurrentHealth <= 0)
                continue;
            if (world.IsContained(candidate.Id) || world.IsCrashing(candidate.Id))
                continue;
            if (world.IsAirborne(candidate.Id) && world.GetUnitAltitude(candidate.Id) > FlightSystem.MinCrashAltitude)
                continue;

            float distSq = Vector2.DistanceSquared(impact2D, candidate.Position);
            if (distSq > radiusSq)
                continue;

            if (_combatCatalog.TryGetProfile(candidate.Definition, out UnitCombatProfile candProfile) &&
                candProfile.Armor.Side > 2.0f)
            {
                // Shaped-charge secondary blast only harms unarmored/soft-skin targets; armor requires direct hit.
                continue;
            }

            float dist = MathF.Sqrt(distSq);
            float falloff = Math.Clamp(1f - 0.65f * (dist / radius), 0.35f, 1f);
            float coverMult = _garrison is not null
                ? _garrison.GetIncomingCoverDamageMultiplier(world, candidate.Id)
                : 1.0f;
            int splashDamage = Math.Max(1, (int)MathF.Round(weapon.Damage * 0.45f * falloff * coverMult));
            world.ApplyDamage(candidate.Id, splashDamage, out bool killed);
            TotalDamageApplied += splashDamage;
            if (!killed)
                continue;

            bool alreadyQueued = false;
            for (int d = 0; d < _destroyedCount; d++)
            {
                if (_destroyedBuffer[d].Value == candidate.Id.Value)
                {
                    alreadyQueued = true;
                    break;
                }
            }
            if (alreadyQueued)
                continue;

            TotalUnitsDestroyed++;
            bool leavesWreck = true;
            if (_combatCatalog.TryGetProfile(candidate.Definition, out UnitCombatProfile victimProfile))
            {
                leavesWreck = victimProfile.LeavesWreck;
            }

            WreckState wreck = default;
            if (leavesWreck)
            {
                world.TryGetCombatState(candidate.Id, out WorldState.CombatState vCs);
                wreck = world.AddWreck(
                    candidate.Definition,
                    candidate.Position,
                    candidate.SupportSurface,
                    vCs.HullHeading,
                    vCs.TurretYaw,
                    tick,
                    candidate.Owner);
                _detection.NotifyWreckCreated(wreck, candidate.Owner, candidate.Id);
            }

            RecordDestroyedEvent(
                tick,
                candidate.Definition,
                candidate.Id,
                candidate.Owner,
                candidate.Position,
                candidate.SupportSurface,
                wreck.Id);

            if (_destroyedCount < _destroyedBuffer.Length)
            {
                _destroyedBuffer[_destroyedCount++] = candidate.Id;
            }

            if (_killCount < _kills.Length)
            {
                _kills[_killCount++] = new CombatKillRecord(
                    tick,
                    attacker.Id,
                    attacker.Definition,
                    attacker.Owner,
                    candidate.Id,
                    candidate.Definition,
                    candidate.Owner,
                    shotDistance);
            }
        }
    }

    public void SetBridgeDestructionSystem(BridgeDestructionSystem? bridgeDestruction)
    {
        _bridgeDestruction = bridgeDestruction;
        if (_bridgeDestruction is not null)
        {
            _bridgeDestruction.OnUnitLostToCollapse = HandleUnitLostToBridgeCollapse;
        }
    }

    private void HandleUnitLostToBridgeCollapse(WorldState world, int tick, EntityId victimId, Vector3 dropPos)
    {
        if (!world.TryGetUnit(victimId, out UnitState victim))
            return;

        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;

        for (int p = 1; p <= _maxSides; p++)
        {
            if (p == victim.Owner || _detection.IsEntityObservedBy(p, victimId))
            {
                AppendEvent(p, new CombatEventObservation(
                    eventId,
                    tick,
                    CombatEventKind.UnitDestroyed,
                    0,
                    dropPos,
                    dropPos,
                    p == victim.Owner ? victimId : default,
                    HitResult.Penetrated));
            }
        }

        TotalUnitsDestroyed++;
        world.RemoveUnit(victimId);
    }

    private void RecordBridgeImpactEvent(
        int tick,
        ushort presentationId,
        EntityId shooterId,
        int shooterOwner,
        StructureId bridgeId,
        Vector3 origin,
        Vector3 impactPoint,
        bool isDestroyed,
        WorldState world)
    {
        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;
        CombatEventKind kind = isDestroyed ? CombatEventKind.BridgeDestroyed : CombatEventKind.BridgeDamaged;

        for (int p = 1; p <= _maxSides; p++)
        {
            if (!_detection.IsBridgeObservedBy(p, bridgeId, world))
                continue;

            bool shooterVisible = p == shooterOwner ||
                (shooterId.Value != 0 && _detection.IsEntityObservedBy(p, shooterId));
            Vector3 safeOrigin = shooterVisible ? origin : impactPoint;

            AppendEvent(p, CombatEventObservation.ForStructure(
                eventId,
                tick,
                kind,
                presentationId,
                safeOrigin,
                impactPoint,
                bridgeId,
                isDestroyed ? HitResult.Penetrated : HitResult.None));
        }
    }

    private void RecordStructureImpactEvent(
        int tick,
        ushort presentationId,
        EntityId shooterId,
        int shooterOwner,
        StructureId structureId,
        Vector3 origin,
        Vector3 impactPoint,
        bool isFloorCollapse,
        bool isFullCollapse,
        WorldState world)
    {
        if (!world.TryGetDestructibleStructure(structureId, out DestructibleStructureState st))
            return;

        uint eventId = _nextEventId++;
        if (_nextEventId == 0) _nextEventId = 1;
        CombatEventKind kind = isFullCollapse
            ? CombatEventKind.StructureCollapsed
            : (isFloorCollapse ? CombatEventKind.StructureFloorCollapsed : CombatEventKind.StructureDamaged);

        for (int p = 1; p <= _maxSides; p++)
        {
            // Strict knowledge filter: only notify sides that actually observe the struck structure.
            if (!_detection.IsStructureObservedBy(p, in st, world))
                continue;

            // Never leak a hidden artillery or direct-fire shooter's origin to sides that do not observe the shooter.
            bool shooterVisible = p == shooterOwner ||
                (shooterId.Value != 0 && _detection.IsEntityObservedBy(p, shooterId));
            Vector3 safeOrigin = shooterVisible ? origin : impactPoint;

            AppendEvent(p, CombatEventObservation.ForStructure(
                eventId,
                tick,
                kind,
                presentationId,
                safeOrigin,
                impactPoint,
                structureId,
                (isFloorCollapse || isFullCollapse) ? HitResult.Penetrated : HitResult.None));
        }
    }

    private void ApplyGarrisonStructuralCasualties(
        WorldState world,
        int tick,
        StructureId structureId,
        int effectiveStructuralDamage,
        byte floorsLost,
        bool sectionCollapsed,
        bool immediateRemoval)
    {
        if (_garrison is null)
            return;

        int casualtyCount = _garrison.ComputeStructuralHitCasualties(
            world,
            structureId,
            effectiveStructuralDamage,
            floorsLost,
            sectionCollapsed,
            _garrisonCasualtyBuffer);

        for (int i = 0; i < casualtyCount; i++)
        {
            GarrisonCasualty c = _garrisonCasualtyBuffer[i];
            if (!world.TryGetUnit(c.UnitId, out UnitState victim))
                continue;

            world.ApplyDamage(c.UnitId, c.Damage, out bool killed);
            TotalDamageApplied += c.Damage;
            if (!killed)
                continue;

            _garrison.RecordCollapseCasualty();
            if (immediateRemoval)
            {
                TotalUnitsDestroyed++;
                RecordDestroyedEvent(tick, victim.Definition, victim.Id, victim.Owner, victim.Position, victim.SupportSurface);
                world.RemoveUnit(victim.Id);
                _navigation?.ClearUnit(victim.Id);
                _detection.NotifyEntityDestroyed(victim.Id);
            }
            else
            {
                bool alreadyQueued = false;
                for (int d = 0; d < _destroyedCount; d++)
                {
                    if (_destroyedBuffer[d].Value == victim.Id.Value)
                    {
                        alreadyQueued = true;
                        break;
                    }
                }
                if (!alreadyQueued && _destroyedCount < _destroyedBuffer.Length)
                {
                    TotalUnitsDestroyed++;
                    RecordDestroyedEvent(tick, victim.Definition, victim.Id, victim.Owner, victim.Position, victim.SupportSurface);
                    _destroyedBuffer[_destroyedCount++] = victim.Id;
                }
            }
        }
    }
}
