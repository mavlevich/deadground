using System.Numerics;

namespace DeadGround.Engine;

/// <summary>
/// Server-authoritative simulation system for military bridging vehicles (pontoon ribbon parks
/// and armored scissor bridge layers). Handles bank placement validation, timed vulnerable
/// deployment, dynamic NavigationGrid bridge insertion/removal, and bridge retrieval for reuse.
/// Strictly allocation-free during steady-state simulation ticks.
/// </summary>
public sealed class BridgeLayerSystem : ISimulationSystem
{
    public const float PontoonDeckFreeboardMeters = 0.45f;
    public const float ScissorDeckClearanceMeters = 0.35f;
    public const float BankAbutmentInsetMeters = 3.5f;
    public const float ApproachClearanceMeters = 6.5f;
    public const float BridgeOverlapMarginMeters = 2.5f;
    public const float MinWaterCrossingMeters = 4.0f;

    private const float EdgeMarginMeters = 4.0f;
    private const float BankSearchMaxMeters = 36.0f;
    private const float WaterMarchStepMeters = 1.5f;
    private const float SlopeSampleStepMeters = 2.0f;
    private const int AutoDirectionCount = 16;

    private readonly StaticGeometry _geometry;
    private readonly IUnitBridgeLayerCatalog _catalog;
    private readonly NavigationGrid? _navigationGrid;
    private readonly NavigationSystem? _navigation;

    public StaticGeometry Geometry => _geometry;
    public IUnitBridgeLayerCatalog Catalog => _catalog;
    public int TotalBridgesDeployed { get; private set; }
    public int TotalBridgesRetrieved { get; private set; }
    public int TotalDeploysAborted { get; private set; }

    public BridgeLayerSystem(
        StaticGeometry geometry,
        IUnitBridgeLayerCatalog catalog,
        NavigationGrid? navigationGrid = null,
        NavigationSystem? navigation = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(catalog);
        _geometry = geometry;
        _catalog = catalog;
        _navigationGrid = navigationGrid;
        _navigation = navigation;
    }

    public bool TryGetProfile(ushort definition, out BridgeLayerProfile profile) =>
        _catalog.TryGetBridgeLayerProfile(definition, out profile) && profile.IsValid;

    public bool CanEnqueueDeployBridge(
        int player,
        DeployBridgeCommand command,
        WorldState world,
        out BridgePlacementEvaluation evaluation)
    {
        evaluation = InvalidPlacement(BridgePlacementBlockReason.InvalidUnit);
        if (!world.TryGetUnit(command.UnitId, out UnitState unit) || unit.Owner != player)
            return false;
        if (world.IsContained(unit.Id) || world.IsGarrisoned(unit.Id) || world.IsAircraft(unit.Id) ||
            world.IsCrashing(unit.Id) || world.IsSlung(unit.Id))
            return false;
        if (!TryGetProfile(unit.Definition, out BridgeLayerProfile profile))
            return false;

        if (world.TryGetBridgeLayerState(unit.Id, out BridgeLayerUnitState existing) &&
            existing.Phase is not (BridgeLayerPhase.Packed or BridgeLayerPhase.MovingToDeploy))
        {
            evaluation = InvalidPlacement(BridgePlacementBlockReason.NoBridgeKit);
            return false;
        }

        evaluation = EvaluatePlacement(
            _geometry,
            _navigationGrid,
            world,
            in profile,
            command.BankPosition,
            command.CrossingDirection);
        return evaluation.IsValid;
    }

    public bool TryExecuteDeployBridge(int player, DeployBridgeCommand command, WorldState world, int tick)
    {
        if (!CanEnqueueDeployBridge(player, command, world, out BridgePlacementEvaluation eval))
            return false;
        if (!world.TryGetUnit(command.UnitId, out UnitState unit) ||
            !TryGetProfile(unit.Definition, out BridgeLayerProfile profile))
            return false;
        if (!world.TryGetOrCreateBridgeLayerState(unit.Id, out int blIndex))
            return false;

        ref BridgeLayerUnitState bl = ref world.GetBridgeLayerStateRef(blIndex);
        bl.TargetBankPos = eval.ApproachPoint;
        bl.PlannedStart = eval.Start;
        bl.PlannedEnd = eval.End;
        bl.PlannedStartHeight = eval.StartHeight;
        bl.PlannedEndHeight = eval.EndHeight;
        bl.PlannedWidth = eval.Width;
        bl.ProgressTicks = 0;
        bl.TotalTicks = profile.DeployDurationTicks;

        world.ClearAttackOrder(unit.Id);
        world.ClearBoardingOrder(unit.Id);
        world.ClearPendingDisembark(unit.Id);
        world.ClearFireMission(unit.Id);
        world.ClearPendingEnterOrder(unit.Id);

        if (Vector2.Distance(unit.Position, eval.ApproachPoint) <= profile.DeployRangeMeters &&
            !_geometry.IsPointInWater(unit.Position, supportSurface: 0))
        {
            return StartDeploying(world, tick, unit, in profile, ref bl);
        }

        bl.Phase = BridgeLayerPhase.MovingToDeploy;
        IssueInternalMove(player, command.Sequence, tick, unit.Id, eval.ApproachPoint, world);
        return true;
    }

