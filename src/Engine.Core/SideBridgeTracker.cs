namespace DeadGround.Engine;

/// <summary>
/// Per-side fog-of-war knowledge filter for destructible bridges, mirroring SideStructureTracker.
/// Tracks the last observed damaged or destroyed state of each bridge per player side so bridge
/// collapse occurring outside line of sight never leaks through snapshots.
/// Strictly allocation-free after initialization.
/// </summary>
public sealed class SideBridgeTracker
{
    public const int DefaultCapacity = WorldState.MaxBridges;

    private readonly BridgeObservation[] _knownBridges;
    private readonly Dictionary<StructureId, int> _indexById;
    private int _count;

    public int Count => _count;
    public ReadOnlySpan<BridgeObservation> KnownBridges => _knownBridges.AsSpan(0, _count);

    public SideBridgeTracker(int capacity = DefaultCapacity)
    {
        _knownBridges = new BridgeObservation[capacity];
        _indexById = new Dictionary<StructureId, int>(capacity);
    }

    public bool TryGet(StructureId id, out BridgeObservation observation)
    {
        if (_indexById.TryGetValue(id, out int index))
        {
            observation = _knownBridges[index];
            return true;
        }
        observation = default;
        return false;
    }

    public ReadOnlySpan<BridgeObservation> ExportBridges() => _knownBridges.AsSpan(0, _count);

    public bool TryUpsert(in BridgeObservation observation)
    {
        if (_indexById.TryGetValue(observation.Id, out int existingIndex))
        {
            if (_knownBridges[existingIndex] == observation)
                return false;
            _knownBridges[existingIndex] = observation;
            return true;
        }

        if (_count >= _knownBridges.Length)
            return false;

        int index = _count++;
        _knownBridges[index] = observation;
        _indexById[observation.Id] = index;
        return true;
    }

    public bool Remove(StructureId id)
    {
        if (!_indexById.TryGetValue(id, out int index))
            return false;

        int last = _count - 1;
        _indexById.Remove(id);
        if (index != last)
        {
            _knownBridges[index] = _knownBridges[last];
            _indexById[_knownBridges[index].Id] = index;
        }
        _knownBridges[last] = default;
        _count = last;
        return true;
    }

    public void Clear()
    {
        _count = 0;
        _indexById.Clear();
    }
}
