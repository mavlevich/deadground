namespace DeadGround.Engine.Net;

public interface IGameSession : IDisposable
{
    ClientReplica Replica { get; }
    MissionObservation Mission { get; }
    double RenderTick { get; }
    int Tick { get; }
    double LastTickMilliseconds { get; }
    long LastTickAllocatedBytes { get; }
    long BytesReceived { get; }
    double PendingSeconds { get; }
    CommandResult? LastCommandResult { get; }
    GroupMoveResult? LastGroupMoveResult { get; }
    DisembarkResult? LastDisembarkResult { get; }
    uint LastSubmittedCommandSequence { get; }
    long RejectedCommands { get; }
    bool IsConnected { get; }
    int AssignedPlayerId { get; }
    string StatusDescription { get; }
    bool Move(EntityId unit, System.Numerics.Vector2 target, float? finalFacing = null, MoveMode mode = MoveMode.Forward, uint? targetSurface = null);
    bool GroupMove(ReadOnlyMemory<EntityId> units, System.Numerics.Vector2 target, uint targetSurface = 0, float? finalFacing = null, MoveMode mode = MoveMode.Forward);
    bool Attack(EntityId unit, ContactId target);
    bool SetFireStance(EntityId unit, FireStance stance);
    bool BoardTransport(EntityId unit, EntityId transport);
    bool Disembark(EntityId transport, System.Numerics.Vector2 target, uint targetSurface = 0);
    bool DeploySmoke(EntityId unit, bool hasTarget = false, System.Numerics.Vector2 target = default, uint targetSurface = 0);
    bool OrderHelicopter(EntityId unit, HelicopterOrderKind kind, AltitudeBand altitudeBand = AltitudeBand.High, bool hasTarget = false, System.Numerics.Vector2 target = default, EntityId targetUnit = default);
    bool FireMission(EntityId unit, System.Numerics.Vector2 target, bool cancel = false);
    bool Stop(EntityId unit);
    bool DeployFlares(EntityId unit, bool toggleAuto = false);
    bool AttackGround(EntityId unit, System.Numerics.Vector3 targetPoint, StructureId targetStructure = default);
    bool EnterBuilding(EntityId unit, StructureId targetStructure, GarrisonSlotKind slotKind = GarrisonSlotKind.Interior);
    bool ExitBuilding(EntityId unit);
    bool DeployBridge(EntityId unit, System.Numerics.Vector2 bankPosition, System.Numerics.Vector2 crossingDirection = default);
    bool RetrieveBridge(EntityId unit);
    void Advance(double elapsedSeconds);
}