    public bool CanEnqueueRetrieveBridge(int player, RetrieveBridgeCommand command, WorldState world)
    {
        if (!world.TryGetUnit(command.UnitId, out UnitState unit) || unit.Owner != player)
            return false;
        if (world.IsContained(unit.Id) || world.IsGarrisoned(unit.Id) || world.IsAircraft(unit.Id) ||
            world.IsCrashing(unit.Id) || world.IsSlung(unit.Id))
            return false;
        if (!TryGetProfile(unit.Definition, out _))
            return false;
        if (!world.TryGetBridgeLayerState(unit.Id, out BridgeLayerUnitState bl))
            return false;
        if (bl.Phase is not (BridgeLayerPhase.Deployed or BridgeLayerPhase.MovingToRetrieve))
            return false;
        if (bl.BridgeId == default)
            return false;
        if (!world.TryGetBridgeState(bl.BridgeId, out BridgeRuntimeState bState) || !bState.IsDynamic || !bState.IsPassable)
            return false;
        return world.TryGetBridgeGeometry(bl.BridgeId, out _);
    }

    public bool TryExecuteRetrieveBridge(int player, RetrieveBridgeCommand command, WorldState world, int tick)
    {
        if (!CanEnqueueRetrieveBridge(player, command, world))
            return false;
        if (!world.TryGetUnit(command.UnitId, out UnitState unit) ||
            !TryGetProfile(unit.Definition, out BridgeLayerProfile profile))
            return false;
        if (!world.TryGetBridgeLayerIndex(unit.Id, out int blIndex))
            return false;

        ref BridgeLayerUnitState bl = ref world.GetBridgeLayerStateRef(blIndex);
        if (!world.TryGetBridgeGeometry(bl.BridgeId, out BridgeStructure bridge))
            return false;

        Vector2 startApproach = ClampToMap(bridge.Start - bridge.Direction * ApproachClearanceMeters, _geometry.HeightMap);
        Vector2 endApproach = ClampToMap(bridge.End + bridge.Direction * ApproachClearanceMeters, _geometry.HeightMap);
        Vector2 approach = Vector2.DistanceSquared(unit.Position, startApproach) <= Vector2.DistanceSquared(unit.Position, endApproach)
            ? startApproach
            : endApproach;

        bl.TargetBankPos = approach;
        bl.ProgressTicks = 0;
        bl.TotalTicks = profile.RetrieveDurationTicks;

        world.ClearAttackOrder(unit.Id);
        world.ClearBoardingOrder(unit.Id);
        world.ClearPendingDisembark(unit.Id);
        world.ClearFireMission(unit.Id);
        world.ClearPendingEnterOrder(unit.Id);

        if (Vector2.Distance(unit.Position, approach) <= profile.DeployRangeMeters &&
            !_geometry.IsPointInWater(unit.Position, supportSurface: 0) &&
            !HasUnitsOnBridge(world, bl.BridgeId))
        {
            return StartRetrieving(world, tick, unit, bridge, in profile, ref bl);
        }

        bl.Phase = BridgeLayerPhase.MovingToRetrieve;
        if (Vector2.Distance(unit.Position, approach) > profile.DeployRangeMeters)
        {
            IssueInternalMove(player, command.Sequence, tick, unit.Id, approach, world);
        }
        else
        {
            StopUnit(unit, world, tick);
        }
        return true;
    }

    /// <summary>
    /// Cancels an active bridging move or in-progress deploy/retrieve when the player gives
    /// an overriding move, stop, or attack order.
    /// </summary>
    public void CancelOrder(EntityId unitId, WorldState world)
    {
        if (!world.TryGetBridgeLayerIndex(unitId, out int blIndex))
            return;

        ref BridgeLayerUnitState bl = ref world.GetBridgeLayerStateRef(blIndex);
        switch (bl.Phase)
        {
            case BridgeLayerPhase.MovingToDeploy:
                bl.Phase = BridgeLayerPhase.Packed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
                break;

            case BridgeLayerPhase.Deploying:
                if (bl.BridgeId != default)
                {
                    world.RemoveDynamicBridge(bl.BridgeId);
                    bl.BridgeId = default;
                }
                bl.Phase = BridgeLayerPhase.Packed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
                TotalDeploysAborted++;
                break;

            case BridgeLayerPhase.MovingToRetrieve:
                bl.Phase = BridgeLayerPhase.Deployed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
                break;

            case BridgeLayerPhase.Retrieving:
                if (bl.BridgeId != default &&
                    world.TryGetBridgeIndex(bl.BridgeId, out int bIdx) &&
                    world.TryGetBridgeGeometry(bl.BridgeId, out BridgeStructure geom))
                {
                    ref BridgeRuntimeState bState = ref world.GetBridgeStateRef(bIdx);
                    if (bState.IsDynamic && bState.State == BridgeDamageState.Retrieving)
                    {
                        bState.State = bState.IntegrityPercent <= BridgeDestructionSystem.DamagedThresholdPercent
                            ? BridgeDamageState.Damaged
                            : BridgeDamageState.Intact;
                        bState.DeployProgressPercent = 100;
                        _navigationGrid?.AddDynamicBridge(geom);
                        _navigation?.InvalidateActiveSearchForGeometryChange(world);
                    }
                }
                bl.Phase = BridgeLayerPhase.Deployed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
                break;
        }
    }

