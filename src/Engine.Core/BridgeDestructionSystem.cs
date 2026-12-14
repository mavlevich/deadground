using System.Numerics;

namespace DeadGround.Engine;

/// <summary>
/// Server-authoritative destructible bridge simulation system.
/// Tracks bridge structural integrity, applies direct and HE/artillery splash damage,
/// updates NavigationGrid passability and reroutes affected units on collapse, and resolves
/// units standing on a collapsing span (amphibious vehicles drop safely into the water while
/// non-amphibious units over water are destroyed). Allocation-free during normal simulation ticks.
/// </summary>
public sealed class BridgeDestructionSystem : ISimulationSystem
{
    public const int DamagedThresholdPercent = 65;
    public const int CollapseSmokeDurationTicks = 240;
    public const int DynamicDestroyedRetentionTicks = 200;

    private readonly StaticGeometry _geometry;
    private readonly NavigationGrid? _navigationGrid;
    private readonly NavigationSystem? _navigation;
    private readonly IUnitMovementCatalog? _movementCatalog;
    private readonly SmokeSystem? _smokeSystem;
    private readonly EntityId[] _collapseDropBuffer = new EntityId[64];
    private readonly EntityId[] _collapseDestroyBuffer = new EntityId[64];

    public StaticGeometry Geometry => _geometry;
    public int TotalDirectHits { get; private set; }
    public int TotalSplashHits { get; private set; }
    public int TotalBridgesDestroyed { get; private set; }
    public int TotalUnitsLostOnCollapse { get; private set; }

    /// <summary>
    /// Optional callback invoked for each non-amphibious unit destroyed when its supporting bridge collapses over water.
    /// </summary>
    public Action<WorldState, int, EntityId, Vector3>? OnUnitLostToCollapse { get; set; }

    public BridgeDestructionSystem(
        StaticGeometry geometry,
        NavigationGrid? navigationGrid = null,
        NavigationSystem? navigation = null,
        IUnitMovementCatalog? movementCatalog = null,
        SmokeSystem? smokeSystem = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        _geometry = geometry;
        _navigationGrid = navigationGrid;
        _navigation = navigation;
        _movementCatalog = movementCatalog;
        _smokeSystem = smokeSystem;
    }

    public int RegisterAllBridges(WorldState world)
    {
        ArgumentNullException.ThrowIfNull(world);
        int registered = 0;
        IReadOnlyList<BridgeStructure> bridges = _geometry.Bridges;
        for (int i = 0; i < bridges.Count; i++)
        {
            BridgeStructure bridge = bridges[i];
            if (!bridge.IsDestructible)
                continue;
            if (world.TryRegisterBridgeState(bridge, i))
            {
                registered++;
            }
        }
        return registered;
    }

    public void Update(WorldState world, int tick)
    {
        // Reclaim destroyed dynamic bridge slots after a retention window so collapse visuals
        // and fog-of-war observations replicate cleanly without leaking WorldState bridge slots.
        for (int i = world.BridgeCount - 1; i >= 0; i--)
        {
            ref readonly BridgeRuntimeState state = ref world.GetBridgeStateRef(i);
            if (state.IsDynamic && state.IsDestroyed && state.DestroyedTick >= 0 &&
                tick - state.DestroyedTick >= DynamicDestroyedRetentionTicks)
            {
                world.RemoveDynamicBridge(state.Id);
            }
        }
    }

    public bool ApplyDirectHit(
        WorldState world,
        int tick,
        StructureId bridgeId,
        Vector3 impactPoint,
        int structuralDamage,
        out bool becameDamaged,
        out bool destroyed)
    {
        becameDamaged = false;
        destroyed = false;

        if (structuralDamage <= 0)
            return false;
        if (!world.TryGetBridgeIndex(bridgeId, out int index))
            return false;

        ref BridgeRuntimeState state = ref world.GetBridgeStateRef(index);
        if (state.IsDestroyed)
            return false;

        int effectiveDamage = structuralDamage - state.StructuralArmor;
        if (effectiveDamage <= 0)
            return false;

        TotalDirectHits++;
        ApplyDamageCore(world, tick, ref state, effectiveDamage, out becameDamaged, out destroyed);
        return true;
    }

