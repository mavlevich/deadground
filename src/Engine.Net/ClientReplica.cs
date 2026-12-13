using System.Numerics;

namespace DeadGround.Engine.Net;

public sealed class ClientReplica
{
    public const int EventCapacity = 128;

    private readonly SnapshotFrame[] _frames = new SnapshotFrame[8];
    private readonly CombatEventObservation[] _eventBuffer = new CombatEventObservation[EventCapacity * 2];
    private int _eventHead;
    private int _eventCount;
    private SnapshotFrame _incoming;
    private int _next, _count;
    private SnapshotFrame Latest => _frames[(_next + _frames.Length - 1) % _frames.Length];
    public int SnapshotCount => _count;
    public bool HasSnapshots => _count > 0;
    public int LatestTick => _count == 0 ? 0 : Latest.Tick;
    public uint LatestSequence => _count == 0 ? 0 : Latest.Sequence;
    public ReadOnlySpan<OwnUnitObservation> OwnUnits => _count == 0 ? [] : Latest.Units.AsSpan(0, Latest.Count);
    public ReadOnlySpan<ContactObservation> Contacts => _count == 0 ? [] : Latest.Contacts.AsSpan(0, Latest.ContactCount);
    public ReadOnlySpan<WreckObservation> Wrecks => _count == 0 ? [] : Latest.Wrecks.AsSpan(0, Latest.WreckCount);
    public int WreckCount => _count == 0 ? 0 : Latest.WreckCount;
    public ReadOnlySpan<SmokeCloudObservation> SmokeClouds => _count == 0 ? [] : Latest.SmokeClouds.AsSpan(0, Latest.SmokeCount);
    public int SmokeCloudCount => _count == 0 ? 0 : Latest.SmokeCount;
    public ReadOnlySpan<GuidedMissileObservation> Missiles => _count == 0 ? [] : Latest.Missiles.AsSpan(0, Latest.MissileCount);
    public int MissileCount => _count == 0 ? 0 : Latest.MissileCount;
    public ReadOnlySpan<StructureObservation> Structures => _count == 0 ? [] : Latest.Structures.AsSpan(0, Latest.StructureCount);
    public int StructureCount => _count == 0 ? 0 : Latest.StructureCount;
    public ReadOnlySpan<BridgeObservation> Bridges => _count == 0 ? [] : Latest.Bridges.AsSpan(0, Latest.BridgeCount);
    public int BridgeCount => _count == 0 ? 0 : Latest.BridgeCount;
    public ReadOnlySpan<CombatEventObservation> Events
    {
        get
        {
            if (_eventCount == 0) return [];
            int start = _eventCount == EventCapacity ? _eventHead : 0;
            return _eventBuffer.AsSpan(start, _eventCount);
        }
    }
    public int ContactCount => _count == 0 ? 0 : Latest.ContactCount;
    public int EventCount => _eventCount;
    public ReadOnlySpan<CombatEventObservation> LatestSnapshotEvents => _count == 0 ? [] : Latest.Events.AsSpan(0, Latest.EventCount);
    public int LatestSnapshotEventCount => _count == 0 ? 0 : Latest.EventCount;
    public MissionObservation LatestMission => _count == 0 ? default : Latest.Mission;
    public MissionObservation Mission => LatestMission;

    public bool TryGetOwnUnit(EntityId id, out OwnUnitObservation unit)
    {
        if (_count == 0 || !Latest.Indices.TryGetValue(id, out int index))
        {
            unit = default;
            return false;
        }
        unit = Latest.Units[index];
        return true;
    }

    public bool TryGetContact(ContactId id, out ContactObservation contact)
    {
        if (_count == 0 || !Latest.ContactIndices.TryGetValue(id, out int index))
        {
            contact = default;
            return false;
        }
        contact = Latest.Contacts[index];
        return true;
    }

    public bool TryGetWreck(WreckId id, out WreckObservation wreck)
    {
        if (_count == 0 || !Latest.WreckIndices.TryGetValue(id, out int index))
        {
            wreck = default;
            return false;
        }
        wreck = Latest.Wrecks[index];
        return true;
    }

    public bool TryGetSmokeCloud(SmokeCloudId id, out SmokeCloudObservation cloud)
    {
        if (_count == 0 || !Latest.SmokeIndices.TryGetValue(id, out int index))
        {
            cloud = default;
            return false;
        }
        cloud = Latest.SmokeClouds[index];
        return true;
    }

    public bool TryGetStructure(StructureId id, out StructureObservation structure)
    {
        if (_count == 0 || !Latest.StructureIndices.TryGetValue(id, out int index))
        {
            structure = default;
            return false;
        }
        structure = Latest.Structures[index];
        return true;
    }

