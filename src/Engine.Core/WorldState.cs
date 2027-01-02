using System.Numerics;
using Arch.Core;
using EcsWorld = Arch.Core.World;

namespace DeadGround.Engine;

// Arch handles never leave this storage adapter.
public sealed class WorldState : IDisposable
{
    private readonly EcsWorld _storage = EcsWorld.Create();
    private readonly Entity[] _entities;
    private readonly Dictionary<EntityId, int> _indices;
    private readonly int[] _playerTeams;
    private uint _nextId = 1;
    private bool _disposed;
    public HeightMap Map { get; }
    public int Count { get; private set; }
    public uint RemovalCount { get; private set; }
    public int Capacity => _entities.Length;
    internal EcsWorld Storage => _storage;

    public const int MaxWrecks = 128;
    private readonly WreckState[] _wrecks = new WreckState[MaxWrecks];
    private int _wreckCount;
    private uint _nextWreckId = 1;

    public int WreckCount => _wreckCount;
    public ReadOnlySpan<WreckState> Wrecks => _wrecks.AsSpan(0, _wreckCount);

    public WreckState AddWreck(
        ushort definition,
        Vector2 position,
        uint supportSurface,
        float hullHeading,
        float turretYaw,
        int destroyedTick,
        int originalOwner)
    {
        uint idVal = _nextWreckId++;
        if (_nextWreckId == 0) _nextWreckId = 1;
        WreckId id = new(idVal);
        WreckState wreck = new(
            id,
            definition,
            position,
            supportSurface,
            hullHeading,
            turretYaw,
            destroyedTick,
            originalOwner);

        if (_wreckCount < _wrecks.Length)
        {
            _wrecks[_wreckCount++] = wreck;
        }
        else
        {
            Array.Copy(_wrecks, 1, _wrecks, 0, _wrecks.Length - 1);
            _wrecks[^1] = wreck;
        }

        return wreck;
    }

    public void ClearWrecks()
    {
        _wreckCount = 0;
        _nextWreckId = 1;
    }

    public const int MaxSmokeClouds = 64;
    private readonly SmokeCloudState[] _smokeClouds = new SmokeCloudState[MaxSmokeClouds];
    private int _smokeCloudCount;
    private uint _nextSmokeCloudId = 1;

    public int SmokeCloudCount => _smokeCloudCount;
    public ReadOnlySpan<SmokeCloudState> SmokeClouds => _smokeClouds.AsSpan(0, _smokeCloudCount);

    public SmokeCloudState AddSmokeCloud(
        int owner,
        Vector2 position,
        uint supportSurface,
        float radius,
        float height,
        int createdTick,
        int expiresTick,
        ushort bloomTicks,
        ushort fadeTicks,
        float opticalDensity)
    {
        uint idVal = _nextSmokeCloudId++;
        if (_nextSmokeCloudId == 0) _nextSmokeCloudId = 1;
        SmokeCloudState cloud = new(
            new SmokeCloudId(idVal),
            owner,
            position,
            supportSurface,
            radius,
            height,
            createdTick,
            expiresTick,
            bloomTicks,
            fadeTicks,
            opticalDensity);

        if (_smokeCloudCount < _smokeClouds.Length)
        {
            _smokeClouds[_smokeCloudCount++] = cloud;
        }
        else if (owner == 0)
        {
            // Neutral collapse dust only recycles older neutral dust and never evicts active player smoke
            int evictIndex = -1;
            for (int i = 0; i < _smokeCloudCount; i++)
            {
                if (_smokeClouds[i].Owner == 0)
                {
                    evictIndex = i;
                    break;
                }
            }
            if (evictIndex < 0)
            {
                return default;
            }
            int remaining = _smokeCloudCount - evictIndex - 1;
            if (remaining > 0)
            {
                Array.Copy(_smokeClouds, evictIndex + 1, _smokeClouds, evictIndex, remaining);
            }
            _smokeClouds[^1] = cloud;
        }
        else
        {
            // Player smoke prefers evicting oldest neutral dust before evicting older player smoke
            int evictIndex = 0;
            for (int i = 0; i < _smokeCloudCount; i++)
            {
                if (_smokeClouds[i].Owner == 0)
                {
                    evictIndex = i;
                    break;
                }
            }
            int remaining = _smokeCloudCount - evictIndex - 1;
            if (remaining > 0)
            {
                Array.Copy(_smokeClouds, evictIndex + 1, _smokeClouds, evictIndex, remaining);
            }
            _smokeClouds[^1] = cloud;
        }

        return cloud;
    }

    public bool TryRefreshSmokeCloud(
        SmokeCloudId id,
        float radius,
        float height,
        int createdTick,
        int expiresTick,
        ushort bloomTicks,
        ushort fadeTicks)
    {
        if (id.Value == 0)
            return false;

        for (int i = 0; i < _smokeCloudCount; i++)
        {
            if (_smokeClouds[i].Id == id)
            {
                SmokeCloudState existing = _smokeClouds[i];
                _smokeClouds[i] = existing with
                {
                    Radius = MathF.Max(existing.Radius, radius),
                    Height = MathF.Max(existing.Height, height),
                    CreatedTick = createdTick,
                    ExpiresTick = Math.Max(existing.ExpiresTick, expiresTick),
                    BloomTicks = bloomTicks,
                    FadeTicks = fadeTicks
                };
                return true;
            }
        }
        return false;
    }

    public int RemoveExpiredSmokeClouds(int tick)
    {
        int removed = 0;
        int write = 0;
        for (int i = 0; i < _smokeCloudCount; i++)
        {
            if (_smokeClouds[i].IsExpired(tick))
            {
                removed++;
            }
            else
            {
                _smokeClouds[write++] = _smokeClouds[i];
            }
        }
        _smokeCloudCount = write;
        return removed;
    }

    public void ClearSmokeClouds()
    {
        _smokeCloudCount = 0;
        _nextSmokeCloudId = 1;
    }

    public const int MaxArtilleryProjectiles = 128;
    private readonly RocketProjectileState[] _artilleryProjectiles = new RocketProjectileState[MaxArtilleryProjectiles];
    private int _artilleryProjectileCount;

    public int ArtilleryProjectileCount => _artilleryProjectileCount;
    public ReadOnlySpan<RocketProjectileState> ArtilleryProjectiles => _artilleryProjectiles.AsSpan(0, _artilleryProjectileCount);

    public bool TryAddArtilleryProjectile(in RocketProjectileState projectile)
    {
        if (_artilleryProjectileCount >= _artilleryProjectiles.Length)
            return false;
        _artilleryProjectiles[_artilleryProjectileCount++] = projectile;
        return true;
    }

    public void RemoveArtilleryProjectileAt(int index)
    {
        if ((uint)index >= (uint)_artilleryProjectileCount)
            return;
        int remaining = _artilleryProjectileCount - index - 1;
        if (remaining > 0)
        {
            Array.Copy(_artilleryProjectiles, index + 1, _artilleryProjectiles, index, remaining);
        }
        _artilleryProjectileCount--;
        _artilleryProjectiles[_artilleryProjectileCount] = default;
    }

    public void ClearArtilleryProjectiles()
    {
        _artilleryProjectileCount = 0;
    }

    public const int MaxGuidedMissiles = 64;
    private readonly GuidedMissileState[] _guidedMissiles = new GuidedMissileState[MaxGuidedMissiles];
    private int _guidedMissileCount;
    private uint _nextGuidedMissileId = 1;

