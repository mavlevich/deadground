using System.Numerics;

namespace DeadGround.Engine;

/// <summary>
/// Structural deployment archetype for military bridging vehicles.
/// Data-driven so both wide-river floating ribbon/pontoon bridges (PMP, M812 Ribbon)
/// and short armored scissor bridges (MTU-20, M60A1 AVLB) share one simulation pipeline.
/// </summary>
public enum BridgeLayerKind : byte
{
    None = 0,
    PontoonRibbon = 1,
    ScissorSpan = 2
}

/// <summary>
/// Operational phase of a bridging vehicle and its bridge kit.
/// </summary>
public enum BridgeLayerPhase : byte
{
    Packed = 0,
    MovingToDeploy = 1,
    Deploying = 2,
    Deployed = 3,
    MovingToRetrieve = 4,
    Retrieving = 5,
    Expended = 6
}

/// <summary>
/// Reason why a bridge deployment order or preview location is rejected.
/// </summary>
public enum BridgePlacementBlockReason : byte
{
    None = 0,
    InvalidUnit = 1,
    NoBridgeKit = 2,
    NotNearWater = 3,
    SpanTooShort = 4,
    SpanTooLong = 5,
    BankSteepOrBlocked = 6,
    OverlapsExistingBridge = 7,
    OutsideMapBounds = 8,
    CapacityReached = 9
}

/// <summary>
/// Data-driven bridging capability profile attached to engineering units in the unit catalog.
/// </summary>
public readonly record struct BridgeLayerProfile(
    BridgeLayerKind Kind,
    float MinSpanMeters,
    float MaxSpanMeters,
    float DeckWidthMeters,
    int DeployDurationTicks,
    int RetrieveDurationTicks,
    int BridgeMaxHealth,
    int BridgeStructuralArmor,
    float MaxBankSlopeDegrees,
    float DeployRangeMeters)
{
    public bool IsValid =>
        Kind != BridgeLayerKind.None &&
        float.IsFinite(MinSpanMeters) && MinSpanMeters >= 4f &&
        float.IsFinite(MaxSpanMeters) && MaxSpanMeters >= MinSpanMeters &&
        float.IsFinite(DeckWidthMeters) && DeckWidthMeters >= 3f &&
        DeployDurationTicks > 0 &&
        RetrieveDurationTicks > 0 &&
        BridgeMaxHealth > 0 &&
        BridgeStructuralArmor >= 0 &&
        float.IsFinite(MaxBankSlopeDegrees) && MaxBankSlopeDegrees > 0f &&
        float.IsFinite(DeployRangeMeters) && DeployRangeMeters > 0f;
}

public interface IUnitBridgeLayerCatalog
{
    bool TryGetBridgeLayerProfile(ushort definition, out BridgeLayerProfile profile);
}

/// <summary>
/// Authoritative per-unit state for a bridging vehicle stored in WorldState.
/// </summary>
public struct BridgeLayerUnitState
{
    public EntityId UnitId;
    public BridgeLayerPhase Phase;
    public StructureId BridgeId;
    public Vector2 TargetBankPos;
    public Vector2 PlannedStart;
    public Vector2 PlannedEnd;
    public float PlannedStartHeight;
    public float PlannedEndHeight;
    public float PlannedWidth;
    public int ProgressTicks;
    public int TotalTicks;

    public readonly byte ProgressPercent => TotalTicks <= 0
        ? (byte)(Phase == BridgeLayerPhase.Deployed ? 100 : 0)
        : (byte)Math.Clamp((ProgressTicks * 100) / TotalTicks, 0, 100);
}

/// <summary>
/// Result of validating a candidate river crossing site for a bridging vehicle.
/// Shared between server command execution and client placement ghost preview.
/// </summary>
public readonly record struct BridgePlacementEvaluation(
    bool IsValid,
    BridgePlacementBlockReason Reason,
    Vector2 Start,
    Vector2 End,
    float StartHeight,
    float EndHeight,
    float Width,
    Vector2 ApproachPoint,
    StructureId ReplacedDestroyedBridgeId);

/// <summary>
/// Player command instructing a bridging vehicle to move to a bank and lay its military bridge across water.
/// If CrossingDirection is zero, the system automatically chooses the shortest valid crossing across the river.
/// </summary>
public readonly record struct DeployBridgeCommand(
    uint Sequence,
    int Tick,
    EntityId UnitId,
    Vector2 BankPosition,
    Vector2 CrossingDirection = default);

/// <summary>
/// Player command instructing a bridging vehicle to return to its deployed bridge and retrieve it for reuse.
/// </summary>
public readonly record struct RetrieveBridgeCommand(
    uint Sequence,
    int Tick,
    EntityId UnitId);
