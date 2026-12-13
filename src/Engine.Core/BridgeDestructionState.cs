using System.Numerics;

namespace DeadGround.Engine;

/// <summary>
/// Structural integrity stage of a bridge span.
/// </summary>
public enum BridgeDamageState : byte
{
    Intact = 0,
    Damaged = 1,
    Destroyed = 2
}

/// <summary>
/// Authoritative runtime state of a registered destructible bridge inside <see cref="WorldState"/>.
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

    public readonly bool IsDamaged => State != BridgeDamageState.Intact || Health < MaxHealth;
    public readonly bool IsDestroyed => State == BridgeDamageState.Destroyed;
    public readonly float HealthRatio => MaxHealth > 0 ? Math.Clamp((float)Health / MaxHealth, 0f, 1f) : 0f;

    public readonly byte IntegrityPercent => MaxHealth <= 0
        ? (byte)0
        : (byte)Math.Clamp((int)MathF.Ceiling(Health * 100f / MaxHealth), 0, 100);

    public readonly BridgeObservation ToObservation() =>
        new(Id, State, IntegrityPercent);
}

/// <summary>
/// Compact fog-of-war filtered snapshot of a damaged or destroyed bridge replicated to clients.
/// </summary>
public readonly record struct BridgeObservation(
    StructureId Id,
    BridgeDamageState State,
    byte IntegrityPercent);

/// <summary>
/// Result of an HE/artillery splash impact against a single destructible bridge span.
/// </summary>
public readonly record struct BridgeSplashResult(
    StructureId Id,
    Vector3 ImpactPoint,
    bool BecameDamaged,
    bool Destroyed);