    public int GuidedMissileCount => _guidedMissileCount;
    public ReadOnlySpan<GuidedMissileState> GuidedMissiles => _guidedMissiles.AsSpan(0, _guidedMissileCount);

    public bool TryAddGuidedMissile(GuidedMissileState missile, out uint assignedId)
    {
        assignedId = 0;
        if (_guidedMissileCount >= _guidedMissiles.Length)
            return false;
        uint id = _nextGuidedMissileId++;
        if (_nextGuidedMissileId == 0) _nextGuidedMissileId = 1;
        missile.MissileId = id;
        _guidedMissiles[_guidedMissileCount++] = missile;
        assignedId = id;
        return true;
    }

    public ref GuidedMissileState GetGuidedMissileRef(int index) => ref _guidedMissiles[index];

    public void RemoveGuidedMissileAt(int index)
    {
        if ((uint)index >= (uint)_guidedMissileCount)
            return;
        int remaining = _guidedMissileCount - index - 1;
        if (remaining > 0)
        {
            Array.Copy(_guidedMissiles, index + 1, _guidedMissiles, index, remaining);
        }
        _guidedMissileCount--;
        _guidedMissiles[_guidedMissileCount] = default;
    }

    public void ClearGuidedMissiles()
    {
        _guidedMissileCount = 0;
        _nextGuidedMissileId = 1;
    }

    public const int MaxDestructibleStructures = 256;
    private readonly DestructibleStructureState[] _destructibleStructures = new DestructibleStructureState[MaxDestructibleStructures];
    private readonly Dictionary<StructureId, int> _destructibleStructureIndices = new(MaxDestructibleStructures);
    private int _destructibleStructureCount;

    public int DestructibleStructureCount => _destructibleStructureCount;
    public ReadOnlySpan<DestructibleStructureState> DestructibleStructures =>
        _destructibleStructures.AsSpan(0, _destructibleStructureCount);

    public bool TryRegisterDestructibleStructure(
        OpaqueStructure structure,
        int geometryIndex,
        in StructureDestructionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(structure);
        if (!profile.IsValid || geometryIndex < 0)
            return false;
        if (_destructibleStructureIndices.ContainsKey(structure.Id) ||
            _destructibleStructureCount >= _destructibleStructures.Length)
            return false;

        int index = _destructibleStructureCount++;
        _destructibleStructures[index] = new DestructibleStructureState
        {
            Id = structure.Id,
            GeometryIndex = geometryIndex,
            Min = structure.Min,
            Max = structure.Max,
            Profile = profile,
            Health = profile.MaxHealth,
            FloorsStanding = profile.FloorsTotal,
            FloorBreachMask = 0,
            FloorIntegrityPacked = StructureDestructionMath.CreateIntactFloorIntegrity(profile.FloorsTotal),
            LastDamagedTick = -1,
            CollapsedTick = -1
        };
        _destructibleStructureIndices[structure.Id] = index;
        return true;
    }

    public bool TryGetDestructibleStructureIndex(StructureId id, out int index) =>
        _destructibleStructureIndices.TryGetValue(id, out index);

    public bool TryGetDestructibleStructure(StructureId id, out DestructibleStructureState state)
    {
        if (_destructibleStructureIndices.TryGetValue(id, out int index))
        {
            state = _destructibleStructures[index];
            return true;
        }
        state = default;
        return false;
    }

    public ref DestructibleStructureState GetDestructibleStructureRef(int index) =>
        ref _destructibleStructures[index];

    public const int MaxBridges = 64;
    public const int FirstDynamicBridgeId = 100;
    private readonly BridgeRuntimeState[] _bridges = new BridgeRuntimeState[MaxBridges];
    private readonly BridgeStructure?[] _bridgeGeometries = new BridgeStructure?[MaxBridges];
    private readonly Dictionary<StructureId, int> _bridgeIndices = new(MaxBridges);
    private int _bridgeCount;
    private int _nextDynamicBridgeId = FirstDynamicBridgeId;

    public const int MaxBridgeLayers = 64;
    private readonly BridgeLayerUnitState[] _bridgeLayers = new BridgeLayerUnitState[MaxBridgeLayers];
    private readonly Dictionary<EntityId, int> _bridgeLayerIndices = new(MaxBridgeLayers);
    private int _bridgeLayerCount;

    public int BridgeCount => _bridgeCount;
    public ReadOnlySpan<BridgeRuntimeState> Bridges => _bridges.AsSpan(0, _bridgeCount);
    public int BridgeLayerCount => _bridgeLayerCount;
    public ReadOnlySpan<BridgeLayerUnitState> BridgeLayers => _bridgeLayers.AsSpan(0, _bridgeLayerCount);

    public StructureId AllocateDynamicBridgeId()
    {
        while (true)
        {
            StructureId candidate = new(_nextDynamicBridgeId++);
            if (!_bridgeIndices.ContainsKey(candidate))
                return candidate;
        }
    }

    public bool TryRegisterBridgeState(BridgeStructure bridge, int bridgeIndex)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        if (!bridge.IsDestructible || bridgeIndex < 0)
            return false;
        if (_bridgeIndices.ContainsKey(bridge.Id))
            return false;
        if (_bridgeCount >= _bridges.Length && !TryReclaimOldestDestroyedDynamicBridge())
            return false;

