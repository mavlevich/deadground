using System.Numerics;

namespace DeadGround.Engine;

/// <summary>
/// Structural and operational stage of a static or dynamically deployed bridge span.
/// </summary>
public enum BridgeDamageState : byte
{
    Intact = 0,
    Damaged = 1,
    Destroyed = 2,
    Deploying = 3,
    Retrieving = 4
}

/// <summary>
/// Authoritative runtime state of a registered static or dynamically deployed bridge inside <see cref="WorldState"/>.
/// Stored in fixed pre-allocated arrays for zero-allocation deterministic simulation ticks.
/// </summary>
public struct BridgeRuntimeState
{
    public StructureId Id;
    public int BridgeIndex;
    public int Health;
    public int MaxHealth;
    public int StructuralArmor;
    public BridgeDamageState State;
    public int DestroyedTick;
    public bool IsDynamic;
    public BridgeLayerKind LayerKind;
    public int OwnerSide;
    public EntityId OwnerUnitId;
    public byte DeployProgressPercent;

    public readonly bool IsDamaged =>
        State is BridgeDamageState.Damaged or BridgeDamageState.Destroyed ||
        (State == BridgeDamageState.Intact && Health < MaxHealth);
    public readonly bool IsDestroyed => State == BridgeDamageState.Destroyed;
    public readonly bool IsPassable => State is BridgeDamageState.Intact or BridgeDamageState.Damaged;
    public readonly float HealthRatio => MaxHealth > 0 ? Math.Clamp((float)Health / MaxHealth, 0f, 1f) : 0f;

    public readonly byte IntegrityPercent => MaxHealth <= 0
        ? (byte)0
        : (byte)Math.Clamp((int)MathF.Ceiling(Health * 100f / MaxHealth), 0, 100);

    public readonly BridgeObservation ToObservation(BridgeStructure? geometry = null) =>
        IsDynamic && geometry is not null
            ? new BridgeObservation(
                Id,
                State,
                IntegrityPercent,
                IsDynamic: true,
                LayerKind: LayerKind,
                OwnerSide: (byte)Math.Clamp(OwnerSide, 0, byte.MaxValue),
                DeployProgressPercent: DeployProgressPercent,
                Start: geometry.Start,
                End: geometry.End,
                Width: geometry.Width,
                StartHeight: geometry.StartHeight,
                EndHeight: geometry.EndHeight)
            : new BridgeObservation(Id, State, IntegrityPercent);
}

/// <summary>
/// Fog-of-war filtered snapshot of a static damaged/destroyed bridge or dynamically deployed military bridge.
/// Static bridges serialize compactly without geometry; dynamic bridges include full span geometry.
/// </summary>
public readonly record struct BridgeObservation(
    StructureId Id,
    BridgeDamageState State,
    byte IntegrityPercent,
    bool IsDynamic = false,
    BridgeLayerKind LayerKind = BridgeLayerKind.None,
    byte OwnerSide = 0,
    byte DeployProgressPercent = 100,
    Vector2 Start = default,
    Vector2 End = default,
    float Width = 0f,
    float StartHeight = 0f,
    float EndHeight = 0f);

/// <summary>
/// Result of an HE/artillery splash impact against a single destructible bridge span.
/// </summary>
public readonly record struct BridgeSplashResult(
    StructureId Id,
    Vector3 ImpactPoint,
    bool BecameDamaged,
    bool Destroyed);