    public bool TryGetBridge(StructureId id, out BridgeObservation bridge)
    {
        if (_count == 0 || !Latest.BridgeIndices.TryGetValue(id, out int index))
        {
            bridge = default;
            return false;
        }
        bridge = Latest.Bridges[index];
        return true;
    }

    public uint SampleSupportSurface(EntityId id)
    {
        if (_count == 0 || !Latest.Indices.TryGetValue(id, out int index))
            return 0;
        return Latest.Units[index].SupportSurface;
    }

    public uint SampleContactSupportSurface(ContactId id)
    {
        if (_count == 0 || !Latest.ContactIndices.TryGetValue(id, out int index))
            return 0;
        return Latest.Contacts[index].SupportSurface;
    }

    public ClientReplica(int capacity = WireProtocol.MaxUnits)
    {
        if (capacity < 1 || capacity > WireProtocol.MaxUnits) throw new ArgumentOutOfRangeException(nameof(capacity));
        for (int i = 0; i < _frames.Length; i++) _frames[i] = new SnapshotFrame(capacity);
        _incoming = new SnapshotFrame(capacity);
    }

    public bool TryApply(ReadOnlySpan<byte> message)
    {
        if (!WireProtocol.TryReadSnapshot(message, _incoming)) return false;
        if (_count > 0 && (_incoming.Sequence <= Latest.Sequence || _incoming.Tick <= Latest.Tick)) return false;
        // Decode into a spare buffer so a partial or malformed message cannot corrupt visible history.
        SnapshotFrame spare = _frames[_next];
        _frames[_next] = _incoming;
        _incoming = spare;
        _next = (_next + 1) % _frames.Length;
        _count = Math.Min(_count + 1, _frames.Length);

        SnapshotFrame applied = Latest;
        for (int i = 0; i < applied.EventCount; i++)
        {
            AddEvent(applied.Events[i]);
        }
        return true;
    }

    public void ClearEvents()
    {
        _eventCount = 0;
        _eventHead = 0;
    }

    private void AddEvent(in CombatEventObservation ev)
    {
        if (ev.EventId != 0 && ContainsEvent(ev.EventId))
        {
            return;
        }

        int slot = _eventHead;
        _eventBuffer[slot] = ev;
        _eventBuffer[slot + EventCapacity] = ev;

        _eventHead = (_eventHead + 1) % EventCapacity;
        if (_eventCount < EventCapacity)
        {
            _eventCount++;
        }
    }