    public int ApplySplashDamage(
        WorldState world,
        int tick,
        Vector3 impactCenter,
        float splashRadius,
        int structuralDamage,
        Span<BridgeSplashResult> results)
    {
        if (structuralDamage <= 0 || splashRadius <= 0f || world.BridgeCount == 0)
            return 0;

        int count = 0;
        Vector2 impact2D = new(impactCenter.X, impactCenter.Z);
        int bridgeCount = world.BridgeCount;

        for (int i = 0; i < bridgeCount; i++)
        {
            ref BridgeRuntimeState state = ref world.GetBridgeStateRef(i);
            if (state.IsDestroyed)
                continue;
            BridgeStructure? bridge = world.GetBridgeGeometryAt(i);
            if (bridge is null)
                continue;

            Vector2 closest2D = ClosestPointOnBridge2D(bridge, impact2D);
            float dist2D = Vector2.Distance(impact2D, closest2D);
            if (dist2D > splashRadius)
                continue;

            float falloff = Math.Clamp(1.0f - (dist2D / MathF.Max(splashRadius, 0.1f)) * 0.70f, 0.25f, 1.0f);
            int scaledDamage = (int)MathF.Round(structuralDamage * falloff);
            int effectiveDamage = scaledDamage - state.StructuralArmor;
            if (effectiveDamage <= 0)
                continue;

            TotalSplashHits++;
            ApplyDamageCore(world, tick, ref state, effectiveDamage, out bool becameDamaged, out bool destroyed);

            if (count < results.Length)
            {
                float deckY = bridge.GetHeight(closest2D);
                results[count++] = new BridgeSplashResult(
                    state.Id,
                    new Vector3(closest2D.X, deckY, closest2D.Y),
                    becameDamaged,
                    destroyed);
            }
        }

        return count;
    }

    private void ApplyDamageCore(
        WorldState world,
        int tick,
        ref BridgeRuntimeState state,
        int effectiveDamage,
        out bool becameDamaged,
        out bool destroyed)
    {
        becameDamaged = false;
        destroyed = false;

        BridgeDamageState prevState = state.State;
        state.Health = Math.Max(0, state.Health - effectiveDamage);

        if (state.Health <= 0)
        {
            state.State = BridgeDamageState.Destroyed;
            state.DestroyedTick = tick;
            destroyed = true;
            TotalBridgesDestroyed++;

            // If this was a dynamically deployed military bridge, mark the owning engineering vehicle as expended
            if (state.IsDynamic && state.OwnerUnitId != default &&
                world.TryGetBridgeLayerIndex(state.OwnerUnitId, out int blIdx))
            {
                ref BridgeLayerUnitState bl = ref world.GetBridgeLayerStateRef(blIdx);
                if (bl.BridgeId == state.Id)
                {
                    bl.Phase = BridgeLayerPhase.Expended;
                    bl.BridgeId = default;
                    bl.ProgressTicks = 0;
                    bl.TotalTicks = 0;
                }
            }

            HandleBridgeCollapse(world, tick, state.Id, state.IsDynamic);
        }
        else if (prevState == BridgeDamageState.Intact && state.IntegrityPercent <= DamagedThresholdPercent)
        {
            state.State = BridgeDamageState.Damaged;
            becameDamaged = true;
        }
    }