    public void Update(WorldState world, int tick)
    {
        // 1. Abort orphaned in-progress dynamic bridges if their owning bridging vehicle was destroyed.
        for (int i = world.BridgeCount - 1; i >= 0; i--)
        {
            ref readonly BridgeRuntimeState b = ref world.GetBridgeStateRef(i);
            if (!b.IsDynamic)
                continue;
            if (b.State is not (BridgeDamageState.Deploying or BridgeDamageState.Retrieving))
                continue;

            if (b.OwnerUnitId == default || !world.TryGetUnit(b.OwnerUnitId, out _))
            {
                if (b.State == BridgeDamageState.Deploying)
                    TotalDeploysAborted++;
                world.RemoveDynamicBridge(b.Id);
            }
        }

        // 2. Advance active bridge-layer vehicles.
        int count = world.BridgeLayerCount;
        for (int i = 0; i < count; i++)
        {
            ref BridgeLayerUnitState bl = ref world.GetBridgeLayerStateRef(i);
            if (bl.Phase is BridgeLayerPhase.Packed or BridgeLayerPhase.Deployed or BridgeLayerPhase.Expended)
                continue;

            if (!world.TryGetUnit(bl.UnitId, out UnitState unit) ||
                !TryGetProfile(unit.Definition, out BridgeLayerProfile profile))
                continue;

            switch (bl.Phase)
            {
                case BridgeLayerPhase.MovingToDeploy:
                    UpdateMovingToDeploy(world, tick, unit, in profile, ref bl);
                    break;

                case BridgeLayerPhase.Deploying:
                    UpdateDeploying(world, tick, unit, ref bl);
                    break;

                case BridgeLayerPhase.MovingToRetrieve:
                    UpdateMovingToRetrieve(world, tick, unit, in profile, ref bl);
                    break;

                case BridgeLayerPhase.Retrieving:
                    UpdateRetrieving(world, ref bl);
                    break;
            }
        }
    }

    private void UpdateMovingToDeploy(
        WorldState world,
        int tick,
        UnitState unit,
        in BridgeLayerProfile profile,
        ref BridgeLayerUnitState bl)
    {
        float dist = Vector2.Distance(unit.Position, bl.TargetBankPos);
        if (dist <= profile.DeployRangeMeters && !_geometry.IsPointInWater(unit.Position, supportSurface: 0))
        {
            // Re-validate site before committing the dynamic bridge.
            Vector2 dir = bl.PlannedEnd - bl.PlannedStart;
            BridgePlacementEvaluation eval = EvaluatePlacement(
                _geometry,
                _navigationGrid,
                world,
                in profile,
                bl.PlannedStart,
                dir);

            if (!eval.IsValid)
            {
                StopUnit(unit, world, tick);
                bl.Phase = BridgeLayerPhase.Packed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
                return;
            }

            bl.PlannedStart = eval.Start;
            bl.PlannedEnd = eval.End;
            bl.PlannedStartHeight = eval.StartHeight;
            bl.PlannedEndHeight = eval.EndHeight;
            bl.PlannedWidth = eval.Width;
            StartDeploying(world, tick, unit, in profile, ref bl);
            return;
        }

        if (!unit.Moving && IsNavigationIdle(unit.Id))
        {
            if (dist <= profile.DeployRangeMeters + 4.0f && !_geometry.IsPointInWater(unit.Position, supportSurface: 0))
            {
                StartDeploying(world, tick, unit, in profile, ref bl);
            }
            else
            {
                bl.Phase = BridgeLayerPhase.Packed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
            }
        }
    }

    private void UpdateDeploying(WorldState world, int tick, UnitState unit, ref BridgeLayerUnitState bl)
    {
        if (bl.BridgeId == default || !world.TryGetBridgeIndex(bl.BridgeId, out int bridgeIdx))
        {
            bl.BridgeId = default;
            bl.Phase = BridgeLayerPhase.Packed;
            bl.ProgressTicks = 0;
            bl.TotalTicks = 0;
            return;
        }

        ref BridgeRuntimeState bState = ref world.GetBridgeStateRef(bridgeIdx);
        if (!bState.IsDynamic || bState.State != BridgeDamageState.Deploying)
        {
            if (bState.IsDestroyed)
            {
                bl.Phase = BridgeLayerPhase.Expended;
                bl.BridgeId = default;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
            }
            return;
        }

        // Keep engineering vehicle stationary and facing across the river during deployment.
        if (unit.Moving)
        {
            StopUnit(unit, world, tick);
        }

        bl.ProgressTicks++;
        bState.DeployProgressPercent = bl.ProgressPercent;

        if (bl.ProgressTicks >= bl.TotalTicks)
        {
            bState.State = bState.IntegrityPercent <= BridgeDestructionSystem.DamagedThresholdPercent
                ? BridgeDamageState.Damaged
                : BridgeDamageState.Intact;
            bState.DeployProgressPercent = 100;
            bl.Phase = BridgeLayerPhase.Deployed;
            bl.ProgressTicks = bl.TotalTicks;

            if (world.TryGetBridgeGeometry(bl.BridgeId, out BridgeStructure bridge))
            {
                _navigationGrid?.AddDynamicBridge(bridge);
                _navigation?.InvalidateActiveSearchForGeometryChange(world);
            }
            TotalBridgesDeployed++;
        }
    }

    private void UpdateMovingToRetrieve(
        WorldState world,
        int tick,
        UnitState unit,
        in BridgeLayerProfile profile,
        ref BridgeLayerUnitState bl)
    {
        if (bl.BridgeId == default ||
            !world.TryGetBridgeState(bl.BridgeId, out BridgeRuntimeState bState) ||
            !bState.IsDynamic || !bState.IsPassable ||
            !world.TryGetBridgeGeometry(bl.BridgeId, out BridgeStructure bridge))
        {
            if (bl.Phase == BridgeLayerPhase.MovingToRetrieve)
            {
                bl.Phase = BridgeLayerPhase.Expended;
                bl.BridgeId = default;
            }
            return;
        }

        float dist = Vector2.Distance(unit.Position, bl.TargetBankPos);
        if (dist <= profile.DeployRangeMeters && !_geometry.IsPointInWater(unit.Position, supportSurface: 0))
        {
            if (unit.Moving)
            {
                StopUnit(unit, world, tick);
            }
            if (!HasUnitsOnBridge(world, bl.BridgeId))
            {
                StartRetrieving(world, tick, unit, bridge, in profile, ref bl);
            }
            return;
        }

        if (!unit.Moving && IsNavigationIdle(unit.Id))
        {
            if (dist <= profile.DeployRangeMeters + 4.0f && !_geometry.IsPointInWater(unit.Position, supportSurface: 0))
            {
                if (!HasUnitsOnBridge(world, bl.BridgeId))
                {
                    StartRetrieving(world, tick, unit, bridge, in profile, ref bl);
                }
            }
            else
            {
                bl.Phase = BridgeLayerPhase.Deployed;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
            }
        }
    }