    private bool ContainsEvent(uint id)
    {
        ReadOnlySpan<CombatEventObservation> span = Events;
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i].EventId == id) return true;
        }
        return false;
    }

    public Vector2 SamplePosition(EntityId id, double renderTick, out int leftTick, out int rightTick, out float alpha)
    {
        if (_count == 0 || !Latest.Indices.TryGetValue(id, out int index))
        {
            leftTick = 0;
            rightTick = 0;
            alpha = 1f;
            return default;
        }
        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out alpha);
        leftTick = left.Tick;
        rightTick = right.Tick;
        if (!left.Indices.TryGetValue(id, out int li) || !right.Indices.TryGetValue(id, out int ri))
            return Latest.Units[index].Position;
        return Vector2.Lerp(left.Units[li].Position, right.Units[ri].Position, alpha);
    }

    public Vector2 SamplePosition(EntityId id, double renderTick) =>
        SamplePosition(id, renderTick, out _, out _, out _);

    public Vector2 SampleContactPosition(ContactId id, double renderTick, out int leftTick, out int rightTick, out float alpha)
    {
        if (_count == 0 || !Latest.ContactIndices.TryGetValue(id, out int index))
        {
            leftTick = 0;
            rightTick = 0;
            alpha = 1f;
            return default;
        }
        ref readonly ContactObservation latestContact = ref Latest.Contacts[index];
        if (latestContact.State != ContactState.Current)
        {
            leftTick = latestContact.LastSeenTick;
            rightTick = latestContact.LastSeenTick;
            alpha = 1f;
            return latestContact.Position;
        }

        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out alpha);
        leftTick = left.Tick;
        rightTick = right.Tick;
        if (!left.ContactIndices.TryGetValue(id, out int li) || !right.ContactIndices.TryGetValue(id, out int ri))
            return latestContact.Position;

        ref readonly ContactObservation leftContact = ref left.Contacts[li];
        ref readonly ContactObservation rightContact = ref right.Contacts[ri];

        // Only interpolate when both frames observe the contact as Current
        if (leftContact.State != ContactState.Current || rightContact.State != ContactState.Current)
            return latestContact.Position;

        return Vector2.Lerp(leftContact.Position, rightContact.Position, alpha);
    }

    public Vector2 SampleContactPosition(ContactId id, double renderTick) =>
        SampleContactPosition(id, renderTick, out _, out _, out _);

    public static float InterpolateYaw(float fromYaw, float toYaw, float alpha)
    {
        float delta = MathF.IEEERemainder(toYaw - fromYaw, MathF.Tau);
        float yaw = fromYaw + delta * alpha;
        yaw = MathF.IEEERemainder(yaw, MathF.Tau);
        if (yaw <= -MathF.PI) yaw += MathF.Tau;
        if (yaw > MathF.PI) yaw -= MathF.Tau;
        return yaw;
    }

    /// <summary>
    /// Turret yaw and hull heading of an own unit, both sampled from the same snapshot pair so a
    /// turret that rides on the hull stays fixed to it on screen.
    /// </summary>
    public void SampleYaws(EntityId id, double renderTick, out float turretYaw, out float hullHeading,
        out int leftTick, out int rightTick, out float alpha)
    {
        turretYaw = 0f;
        hullHeading = 0f;
        if (_count == 0 || !Latest.Indices.TryGetValue(id, out int index))
        {
            leftTick = 0; rightTick = 0; alpha = 1f;
            return;
        }
        ref readonly OwnUnitObservation latest = ref Latest.Units[index];
        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out alpha);
        leftTick = left.Tick;
        rightTick = right.Tick;
        if (!left.Indices.TryGetValue(id, out int li) || !right.Indices.TryGetValue(id, out int ri))
        {
            turretYaw = latest.TurretYaw;
            hullHeading = latest.HullHeading;
            return;
        }
        turretYaw = InterpolateYaw(left.Units[li].TurretYaw, right.Units[ri].TurretYaw, alpha);
        hullHeading = InterpolateYaw(left.Units[li].HullHeading, right.Units[ri].HullHeading, alpha);
    }

    public void SampleYaws(EntityId id, double renderTick, out float turretYaw, out float hullHeading) =>
        SampleYaws(id, renderTick, out turretYaw, out hullHeading, out _, out _, out _);

    /// <summary>
    /// Turret yaw and hull heading of a contact. A contact that is not current keeps its last seen pose.
    /// </summary>
    public void SampleContactYaws(ContactId id, double renderTick, out float turretYaw, out float hullHeading,
        out int leftTick, out int rightTick, out float alpha)
    {
        turretYaw = 0f;
        hullHeading = 0f;
        if (_count == 0 || !Latest.ContactIndices.TryGetValue(id, out int index))
        {
            leftTick = 0; rightTick = 0; alpha = 1f;
            return;
        }
        ref readonly ContactObservation latest = ref Latest.Contacts[index];
        turretYaw = latest.TurretYaw;
        hullHeading = latest.HullHeading;
        if (latest.State != ContactState.Current)
        {
            leftTick = latest.LastSeenTick; rightTick = latest.LastSeenTick; alpha = 1f;
            return;
        }

        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out alpha);
        leftTick = left.Tick;
        rightTick = right.Tick;
        if (!left.ContactIndices.TryGetValue(id, out int li) || !right.ContactIndices.TryGetValue(id, out int ri))
            return;

        ref readonly ContactObservation leftContact = ref left.Contacts[li];
        ref readonly ContactObservation rightContact = ref right.Contacts[ri];
        if (leftContact.State != ContactState.Current || rightContact.State != ContactState.Current)
            return;

        turretYaw = InterpolateYaw(leftContact.TurretYaw, rightContact.TurretYaw, alpha);
        hullHeading = InterpolateYaw(leftContact.HullHeading, rightContact.HullHeading, alpha);
    }

    public void SampleContactYaws(ContactId id, double renderTick, out float turretYaw, out float hullHeading) =>
        SampleContactYaws(id, renderTick, out turretYaw, out hullHeading, out _, out _, out _);

    public void SampleFlightPose(EntityId id, double renderTick, out float altitude, out float pitchRad, out float rollRad)
    {
        altitude = 0f;
        pitchRad = 0f;
        rollRad = 0f;
        if (_count == 0 || !Latest.Indices.TryGetValue(id, out int index))
            return;

        ref readonly OwnUnitObservation latest = ref Latest.Units[index];
        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out float alpha);
        if (!left.Indices.TryGetValue(id, out int li) || !right.Indices.TryGetValue(id, out int ri))
        {
            altitude = latest.Altitude;
            pitchRad = latest.PitchRad;
            rollRad = latest.RollRad;
            return;
        }

        ref readonly OwnUnitObservation leftUnit = ref left.Units[li];
        ref readonly OwnUnitObservation rightUnit = ref right.Units[ri];
        altitude = leftUnit.Altitude + (rightUnit.Altitude - leftUnit.Altitude) * alpha;
        pitchRad = leftUnit.PitchRad + (rightUnit.PitchRad - leftUnit.PitchRad) * alpha;
        rollRad = leftUnit.RollRad + (rightUnit.RollRad - leftUnit.RollRad) * alpha;
    }

    public float SampleContactAltitude(ContactId id, double renderTick)
    {
        if (_count == 0 || !Latest.ContactIndices.TryGetValue(id, out int index))
            return 0f;

        ref readonly ContactObservation latest = ref Latest.Contacts[index];
        if (latest.State != ContactState.Current)
            return latest.Altitude;

        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out float alpha);
        if (!left.ContactIndices.TryGetValue(id, out int li) || !right.ContactIndices.TryGetValue(id, out int ri))
            return latest.Altitude;

        ref readonly ContactObservation leftContact = ref left.Contacts[li];
        ref readonly ContactObservation rightContact = ref right.Contacts[ri];
        if (leftContact.State != ContactState.Current || rightContact.State != ContactState.Current)
            return latest.Altitude;

        return leftContact.Altitude + (rightContact.Altitude - leftContact.Altitude) * alpha;
    }

    public float SampleGunPitch(EntityId id, double renderTick)
    {
        if (_count == 0 || !Latest.Indices.TryGetValue(id, out int index))
            return 0f;

        ref readonly OwnUnitObservation latest = ref Latest.Units[index];
        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out float alpha);
        if (!left.Indices.TryGetValue(id, out int li) || !right.Indices.TryGetValue(id, out int ri))
            return latest.GunPitchRad;

        return left.Units[li].GunPitchRad + (right.Units[ri].GunPitchRad - left.Units[li].GunPitchRad) * alpha;
    }

    public float SampleContactGunPitch(ContactId id, double renderTick)
    {
        if (_count == 0 || !Latest.ContactIndices.TryGetValue(id, out int index))
            return 0f;

        ref readonly ContactObservation latest = ref Latest.Contacts[index];
        if (latest.State != ContactState.Current)
            return latest.GunPitchRad;

        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out float alpha);
        if (!left.ContactIndices.TryGetValue(id, out int li) || !right.ContactIndices.TryGetValue(id, out int ri))
            return latest.GunPitchRad;

        ref readonly ContactObservation leftContact = ref left.Contacts[li];
        ref readonly ContactObservation rightContact = ref right.Contacts[ri];
        if (leftContact.State != ContactState.Current || rightContact.State != ContactState.Current)
            return latest.GunPitchRad;

        return leftContact.GunPitchRad + (rightContact.GunPitchRad - leftContact.GunPitchRad) * alpha;
    }

    public bool TryGetMissile(uint missileId, out GuidedMissileObservation missile)
    {
        if (_count == 0 || !Latest.MissileIndices.TryGetValue(missileId, out int index))
        {
            missile = default;
            return false;
        }
        missile = Latest.Missiles[index];
        return true;
    }

    public bool SampleMissilePose(
        uint missileId,
        double renderTick,
        out Vector3 position,
        out Vector3 velocity,
        out GuidedMissileFlags flags)
    {
        position = default;
        velocity = default;
        flags = GuidedMissileFlags.None;
        if (_count == 0 || !Latest.MissileIndices.TryGetValue(missileId, out int latestIdx))
            return false;

        ref readonly GuidedMissileObservation latest = ref Latest.Missiles[latestIdx];
        FindBracket(renderTick, out SnapshotFrame left, out SnapshotFrame right, out float alpha);
        if (left.MissileIndices.TryGetValue(missileId, out int li) && right.MissileIndices.TryGetValue(missileId, out int ri))
        {
            ref readonly GuidedMissileObservation lm = ref left.Missiles[li];
            ref readonly GuidedMissileObservation rm = ref right.Missiles[ri];
            position = Vector3.Lerp(lm.Position, rm.Position, alpha);
            velocity = Vector3.Lerp(lm.Velocity, rm.Velocity, alpha);
            flags = alpha >= 0.5f ? rm.Flags : lm.Flags;
            return true;
        }

        // Smooth velocity-based fallback for a newly launched missile present only in the latest bracket
        float dtTicks = (float)Math.Clamp(renderTick - Latest.Tick, -2.0, 1.0);
        position = latest.Position + latest.Velocity * (dtTicks * Simulation.TickSeconds);
        velocity = latest.Velocity;
        flags = latest.Flags;
        return true;
    }

    private void FindBracket(double renderTick, out SnapshotFrame left, out SnapshotFrame right, out float alpha)
    {
        int oldest = (_next - _count + _frames.Length) % _frames.Length;
        left = _frames[oldest];
        right = Latest;
        for (int i = 0; i < _count; i++)
        {
            SnapshotFrame frame = _frames[(oldest + i) % _frames.Length];
            if (frame.Tick <= renderTick) left = frame;
            if (frame.Tick >= renderTick) { right = frame; break; }
        }
        alpha = right.Tick == left.Tick ? 1 :
            (float)Math.Clamp((renderTick - left.Tick) / (right.Tick - left.Tick), 0, 1);
    }
}