        int index = _bridgeCount++;
        _bridges[index] = new BridgeRuntimeState
        {
            Id = bridge.Id,
            BridgeIndex = bridgeIndex,
            Health = bridge.MaxHealth,
            MaxHealth = bridge.MaxHealth,
            StructuralArmor = bridge.StructuralArmor,
            State = BridgeDamageState.Intact,
            DestroyedTick = -1,
            IsDynamic = false,
            LayerKind = BridgeLayerKind.None,
            OwnerSide = 0,
            OwnerUnitId = default,
            DeployProgressPercent = 100
        };
        _bridgeGeometries[index] = bridge;
        _bridgeIndices[bridge.Id] = index;
        return true;
    }

    public bool TryRegisterDynamicBridge(
        BridgeStructure bridge,
        BridgeLayerKind kind,
        int ownerSide,
        EntityId ownerUnitId,
        BridgeDamageState initialState,
        byte deployProgressPercent,
        out int index)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        index = -1;
        if (_bridgeIndices.ContainsKey(bridge.Id))
            return false;
        if (_bridgeCount >= _bridges.Length && !TryReclaimOldestDestroyedDynamicBridge())
            return false;

        index = _bridgeCount++;
        _bridges[index] = new BridgeRuntimeState
        {
            Id = bridge.Id,
            BridgeIndex = index,
            Health = bridge.MaxHealth,
            MaxHealth = bridge.MaxHealth,
            StructuralArmor = bridge.StructuralArmor,
            State = initialState,
            DestroyedTick = -1,
            IsDynamic = true,
            LayerKind = kind,
            OwnerSide = ownerSide,
            OwnerUnitId = ownerUnitId,
            DeployProgressPercent = deployProgressPercent
        };
        _bridgeGeometries[index] = bridge;
        _bridgeIndices[bridge.Id] = index;
        return true;
    }

    public bool RemoveDynamicBridge(StructureId id)
    {
        if (!_bridgeIndices.TryGetValue(id, out int index) || !_bridges[index].IsDynamic)
            return false;

        int last = _bridgeCount - 1;
        _bridgeIndices.Remove(id);
        if (index != last)
        {
            _bridges[index] = _bridges[last];
            _bridgeGeometries[index] = _bridgeGeometries[last];
            if (_bridges[index].IsDynamic)
                _bridges[index].BridgeIndex = index;
            _bridgeIndices[_bridges[index].Id] = index;
        }
        _bridges[last] = default;
        _bridgeGeometries[last] = null;
        _bridgeCount = last;
        return true;
    }

    public bool HasCapacityForDynamicBridge()
    {
        if (_bridgeCount < _bridges.Length)
            return true;
        for (int i = 0; i < _bridgeCount; i++)
        {
            if (_bridges[i].IsDynamic && _bridges[i].IsDestroyed)
                return true;
        }
        return false;
    }

    public bool TryReclaimOldestDestroyedDynamicBridge()
    {
        int oldestIdx = -1;
        int oldestTick = int.MaxValue;
        for (int i = 0; i < _bridgeCount; i++)
        {
            ref readonly BridgeRuntimeState b = ref _bridges[i];
            if (!b.IsDynamic || !b.IsDestroyed)
                continue;
            int destroyedTick = b.DestroyedTick >= 0 ? b.DestroyedTick : 0;
            if (oldestIdx < 0 || destroyedTick < oldestTick)
            {
                oldestIdx = i;
                oldestTick = destroyedTick;
            }
        }
        return oldestIdx >= 0 && RemoveDynamicBridge(_bridges[oldestIdx].Id);
    }

    public bool TryGetBridgeIndex(StructureId id, out int index) =>
        _bridgeIndices.TryGetValue(id, out index);

    public bool TryGetBridgeState(StructureId id, out BridgeRuntimeState state)
    {
        if (_bridgeIndices.TryGetValue(id, out int index))
        {
            state = _bridges[index];
            return true;
        }
        state = default;
        return false;
    }

    public bool TryGetBridgeGeometry(StructureId id, out BridgeStructure bridge)
    {
        if (_bridgeIndices.TryGetValue(id, out int index) && _bridgeGeometries[index] is BridgeStructure geom)
        {
            bridge = geom;
            return true;
        }
        bridge = null!;
        return false;
    }

    public bool TryGetBridgeGeometry(uint bridgeId, out BridgeStructure bridge) =>
        TryGetBridgeGeometry(new StructureId((int)bridgeId), out bridge);

    public BridgeStructure? GetBridgeGeometryAt(int index) =>
        (uint)index < (uint)_bridgeCount ? _bridgeGeometries[index] : null;

    public float GetSurfaceHeight(StaticGeometry geometry, Vector2 position, uint supportSurface = 0)
    {
        if (supportSurface > 0 && TryGetBridgeGeometry(supportSurface, out BridgeStructure bridge))
        {
            if (bridge.Contains(position))
                return bridge.GetHeight(position);
        }
        return geometry.GetSurfaceHeight(position, supportSurface);
    }

    public ref BridgeRuntimeState GetBridgeStateRef(int index) =>
        ref _bridges[index];

    public bool IsBridgeDestroyed(StructureId id) =>
        _bridgeIndices.TryGetValue(id, out int index) && _bridges[index].IsDestroyed;

    public bool TryGetBridgeLayerState(EntityId unitId, out BridgeLayerUnitState state)
    {
        if (_bridgeLayerIndices.TryGetValue(unitId, out int index))
        {
            state = _bridgeLayers[index];
            return true;
        }
        state = default;
        return false;
    }

    public bool TryGetBridgeLayerIndex(EntityId unitId, out int index) =>
        _bridgeLayerIndices.TryGetValue(unitId, out index);

    public ref BridgeLayerUnitState GetBridgeLayerStateRef(int index) =>
        ref _bridgeLayers[index];

    public bool TryGetOrCreateBridgeLayerState(EntityId unitId, out int index)
    {
        if (_bridgeLayerIndices.TryGetValue(unitId, out index))
            return true;
        if (_bridgeLayerCount >= _bridgeLayers.Length)
        {
            index = -1;
            return false;
        }
        index = _bridgeLayerCount++;
        _bridgeLayers[index] = new BridgeLayerUnitState
        {
            UnitId = unitId,
            Phase = BridgeLayerPhase.Packed
        };
        _bridgeLayerIndices[unitId] = index;
        return true;
    }

    public bool RemoveBridgeLayerState(EntityId unitId)
    {
        if (!_bridgeLayerIndices.TryGetValue(unitId, out int index))
            return false;
        int last = _bridgeLayerCount - 1;
        _bridgeLayerIndices.Remove(unitId);
        if (index != last)
        {
            _bridgeLayers[index] = _bridgeLayers[last];
            _bridgeLayerIndices[_bridgeLayers[index].UnitId] = index;
        }
        _bridgeLayers[last] = default;
        _bridgeLayerCount = last;
        return true;
    }

    public int CopyGuidedMissileObservations(int currentTick, Span<GuidedMissileObservation> destination)
    {
        int count = Math.Min(_guidedMissileCount, destination.Length);
        for (int i = 0; i < count; i++)
        {
            ref readonly GuidedMissileState m = ref _guidedMissiles[i];
            GuidedMissileFlags flags = GuidedMissileFlags.None;
            if (currentTick - m.LaunchedTick < m.MotorBurnTicks)
                flags |= GuidedMissileFlags.MotorBurning;
            if (m.Decoyed)
                flags |= GuidedMissileFlags.Decoyed;
            destination[i] = new GuidedMissileObservation(m.MissileId, m.PresentationId, m.Position, m.Velocity, flags);
        }
        return count;
    }

    private record struct Identity(EntityId Id, int Owner, ushort Definition);

    public sealed class ContainerData
    {
        public int Capacity;
        public int ReservedSeats;
        public int PassengerCount;
        public int UsedSlots;
        public readonly EntityId[] Passengers = new EntityId[32];
        public readonly int[] PassengerSlots = new int[32];
    }

    public readonly record struct PendingDisembarkOrder(
        uint Sequence,
        int Player,
        Vector2 Target,
        uint Surface,
        int WaitTicks = 0);

    private readonly Dictionary<EntityId, ContainerData> _containers = new();
    private readonly List<EntityId> _containerIds = new(32);
    private readonly record struct GarrisonMembership(StructureId StructureId, GarrisonSlotKind SlotKind);
    private readonly record struct PendingEnterBuildingOrder(
        StructureId StructureId,
        GarrisonSlotKind SlotKind,
        Vector2 EntrancePos,
        int TransferTicksRemaining = 0);

    private readonly Dictionary<EntityId, EntityId> _containedIn = new();
    private readonly Dictionary<EntityId, GarrisonMembership> _garrisonedIn = new(128);
    private readonly Dictionary<EntityId, PendingEnterBuildingOrder> _pendingEnterOrders = new(128);
    private readonly Dictionary<EntityId, int> _unitLastFiredTicks = new(256);
    private readonly Dictionary<EntityId, EntityId> _boardingOrders = new();
    private readonly Dictionary<EntityId, int> _boardingSlots = new();
    private readonly Dictionary<EntityId, PendingDisembarkOrder> _pendingDisembarks = new();

    public WorldState(HeightMap map, int capacity = 1024, ReadOnlySpan<int> playerTeams = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Map = map;
        _entities = new Entity[capacity];
        _indices = new Dictionary<EntityId, int>(capacity);
        _playerTeams = new int[Simulation.MaxPlayers];
        for (int i = 0; i < _playerTeams.Length; i++)
        {
            _playerTeams[i] = MatchSetup.ResolveTeam(playerTeams, i + 1);
        }
    }

    public void SetPlayerTeam(int player, int team)
    {
        if (player >= 1 && player <= _playerTeams.Length)
        {
            _playerTeams[player - 1] = team;
        }
    }

    public int GetPlayerTeam(int player) =>
        (player >= 1 && player <= _playerTeams.Length) ? _playerTeams[player - 1] : player;

    public bool AreHostile(int playerA, int playerB) =>
        playerA != playerB && GetPlayerTeam(playerA) != GetPlayerTeam(playerB);

    public record struct CombatState(
        int CurrentHealth,
        int MaxHealth,
        int Ammunition,
        int ReloadTicksRemaining,
        bool HasAttackOrder,
        ContactId TargetContactId,
        EntityId TargetEntityId,
        AttackExecutionStatus Status,
        FireStance Stance = FireStance.FireAtWill,
        Vector2 PursuitDestination = default,
        EntityId LastTookFireAttacker = default,
        int LastTookFireTick = -1,
        int LastPursuitRequestTick = -1,
        float TurretYaw = 0f,
        float HullHeading = 0f,
        int ConsecutiveShotsOnTarget = 0,
        EntityId LastTargetEntityId = default,
        Vector2 LastTargetPosition = default,
        int LastMovedTick = -1,
        bool HasSwitchedTargetThisReload = false,
        bool HasAttackGroundOrder = false,
        Vector3 AttackGroundTarget = default,
        StructureId AttackGroundStructureId = default,
        int SecondaryAmmo1 = 0,
        int SecondaryReload1 = 0,
        int SecondaryAmmo2 = 0,
        int SecondaryReload2 = 0,
        byte ActiveWeaponSlot = 0,
        int RocketSalvoRemaining = 0,
        int RocketSalvoCooldownTicks = 0,
        Vector3 RocketSalvoTarget = default,
        byte RocketSalvoPodToggle = 0,
        bool SecondaryAmmoInitialized = false);

    public record struct UnitSmokeState(
        bool Initialized,
        bool HasCapability,
        int ChargesRemaining,
        int CooldownTicksRemaining,
        int ActiveEmitTicksRemaining,
        int EmitIntervalRemaining,
        bool HasLastCloud,
        Vector2 LastCloudPosition,
        int LastCloudTick);

    public record struct UnitFlightState(
        bool Initialized,
        bool HasCapability,
        FlightPhase Phase,
        AltitudeBand DesiredBand,
        float Altitude,
        Vector2 Velocity,
        Vector2 TargetPosition,
        bool HasMoveTarget,
        bool LandOnArrival,
        bool HasFinalFacing,
        float FinalFacing,
        float PitchRad,
        float RollRad,
        float CrashSpinVelocity,
        int CrashTicks,
        EntityId CrashKillerId,
        ushort CrashKillerDefinition,
        int CrashKillerOwner,
        float CrashShotDistance,
        bool FastRopePending = false,
        bool FastRopeActive = false,
        int FastRopeCooldownTicks = 0,
        EntityId SlingLoadId = default,
        EntityId PendingSlingTargetId = default,
        bool SlingDropPending = false,
        int SlingActionTicks = 0,
        EntityId SlungById = default,
        float SlungAltitude = 0f);

    public record struct UnitArtilleryState(
        bool HasFireMission,
        Vector2 Target,
        int SetupTicksRemaining,
        int SalvoRemaining,
        int SalvoIntervalRemaining,
        float GunPitchRad,
        int NextTubeIndex);

    public record struct UnitCountermeasureState(
        bool Initialized,
        bool HasFlares,
        int ChargesRemaining,
        int CooldownTicksRemaining,
        int ActiveTicksRemaining,
        bool AutoFlaresEnabled,
        bool MissileWarningActive,
        int LastFlareBurstTick);

    public EntityId CreateUnit(
        int owner,
        ushort definition,
        Vector2 position,
        float speed,
        int maxHealth = 100,
        int ammo = 0,
        float initialTurretYaw = 0f,
        uint initialSupportSurface = 0,
        int passengerCapacity = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Count == Capacity) throw new InvalidOperationException("World capacity exceeded.");
        if (owner < 1 || !Map.Contains(position) || !float.IsFinite(speed) || speed <= 0)
            throw new ArgumentException("Invalid unit definition or position.");
        EntityId id = new(_nextId);
        _nextId = checked(_nextId + 1);
        CombatState combat = new(
            maxHealth,
            maxHealth,
            ammo,
            0,
            false,
            default,
            default,
            AttackExecutionStatus.None,
            FireStance.FireAtWill,
            Vector2.Zero,
            default,
            -1,
            -1,
            initialTurretYaw,
            initialTurretYaw);
        Entity entity = _storage.Create(new Identity(id, owner, definition),
            new Position(position), new Motion(position, speed, false, initialSupportSurface), combat, default(UnitSmokeState), default(UnitFlightState), default(UnitArtilleryState), default(UnitCountermeasureState));
        _entities[Count] = entity;
        _indices.Add(id, Count++);

        if (passengerCapacity > 0)
        {
            RegisterContainer(id, passengerCapacity);
        }

        return id;
    }

    public bool RemoveUnit(EntityId id)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;

        // Clean up sling load relationships before removing entity from storage
        UnitFlightState removedFlight = _storage.Get<UnitFlightState>(_entities[index]);
        if (removedFlight.SlingLoadId != default && TryGetFlightState(removedFlight.SlingLoadId, out UnitFlightState loadFs))
        {
            loadFs.SlungById = default;
            loadFs.SlungAltitude = 0f;
            SetFlightState(removedFlight.SlingLoadId, in loadFs);
        }
        if (removedFlight.SlungById != default && TryGetFlightState(removedFlight.SlungById, out UnitFlightState carrierFs))
        {
            if (carrierFs.SlingLoadId == id)
            {
                carrierFs.SlingLoadId = default;
                carrierFs.SlingDropPending = false;
                carrierFs.SlingActionTicks = 0;
            }
            if (carrierFs.PendingSlingTargetId == id)
            {
                carrierFs.PendingSlingTargetId = default;
                carrierFs.SlingActionTicks = 0;
            }
            SetFlightState(removedFlight.SlungById, in carrierFs);
        }

        _indices.Remove(id);
        RemoveBridgeLayerState(id);

        if (_boardingOrders.Remove(id, out EntityId targetTransport))
        {
            int slots = _boardingSlots.Remove(id, out int reservedSlots) ? reservedSlots : 1;
            ReleaseSeatReservation(targetTransport, slots);
        }
        else
        {
            _boardingSlots.Remove(id);
        }
        _pendingDisembarks.Remove(id);
        _garrisonedIn.Remove(id);
        _pendingEnterOrders.Remove(id);
        _unitLastFiredTicks.Remove(id);
        if (_containedIn.Remove(id, out EntityId containerId))
        {
            if (_containers.TryGetValue(containerId, out ContainerData? c))
            {
                int pIdx = Array.IndexOf(c.Passengers, id, 0, c.PassengerCount);
                if (pIdx >= 0)
                {
                    int freedSlots = Math.Max(1, c.PassengerSlots[pIdx]);
                    for (int i = pIdx; i < c.PassengerCount - 1; i++)
                    {
                        c.Passengers[i] = c.Passengers[i + 1];
                        c.PassengerSlots[i] = c.PassengerSlots[i + 1];
                    }
                    c.PassengerCount--;
                    c.UsedSlots = Math.Max(0, c.UsedSlots - freedSlots);
                    c.Passengers[c.PassengerCount] = default;
                    c.PassengerSlots[c.PassengerCount] = 0;
                }
            }
        }
        if (_containers.Remove(id, out ContainerData? container))
        {
            _containerIds.Remove(id);
            for (int i = 0; i < container.PassengerCount; i++)
            {
                _containedIn.Remove(container.Passengers[i]);
            }
        }

        _storage.Destroy(_entities[index]);
        Count--;
        RemovalCount++;
        if (index != Count)
        {
            _entities[index] = _entities[Count];
            _indices[_storage.Get<Identity>(_entities[index]).Id] = index;
        }
        return true;
    }

    public void RegisterContainer(EntityId id, int capacity)
    {
        if (capacity > 0)
        {
            _containers[id] = new ContainerData { Capacity = capacity };
            if (!_containerIds.Contains(id)) _containerIds.Add(id);
        }
    }

    public bool IsContainer(EntityId id) => _containers.ContainsKey(id);
    public int ContainerCount => _containerIds.Count;
    public EntityId GetContainerIdAt(int index) => _containerIds[index];
    public int GetContainerCapacity(EntityId id) => _containers.TryGetValue(id, out ContainerData? c) ? c.Capacity : 0;
    public int GetPassengerCount(EntityId id) => _containers.TryGetValue(id, out ContainerData? c) ? c.PassengerCount : 0;
    public int GetUsedCargoSlots(EntityId id) => _containers.TryGetValue(id, out ContainerData? c) ? c.UsedSlots : 0;
    public int GetReservedSeats(EntityId id) => _containers.TryGetValue(id, out ContainerData? c) ? c.ReservedSeats : 0;
    public int GetAvailableSeats(EntityId id) => _containers.TryGetValue(id, out ContainerData? c) ? Math.Max(0, c.Capacity - c.UsedSlots - c.ReservedSeats) : 0;

    public bool TryReserveSeat(EntityId transportId, int slots = 1)
    {
        int required = Math.Max(1, slots);
        if (_containers.TryGetValue(transportId, out ContainerData? c))
        {
            if (c.UsedSlots + c.ReservedSeats + required <= c.Capacity)
            {
                c.ReservedSeats += required;
                return true;
            }
        }
        return false;
    }

    public void ReleaseSeatReservation(EntityId transportId, int slots = 1)
    {
        int release = Math.Max(1, slots);
        if (_containers.TryGetValue(transportId, out ContainerData? c) && c.ReservedSeats > 0)
        {
            c.ReservedSeats = Math.Max(0, c.ReservedSeats - release);
        }
    }

    public bool IsContained(EntityId unitId) => _containedIn.ContainsKey(unitId);
    public EntityId GetContainerId(EntityId unitId) => _containedIn.TryGetValue(unitId, out EntityId cId) ? cId : default;

    public bool IsGarrisoned(EntityId unitId) => _garrisonedIn.ContainsKey(unitId);

    public bool TryGetGarrison(EntityId unitId, out StructureId structureId, out GarrisonSlotKind slotKind)
    {
        if (_garrisonedIn.TryGetValue(unitId, out GarrisonMembership m))
        {
            structureId = m.StructureId;
            slotKind = m.SlotKind;
            return true;
        }
        structureId = default;
        slotKind = GarrisonSlotKind.None;
        return false;
    }

    public StructureId GetGarrisonStructureId(EntityId unitId) =>
        _garrisonedIn.TryGetValue(unitId, out GarrisonMembership m) ? m.StructureId : default;

    public GarrisonSlotKind GetGarrisonSlotKind(EntityId unitId) =>
        _garrisonedIn.TryGetValue(unitId, out GarrisonMembership m) ? m.SlotKind : GarrisonSlotKind.None;

    public void SetGarrisonMembership(EntityId unitId, StructureId structureId, GarrisonSlotKind slotKind)
    {
        if (structureId == default || slotKind == GarrisonSlotKind.None)
        {
            _garrisonedIn.Remove(unitId);
            return;
        }
        _garrisonedIn[unitId] = new GarrisonMembership(structureId, slotKind);
    }

    public void ClearGarrisonMembership(EntityId unitId) => _garrisonedIn.Remove(unitId);

    public bool TryGetPendingEnterOrder(EntityId unitId, out StructureId structureId, out GarrisonSlotKind slotKind, out Vector2 entrancePos) =>
        TryGetPendingEnterOrder(unitId, out structureId, out slotKind, out entrancePos, out _);

    public bool TryGetPendingEnterOrder(
        EntityId unitId,
        out StructureId structureId,
        out GarrisonSlotKind slotKind,
        out Vector2 entrancePos,
        out int transferTicksRemaining)
    {
        if (_pendingEnterOrders.TryGetValue(unitId, out PendingEnterBuildingOrder order))
        {
            structureId = order.StructureId;
            slotKind = order.SlotKind;
            entrancePos = order.EntrancePos;
            transferTicksRemaining = order.TransferTicksRemaining;
            return true;
        }
        structureId = default;
        slotKind = GarrisonSlotKind.None;
        entrancePos = default;
        transferTicksRemaining = 0;
        return false;
    }

    public void SetPendingEnterOrder(
        EntityId unitId,
        StructureId structureId,
        GarrisonSlotKind slotKind,
        Vector2 entrancePos,
        int transferTicksRemaining = 0)
    {
        _pendingEnterOrders[unitId] = new PendingEnterBuildingOrder(structureId, slotKind, entrancePos, transferTicksRemaining);
    }

    public void ClearPendingEnterOrder(EntityId unitId) => _pendingEnterOrders.Remove(unitId);

    public void RecordUnitFired(EntityId unitId, int tick) => _unitLastFiredTicks[unitId] = tick;

    public int GetUnitLastFiredTick(EntityId unitId) =>
        _unitLastFiredTicks.TryGetValue(unitId, out int t) ? t : -1;

    public ReadOnlySpan<EntityId> GetPassengers(EntityId transportId)
    {
        if (_containers.TryGetValue(transportId, out ContainerData? c))
            return c.Passengers.AsSpan(0, c.PassengerCount);
        return [];
    }

    public bool Board(EntityId transportId, EntityId passengerId, int slots = 1)
    {
        int required = Math.Max(1, slots);
        if (!_containers.TryGetValue(transportId, out ContainerData? c)) return false;
        if (c.PassengerCount >= c.Passengers.Length) return false;
        if (c.UsedSlots + required > c.Capacity) return false;
        if (_containedIn.ContainsKey(passengerId)) return false;

        if (_boardingOrders.Remove(passengerId))
        {
            int reserved = _boardingSlots.Remove(passengerId, out int s) ? s : required;
            if (c.ReservedSeats > 0) c.ReservedSeats = Math.Max(0, c.ReservedSeats - reserved);
        }
        else
        {
            _boardingSlots.Remove(passengerId);
        }

        c.Passengers[c.PassengerCount] = passengerId;
        c.PassengerSlots[c.PassengerCount] = required;
        c.PassengerCount++;
        c.UsedSlots += required;
        _containedIn[passengerId] = transportId;

        if (TryGetUnit(transportId, out UnitState transport))
        {
            SetPosition(passengerId, transport.Position);
            UpdateUnitNavigation(passengerId, transport.Position, transport.Position, false, supportSurface: transport.SupportSurface);
        }
        return true;
    }

    public bool Disembark(EntityId transportId, EntityId passengerId, Vector2 destination, uint supportSurface = 0)
    {
        if (!_containers.TryGetValue(transportId, out ContainerData? c)) return false;
        if (!_containedIn.TryGetValue(passengerId, out EntityId containerId) || containerId != transportId) return false;

        int idx = -1;
        for (int i = 0; i < c.PassengerCount; i++)
        {
            if (c.Passengers[i] == passengerId)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return false;

        int freedSlots = Math.Max(1, c.PassengerSlots[idx]);
        for (int i = idx; i < c.PassengerCount - 1; i++)
        {
            c.Passengers[i] = c.Passengers[i + 1];
            c.PassengerSlots[i] = c.PassengerSlots[i + 1];
        }
        c.PassengerCount--;
        c.UsedSlots = Math.Max(0, c.UsedSlots - freedSlots);
        c.Passengers[c.PassengerCount] = default;
        c.PassengerSlots[c.PassengerCount] = 0;
        _containedIn.Remove(passengerId);

        SetPosition(passengerId, destination);
        UpdateUnitNavigation(passengerId, destination, destination, false, supportSurface: supportSurface);
        return true;
    }

    public bool SetBoardingOrder(EntityId unitId, EntityId transportId, int slots = 1)
    {
        _boardingOrders[unitId] = transportId;
        _boardingSlots[unitId] = Math.Max(1, slots);
        return true;
    }

    public bool TryGetBoardingTarget(EntityId unitId, out EntityId transportId) => _boardingOrders.TryGetValue(unitId, out transportId);

    public int GetBoardingSlots(EntityId unitId) => _boardingSlots.TryGetValue(unitId, out int s) ? s : 1;

    public bool ClearBoardingOrder(EntityId unitId)
    {
        if (_boardingOrders.Remove(unitId, out EntityId transportId))
        {
            int slots = _boardingSlots.Remove(unitId, out int s) ? s : 1;
            ReleaseSeatReservation(transportId, slots);
            return true;
        }
        _boardingSlots.Remove(unitId);
        return false;
    }

    public int PendingDisembarkCount => _pendingDisembarks.Count;

    public void SetPendingDisembark(EntityId transportId, uint sequence, int player, Vector2 target, uint surface)
    {
        _pendingDisembarks[transportId] = new PendingDisembarkOrder(sequence, player, target, surface);
    }

    public bool TryGetPendingDisembark(EntityId transportId, out PendingDisembarkOrder order) =>
        _pendingDisembarks.TryGetValue(transportId, out order);

    public void UpdatePendingDisembark(EntityId transportId, PendingDisembarkOrder order) =>
        _pendingDisembarks[transportId] = order;

    public bool ClearPendingDisembark(EntityId transportId) =>
        _pendingDisembarks.Remove(transportId);

    public void UpdateContainedPositions()
    {
        for (int k = 0; k < _containerIds.Count; k++)
        {
            EntityId transportId = _containerIds[k];
            if (!_containers.TryGetValue(transportId, out ContainerData? container) || container.PassengerCount == 0)
                continue;
            if (!TryGetUnit(transportId, out UnitState transport))
                continue;

            for (int i = 0; i < container.PassengerCount; i++)
            {
                EntityId passengerId = container.Passengers[i];
                SetPosition(passengerId, transport.Position);
                UpdateUnitNavigation(passengerId, transport.Position, transport.Position, false, supportSurface: transport.SupportSurface);
            }
        }
    }

    public UnitState GetUnitAt(int index)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        Entity entity = _entities[index];
        ref Identity identity = ref _storage.Get<Identity>(entity);
        ref Motion motion = ref _storage.Get<Motion>(entity);
        return new UnitState(identity.Id, identity.Owner, identity.Definition,
            _storage.Get<Position>(entity).Value, motion.Target, motion.Active, motion.SupportSurface);
    }

    public bool TryGetUnit(EntityId id, out UnitState unit)
    {
        if (_indices.TryGetValue(id, out int index)) { unit = GetUnitAt(index); return true; }
        unit = default;
        return false;
    }

    internal bool SetMoveTarget(int player, EntityId id, Vector2 target)
    {
        if (!Map.Contains(target) || !_indices.TryGetValue(id, out int index)) return false;
        Entity entity = _entities[index];
        if (_storage.Get<Identity>(entity).Owner != player) return false;
        ref Motion motion = ref _storage.Get<Motion>(entity);
        motion.Target = target;
        motion.Active = true;
        return true;
    }

    public bool SetPosition(EntityId id, Vector2 position)
    {
        if (!Map.Contains(position) || !_indices.TryGetValue(id, out int index)) return false;
        Entity entity = _entities[index];
        _storage.Get<Position>(entity).Value = position;
        return true;
    }

    public float GetUnitSpeed(EntityId id) =>
        _indices.TryGetValue(id, out int index) ? _storage.Get<Motion>(_entities[index]).Speed : 0f;

    internal bool UpdateUnitNavigation(EntityId id, Vector2 position, Vector2 target, bool active, int tick = -1, uint? supportSurface = null, float? hullHeading = null)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        Entity entity = _entities[index];
        ref Position pos = ref _storage.Get<Position>(entity);
        ref Motion motion = ref _storage.Get<Motion>(entity);
        ref CombatState combat = ref _storage.Get<CombatState>(entity);

        if (hullHeading.HasValue)
        {
            TurnHullTo(ref combat, hullHeading.Value, tick);
            if (position != pos.Value && tick >= 0)
            {
                combat.LastMovedTick = tick;
                combat.ConsecutiveShotsOnTarget = 0;
            }
        }
        else
        {
            Vector2 step = position - pos.Value;
            if (step.LengthSquared() > 0.0001f)
            {
                TurnHullAlong(ref combat, step);
                if (tick >= 0)
                {
                    combat.LastMovedTick = tick;
                }
                combat.ConsecutiveShotsOnTarget = 0;
            }
        }

        pos.Value = position;
        motion.Target = target;
        motion.Active = active;
        if (supportSurface.HasValue)
        {
            motion.SupportSurface = supportSurface.Value;
        }
        return true;
    }

    public bool TryGetCombatState(EntityId id, out CombatState combat)
    {
        if (_indices.TryGetValue(id, out int index))
        {
            combat = _storage.Get<CombatState>(_entities[index]);
            return true;
        }
        combat = default;
        return false;
    }

    public bool SetCombatState(EntityId id, in CombatState combat)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        _storage.Get<CombatState>(_entities[index]) = combat;
        return true;
    }

    public bool TryGetSmokeState(EntityId id, out UnitSmokeState smoke)
    {
        if (_indices.TryGetValue(id, out int index))
        {
            smoke = _storage.Get<UnitSmokeState>(_entities[index]);
            return true;
        }
        smoke = default;
        return false;
    }

    public bool SetSmokeState(EntityId id, in UnitSmokeState smoke)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        _storage.Get<UnitSmokeState>(_entities[index]) = smoke;
        return true;
    }

    public bool TryGetFlightState(EntityId id, out UnitFlightState flight)
    {
        if (_indices.TryGetValue(id, out int index))
        {
            flight = _storage.Get<UnitFlightState>(_entities[index]);
            return true;
        }
        flight = default;
        return false;
    }

    public bool SetFlightState(EntityId id, in UnitFlightState flight)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        _storage.Get<UnitFlightState>(_entities[index]) = flight;
        return true;
    }

    public bool TryGetArtilleryState(EntityId id, out UnitArtilleryState artillery)
    {
        if (_indices.TryGetValue(id, out int index))
        {
            artillery = _storage.Get<UnitArtilleryState>(_entities[index]);
            return true;
        }
        artillery = default;
        return false;
    }

    public bool SetArtilleryState(EntityId id, in UnitArtilleryState artillery)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        _storage.Get<UnitArtilleryState>(_entities[index]) = artillery;
        return true;
    }

    public bool TryGetCountermeasureState(EntityId id, out UnitCountermeasureState cm)
    {
        if (_indices.TryGetValue(id, out int index))
        {
            cm = _storage.Get<UnitCountermeasureState>(_entities[index]);
            return true;
        }
        cm = default;
        return false;
    }

    public bool SetCountermeasureState(EntityId id, in UnitCountermeasureState cm)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        _storage.Get<UnitCountermeasureState>(_entities[index]) = cm;
        return true;
    }

    public CountermeasureFlags GetCountermeasureFlags(EntityId id)
    {
        if (!TryGetCountermeasureState(id, out UnitCountermeasureState cm) || !cm.HasFlares)
            return CountermeasureFlags.None;
        CountermeasureFlags flags = CountermeasureFlags.HasFlares;
        if (cm.ActiveTicksRemaining > 0)
            flags |= CountermeasureFlags.FlaresActive;
        if (cm.AutoFlaresEnabled)
            flags |= CountermeasureFlags.AutoFlares;
        if (cm.MissileWarningActive)
            flags |= CountermeasureFlags.MissileWarning;
        return flags;
    }

    public bool ClearFireMission(EntityId id)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        ref UnitArtilleryState art = ref _storage.Get<UnitArtilleryState>(_entities[index]);
        if (!art.HasFireMission)
            return false;
        art.HasFireMission = false;
        art.SetupTicksRemaining = 0;
        art.SalvoRemaining = 0;
        art.SalvoIntervalRemaining = 0;
        ref CombatState cs = ref _storage.Get<CombatState>(_entities[index]);
        if (cs.Status == AttackExecutionStatus.Aiming)
        {
            cs.Status = AttackExecutionStatus.None;
        }
        return true;
    }

    public ArtilleryFlags GetArtilleryFlags(EntityId id)
    {
        if (!TryGetArtilleryState(id, out UnitArtilleryState art) || !art.HasFireMission)
            return ArtilleryFlags.None;
        if (art.SetupTicksRemaining > 0)
            return ArtilleryFlags.SettingUp;
        return ArtilleryFlags.Firing;
    }

    public bool IsAircraft(EntityId id) =>
        TryGetFlightState(id, out UnitFlightState flight) && flight.HasCapability;

    public bool IsAirborne(EntityId id) =>
        TryGetFlightState(id, out UnitFlightState flight) && flight.HasCapability && flight.Phase != FlightPhase.Ground;

    public bool IsCrashing(EntityId id) =>
        TryGetFlightState(id, out UnitFlightState flight) && flight.HasCapability && flight.Phase == FlightPhase.Crashing;

    public bool IsSlung(EntityId id) =>
        TryGetFlightState(id, out UnitFlightState flight) && flight.SlungById != default;

    public EntityId GetSlungBy(EntityId id) =>
        TryGetFlightState(id, out UnitFlightState flight) ? flight.SlungById : default;

    public EntityId GetSlingLoad(EntityId id) =>
        TryGetFlightState(id, out UnitFlightState flight) ? flight.SlingLoadId : default;

    public FlightStateFlags GetFlightFlags(EntityId id)
    {
        if (!TryGetFlightState(id, out UnitFlightState flight) || !flight.HasCapability)
            return FlightStateFlags.None;
        FlightStateFlags flags = FlightStateFlags.None;
        if (flight.FastRopeActive)
            flags |= FlightStateFlags.FastRopeActive;
        if (flight.PendingSlingTargetId != default && flight.SlingActionTicks > 0)
            flags |= FlightStateFlags.SlingHookupActive;
        if (flight.SlingDropPending && flight.SlingActionTicks > 0)
            flags |= FlightStateFlags.SlingDropActive;
        return flags;
    }

    public float GetUnitAltitude(EntityId id)
    {
        if (!TryGetFlightState(id, out UnitFlightState flight))
            return 0f;
        if (flight.HasCapability)
            return flight.Altitude;
        return flight.SlungById != default ? flight.SlungAltitude : 0f;
    }

    public bool ApplyDamage(EntityId id, int damage, out bool destroyed)
    {
        destroyed = false;
        if (!_indices.TryGetValue(id, out int index)) return false;
        ref CombatState combat = ref _storage.Get<CombatState>(_entities[index]);
        bool wasAlive = combat.CurrentHealth > 0;
        combat.CurrentHealth = Math.Max(0, combat.CurrentHealth - damage);
        destroyed = wasAlive && combat.CurrentHealth == 0;
        return true;
    }

    public bool ClearAttackOrder(EntityId id)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        ref CombatState combat = ref _storage.Get<CombatState>(_entities[index]);
        // Only an ordered target is dropped. A target picked by auto-fire stays, so a unit driving off
        // keeps its gun on it; the combat system drops it as soon as it is no longer valid.
        if (combat.HasAttackOrder)
        {
            combat.TargetContactId = default;
            combat.TargetEntityId = default;
            combat.Status = AttackExecutionStatus.None;
        }
        combat.HasAttackOrder = false;
        combat.HasAttackGroundOrder = false;
        combat.AttackGroundTarget = default;
        combat.AttackGroundStructureId = default;
        combat.PursuitDestination = default;
        combat.LastPursuitRequestTick = -1;
        combat.RocketSalvoRemaining = 0;
        combat.RocketSalvoCooldownTicks = 0;
        combat.RocketSalvoTarget = default;
        return true;
    }

    public bool SetAttackGroundOrder(EntityId id, Vector3 targetPoint, StructureId targetStructure = default)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        ref CombatState combat = ref _storage.Get<CombatState>(_entities[index]);
        combat.HasAttackOrder = false;
        combat.TargetContactId = default;
        combat.TargetEntityId = default;
        combat.PursuitDestination = default;
        combat.LastPursuitRequestTick = -1;
        combat.HasAttackGroundOrder = true;
        combat.AttackGroundTarget = targetPoint;
        combat.AttackGroundStructureId = targetStructure;
        combat.RocketSalvoRemaining = 0;
        combat.RocketSalvoCooldownTicks = 0;
        combat.RocketSalvoTarget = default;
        combat.Status = AttackExecutionStatus.None;
        return true;
    }

    public bool SetFireStance(EntityId id, FireStance stance)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        ref CombatState combat = ref _storage.Get<CombatState>(_entities[index]);
        combat.Stance = stance;
        if (stance == FireStance.HoldFire)
        {
            combat.RocketSalvoRemaining = 0;
            combat.RocketSalvoCooldownTicks = 0;
            combat.RocketSalvoTarget = default;
        }
        return true;
    }

    /// <summary>
    /// Steers the hull to a specified world heading.
    /// With no target the turret rides on the hull, so a hull turn carries the gun along. With a target
    /// the gunner keeps the gun on it while the hull turns, so the gun's world bearing stays.
    /// </summary>
    internal static void TurnHullTo(ref CombatState combat, float newHullHeading, int tick = -1)
    {
        float delta = CombatSystem.ShorterArcDelta(combat.HullHeading, newHullHeading);
        if (MathF.Abs(delta) > 0.0001f)
        {
            if (combat.TargetContactId.Value == 0 && !combat.HasAttackGroundOrder)
                combat.TurretYaw = CombatSystem.NormalizeYaw(combat.TurretYaw + delta);
            combat.HullHeading = CombatSystem.NormalizeYaw(newHullHeading);
            if (tick >= 0)
            {
                combat.LastMovedTick = tick;
            }
            combat.ConsecutiveShotsOnTarget = 0;
        }
    }

    /// <summary>
    /// The hull faces the way the unit just moved. Until hull turn rates land (TDD 9.5) it turns at once.
    /// With no target the turret rides on the hull, so a hull turn carries the gun along. With a target
    /// the gunner keeps the gun on it while the hull turns (a real hull turns over seconds and the
    /// gunner tracks through it), so the gun's world bearing stays.
    /// </summary>
    internal static void TurnHullAlong(ref CombatState combat, Vector2 step)
    {
        if (step.LengthSquared() < MinHullStep * MinHullStep) return;
        float hull = MathF.Atan2(-step.X, -step.Y);
        if (combat.TargetContactId.Value == 0 && !combat.HasAttackGroundOrder)
            combat.TurretYaw = CombatSystem.NormalizeYaw(combat.TurretYaw + CombatSystem.ShorterArcDelta(combat.HullHeading, hull));
        combat.HullHeading = hull;
    }

    // Shorter moves (a final nudge onto the target point) do not say which way the hull faces.
    internal const float MinHullStep = 0.01f;

    public bool SetTurretYaw(EntityId id, float yaw)
    {
        if (!_indices.TryGetValue(id, out int index)) return false;
        ref CombatState combat = ref _storage.Get<CombatState>(_entities[index]);
        combat.TurretYaw = yaw;
        return true;
    }

    /// <summary>
    /// Computes a deterministic 64-bit FNV-1a hash of authoritative world state including
    /// units, destructible structures, smoke clouds, wrecks, and guided missiles.
    /// Allocation-free.
    /// </summary>
    public ulong ComputeStateHash()
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;

        static ulong Mix(ulong h, ulong value) => (h ^ value) * prime;
        static ulong MixFloat(ulong h, float value) => Mix(h, (uint)BitConverter.SingleToInt32Bits(value));

        hash = Mix(hash, (ulong)Count);
        for (int i = 0; i < Count; i++)
        {
            Entity entity = _entities[i];
            Identity id = _storage.Get<Identity>(entity);
            Position pos = _storage.Get<Position>(entity);
            CombatState combat = _storage.Get<CombatState>(entity);
            hash = Mix(hash, id.Id.Value);
            hash = Mix(hash, (ulong)id.Owner);
            hash = Mix(hash, id.Definition);
            hash = MixFloat(hash, pos.Value.X);
            hash = MixFloat(hash, pos.Value.Y);
            hash = Mix(hash, (ulong)combat.CurrentHealth);
            hash = Mix(hash, (ulong)combat.Ammunition);
            hash = Mix(hash, (ulong)combat.ReloadTicksRemaining);
            hash = Mix(hash, (ulong)combat.SecondaryAmmo1);
            hash = Mix(hash, (ulong)combat.SecondaryReload1);
            hash = Mix(hash, (ulong)combat.SecondaryAmmo2);
            hash = Mix(hash, (ulong)combat.SecondaryReload2);
            hash = Mix(hash, combat.ActiveWeaponSlot);
            hash = Mix(hash, (ulong)combat.RocketSalvoRemaining);
            hash = Mix(hash, (ulong)combat.RocketSalvoCooldownTicks);
            hash = MixFloat(hash, combat.RocketSalvoTarget.X);
            hash = MixFloat(hash, combat.RocketSalvoTarget.Y);
            hash = MixFloat(hash, combat.RocketSalvoTarget.Z);
            hash = Mix(hash, combat.RocketSalvoPodToggle);
            hash = Mix(hash, combat.SecondaryAmmoInitialized ? 1UL : 0UL);
            hash = MixFloat(hash, combat.TurretYaw);
            hash = MixFloat(hash, combat.HullHeading);
            if (_garrisonedIn.TryGetValue(id.Id, out GarrisonMembership gm))
            {
                hash = Mix(hash, (ulong)(uint)gm.StructureId.Value);
                hash = Mix(hash, (ulong)gm.SlotKind);
            }
            if (_pendingEnterOrders.TryGetValue(id.Id, out PendingEnterBuildingOrder pe))
            {
                hash = Mix(hash, (ulong)(uint)pe.StructureId.Value);
                hash = Mix(hash, (ulong)pe.SlotKind);
                hash = Mix(hash, (ulong)(uint)pe.TransferTicksRemaining);
            }
            if (_unitLastFiredTicks.TryGetValue(id.Id, out int lastFiredTick))
            {
                hash = Mix(hash, (ulong)(uint)lastFiredTick);
            }
        }

        hash = Mix(hash, (ulong)_destructibleStructureCount);
        for (int i = 0; i < _destructibleStructureCount; i++)
        {
            ref readonly DestructibleStructureState s = ref _destructibleStructures[i];
            hash = Mix(hash, (ulong)(uint)s.Id.Value);
            hash = Mix(hash, s.Health);
            hash = Mix(hash, s.FloorsStanding);
            hash = Mix(hash, s.FloorBreachMask);
            hash = Mix(hash, s.FloorIntegrityPacked);
            hash = Mix(hash, (ulong)s.CollapsedTick);
        }

        if (_bridgeCount > 0)
        {
            hash = Mix(hash, (ulong)_bridgeCount);
            for (int i = 0; i < _bridgeCount; i++)
            {
                ref readonly BridgeRuntimeState b = ref _bridges[i];
                hash = Mix(hash, (ulong)(uint)b.Id.Value);
                hash = Mix(hash, (ulong)(uint)b.Health);
                hash = Mix(hash, (byte)b.State);
                hash = Mix(hash, (ulong)b.DestroyedTick);
                if (b.IsDynamic)
                {
                    hash = Mix(hash, 1UL);
                    hash = Mix(hash, (byte)b.LayerKind);
                    hash = Mix(hash, (ulong)(uint)b.OwnerSide);
                    hash = Mix(hash, b.DeployProgressPercent);
                }
            }
        }

        if (_bridgeLayerCount > 0)
        {
            hash = Mix(hash, (ulong)_bridgeLayerCount);
            for (int i = 0; i < _bridgeLayerCount; i++)
            {
                ref readonly BridgeLayerUnitState bl = ref _bridgeLayers[i];
                hash = Mix(hash, bl.UnitId.Value);
                hash = Mix(hash, (byte)bl.Phase);
                hash = Mix(hash, (ulong)(uint)bl.BridgeId.Value);
                hash = Mix(hash, (ulong)(uint)bl.ProgressTicks);
            }
        }

        hash = Mix(hash, (ulong)_smokeCloudCount);
        for (int i = 0; i < _smokeCloudCount; i++)
        {
            ref readonly SmokeCloudState sm = ref _smokeClouds[i];
            hash = Mix(hash, sm.Id.Value);
            hash = MixFloat(hash, sm.Position.X);
            hash = MixFloat(hash, sm.Position.Y);
            hash = Mix(hash, (ulong)sm.ExpiresTick);
        }

        hash = Mix(hash, (ulong)_wreckCount);
        for (int i = 0; i < _wreckCount; i++)
        {
            hash = Mix(hash, _wrecks[i].Id.Value);
        }

        hash = Mix(hash, (ulong)_guidedMissileCount);
        for (int i = 0; i < _guidedMissileCount; i++)
        {
            ref readonly GuidedMissileState m = ref _guidedMissiles[i];
            hash = Mix(hash, m.MissileId);
            hash = MixFloat(hash, m.Position.X);
            hash = MixFloat(hash, m.Position.Y);
            hash = MixFloat(hash, m.Position.Z);
        }

        return hash;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _storage.Dispose();
    }
}
