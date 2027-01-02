namespace DeadGround.Engine;

public sealed class PlayerKnowledge
{
    public const int DefaultContactCapacity = 256;
    public const int DefaultEventCapacity = 64;
    public const int DefaultWreckCapacity = 128;
    public const int DefaultSmokeCapacity = WorldState.MaxSmokeClouds;
    public const int DefaultMissileCapacity = WorldState.MaxGuidedMissiles;
    public const int DefaultStructureCapacity = WorldState.MaxDestructibleStructures;
    public const int DefaultBridgeCapacity = WorldState.MaxBridges;
    private readonly OwnUnitObservation[] _ownUnits;
    private readonly ContactObservation[] _contacts;
    private readonly CombatEventObservation[] _events;
    private readonly WreckObservation[] _wrecks;
    private readonly SmokeCloudObservation[] _smokeClouds;
    private readonly GuidedMissileObservation[] _missiles;
    private readonly StructureObservation[] _structures;
    private readonly BridgeObservation[] _bridges;

    public int Player { get; }
    public int Count { get; private set; }
    public int ContactCount { get; private set; }
    public int EventCount { get; private set; }
    public int WreckCount { get; private set; }
    public int SmokeCloudCount { get; private set; }
    public int MissileCount { get; private set; }
    public int StructureCount { get; private set; }
    public int BridgeCount { get; private set; }
    public MissionObservation Mission { get; set; }

    public ReadOnlySpan<OwnUnitObservation> OwnUnits => _ownUnits.AsSpan(0, Count);
    public ReadOnlySpan<ContactObservation> Contacts => _contacts.AsSpan(0, ContactCount);
    public ReadOnlySpan<CombatEventObservation> Events => _events.AsSpan(0, EventCount);
    public ReadOnlySpan<WreckObservation> Wrecks => _wrecks.AsSpan(0, WreckCount);
    public ReadOnlySpan<SmokeCloudObservation> SmokeClouds => _smokeClouds.AsSpan(0, SmokeCloudCount);
    public ReadOnlySpan<GuidedMissileObservation> Missiles => _missiles.AsSpan(0, MissileCount);
    public ReadOnlySpan<StructureObservation> Structures => _structures.AsSpan(0, StructureCount);
    public ReadOnlySpan<BridgeObservation> Bridges => _bridges.AsSpan(0, BridgeCount);

    public PlayerKnowledge(
        int player,
        int capacity = 1024,
        int contactCapacity = DefaultContactCapacity,
        int eventCapacity = DefaultEventCapacity,
        int wreckCapacity = DefaultWreckCapacity,
        int smokeCapacity = DefaultSmokeCapacity,
        int missileCapacity = DefaultMissileCapacity,
        int structureCapacity = DefaultStructureCapacity,
        int bridgeCapacity = DefaultBridgeCapacity)
    {
        if (player < 1) throw new ArgumentOutOfRangeException(nameof(player));
        Player = player;
        _ownUnits = new OwnUnitObservation[capacity];
        _contacts = new ContactObservation[contactCapacity];
        _events = new CombatEventObservation[eventCapacity];
        _wrecks = new WreckObservation[wreckCapacity];
        _smokeClouds = new SmokeCloudObservation[smokeCapacity];
        _missiles = new GuidedMissileObservation[missileCapacity];
        _structures = new StructureObservation[structureCapacity];
        _bridges = new BridgeObservation[bridgeCapacity];
    }

    internal void Refresh(WorldState world) => Refresh(world, [], null, []);

    internal void Refresh(WorldState world, ReadOnlySpan<ContactObservation> contacts) => Refresh(world, contacts, null, []);

    internal void Refresh(WorldState world, ReadOnlySpan<ContactObservation> contacts, NavigationSystem? navigation) =>
        Refresh(world, contacts, navigation, []);