    private void HandleBridgeCollapse(WorldState world, int tick, StructureId bridgeId, bool isDynamic)
    {
        if (!world.TryGetBridgeGeometry(bridgeId, out BridgeStructure bridge))
            return;

        // 1. Mark bridge impassable and rebuild hierarchical navigation connectivity
        if (isDynamic)
        {
            _navigationGrid?.RemoveDynamicBridge(bridgeId);
        }
        else
        {
            _navigationGrid?.SetBridgeDestroyed(bridgeId, true);
        }

        // 2. Resolve units currently standing on the collapsed span
        uint bridgeSurface = (uint)bridgeId.Value;
        int dropCount = 0;
        int destroyCount = 0;

        for (int i = 0; i < world.Count; i++)
        {
            UnitState unit = world.GetUnitAt(i);
            if (unit.SupportSurface != bridgeSurface)
                continue;
            if (world.IsContained(unit.Id) || world.IsAirborne(unit.Id) || world.IsSlung(unit.Id))
                continue;

            bool overWater = _geometry.IsPointInWater(unit.Position, supportSurface: 0);
            bool isAmphibious = _movementCatalog is not null &&
                                _movementCatalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile) &&
                                profile.IsAmphibious;

            if (overWater && !isAmphibious)
            {
                if (destroyCount < _collapseDestroyBuffer.Length)
                    _collapseDestroyBuffer[destroyCount++] = unit.Id;
            }
            else
            {
                if (dropCount < _collapseDropBuffer.Length)
                    _collapseDropBuffer[dropCount++] = unit.Id;
            }
        }

        for (int i = 0; i < dropCount; i++)
        {
            EntityId unitId = _collapseDropBuffer[i];
            if (!world.TryGetUnit(unitId, out UnitState u))
                continue;

            // Safely drop onto water surface (buoyant swim) or dry bank abutment with minor non-lethal fall shock
            _navigation?.ClearUnit(unitId);
            world.UpdateUnitNavigation(unitId, u.Position, u.Position, false, supportSurface: 0);
            if (world.TryGetCombatState(unitId, out WorldState.CombatState cs) && cs.CurrentHealth > 1)
            {
                int fallShock = Math.Min(cs.CurrentHealth - 1, Math.Max(1, cs.CurrentHealth / 5));
                world.ApplyDamage(unitId, fallShock, out _);
            }
        }

        for (int i = 0; i < destroyCount; i++)
        {
            EntityId victimId = _collapseDestroyBuffer[i];
            if (!world.TryGetUnit(victimId, out UnitState victim))
                continue;

            Vector3 dropPos = new(victim.Position.X, bridge.GetHeight(victim.Position), victim.Position.Y);
            TotalUnitsLostOnCollapse++;
            _navigation?.ClearUnit(victimId);
            if (OnUnitLostToCollapse is not null)
            {
                OnUnitLostToCollapse(world, tick, victimId, dropPos);
            }
            else
            {
                world.RemoveUnit(victimId);
            }
        }

        // 3. Replan/cancel active routes that depended on the collapsed bridge
        _navigation?.InvalidateRoutesForDestroyedBridge(world, bridge);

        // 4. Spawn brief collapse dust plume only for dry-land overpasses; over-water bridges use water geyser plumes in VFX
        if (_smokeSystem is not null && !_geometry.IsPointInWater(bridge.Center, supportSurface: 0))
        {
            Vector2 mid = bridge.Center;
            world.AddSmokeCloud(
                owner: 0,
                position: mid,
                supportSurface: 0,
                radius: Math.Clamp(bridge.Width * 1.15f, 8.0f, 18.0f),
                height: 10.0f,
                createdTick: tick,
                expiresTick: tick + CollapseSmokeDurationTicks,
                bloomTicks: 0,
                fadeTicks: 60,
                opticalDensity: 0.95f);
            _smokeSystem.RebuildActiveVolumes(world, tick);
        }
    }

    public static Vector2 ClosestPointOnBridge2D(BridgeStructure bridge, Vector2 point)
    {
        Vector2 rel = point - bridge.Start;
        float u = Math.Clamp(Vector2.Dot(rel, bridge.Direction), 0f, bridge.Length);
        float v = Math.Clamp(Vector2.Dot(rel, bridge.Perpendicular), -bridge.Width * 0.5f, bridge.Width * 0.5f);
        return bridge.Start + bridge.Direction * u + bridge.Perpendicular * v;
    }
}