    private void UpdateRetrieving(WorldState world, ref BridgeLayerUnitState bl)
    {
        if (bl.BridgeId == default || !world.TryGetBridgeIndex(bl.BridgeId, out int bridgeIdx))
        {
            bl.BridgeId = default;
            bl.Phase = BridgeLayerPhase.Packed;
            bl.ProgressTicks = 0;
            bl.TotalTicks = 0;
            return;
        }

        ref BridgeRuntimeState bState = ref world.GetBridgeStateRef(bridgeIdx);
        if (!bState.IsDynamic || bState.State != BridgeDamageState.Retrieving)
        {
            if (bState.IsDestroyed)
            {
                bl.Phase = BridgeLayerPhase.Expended;
                bl.BridgeId = default;
                bl.ProgressTicks = 0;
                bl.TotalTicks = 0;
            }
            return;
        }

        bl.ProgressTicks++;
        bState.DeployProgressPercent = (byte)Math.Clamp(100 - bl.ProgressPercent, 0, 100);

        if (bl.ProgressTicks >= bl.TotalTicks)
        {
            StructureId removedId = bl.BridgeId;
            world.RemoveDynamicBridge(removedId);
            bl.BridgeId = default;
            bl.Phase = BridgeLayerPhase.Packed;
            bl.ProgressTicks = 0;
            bl.TotalTicks = 0;
            TotalBridgesRetrieved++;
        }
    }

    private bool StartDeploying(
        WorldState world,
        int tick,
        UnitState unit,
        in BridgeLayerProfile profile,
        ref BridgeLayerUnitState bl)
    {
        if (!world.HasCapacityForDynamicBridge())
        {
            bl.Phase = BridgeLayerPhase.Packed;
            return false;
        }

        StructureId bridgeId = world.AllocateDynamicBridgeId();
        float deckThickness = profile.Kind == BridgeLayerKind.PontoonRibbon ? 0.55f : 0.65f;
        BridgeStructure bridge = new(
            bridgeId,
            bl.PlannedStart,
            bl.PlannedEnd,
            bl.PlannedWidth,
            bl.PlannedStartHeight,
            bl.PlannedEndHeight,
            thickness: deckThickness,
            maxHealth: profile.BridgeMaxHealth,
            structuralArmor: profile.BridgeStructuralArmor,
            isDestructible: true);

        if (!world.TryRegisterDynamicBridge(
                bridge,
                profile.Kind,
                unit.Owner,
                unit.Id,
                BridgeDamageState.Deploying,
                deployProgressPercent: 0,
                out _))
        {
            bl.Phase = BridgeLayerPhase.Packed;
            return false;
        }

        Vector2 dir = bridge.Direction;
        // Pontoon ribbon trucks back their rear launch cradle up to the water's edge;
        // armored scissor bridge layers launch over their nose.
        float facingYaw = profile.Kind == BridgeLayerKind.PontoonRibbon
            ? MathF.Atan2(dir.X, dir.Y)
            : MathF.Atan2(-dir.X, -dir.Y);
        StopUnit(unit, world, tick, facingYaw);

        bl.BridgeId = bridgeId;
        bl.Phase = BridgeLayerPhase.Deploying;
        bl.ProgressTicks = 0;
        bl.TotalTicks = profile.DeployDurationTicks;
        return true;
    }

    private bool StartRetrieving(
        WorldState world,
        int tick,
        UnitState unit,
        BridgeStructure bridge,
        in BridgeLayerProfile profile,
        ref BridgeLayerUnitState bl)
    {
        if (!world.TryGetBridgeIndex(bl.BridgeId, out int bridgeIdx))
            return false;

        ref BridgeRuntimeState bState = ref world.GetBridgeStateRef(bridgeIdx);
        if (!bState.IsDynamic || !bState.IsPassable)
            return false;

        Vector2 toBridge = bridge.Center - unit.Position;
        float? facingYaw = toBridge.LengthSquared() > 0.01f
            ? (profile.Kind == BridgeLayerKind.PontoonRibbon
                ? MathF.Atan2(toBridge.X, toBridge.Y)
                : MathF.Atan2(-toBridge.X, -toBridge.Y))
            : null;
        StopUnit(unit, world, tick, facingYaw);

        // Immediately close the crossing to traffic and invalidate routes heading across it.
        _navigationGrid?.RemoveDynamicBridge(bridge.Id);
        _navigation?.InvalidateRoutesForDestroyedBridge(world, bridge);

        bState.State = BridgeDamageState.Retrieving;
        bState.DeployProgressPercent = 100;

        bl.Phase = BridgeLayerPhase.Retrieving;
        bl.ProgressTicks = 0;
        bl.TotalTicks = profile.RetrieveDurationTicks;
        return true;
    }

    private void IssueInternalMove(int player, uint sequence, int tick, EntityId unitId, Vector2 target, WorldState world)
    {
        MoveCommand moveCmd = new(sequence, tick, unitId, target);
        if (_navigation is not null)
        {
            _navigation.EnqueueCommand(player, moveCmd, world);
        }
        else
        {
            world.SetMoveTarget(player, unitId, target);
        }
    }

    private void StopUnit(UnitState unit, WorldState world, int tick, float? facingYaw = null)
    {
        _navigation?.ClearUnit(unit.Id);
        world.UpdateUnitNavigation(unit.Id, unit.Position, unit.Position, false, tick, unit.SupportSurface, facingYaw);
    }