    internal void Refresh(
        WorldState world,
        ReadOnlySpan<ContactObservation> contacts,
        NavigationSystem? navigation,
        ReadOnlySpan<CombatEventObservation> events,
        MissionObservation mission = default,
        ReadOnlySpan<WreckObservation> wrecks = default,
        ReadOnlySpan<SmokeCloudObservation> smokeClouds = default,
        int currentTick = 0,
        DetectionSystem? detection = null,
        ReadOnlySpan<StructureObservation> structures = default,
        ReadOnlySpan<BridgeObservation> bridges = default)
    {
        int count = 0;
        for (int i = 0; i < world.Count; i++)
        {
            UnitState unit = world.GetUnitAt(i);
            if (unit.Owner != Player) continue;
            if (count == _ownUnits.Length) throw new InvalidOperationException("Knowledge capacity exceeded.");

            EntityId containerId = world.GetContainerId(unit.Id);
            world.TryGetGarrison(unit.Id, out StructureId garrisonStructureId, out GarrisonSlotKind garrisonSlotKind);
            byte passengerCount = (byte)Math.Clamp(world.GetPassengerCount(unit.Id), 0, 255);
            byte passengerCapacity = (byte)Math.Clamp(world.GetContainerCapacity(unit.Id), 0, 255);

            PathRequestStatus navStatus = containerId.Value != 0
                ? PathRequestStatus.None
                : (navigation?.GetUnitStatus(unit.Id) ?? PathRequestStatus.None);
            uint navOrderSeq = containerId.Value != 0
                ? 0
                : (navigation?.GetUnitOrderSequence(unit.Id) ?? 0);

            byte smokeCharges = 0;
            ushort smokeCooldown = 0;
            bool hasSmoke = false;
            bool smokeActive = false;
            if (world.TryGetSmokeState(unit.Id, out WorldState.UnitSmokeState smokeState) && smokeState.HasCapability)
            {
                hasSmoke = true;
                smokeCharges = (byte)Math.Clamp(smokeState.ChargesRemaining, 0, byte.MaxValue);
                smokeCooldown = (ushort)Math.Clamp(smokeState.CooldownTicksRemaining, 0, ushort.MaxValue);
                smokeActive = smokeState.ActiveEmitTicksRemaining > 0;
            }

            float altitude = 0f;
            FlightPhase flightPhase = FlightPhase.Ground;
            AltitudeBand altitudeBand = AltitudeBand.High;
            float pitchRad = 0f;
            float rollRad = 0f;
            bool hasFlight = false;
            EntityId slingLoadId = default;
            EntityId slungById = default;
            FlightStateFlags flightFlags = FlightStateFlags.None;
            if (world.TryGetFlightState(unit.Id, out WorldState.UnitFlightState flightState))
            {
                if (flightState.HasCapability)
                {
                    hasFlight = true;
                    altitude = flightState.Altitude;
                    flightPhase = flightState.Phase;
                    altitudeBand = flightState.DesiredBand;
                    pitchRad = flightState.PitchRad;
                    rollRad = flightState.RollRad;
                    slingLoadId = flightState.SlingLoadId;
                    flightFlags = world.GetFlightFlags(unit.Id);
                }
                else if (flightState.SlungById != default)
                {
                    slungById = flightState.SlungById;
                    altitude = flightState.SlungAltitude;
                }
            }

            float gunPitchRad = 0f;
            ArtilleryFlags artilleryFlags = ArtilleryFlags.None;
            if (world.TryGetArtilleryState(unit.Id, out WorldState.UnitArtilleryState artState))
            {
                gunPitchRad = artState.GunPitchRad;
                artilleryFlags = world.GetArtilleryFlags(unit.Id);
            }

            byte flareCharges = 0;
            ushort flareCooldown = 0;
            CountermeasureFlags countermeasureFlags = CountermeasureFlags.None;
            if (world.TryGetCountermeasureState(unit.Id, out WorldState.UnitCountermeasureState cmState) && cmState.HasFlares)
            {
                flareCharges = (byte)Math.Clamp(cmState.ChargesRemaining, 0, byte.MaxValue);
                flareCooldown = (ushort)Math.Clamp(cmState.CooldownTicksRemaining, 0, ushort.MaxValue);
                countermeasureFlags = world.GetCountermeasureFlags(unit.Id);
            }

            BridgeLayerPhase bridgeLayerPhase = BridgeLayerPhase.Packed;
            byte bridgeLayerProgress = 0;
            StructureId deployedBridgeId = default;
            if (world.TryGetBridgeLayerState(unit.Id, out BridgeLayerUnitState blState))
            {
                bridgeLayerPhase = blState.Phase;
                bridgeLayerProgress = blState.ProgressPercent;
                deployedBridgeId = blState.BridgeId;
            }

            if (world.TryGetCombatState(unit.Id, out WorldState.CombatState combat))
            {
                int activeReload = combat.ActiveWeaponSlot switch
                {
                    1 => combat.SecondaryReload1,
                    2 => combat.SecondaryReload2,
                    _ => combat.ReloadTicksRemaining
                };
                int activeAmmo = combat.ActiveWeaponSlot switch
                {
                    1 => combat.SecondaryAmmo1,
                    2 => combat.SecondaryAmmo2,
                    _ => combat.Ammunition
                };
                if (activeAmmo == 0)
                {
                    if (combat.SecondaryAmmo1 > 0) activeReload = combat.SecondaryReload1;
                    else if (combat.SecondaryAmmo2 > 0) activeReload = combat.SecondaryReload2;
                    else if (combat.Ammunition > 0) activeReload = combat.ReloadTicksRemaining;
                }

                _ownUnits[count++] = new OwnUnitObservation(
                    unit.Id,
                    unit.Definition,
                    unit.Position,
                    unit.SupportSurface,
                    navStatus,
                    (ushort)Math.Clamp(combat.CurrentHealth, 0, ushort.MaxValue),
                    (ushort)Math.Clamp(combat.Ammunition, 0, ushort.MaxValue),
                    (ushort)Math.Clamp(activeReload, 0, ushort.MaxValue),
                    (containerId.Value != 0 || slungById.Value != 0) ? AttackExecutionStatus.None : combat.Status,
                    (containerId.Value != 0 || slungById.Value != 0) ? default : combat.TargetContactId,
                    combat.Stance,
                    combat.TurretYaw,
                    combat.HullHeading,
                    navOrderSeq,
                    containerId,
                    passengerCount,
                    passengerCapacity,
                    smokeCharges,
                    smokeCooldown,
                    hasSmoke,
                    smokeActive,
                    altitude,
                    flightPhase,
                    altitudeBand,
                    pitchRad,
                    rollRad,
                    hasFlight,
                    slingLoadId,
                    slungById,
                    flightFlags,
                    gunPitchRad,
                    artilleryFlags,
                    flareCharges,
                    flareCooldown,
                    countermeasureFlags,
                    garrisonStructureId,
                    garrisonSlotKind,
                    bridgeLayerPhase,
                    bridgeLayerProgress,
                    deployedBridgeId,
                    (ushort)Math.Clamp(combat.SecondaryAmmo1, 0, ushort.MaxValue),
                    (ushort)Math.Clamp(combat.SecondaryAmmo2, 0, ushort.MaxValue),
                    combat.ActiveWeaponSlot);
            }
            else
            {
                _ownUnits[count++] = new OwnUnitObservation(
                    unit.Id,
                    unit.Definition,
                    unit.Position,
                    unit.SupportSurface,
                    navStatus,
                    Stance: FireStance.FireAtWill,
                    TurretYaw: 0f,
                    NavOrderSequence: navOrderSeq,
                    ContainerId: containerId,
                    PassengerCount: passengerCount,
                    PassengerCapacity: passengerCapacity,
                    SmokeCharges: smokeCharges,
                    SmokeCooldownTicks: smokeCooldown,
                    HasSmokeCapability: hasSmoke,
                    SmokeActive: smokeActive,
                    Altitude: altitude,
                    FlightPhase: flightPhase,
                    AltitudeBand: altitudeBand,
                    PitchRad: pitchRad,
                    RollRad: rollRad,
                    HasFlightCapability: hasFlight,
                    SlingLoadId: slingLoadId,
                    SlungById: slungById,
                    FlightFlags: flightFlags,
                    GunPitchRad: gunPitchRad,
                    ArtilleryFlags: artilleryFlags,
                    FlareCharges: flareCharges,
                    FlareCooldownTicks: flareCooldown,
                    CountermeasureFlags: countermeasureFlags,
                    GarrisonStructureId: garrisonStructureId,
                    GarrisonSlotKind: garrisonSlotKind,
                    BridgeLayerPhase: bridgeLayerPhase,
                    BridgeLayerProgressPercent: bridgeLayerProgress,
                    DeployedBridgeId: deployedBridgeId);
            }
        }
        Count = count;

        if (contacts.Length > _contacts.Length)
            throw new InvalidOperationException("Contact knowledge capacity exceeded.");

        contacts.CopyTo(_contacts.AsSpan(0, contacts.Length));
        ContactCount = contacts.Length;

        if (events.Length > _events.Length)
            throw new InvalidOperationException("Event knowledge capacity exceeded.");

        events.CopyTo(_events.AsSpan(0, events.Length));
        EventCount = events.Length;

        if (wrecks.Length > _wrecks.Length)
            throw new InvalidOperationException("Wreck knowledge capacity exceeded.");

        wrecks.CopyTo(_wrecks.AsSpan(0, wrecks.Length));
        WreckCount = wrecks.Length;

        if (smokeClouds.Length > _smokeClouds.Length)
            throw new InvalidOperationException("Smoke knowledge capacity exceeded.");

        smokeClouds.CopyTo(_smokeClouds.AsSpan(0, smokeClouds.Length));
        SmokeCloudCount = smokeClouds.Length;

        MissileCount = detection is not null
            ? detection.CopyVisibleGuidedMissiles(world, Player, currentTick, _missiles)
            : world.CopyGuidedMissileObservations(currentTick, _missiles);

        if (structures.Length > _structures.Length)
            throw new InvalidOperationException("Structure knowledge capacity exceeded.");

        structures.CopyTo(_structures.AsSpan(0, structures.Length));
        StructureCount = structures.Length;

        if (bridges.Length > _bridges.Length)
            throw new InvalidOperationException("Bridge knowledge capacity exceeded.");

        bridges.CopyTo(_bridges.AsSpan(0, bridges.Length));
        BridgeCount = bridges.Length;

        Mission = mission;
    }
}