    private bool IsNavigationIdle(EntityId unitId)
    {
        if (_navigation is null)
            return true;
        if (_navigation.HasActiveRoute(unitId))
            return false;
        PathRequestStatus status = _navigation.GetUnitStatus(unitId);
        return status is not (PathRequestStatus.Pending or PathRequestStatus.Searching or PathRequestStatus.WaitingForClearance);
    }

    private static bool HasUnitsOnBridge(WorldState world, StructureId bridgeId)
    {
        uint bridgeSurface = (uint)bridgeId.Value;
        for (int i = 0; i < world.Count; i++)
        {
            UnitState u = world.GetUnitAt(i);
            if (u.SupportSurface == bridgeSurface &&
                !world.IsContained(u.Id) && !world.IsAirborne(u.Id) && !world.IsSlung(u.Id))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Evaluates a candidate bank site for military bridge deployment.
    /// Deterministic and zero-allocation; shared by authoritative simulation and client ghost previews.
    /// </summary>
    public static BridgePlacementEvaluation EvaluatePlacement(
        StaticGeometry geometry,
        NavigationGrid? navGrid,
        WorldState? world,
        in BridgeLayerProfile profile,
        Vector2 bankPos,
        Vector2 preferredDir = default,
        StructureId ignoreBridgeId = default)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        if (!profile.IsValid)
            return InvalidPlacement(BridgePlacementBlockReason.InvalidUnit);
        if (!float.IsFinite(bankPos.X) || !float.IsFinite(bankPos.Y))
            return InvalidPlacement(BridgePlacementBlockReason.OutsideMapBounds);

        HeightMap map = geometry.HeightMap;
        if (!IsInsideMapWithMargin(bankPos, map, EdgeMarginMeters))
            return InvalidPlacement(BridgePlacementBlockReason.OutsideMapBounds);
        if (!geometry.HasWaterSurface)
            return InvalidPlacement(BridgePlacementBlockReason.NotNearWater);
        if (world is not null && !world.HasCapacityForDynamicBridge())
            return InvalidPlacement(BridgePlacementBlockReason.CapacityReached);

        bool hasExplicitDir = float.IsFinite(preferredDir.X) && float.IsFinite(preferredDir.Y) &&
                              preferredDir.LengthSquared() > 0.01f;

        if (hasExplicitDir)
        {
            Vector2 dir = Vector2.Normalize(preferredDir);
            StructureId destroyedId = FindNearbyDestroyedStaticBridge(geometry, world, bankPos, out _);
            return EvaluateDirection(geometry, navGrid, world, in profile, bankPos, dir, destroyedId, ignoreBridgeId);
        }

        BridgePlacementEvaluation best = InvalidPlacement(BridgePlacementBlockReason.NotNearWater);
        float bestScore = float.MaxValue;
        BridgePlacementBlockReason bestFailure = BridgePlacementBlockReason.NotNearWater;

        // 1. If clicking near a destroyed static bridge, test aligning along the old bridge centerline first.
        StructureId nearbyDestroyedId = FindNearbyDestroyedStaticBridge(geometry, world, bankPos, out BridgeStructure? destroyedBridge);
        if (destroyedBridge is not null)
        {
            Vector2 snappedOrigin = ProjectOntoBridgeCenterline(destroyedBridge, bankPos);
            BridgePlacementEvaluation forwardEval = EvaluateDirection(
                geometry, navGrid, world, in profile, snappedOrigin, destroyedBridge.Direction, nearbyDestroyedId, ignoreBridgeId);
            if (forwardEval.IsValid)
            {
                float span = Vector2.Distance(forwardEval.Start, forwardEval.End);
                best = forwardEval;
                bestScore = span - 4.0f; // Slight preference for snapping cleanly onto the destroyed road alignment
            }
            else
            {
                bestFailure = PreferSpecificFailure(bestFailure, forwardEval.Reason);
            }

            BridgePlacementEvaluation reverseEval = EvaluateDirection(
                geometry, navGrid, world, in profile, snappedOrigin, -destroyedBridge.Direction, nearbyDestroyedId, ignoreBridgeId);
            if (reverseEval.IsValid)
            {
                float span = Vector2.Distance(reverseEval.Start, reverseEval.End);
                float score = span - 4.0f;
                if (score < bestScore)
                {
                    best = reverseEval;
                    bestScore = score;
                }
            }
            else
            {
                bestFailure = PreferSpecificFailure(bestFailure, reverseEval.Reason);
            }
        }

        // 2. Auto-search 16 radial directions and select the shortest valid water crossing.
        for (int i = 0; i < AutoDirectionCount; i++)
        {
            float angle = (MathF.Tau * i) / AutoDirectionCount;
            Vector2 dir = new(MathF.Cos(angle), MathF.Sin(angle));
            BridgePlacementEvaluation eval = EvaluateDirection(
                geometry, navGrid, world, in profile, bankPos, dir, nearbyDestroyedId, ignoreBridgeId);

            if (eval.IsValid)
            {
                float span = Vector2.Distance(eval.Start, eval.End);
                float nearDist = Vector2.Distance(bankPos, eval.Start);
                float score = span + nearDist * 0.25f;
                if (score < bestScore)
                {
                    best = eval;
                    bestScore = score;
                }
            }
            else
            {
                bestFailure = PreferSpecificFailure(bestFailure, eval.Reason);
            }
        }

        return best.IsValid ? best : InvalidPlacement(bestFailure);
    }

    private static BridgePlacementEvaluation EvaluateDirection(
        StaticGeometry geometry,
        NavigationGrid? navGrid,
        WorldState? world,
        in BridgeLayerProfile profile,
        Vector2 origin,
        Vector2 dir,
        StructureId nearbyDestroyedId,
        StructureId ignoreBridgeId)
    {
        HeightMap map = geometry.HeightMap;
        float sNearShore;

        if (!geometry.IsPointInWater(origin, supportSurface: 0))
        {
            float sHit = -1f;
            for (float s = WaterMarchStepMeters; s <= BankSearchMaxMeters; s += WaterMarchStepMeters)
            {
                Vector2 pt = origin + dir * s;
                if (!IsInsideMapWithMargin(pt, map, EdgeMarginMeters))
                    break;
                if (geometry.IsPointInWater(pt, supportSurface: 0))
                {
                    sHit = s;
                    break;
                }
            }
            if (sHit < 0f)
                return InvalidPlacement(BridgePlacementBlockReason.NotNearWater);

            sNearShore = RefineShoreline(geometry, origin, dir, sHit - WaterMarchStepMeters, sHit, startIsDry: true);
        }
        else
        {
            // Clicked directly over water near a shore: back up along -dir to find the near dry bank.
            float backLimit = MathF.Min(profile.MaxSpanMeters * 0.65f, 75.0f);
            float sDry = float.NaN;
            for (float s = -WaterMarchStepMeters; s >= -backLimit; s -= WaterMarchStepMeters)
            {
                Vector2 pt = origin + dir * s;
                if (!IsInsideMapWithMargin(pt, map, EdgeMarginMeters))
                    return InvalidPlacement(BridgePlacementBlockReason.OutsideMapBounds);
                if (!geometry.IsPointInWater(pt, supportSurface: 0))
                {
                    sDry = s;
                    break;
                }
            }
            if (float.IsNaN(sDry))
                return InvalidPlacement(BridgePlacementBlockReason.NotNearWater);

            sNearShore = RefineShoreline(geometry, origin, dir, sDry, sDry + WaterMarchStepMeters, startIsDry: true);
        }

        // March across water to find the far dry shoreline.
        float maxWaterMarch = sNearShore + profile.MaxSpanMeters + 16.0f;
        float sFarDry = float.NaN;
        for (float s = sNearShore + WaterMarchStepMeters; s <= maxWaterMarch; s += WaterMarchStepMeters)
        {
            Vector2 pt = origin + dir * s;
            if (!IsInsideMapWithMargin(pt, map, EdgeMarginMeters))
                return InvalidPlacement(BridgePlacementBlockReason.OutsideMapBounds);
            if (!geometry.IsPointInWater(pt, supportSurface: 0))
            {
                sFarDry = s;
                break;
            }
        }

        if (float.IsNaN(sFarDry))
            return InvalidPlacement(BridgePlacementBlockReason.SpanTooLong);

        float sFarShore = RefineShoreline(geometry, origin, dir, sFarDry - WaterMarchStepMeters, sFarDry, startIsDry: false);
        float waterSpan = sFarShore - sNearShore;
        if (waterSpan < MinWaterCrossingMeters)
            return InvalidPlacement(BridgePlacementBlockReason.SpanTooShort);

        Vector2 start = origin + dir * (sNearShore - BankAbutmentInsetMeters);
        Vector2 end = origin + dir * (sFarShore + BankAbutmentInsetMeters);
        if (!IsInsideMapWithMargin(start, map, EdgeMarginMeters) || !IsInsideMapWithMargin(end, map, EdgeMarginMeters))
            return InvalidPlacement(BridgePlacementBlockReason.OutsideMapBounds);

        float totalSpan = Vector2.Distance(start, end);
        if (totalSpan < profile.MinSpanMeters)
            return InvalidPlacement(BridgePlacementBlockReason.SpanTooShort);
        if (totalSpan > profile.MaxSpanMeters)
            return InvalidPlacement(BridgePlacementBlockReason.SpanTooLong);

        // Verify both bank abutments and approach ramps are dry, gentle enough, and unobstructed.
        Vector2 startRamp = start - dir * 2.5f;
        Vector2 endRamp = end + dir * 2.5f;
        if (!IsBankPointValid(geometry, navGrid, start, profile.MaxBankSlopeDegrees) ||
            !IsBankPointValid(geometry, navGrid, end, profile.MaxBankSlopeDegrees) ||
            !IsBankPointValid(geometry, navGrid, startRamp, profile.MaxBankSlopeDegrees) ||
            !IsBankPointValid(geometry, navGrid, endRamp, profile.MaxBankSlopeDegrees))
        {
            return InvalidPlacement(BridgePlacementBlockReason.BankSteepOrBlocked);
        }

        // Verify lateral clearance across the ramp width at both banks.
        Vector2 perp = new(-dir.Y, dir.X);
        float halfCheck = MathF.Max(1.0f, profile.DeckWidthMeters * 0.35f);
        if (!IsBankPointValid(geometry, navGrid, startRamp + perp * halfCheck, profile.MaxBankSlopeDegrees) ||
            !IsBankPointValid(geometry, navGrid, startRamp - perp * halfCheck, profile.MaxBankSlopeDegrees) ||
            !IsBankPointValid(geometry, navGrid, endRamp + perp * halfCheck, profile.MaxBankSlopeDegrees) ||
            !IsBankPointValid(geometry, navGrid, endRamp - perp * halfCheck, profile.MaxBankSlopeDegrees))
        {
            return InvalidPlacement(BridgePlacementBlockReason.BankSteepOrBlocked);
        }

        // Verify the span does not cut through buildings or terrain obstacles over the crossing.
        if (HasSpanObstacleConflict(geometry, start, end, profile.DeckWidthMeters))
            return InvalidPlacement(BridgePlacementBlockReason.BankSteepOrBlocked);

        // Verify no overlap with existing intact, damaged, deploying, or retrieving bridges.
        if (OverlapsExistingActiveBridge(geometry, world, start, end, profile.DeckWidthMeters, ignoreBridgeId))
            return InvalidPlacement(BridgePlacementBlockReason.OverlapsExistingBridge);

        // Find a valid dry approach point behind the near ramp for the bridging vehicle.
        if (!TryFindApproachPoint(geometry, navGrid, start, dir, perp, profile.MaxBankSlopeDegrees, out Vector2 approachPoint))
            return InvalidPlacement(BridgePlacementBlockReason.BankSteepOrBlocked);

        float startGroundY = map.GetHeight(start.X, start.Y);
        float endGroundY = map.GetHeight(end.X, end.Y);
        float startHeight;
        float endHeight;
        if (profile.Kind == BridgeLayerKind.PontoonRibbon)
        {
            float deckBaseY = geometry.WaterSurfaceLevel + PontoonDeckFreeboardMeters;
            startHeight = Math.Clamp(startGroundY, deckBaseY, deckBaseY + 1.25f);
            endHeight = Math.Clamp(endGroundY, deckBaseY, deckBaseY + 1.25f);
        }
        else
        {
            float deckMinY = geometry.WaterSurfaceLevel + ScissorDeckClearanceMeters;
            startHeight = MathF.Max(startGroundY, deckMinY);
            endHeight = MathF.Max(endGroundY, deckMinY);
        }

        return new BridgePlacementEvaluation(
            IsValid: true,
            Reason: BridgePlacementBlockReason.None,
            Start: start,
            End: end,
            StartHeight: startHeight,
            EndHeight: endHeight,
            Width: profile.DeckWidthMeters,
            ApproachPoint: approachPoint,
            ReplacedDestroyedBridgeId: nearbyDestroyedId);
    }

    private static float RefineShoreline(StaticGeometry geometry, Vector2 origin, Vector2 dir, float sA, float sB, bool startIsDry)
    {
        float lo = sA;
        float hi = sB;
        for (int iter = 0; iter < 4; iter++)
        {
            float mid = (lo + hi) * 0.5f;
            bool inWater = geometry.IsPointInWater(origin + dir * mid, supportSurface: 0);
            if (startIsDry)
            {
                if (inWater) hi = mid;
                else lo = mid;
            }
            else
            {
                if (inWater) lo = mid;
                else hi = mid;
            }
        }
        return (lo + hi) * 0.5f;
    }

    private static bool IsBankPointValid(StaticGeometry geometry, NavigationGrid? navGrid, Vector2 point, float maxSlopeDeg)
    {
        if (!IsInsideMapWithMargin(point, geometry.HeightMap, EdgeMarginMeters))
            return false;
        if (geometry.IsPointInWater(point, supportSurface: 0))
            return false;
        if (ComputeSlopeDegrees(geometry.HeightMap, point) > maxSlopeDeg)
            return false;

        if (navGrid is not null)
        {
            return navGrid.IsPointClear(
                point,
                MovementClassExtensions.TrackedRadius,
                TraversabilityCapabilities.DefaultVehicle,
                supportSurface: 0);
        }

        return !IsPointBlockedByStaticStructure(geometry, point, MovementClassExtensions.TrackedRadius);
    }

    private static bool TryFindApproachPoint(
        StaticGeometry geometry,
        NavigationGrid? navGrid,
        Vector2 start,
        Vector2 dir,
        Vector2 perp,
        float maxSlopeDeg,
        out Vector2 approachPoint)
    {
        // Prefer parking beside the bridgehead ramp with >=11m lateral clearance so the
        // bridging truck never enters heavy-tank separation bubbles at the bridge entrance.
        Vector2 sideBackLeft = start - dir * 11.5f + perp * 11.0f;
        if (IsBankPointValid(geometry, navGrid, sideBackLeft, maxSlopeDeg))
        {
            approachPoint = sideBackLeft;
            return true;
        }

        Vector2 sideBackRight = start - dir * 11.5f - perp * 11.0f;
        if (IsBankPointValid(geometry, navGrid, sideBackRight, maxSlopeDeg))
        {
            approachPoint = sideBackRight;
            return true;
        }

        Vector2 farBack = start - dir * 14.0f;
        if (IsBankPointValid(geometry, navGrid, farBack, maxSlopeDeg))
        {
            approachPoint = farBack;
            return true;
        }

        Vector2 primary = start - dir * ApproachClearanceMeters;
        if (IsBankPointValid(geometry, navGrid, primary, maxSlopeDeg))
        {
            approachPoint = primary;
            return true;
        }

        Vector2 closer = start - dir * 4.5f;
        if (IsBankPointValid(geometry, navGrid, closer, maxSlopeDeg))
        {
            approachPoint = closer;
            return true;
        }

        approachPoint = default;
        return false;
    }

    private static bool HasSpanObstacleConflict(StaticGeometry geometry, Vector2 start, Vector2 end, float width)
    {
        float radius = MathF.Max(1.0f, width * 0.35f);
        const int samples = 7;
        for (int i = 1; i < samples; i++)
        {
            float t = (float)i / samples;
            Vector2 pt = Vector2.Lerp(start, end, t);
            if (IsPointBlockedByStaticStructure(geometry, pt, radius))
                return true;
        }
        return false;
    }

    private static bool IsPointBlockedByStaticStructure(StaticGeometry geometry, Vector2 point, float radius)
    {
        float rSq = radius * radius;
        IReadOnlyList<OpaqueStructure> structures = geometry.Structures;
        for (int i = 0; i < structures.Count; i++)
        {
            OpaqueStructure st = structures[i];
            float dx = MathF.Max(0f, MathF.Max(st.MinX - point.X, point.X - st.MaxX));
            float dz = MathF.Max(0f, MathF.Max(st.MinZ - point.Y, point.Y - st.MaxZ));
            if (dx * dx + dz * dz < rSq)
                return true;
        }
        return false;
    }

    private static bool OverlapsExistingActiveBridge(
        StaticGeometry geometry,
        WorldState? world,
        Vector2 start,
        Vector2 end,
        float width,
        StructureId ignoreBridgeId)
    {
        float margin = width * 0.5f + BridgeOverlapMarginMeters;
        if (world is not null && world.BridgeCount > 0)
        {
            for (int i = 0; i < world.BridgeCount; i++)
            {
                ref readonly BridgeRuntimeState state = ref world.GetBridgeStateRef(i);
                if (state.Id == ignoreBridgeId || state.IsDestroyed)
                    continue;
                BridgeStructure? existing = world.GetBridgeGeometryAt(i);
                if (existing is not null && BridgesOverlap(start, end, width, existing, margin))
                    return true;
            }
            return false;
        }

        IReadOnlyList<BridgeStructure> staticBridges = geometry.Bridges;
        for (int i = 0; i < staticBridges.Count; i++)
        {
            BridgeStructure existing = staticBridges[i];
            if (existing.Id == ignoreBridgeId)
                continue;
            if (BridgesOverlap(start, end, width, existing, margin))
                return true;
        }
        return false;
    }

    private static bool BridgesOverlap(Vector2 start, Vector2 end, float width, BridgeStructure existing, float margin)
    {
        const int samples = 9;
        for (int i = 0; i <= samples; i++)
        {
            Vector2 pt = Vector2.Lerp(start, end, (float)i / samples);
            if (existing.Contains(pt, margin))
                return true;
        }

        Vector2 delta = end - start;
        float len = delta.Length();
        if (len < 0.1f)
            return false;
        Vector2 dir = delta / len;
        Vector2 perp = new(-dir.Y, dir.X);
        float halfW = width * 0.5f + BridgeOverlapMarginMeters;

        for (int i = 0; i <= samples; i++)
        {
            Vector2 pt = Vector2.Lerp(existing.Start, existing.End, (float)i / samples);
            Vector2 rel = pt - start;
            float u = Vector2.Dot(rel, dir);
            float v = MathF.Abs(Vector2.Dot(rel, perp));
            if (u >= -BridgeOverlapMarginMeters && u <= len + BridgeOverlapMarginMeters && v <= halfW + existing.Width * 0.5f)
                return true;
        }
        return false;
    }

    private static StructureId FindNearbyDestroyedStaticBridge(
        StaticGeometry geometry,
        WorldState? world,
        Vector2 point,
        out BridgeStructure? foundBridge)
    {
        foundBridge = null;
        if (world is null)
            return default;

        for (int i = 0; i < world.BridgeCount; i++)
        {
            ref readonly BridgeRuntimeState state = ref world.GetBridgeStateRef(i);
            if (state.IsDynamic || !state.IsDestroyed)
                continue;
            BridgeStructure? bridge = world.GetBridgeGeometryAt(i);
            if (bridge is not null && bridge.Contains(point, 16.0f))
            {
                foundBridge = bridge;
                return state.Id;
            }
        }
        return default;
    }

    private static Vector2 ProjectOntoBridgeCenterline(BridgeStructure bridge, Vector2 point)
    {
        float u = Math.Clamp(Vector2.Dot(point - bridge.Start, bridge.Direction), 0f, bridge.Length);
        return bridge.Start + bridge.Direction * u;
    }

    private static float ComputeSlopeDegrees(HeightMap map, Vector2 point)
    {
        float hL = map.GetHeight(Math.Clamp(point.X - SlopeSampleStepMeters, 0f, map.Width), point.Y);
        float hR = map.GetHeight(Math.Clamp(point.X + SlopeSampleStepMeters, 0f, map.Width), point.Y);
        float hD = map.GetHeight(point.X, Math.Clamp(point.Y - SlopeSampleStepMeters, 0f, map.Depth));
        float hU = map.GetHeight(point.X, Math.Clamp(point.Y + SlopeSampleStepMeters, 0f, map.Depth));

        float dx = (hR - hL) / (2.0f * SlopeSampleStepMeters);
        float dz = (hU - hD) / (2.0f * SlopeSampleStepMeters);
        float grad = MathF.Sqrt(dx * dx + dz * dz);
        return MathF.Atan(grad) * (180.0f / MathF.PI);
    }

    private static bool IsInsideMapWithMargin(Vector2 point, HeightMap map, float margin) =>
        point.X >= margin && point.X <= map.Width - margin &&
        point.Y >= margin && point.Y <= map.Depth - margin;

    private static Vector2 ClampToMap(Vector2 point, HeightMap map) =>
        new(
            Math.Clamp(point.X, EdgeMarginMeters, MathF.Max(EdgeMarginMeters, map.Width - EdgeMarginMeters)),
            Math.Clamp(point.Y, EdgeMarginMeters, MathF.Max(EdgeMarginMeters, map.Depth - EdgeMarginMeters)));

    private static BridgePlacementBlockReason PreferSpecificFailure(
        BridgePlacementBlockReason current,
        BridgePlacementBlockReason candidate)
    {
        static int Priority(BridgePlacementBlockReason r) => r switch
        {
            BridgePlacementBlockReason.OverlapsExistingBridge => 5,
            BridgePlacementBlockReason.BankSteepOrBlocked => 4,
            BridgePlacementBlockReason.SpanTooLong => 3,
            BridgePlacementBlockReason.SpanTooShort => 2,
            BridgePlacementBlockReason.OutsideMapBounds => 1,
            _ => 0
        };
        return Priority(candidate) > Priority(current) ? candidate : current;
    }

    private static BridgePlacementEvaluation InvalidPlacement(BridgePlacementBlockReason reason) =>
        new(false, reason, default, default, 0f, 0f, 0f, default, default);
}
