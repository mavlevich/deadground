using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DeadGround.Engine;

/// <summary>
/// Server-side authoritative hierarchical navigation and deterministic path planning system.
/// Combines high-level Region-Portal Graph planning with fine local window A* search.
/// Strictly allocation-free during simulation ticks with bounded per-tick work across all expensive stages.
/// </summary>
public sealed class NavigationSystem : ISimulationSystem
{
    private const float GeometryTolerance = 1e-4f;
    private const int MaxGlobalPlanPortals = 1024;
    private const int MaxLocalWindowCells = 524_288;

    private readonly NavigationGrid _grid;
    private readonly IUnitMovementCatalog _catalog;
    private readonly NavigationTuning _tuning;

    // Fixed neighbor offsets: 4 cardinal followed by 4 diagonal
    private static readonly (int dCol, int dRow, bool isDiagonal, int c1Col, int c1Row, int c2Col, int c2Row)[] s_neighbors =
    [
        ( 0,  1, false,  0, 0,  0, 0), // North
        ( 1,  0, false,  0, 0,  0, 0), // East
        ( 0, -1, false,  0, 0,  0, 0), // South
        (-1,  0, false,  0, 0,  0, 0), // West
        ( 1,  1, true,   1, 0,  0, 1), // North-East
        ( 1, -1, true,   1, 0,  0,-1), // South-East
        (-1, -1, true,  -1, 0,  0,-1), // South-West
        (-1,  1, true,  -1, 0,  0, 1), // North-West
    ];

    // Request queue (ring buffer)
    private readonly PathRequest[] _requestQueue;
    private readonly PathRequest[] _tempQueue;
    private int _queueHead;
    private int _queueTail;
    private int _queueCount;

    // Active in-flight search state machine
    private bool _hasActiveSearch;
    private PathRequest _activeRequest;
    private NavigationSearchStage _activeStage;
    private float _activeRadius;
    private uint _activeSurface;
    private int _activeTotalExpansions;

    // Global planning state
    private readonly Vector2[] _activeGlobalPortals;
    private int _activeGlobalPortalCount;
    private int _currentTick;

    // Local window definition
    private float _localWinMinX;
    private float _localWinMinZ;
    private int _localWinCols;
    private int _localWinRows;
    private int _localWinTotalCells;
    private readonly float[] _localClearance;
    private int _areaPrepCurrentRow;
    private int _areaPrepCurrentCol;

    // Cached prepared window for static clearance reuse
    private float _preparedWinMinX;
    private float _preparedWinMinZ;
    private int _preparedWinCols;
    private int _preparedWinRows;
    private TraversabilityCapabilities _preparedCapabilities;
    private uint _preparedGeometryVersion;
    private bool _preparedValid;

    // Local A* preallocated search buffers
    private readonly int _virtualGoalCell;
    private readonly int _layerCapacity;
    private readonly int[] _heap;
    private int _heapCount;
    private readonly int[] _heapPosition;
    private readonly uint[] _heapGen;
    private readonly float[] _gScore;
    private readonly int[] _cameFrom;
    private readonly uint[] _searchGen;
    private readonly uint[] _closedGen;
    private readonly uint[] _goalAnchorGen;
    private readonly uint[] _cellSurface;
    private uint _searchGeneration;

    // Path reconstruction and smoothing buffers
    private readonly Vector2[] _rawPathBuffer;
    private readonly uint[] _rawPathSurfaceBuffer;
    private int _rawPathCount;
    private readonly Vector2[] _smoothedPathBuffer;
    private int _smoothingAnchorIdx;
    private int _smoothingCandidateIdx;
    private int _smoothedCount;
    private Vector2 _smoothingCurrentAnchor;
    private uint _smoothingCurrentAnchorSurface;

    // Bounded live unit storage slots and lookup table
    private readonly int _maxUnits;
    private readonly int[] _freeSlots;
    private int _freeSlotCount;
    private readonly EntityId[] _slotUnitIds;
    private readonly uint[] _idTableKeys;
    private readonly int[] _idTableSlots;
    private readonly int _idTableMask;
    private uint _lastWorldRemovalCount;

    // Preallocated per-slot route storage and chunk chaining
    private readonly Vector2[] _routeWaypoints;
    private readonly int[] _routeCounts;
    private readonly int[] _routeIndices;
    private readonly Vector2[] _unitFinalTargets;
    private readonly uint[] _unitTargetSurfaces;
    private readonly bool[] _unitHasFinalFacing;
    private readonly float[] _unitFinalFacings;
    private readonly float[] _unitLinearSpeed;
    private readonly MoveMode[] _unitMoveMode;
    private readonly MoveMode[] _unitTargetMoveMode;
    private readonly bool[] _unitIsBrakingToHalt;
    private readonly PathRequestStatus[] _unitStatuses;
    private readonly uint[] _unitOrderGenerations;
    private readonly uint[] _routeOrderGenerations;
    private readonly uint[] _unitOrderSequences;
    private readonly int[] _unitOrderExecutionTicks;
    private readonly float[] _unitBestFinalDist;
    private readonly bool[] _unitHasActiveRoutes;
    private readonly bool[] _unitChunkPending;
    private readonly int[] _unitChunkWaitTicks;
    private readonly int[] _unitClearanceWaitTicks;
    private readonly int[] _unitDetourCooldownTicks;
    private readonly int[] _unitStationaryBlockTicks;
    private readonly GroupUnitInput[] _groupUnitInputsBuffer = new GroupUnitInput[GroupDestinationDistribution.MaxCandidates];
    private uint _nextOrderGeneration;

    // Next chunk staging buffers per unit slot
    private readonly Vector2[] _slotNextChunkWaypoints;
    private readonly int[] _slotNextChunkCounts;

    // Global portal plans stored per unit slot
    private readonly Vector2[] _slotGlobalPortals;
    private readonly int[] _slotGlobalPortalCounts;
    private readonly int[] _slotGlobalPortalIndices;

    // Vehicle separation and dynamic collision system
    private readonly VehicleSeparationSystem _separation;
    private Vector2[] _candidateDisplacements;
    private float[] _candidateSpeeds;
    private float[] _candidateHeadings;
    private float[] _candidateHeadingErrors;
    private MoveMode[] _candidateModes;
    private int[] _candidateIndices;
    private bool[] _candidateBlockedAhead;
    private bool[] _candidateBlockedAheadByInfantry;
    private uint[] _candidateSurfaces;
    private float[] _candidateInitialDist;
    private byte[] _candidateStage;
    private readonly Vector2[] _singleTargetArray = new Vector2[1];

    // Static-graph corridor reuse. Fine paths and exact destinations remain per unit.
    private readonly record struct GlobalPlanKey(
        int StartSector,
        int StartComponent,
        int TargetSector,
        int TargetComponent,
        float Radius,
        TraversabilityCapabilities Capabilities = TraversabilityCapabilities.DefaultVehicle)
    {
        public bool Matches(GlobalPlanKey other) =>
            StartSector == other.StartSector &&
            StartComponent == other.StartComponent &&
            TargetSector == other.TargetSector &&
            TargetComponent == other.TargetComponent &&
            Radius == other.Radius &&
            Capabilities == other.Capabilities;
    }
    private readonly GlobalPlanKey[] _cachedPlanKeys;
    private readonly int[] _cachedPlanCounts;
    private readonly uint[] _cachedPlanVersions;
    private readonly Vector2[] _cachedPlanPortals;
    private int _nextCachedPlan;
    private GlobalPlanKey _activePlanKey;
    public int GlobalPlanCacheHits { get; private set; }
    public int GlobalPlanCacheMisses { get; private set; }

    public NavigationGrid Grid => _grid;
    public IUnitMovementCatalog Catalog => _catalog;
    public DestinationEvaluator Evaluator => _grid.Evaluator;
    public NavigationTuning Tuning => _tuning;
    public int PendingRequests => _queueCount + (_hasActiveSearch ? 1 : 0);
    public NavigationSearchStage ActiveStage => _activeStage;
    internal bool IsWindowCacheValid => _preparedValid;

    internal bool TryGetCachedLocalClearanceAt(Vector2 point, out float clearance)
    {
        if (_preparedValid &&
            _preparedGeometryVersion == _grid.GeometryVersion &&
            point.X >= _preparedWinMinX && point.X < _preparedWinMinX + _preparedWinCols * _grid.CellSize &&
            point.Y >= _preparedWinMinZ && point.Y < _preparedWinMinZ + _preparedWinRows * _grid.CellSize)
        {
            int col = (int)((point.X - _preparedWinMinX) / _grid.CellSize);
            int row = (int)((point.Y - _preparedWinMinZ) / _grid.CellSize);
            clearance = _localClearance[row * _preparedWinCols + col];
            return true;
        }
        clearance = 0f;
        return false;
    }

    // Metrics and counters
    public int NodesExpandedThisTick => GlobalExpansionsThisTick + LocalExpansionsThisTick;
    public int TotalNodesExpanded => TotalGlobalExpansions + TotalLocalExpansions;

    public int GlobalExpansionsThisTick { get; private set; }
    public int TotalGlobalExpansions { get; private set; }

    public int LocalExpansionsThisTick { get; private set; }
    public int TotalLocalExpansions { get; private set; }

    public int SmoothingRaycastsThisTick { get; private set; }
    public int TotalSmoothingRaycasts { get; private set; }

    public int AreaPrepCellsThisTick { get; private set; }
    public int TotalAreaPrepCells { get; private set; }

    public int CompletedSearches { get; private set; }
    public int FailedSearches { get; private set; }
    public int CapacityExceeded { get; private set; }

    public int ChunkRequestsCompleted { get; private set; }
    public int ChunkWaitTicks { get; private set; }
    public int StationaryDetoursInserted { get; private set; }

    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double LastTickGlobalPlanMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double LastTickAreaPrepMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double LastTickLocalPlanMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double LastTickSmoothingMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double LastTickMovementMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double LastTickSeparationMs { get; private set; }

    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double TotalGlobalPlanMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double TotalAreaPrepMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double TotalLocalPlanMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double TotalSmoothingMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double TotalMovementMs { get; private set; }
    /// <summary>Diagnostic timing only, non-deterministic. Must not be used in gameplay logic.</summary>
    public double TotalSeparationMs { get; private set; }

    public VehicleSeparationSystem Separation => _separation;
    public int SeparationCandidatesChecked => _separation.CandidatesChecked;
    public int SeparationExactChecks => _separation.ExactChecks;
    public int SeparationWaitingUnits => _separation.WaitingUnits;
    public int SeparationEmergencyStops => _separation.EmergencyStops;
    public int SeparationBufferOverflows => _separation.BufferOverflows;

    public long EstimatedMemoryBytes
    {
        get
        {
            long bytes = _grid.EstimatedMemoryBytes;
            bytes += (long)(_requestQueue.Length + _tempQueue.Length) * Unsafe.SizeOf<PathRequest>();
            bytes += (long)(_activeGlobalPortals.Length + _routeWaypoints.Length + _slotNextChunkWaypoints.Length +
                            _slotGlobalPortals.Length + _unitFinalTargets.Length + _rawPathBuffer.Length + _smoothedPathBuffer.Length) * 8;
            bytes += (long)_localClearance.Length * 4;
            bytes += (long)(_heap.Length + _heapPosition.Length + _heapGen.Length + _gScore.Length + _cameFrom.Length +
                            _searchGen.Length + _closedGen.Length + _goalAnchorGen.Length + _cellSurface.Length + _rawPathSurfaceBuffer.Length) * 4;
            bytes += (long)(_freeSlots.Length + _idTableKeys.Length + _idTableSlots.Length + _routeCounts.Length +
                            _routeIndices.Length + _unitOrderGenerations.Length + _unitChunkWaitTicks.Length +
                            _slotNextChunkCounts.Length + _slotGlobalPortalCounts.Length + _slotGlobalPortalIndices.Length) * 4;
            bytes += (long)_slotUnitIds.Length * Unsafe.SizeOf<EntityId>();
            bytes += (long)_unitStatuses.Length * Unsafe.SizeOf<PathRequestStatus>();
            bytes += _unitHasActiveRoutes.Length + _unitChunkPending.Length;
            bytes += (long)_cachedPlanKeys.Length * Unsafe.SizeOf<GlobalPlanKey>() +
                (long)_cachedPlanCounts.Length * 4 + (long)_cachedPlanPortals.Length * 8;
            return bytes;
        }
    }

    public readonly record struct PathRequest(
        int Player,
        EntityId Unit,
        Vector2 Start,
        Vector2 Target,
        float Radius,
        uint OrderGeneration,
        bool IsChunkContinuation = false,
        TraversabilityCapabilities Capabilities = TraversabilityCapabilities.DefaultVehicle,
        uint TargetSurface = 0);

    public NavigationSystem(
        NavigationGrid grid,
        IUnitMovementCatalog catalog,
        NavigationTuning? tuning = null,
        int maxUnits = 4096)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(catalog);

        _grid = grid;
        _catalog = catalog;
        _tuning = tuning ?? new NavigationTuning();
        _maxUnits = Math.Max(1024, maxUnits);
        if (_tuning.GlobalPlanCacheEntries < 0)
            throw new ArgumentOutOfRangeException(nameof(tuning), "Global plan cache entries cannot be negative.");
        _cachedPlanKeys = new GlobalPlanKey[_tuning.GlobalPlanCacheEntries];
        _cachedPlanCounts = new int[_tuning.GlobalPlanCacheEntries];
        _cachedPlanVersions = new uint[_tuning.GlobalPlanCacheEntries];
        _cachedPlanPortals = new Vector2[checked(_tuning.GlobalPlanCacheEntries * MaxGlobalPlanPortals)];

        _requestQueue = new PathRequest[_tuning.MaxPendingRequests];
        _tempQueue = new PathRequest[_tuning.MaxPendingRequests];

        int localCellCapacity = _grid.IsFlatGrid
            ? _grid.TotalCells
            : Math.Min(MaxLocalWindowCells, Math.Max(4096, (int)MathF.Ceiling((_tuning.MaxLocalWindowSize / _grid.CellSize) * (_tuning.MaxLocalWindowSize / _grid.CellSize))));

        _layerCapacity = localCellCapacity;
        int nodeCount = _layerCapacity * 2 + 1;
        _virtualGoalCell = _layerCapacity * 2;

        _localClearance = new float[localCellCapacity];
        _activeGlobalPortals = new Vector2[MaxGlobalPlanPortals];

        _heap = new int[nodeCount];
        _heapPosition = new int[nodeCount];
        _heapGen = new uint[nodeCount];
        _gScore = new float[nodeCount];
        _cameFrom = new int[nodeCount];
        _searchGen = new uint[nodeCount];
        _closedGen = new uint[nodeCount];
        _goalAnchorGen = new uint[nodeCount];
        _cellSurface = new uint[nodeCount];

        _rawPathBuffer = new Vector2[Math.Max(1024, nodeCount + 4)];
        _rawPathSurfaceBuffer = new uint[_rawPathBuffer.Length];
        _smoothedPathBuffer = new Vector2[_tuning.MaxWaypointsPerRoute];

        // Slot management structures
        _freeSlots = new int[_maxUnits];
        _freeSlotCount = _maxUnits;
        for (int i = 0; i < _maxUnits; i++)
        {
            _freeSlots[i] = _maxUnits - 1 - i;
        }
        _slotUnitIds = new EntityId[_maxUnits];

        int tableSize = 1;
        while (tableSize < _maxUnits * 2) tableSize <<= 1;
        _idTableKeys = new uint[tableSize];
        _idTableSlots = new int[tableSize];
        _idTableMask = tableSize - 1;

        _routeWaypoints = new Vector2[_maxUnits * _tuning.MaxWaypointsPerRoute];
        _routeCounts = new int[_maxUnits];
        _routeIndices = new int[_maxUnits];
        _unitFinalTargets = new Vector2[_maxUnits];
        _unitTargetSurfaces = new uint[_maxUnits];
        _unitHasFinalFacing = new bool[_maxUnits];
        _unitFinalFacings = new float[_maxUnits];
        _unitLinearSpeed = new float[_maxUnits];
        _unitMoveMode = new MoveMode[_maxUnits];
        _unitTargetMoveMode = new MoveMode[_maxUnits];
        _unitIsBrakingToHalt = new bool[_maxUnits];
        _unitStatuses = new PathRequestStatus[_maxUnits];
        _unitOrderGenerations = new uint[_maxUnits];
        _routeOrderGenerations = new uint[_maxUnits];
        _unitOrderSequences = new uint[_maxUnits];
        _unitOrderExecutionTicks = new int[_maxUnits];
        _unitBestFinalDist = new float[_maxUnits];
        Array.Fill(_unitBestFinalDist, float.MaxValue);
        _unitHasActiveRoutes = new bool[_maxUnits];
        _unitChunkPending = new bool[_maxUnits];
        _unitChunkWaitTicks = new int[_maxUnits];
        _unitClearanceWaitTicks = new int[_maxUnits];
        _unitDetourCooldownTicks = new int[_maxUnits];
        _unitStationaryBlockTicks = new int[_maxUnits];

        _slotNextChunkWaypoints = new Vector2[_maxUnits * _tuning.MaxWaypointsPerRoute];
        _slotNextChunkCounts = new int[_maxUnits];

        _slotGlobalPortals = new Vector2[_maxUnits * MaxGlobalPlanPortals];
        _slotGlobalPortalCounts = new int[_maxUnits];
        _slotGlobalPortalIndices = new int[_maxUnits];

        _separation = new VehicleSeparationSystem(_grid, _grid.MapWidth, _grid.MapDepth, maxUnits: _maxUnits);
        _candidateDisplacements = new Vector2[_maxUnits];
        _candidateSpeeds = new float[_maxUnits];
        _candidateHeadings = new float[_maxUnits];
        _candidateHeadingErrors = new float[_maxUnits];
        _candidateModes = new MoveMode[_maxUnits];
        _candidateIndices = new int[_maxUnits];
        _candidateBlockedAhead = new bool[_maxUnits];
        _candidateBlockedAheadByInfantry = new bool[_maxUnits];
        _candidateSurfaces = new uint[_maxUnits];
        _candidateInitialDist = new float[_maxUnits];
        _candidateStage = new byte[_maxUnits];
    }

    private void EnsureCandidateArraysCapacity(int requiredCapacity)
    {
        if (_candidateDisplacements.Length < requiredCapacity)
        {
            int newCap = Math.Max(requiredCapacity, _candidateDisplacements.Length * 2);
            Array.Resize(ref _candidateDisplacements, newCap);
            Array.Resize(ref _candidateSpeeds, newCap);
            Array.Resize(ref _candidateHeadings, newCap);
            Array.Resize(ref _candidateHeadingErrors, newCap);
            Array.Resize(ref _candidateModes, newCap);
            Array.Resize(ref _candidateIndices, newCap);
            Array.Resize(ref _candidateBlockedAhead, newCap);
            Array.Resize(ref _candidateBlockedAheadByInfantry, newCap);
            Array.Resize(ref _candidateSurfaces, newCap);
            Array.Resize(ref _candidateInitialDist, newCap);
            Array.Resize(ref _candidateStage, newCap);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint HashId(uint id)
    {
        id ^= id >> 16;
        id *= 0x85ebca6b;
        id ^= id >> 13;
        id *= 0xc2b2ae35;
        id ^= id >> 16;
        return id;
    }

    private bool TryGetSlot(EntityId id, out int slot)
    {
        uint key = id.Value;
        if (key == 0)
        {
            slot = -1;
            return false;
        }

        uint mask = (uint)_idTableMask;
        uint idx = HashId(key) & mask;
        while (true)
        {
            uint tableKey = _idTableKeys[idx];
            if (tableKey == key)
            {
                slot = _idTableSlots[idx];
                return true;
            }
            if (tableKey == 0)
            {
                slot = -1;
                return false;
            }
            idx = (idx + 1) & mask;
        }
    }

    private bool GetOrCreateSlot(EntityId id, out int slot)
    {
        uint key = id.Value;
        if (key == 0)
        {
            slot = -1;
            return false;
        }

        uint mask = (uint)_idTableMask;
        uint idx = HashId(key) & mask;
        while (true)
        {
            uint tableKey = _idTableKeys[idx];
            if (tableKey == key)
            {
                slot = _idTableSlots[idx];
                return true;
            }
            if (tableKey == 0)
            {
                if (_freeSlotCount == 0)
                {
                    slot = -1;
                    return false;
                }
                slot = _freeSlots[--_freeSlotCount];
                _slotUnitIds[slot] = id;
                _idTableKeys[idx] = key;
                _idTableSlots[idx] = slot;
                _unitStatuses[slot] = PathRequestStatus.None;
                _unitHasActiveRoutes[slot] = false;
                _routeCounts[slot] = 0;
                _routeIndices[slot] = 0;
                _unitOrderGenerations[slot] = 0;
                _routeOrderGenerations[slot] = 0;
                _unitOrderSequences[slot] = 0;
                _unitOrderExecutionTicks[slot] = 0;
                _unitBestFinalDist[slot] = float.MaxValue;
                _unitFinalTargets[slot] = Vector2.Zero;
                _unitTargetSurfaces[slot] = 0;
                _unitHasFinalFacing[slot] = false;
                _unitFinalFacings[slot] = 0f;
                _unitLinearSpeed[slot] = 0f;
                _unitMoveMode[slot] = MoveMode.Forward;
                _unitTargetMoveMode[slot] = MoveMode.Forward;
                _unitIsBrakingToHalt[slot] = false;
                _unitChunkPending[slot] = false;
                _unitChunkWaitTicks[slot] = 0;
                _unitClearanceWaitTicks[slot] = 0;
                _unitDetourCooldownTicks[slot] = 0;
                _unitStationaryBlockTicks[slot] = 0;
                _slotNextChunkCounts[slot] = 0;
                _slotGlobalPortalCounts[slot] = 0;
                _slotGlobalPortalIndices[slot] = 0;
                return true;
            }
            idx = (idx + 1) & mask;
        }
    }

    private void ReleaseSlot(int slot)
    {
        if ((uint)slot >= (uint)_maxUnits) return;
        EntityId id = _slotUnitIds[slot];
        uint key = id.Value;
        if (key == 0) return;

        uint mask = (uint)_idTableMask;
        uint idx = HashId(key) & mask;
        while (_idTableKeys[idx] != key)
        {
            if (_idTableKeys[idx] == 0) return;
            idx = (idx + 1) & mask;
        }

        uint curr = idx;
        while (true)
        {
            _idTableKeys[curr] = 0;
            _idTableSlots[curr] = 0;

            uint next = (curr + 1) & mask;
            while (_idTableKeys[next] != 0)
            {
                uint r = HashId(_idTableKeys[next]) & mask;
                bool cyclicallyBetween = (curr <= next) ? (r <= curr || r > next) : (r <= curr && r > next);
                if (cyclicallyBetween)
                {
                    _idTableKeys[curr] = _idTableKeys[next];
                    _idTableSlots[curr] = _idTableSlots[next];
                    curr = next;
                }
                next = (next + 1) & mask;
            }

            if (curr == idx)
            {
                _idTableKeys[curr] = 0;
                _idTableSlots[curr] = 0;
                break;
            }
            idx = curr;
        }

        _slotUnitIds[slot] = default;
        _unitStatuses[slot] = PathRequestStatus.None;
        _unitHasActiveRoutes[slot] = false;
        _routeCounts[slot] = 0;
        _routeIndices[slot] = 0;
        _unitOrderGenerations[slot] = 0;
        _routeOrderGenerations[slot] = 0;
        _unitOrderSequences[slot] = 0;
        _unitOrderExecutionTicks[slot] = 0;
        _unitBestFinalDist[slot] = float.MaxValue;
        _unitFinalTargets[slot] = Vector2.Zero;
        _unitTargetSurfaces[slot] = 0;
        _unitHasFinalFacing[slot] = false;
        _unitFinalFacings[slot] = 0f;
        _unitLinearSpeed[slot] = 0f;
        _unitMoveMode[slot] = MoveMode.Forward;
        _unitTargetMoveMode[slot] = MoveMode.Forward;
        _unitIsBrakingToHalt[slot] = false;
        _unitChunkPending[slot] = false;
        _unitChunkWaitTicks[slot] = 0;
        _unitClearanceWaitTicks[slot] = 0;
        _unitDetourCooldownTicks[slot] = 0;
        _unitStationaryBlockTicks[slot] = 0;
        _slotNextChunkCounts[slot] = 0;
        _slotGlobalPortalCounts[slot] = 0;
        _slotGlobalPortalIndices[slot] = 0;
        _freeSlots[_freeSlotCount++] = slot;
    }

    public void SweepRemovedUnits(WorldState world)
    {
        int allocated = _maxUnits - _freeSlotCount;
        if (allocated == 0)
        {
            _lastWorldRemovalCount = world.RemovalCount;
            return;
        }

        if (world.RemovalCount == _lastWorldRemovalCount && allocated <= world.Count)
        {
            return;
        }

        _lastWorldRemovalCount = world.RemovalCount;

        for (int s = 0; s < _maxUnits; s++)
        {
            EntityId id = _slotUnitIds[s];
            if (id.Value != 0 && !world.TryGetUnit(id, out _))
            {
                if (_hasActiveSearch && _activeRequest.Unit == id)
                {
                    CancelActiveSearch();
                }
                ReleaseSlot(s);
            }
        }
    }

    public void ClearUnit(EntityId unit)
    {
        if (TryGetSlot(unit, out int slot))
        {
            if (_hasActiveSearch && _activeRequest.Unit == unit)
            {
                CancelActiveSearch();
            }
            ReleaseSlot(slot);
        }
    }

    /// <summary>
    /// Invalidates any in-flight search and active routes that depend on a newly destroyed bridge,
    /// triggering automatic rerouting (alternate bridge or amphibious crossing) or a safe halt
    /// when a unit's destination lay directly on the collapsed deck.
    /// </summary>
    public void InvalidateRoutesForDestroyedBridge(WorldState world, BridgeStructure destroyedBridge)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(destroyedBridge);

        if (_hasActiveSearch)
        {
            CancelActiveSearch();
        }
        _preparedValid = false;

        uint bridgeSurface = (uint)destroyedBridge.Id.Value;
        for (int slot = 0; slot < _maxUnits; slot++)
        {
            EntityId unitId = _slotUnitIds[slot];
            if (unitId.Value == 0) continue;
            if (!world.TryGetUnit(unitId, out UnitState unit)) continue;

            bool needsReplan = _unitTargetSurfaces[slot] == bridgeSurface;
            if (!needsReplan && _unitHasActiveRoutes[slot])
            {
                int offset = slot * _tuning.MaxWaypointsPerRoute;
                int count = _routeCounts[slot];
                for (int i = _routeIndices[slot]; i < count; i++)
                {
                    if (destroyedBridge.Contains(_routeWaypoints[offset + i], 2.0f))
                    {
                        needsReplan = true;
                        break;
                    }
                }
            }
            if (!needsReplan && _slotGlobalPortalCounts[slot] > 0)
            {
                int pOffset = slot * MaxGlobalPlanPortals;
                int pCount = _slotGlobalPortalCounts[slot];
                for (int i = _slotGlobalPortalIndices[slot]; i < pCount; i++)
                {
                    if (destroyedBridge.Contains(_slotGlobalPortals[pOffset + i], 4.0f))
                    {
                        needsReplan = true;
                        break;
                    }
                }
            }
            if (!needsReplan && _unitStatuses[slot] == PathRequestStatus.Searching)
            {
                needsReplan = true;
            }

            if (!needsReplan) continue;

            Vector2 finalTarget = _unitFinalTargets[slot];
            bool destOnDestroyedBridge = _unitTargetSurfaces[slot] == bridgeSurface || destroyedBridge.Contains(finalTarget);

            _unitHasActiveRoutes[slot] = false;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            _slotNextChunkCounts[slot] = 0;
            _slotGlobalPortalCounts[slot] = 0;
            _slotGlobalPortalIndices[slot] = 0;
            _unitChunkPending[slot] = false;
            _unitClearanceWaitTicks[slot] = 0;
            _unitStationaryBlockTicks[slot] = 0;

            if (destOnDestroyedBridge || finalTarget == Vector2.Zero)
            {
                _unitStatuses[slot] = PathRequestStatus.NoPath;
                _unitLinearSpeed[slot] = 0f;
                _unitTargetSurfaces[slot] = 0;
                world.UpdateUnitNavigation(unitId, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                continue;
            }

            float radius = 1.0f;
            TraversabilityCapabilities capabilities = TraversabilityCapabilities.DefaultVehicle;
            if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile))
            {
                radius = profile.Radius;
                capabilities = profile.Capabilities;
            }

            uint orderGen = checked(++_nextOrderGeneration);
            _unitOrderGenerations[slot] = orderGen;
            _unitTargetSurfaces[slot] = 0;
            _unitStatuses[slot] = PathRequestStatus.Searching;

            if (_queueCount < _requestQueue.Length)
            {
                _requestQueue[_queueTail] = new PathRequest(
                    unit.Owner,
                    unitId,
                    unit.Position,
                    finalTarget,
                    radius,
                    orderGen,
                    IsChunkContinuation: false,
                    Capabilities: capabilities,
                    TargetSurface: 0);
                _queueTail = (_queueTail + 1) % _requestQueue.Length;
                _queueCount++;
            }
            else
            {
                _unitStatuses[slot] = PathRequestStatus.NoPath;
                _unitLinearSpeed[slot] = 0f;
                world.UpdateUnitNavigation(unitId, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            }
        }
    }

    private void CancelActiveSearch()
    {
        if (_activeStage == NavigationSearchStage.AreaPreparation)
        {
            _preparedValid = false;
        }
        _hasActiveSearch = false;
        _activeStage = NavigationSearchStage.None;
        _activeSurface = 0;
        _grid.GetHierarchicalGraph(_activeRadius > 0f ? _activeRadius : MovementClassExtensions.TrackedRadius, _activeRequest.Capabilities).CancelGlobalSearch();
    }

    /// <summary>
    /// Invalidates cached area preparation and restarts any in-progress multi-tick path search
    /// after dynamic navigation geometry changes (such as a newly deployed pontoon bridge).
    /// </summary>
    public void InvalidateActiveSearchForGeometryChange(WorldState world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _preparedValid = false;
        if (!_hasActiveSearch)
            return;

        PathRequest interrupted = _activeRequest;
        CancelActiveSearch();

        if (!TryGetSlot(interrupted.Unit, out int slot) ||
            _unitOrderGenerations[slot] != interrupted.OrderGeneration ||
            !world.TryGetUnit(interrupted.Unit, out UnitState unit))
        {
            return;
        }

        if (_queueCount < _requestQueue.Length)
        {
            _requestQueue[_queueTail] = interrupted with { Start = unit.Position };
            _queueTail = (_queueTail + 1) % _requestQueue.Length;
            _queueCount++;
            _unitStatuses[slot] = PathRequestStatus.Pending;
        }
        else
        {
            _unitStatuses[slot] = PathRequestStatus.CapacityExceeded;
            _unitHasActiveRoutes[slot] = false;
            _unitLinearSpeed[slot] = 0f;
            world.UpdateUnitNavigation(interrupted.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
        }
    }

    public PathRequestStatus GetUnitStatus(EntityId unit)
    {
        if (TryGetSlot(unit, out int slot))
            return _unitStatuses[slot];
        return PathRequestStatus.None;
    }

    public uint GetUnitOrderSequence(EntityId unit)
    {
        if (TryGetSlot(unit, out int slot))
            return _unitOrderSequences[slot];
        return 0;
    }

    public bool HasActiveRoute(EntityId unit) => TryGetSlot(unit, out int slot) && _unitHasActiveRoutes[slot];

    public bool IsUnitManeuvering(EntityId unit) => TryGetSlot(unit, out int slot) && (_unitHasActiveRoutes[slot] || _unitLinearSpeed[slot] > 1e-4f);

    public float GetUnitSpeed(EntityId unit) => TryGetSlot(unit, out int slot) ? _unitLinearSpeed[slot] : 0f;

    public Vector2 GetUnitFinalTarget(EntityId unit) => TryGetSlot(unit, out int slot) ? _unitFinalTargets[slot] : Vector2.Zero;

    public uint GetUnitTargetSurface(EntityId unit) => TryGetSlot(unit, out int slot) ? _unitTargetSurfaces[slot] : 0;

    public MoveMode GetUnitMoveMode(EntityId unit) => TryGetSlot(unit, out int slot) ? _unitMoveMode[slot] : MoveMode.Forward;

    public int GetRouteIndex(EntityId unit) => TryGetSlot(unit, out int slot) ? _routeIndices[slot] : -1;

    public int CopyRouteWaypoints(EntityId unit, Span<Vector2> destination)
    {
        if (!TryGetSlot(unit, out int slot) || !_unitHasActiveRoutes[slot]) return 0;
        int count = Math.Min(_routeCounts[slot], destination.Length);
        int offset = slot * _tuning.MaxWaypointsPerRoute;
        for (int i = 0; i < count; i++)
        {
            destination[i] = _routeWaypoints[offset + i];
        }
        return count;
    }

    public bool EnqueueCommand(int player, MoveCommand command, WorldState? world = null)
    {
        if (world is not null && (world.IsAircraft(command.Unit) || world.IsSlung(command.Unit)))
        {
            return false;
        }

        if (!GetOrCreateSlot(command.Unit, out int slot))
        {
            CapacityExceeded++;
            return false;
        }

        _unitOrderSequences[slot] = command.Sequence;
        _unitOrderExecutionTicks[slot] = 0;
        _unitBestFinalDist[slot] = float.MaxValue;

        int existingQueueIdx = -1;
        for (int i = 0; i < _queueCount; i++)
        {
            int qIdx = (_queueHead + i) % _requestQueue.Length;
            if (_requestQueue[qIdx].Unit == command.Unit)
            {
                existingQueueIdx = qIdx;
                break;
            }
        }

        if (existingQueueIdx < 0 && _queueCount == _requestQueue.Length)
        {
            CapacityExceeded++;
            _unitOrderGenerations[slot] = checked(++_nextOrderGeneration);
            _unitStatuses[slot] = PathRequestStatus.CapacityExceeded;
            return false;
        }

        // Validate destination if world is provided
        TraversabilityCapabilities capabilities = TraversabilityCapabilities.DefaultVehicle;
        float radius = 1.0f;
        UnitMovementProfile profile = default;
        bool hasProfile = false;
        uint destSurface = command.TargetSurface;
        if (world is not null && world.TryGetUnit(command.Unit, out UnitState unit))
        {
            if (_catalog.TryGetProfile(unit.Definition, out profile))
            {
                hasProfile = true;
                radius = profile.Radius;
                capabilities = profile.Capabilities;
            }

            if (command.Mode == MoveMode.Reverse && (!hasProfile || profile.ReverseSpeed <= 0f))
            {
                _unitOrderGenerations[slot] = checked(++_nextOrderGeneration);
                _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                FailedSearches++;
                return false;
            }

            if (destSurface == 0 && _grid.Bridges.Count > 0 && (capabilities & TraversabilityCapabilities.Bridge) != 0)
            {
                TraversabilityCapabilities dryCapabilities = capabilities & ~TraversabilityCapabilities.Water;
                for (int b = 0; b < _grid.Bridges.Count; b++)
                {
                    BridgeStructure br = _grid.Bridges[b];
                    if (!_grid.IsBridgePassable(br.Id)) continue;
                    if (br.Contains(command.Target) &&
                        !_grid.IsPointClear(command.Target, radius, dryCapabilities, 0) &&
                        _grid.IsPointClear(command.Target, radius, capabilities, (uint)br.Id.Value))
                    {
                        destSurface = (uint)br.Id.Value;
                        break;
                    }
                }
            }

            if (!_grid.IsPointClear(command.Target, radius, capabilities, destSurface))
            {
                if (!TrySnapDestination(unit.Position, command.Target, radius, capabilities, destSurface, out _))
                {
                    _unitOrderGenerations[slot] = checked(++_nextOrderGeneration);
                    _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                    FailedSearches++;
                    if (!_unitHasActiveRoutes[slot] && _unitLinearSpeed[slot] <= 1e-4f)
                    {
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        world.UpdateUnitNavigation(command.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                    }
                    return false;
                }
            }

            if (hasProfile && !profile.CanPivot && command.FinalFacing.HasValue)
            {
                float facing = CombatSystem.NormalizeYaw(command.FinalFacing.Value);
                float currentFacing = 0f;
                if (world.TryGetCombatState(unit.Id, out WorldState.CombatState cs))
                {
                    currentFacing = cs.HullHeading;
                }
                float facingDiff = MathF.Abs(CombatSystem.ShorterArcDelta(currentFacing, facing));

                if (Vector2.DistanceSquared(unit.Position, command.Target) <= 0.25f && facingDiff > _tuning.FinalFacingTolerance)
                {
                    _unitOrderGenerations[slot] = checked(++_nextOrderGeneration);
                    _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                    FailedSearches++;
                    return false;
                }

                Vector2 forwardDir = new(-MathF.Sin(facing), -MathF.Cos(facing));
                Vector2 approachDir = command.Mode == MoveMode.Forward ? -forwardDir : forwardDir;
                float approachDist = MathF.Max(2.0f * profile.MinTurnRadius, 4.0f);
                Vector2 approachPoint = command.Target + approachDir * approachDist;

                if (!_grid.IsPointClear(approachPoint, radius, capabilities, destSurface) ||
                    !_grid.IsSegmentClear(approachPoint, command.Target, radius, capabilities, destSurface))
                {
                    _unitOrderGenerations[slot] = checked(++_nextOrderGeneration);
                    _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                    FailedSearches++;
                    return false;
                }
            }
        }

        // Cancel previous active search if it belonged to this unit
        if (_hasActiveSearch && _activeRequest.Unit == command.Unit)
        {
            CancelActiveSearch();
        }

        uint orderGen = checked(++_nextOrderGeneration);
        _unitOrderGenerations[slot] = orderGen;
        _unitFinalTargets[slot] = command.Target;
        _unitTargetSurfaces[slot] = destSurface;
        if (command.FinalFacing.HasValue)
        {
            _unitHasFinalFacing[slot] = true;
            _unitFinalFacings[slot] = CombatSystem.NormalizeYaw(command.FinalFacing.Value);
        }
        else
        {
            _unitHasFinalFacing[slot] = false;
            _unitFinalFacings[slot] = 0f;
        }

        _unitTargetMoveMode[slot] = command.Mode;
        if (!_unitHasActiveRoutes[slot] && _unitLinearSpeed[slot] <= 1e-4f)
        {
            _unitMoveMode[slot] = command.Mode;
        }

        _unitStatuses[slot] = PathRequestStatus.Pending;
        _unitChunkPending[slot] = false;
        _unitChunkWaitTicks[slot] = 0;
        _unitClearanceWaitTicks[slot] = 0;
        _unitDetourCooldownTicks[slot] = 0;
        _unitStationaryBlockTicks[slot] = 0;
        _slotNextChunkCounts[slot] = 0;
        _slotGlobalPortalCounts[slot] = 0;
        _slotGlobalPortalIndices[slot] = 0;

        Vector2 start = command.Target;
        PathRequest req = new(player, command.Unit, start, command.Target, radius, orderGen, false, capabilities, destSurface);
        if (existingQueueIdx >= 0)
        {
            _requestQueue[existingQueueIdx] = req;
        }
        else
        {
            _requestQueue[_queueTail] = req;
            _queueTail = (_queueTail + 1) % _requestQueue.Length;
            _queueCount++;
        }
        return true;
    }

    public GroupMoveResult ExecuteGroupMove(int player, GroupMoveCommand command, WorldState world)
    {
        ReadOnlySpan<EntityId> unitIds = command.Units.Span;
        int count = unitIds.Length;
        if (count == 0)
        {
            return new GroupMoveResult(
                command.Sequence,
                _currentTick,
                command.Target,
                command.TargetSurface,
                command.Mode,
                ReadOnlyMemory<GroupMoveAssignment>.Empty,
                ReadOnlyMemory<GroupMoveUnplaced>.Empty);
        }

        count = Math.Min(count, _groupUnitInputsBuffer.Length);
        int validCount = 0;
        for (int i = 0; i < count; i++)
        {
            EntityId id = unitIds[i];
            if (!world.TryGetUnit(id, out UnitState unit) || unit.Owner != player)
                continue;

            float speed = 10f;
            float radius = 1.0f;
            float colRadius = 0f;
            TraversabilityCapabilities capabilities = TraversabilityCapabilities.DefaultVehicle;
            bool canReverse = true;
            float reverseSpeed = 2.5f;

            if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile))
            {
                speed = profile.Speed;
                radius = profile.Radius;
                colRadius = profile.EffectiveCollisionRadius;
                capabilities = profile.Capabilities;
                canReverse = profile.ReverseSpeed > 0f;
                reverseSpeed = profile.ReverseSpeed;
            }

            float heading = 0f;
            if (world.TryGetCombatState(id, out WorldState.CombatState cs))
            {
                heading = cs.HullHeading;
            }

            _groupUnitInputsBuffer[validCount++] = new GroupUnitInput(
                id,
                unit.Position,
                heading,
                radius,
                colRadius,
                capabilities,
                canReverse,
                reverseSpeed);
        }

        GroupMoveResult result = GroupDestinationDistribution.Distribute(
            command.Sequence,
            _currentTick,
            _groupUnitInputsBuffer.AsSpan(0, validCount),
            command.Target,
            command.TargetSurface,
            command.FinalFacing,
            command.Mode,
            _grid.Evaluator);

        ReadOnlySpan<GroupMoveAssignment> placed = result.Placed.Span;
        int enqueuedCount = 0;
        Span<bool> enqueuedFlags = placed.Length <= 1024 ? stackalloc bool[placed.Length] : new bool[placed.Length];
        for (int i = 0; i < placed.Length; i++)
        {
            GroupMoveAssignment a = placed[i];
            MoveCommand moveCmd = new(
                command.Sequence,
                command.ClientTick,
                a.Unit,
                a.Target,
                a.FinalFacing,
                command.Mode,
                a.TargetSurface);

            if (EnqueueCommand(player, moveCmd, world))
            {
                world.ClearAttackOrder(a.Unit);
                enqueuedFlags[i] = true;
                enqueuedCount++;
            }
            else
            {
                enqueuedFlags[i] = false;
            }
        }

        if (enqueuedCount == placed.Length)
        {
            return result;
        }

        GroupMoveAssignment[] newPlaced = enqueuedCount > 0 ? new GroupMoveAssignment[enqueuedCount] : Array.Empty<GroupMoveAssignment>();
        int failedCount = placed.Length - enqueuedCount;
        GroupMoveUnplaced[] newUnplaced = new GroupMoveUnplaced[result.Unplaced.Length + failedCount];
        result.Unplaced.Span.CopyTo(newUnplaced);

        int pIdx = 0;
        int uIdx = result.Unplaced.Length;
        for (int i = 0; i < placed.Length; i++)
        {
            if (enqueuedFlags[i])
            {
                newPlaced[pIdx++] = placed[i];
            }
            else
            {
                newUnplaced[uIdx++] = new GroupMoveUnplaced(placed[i].Unit, DestinationBlockReason.InsufficientClearance);
            }
        }

        return new GroupMoveResult(
            result.Sequence,
            result.ServerTick,
            result.Target,
            result.TargetSurface,
            result.Mode,
            newPlaced,
            newUnplaced);
    }

    public void ResetPlayer(int player)
    {
        if (_hasActiveSearch && _activeRequest.Player == player)
        {
            EntityId unitId = _activeRequest.Unit;
            CancelActiveSearch();
            if (TryGetSlot(unitId, out int s))
            {
                _unitStatuses[s] = PathRequestStatus.None;
                _unitHasActiveRoutes[s] = false;
                _routeCounts[s] = 0;
                _routeIndices[s] = 0;
                _unitFinalTargets[s] = Vector2.Zero;
                _unitHasFinalFacing[s] = false;
                _unitFinalFacings[s] = 0f;
                _unitLinearSpeed[s] = 0f;
                _unitMoveMode[s] = MoveMode.Forward;
                _unitTargetMoveMode[s] = MoveMode.Forward;
                _unitIsBrakingToHalt[s] = false;
                _unitChunkPending[s] = false;
                _slotNextChunkCounts[s] = 0;
            }
        }

        if (_queueCount > 0)
        {
            int remaining = 0;
            while (_queueCount > 0)
            {
                PathRequest req = _requestQueue[_queueHead];
                _queueHead = (_queueHead + 1) % _requestQueue.Length;
                _queueCount--;

                if (req.Player == player)
                {
                    if (TryGetSlot(req.Unit, out int s) && req.OrderGeneration == _unitOrderGenerations[s])
                    {
                        _unitStatuses[s] = PathRequestStatus.None;
                        _unitHasActiveRoutes[s] = false;
                        _routeCounts[s] = 0;
                        _routeIndices[s] = 0;
                        _unitFinalTargets[s] = Vector2.Zero;
                        _unitHasFinalFacing[s] = false;
                        _unitFinalFacings[s] = 0f;
                        _unitLinearSpeed[s] = 0f;
                        _unitMoveMode[s] = MoveMode.Forward;
                        _unitTargetMoveMode[s] = MoveMode.Forward;
                        _unitIsBrakingToHalt[s] = false;
                        _unitChunkPending[s] = false;
                        _slotNextChunkCounts[s] = 0;
                    }
                    continue;
                }

                _tempQueue[remaining++] = req;
            }

            for (int i = 0; i < remaining; i++)
            {
                _requestQueue[i] = _tempQueue[i];
            }
            _queueHead = 0;
            _queueTail = remaining % _requestQueue.Length;
            _queueCount = remaining;
        }
    }

    public void Update(WorldState world, int tick)
    {
        ArgumentNullException.ThrowIfNull(world);

        _currentTick = tick;
        SweepRemovedUnits(world);

        GlobalExpansionsThisTick = 0;
        LocalExpansionsThisTick = 0;
        SmoothingRaycastsThisTick = 0;
        AreaPrepCellsThisTick = 0;
        LastTickGlobalPlanMs = 0;
        LastTickAreaPrepMs = 0;
        LastTickLocalPlanMs = 0;
        LastTickSmoothingMs = 0;
        LastTickMovementMs = 0;
        LastTickSeparationMs = 0;

        // 1. Process pathfinding requests across hierarchical stages
        ProcessPlanning(world);

        // 2. Follow established routes and advance unit positions
        if (_tuning.CollectStageTimings)
        {
            long moveStart = Stopwatch.GetTimestamp();
            ProcessMovement(world);
            double totalMoveMs = Stopwatch.GetElapsedTime(moveStart).TotalMilliseconds;
            LastTickMovementMs = Math.Max(0.0, totalMoveMs - LastTickSeparationMs);
            TotalMovementMs += LastTickMovementMs;
        }
        else
        {
            ProcessMovement(world);
        }
    }

    private void ProcessPlanning(WorldState world)
    {
        ProcessImmediateOrders(world);

        while (NodesExpandedThisTick < _tuning.MaxNodeExpansionsPerTick)
        {
            if (!_hasActiveSearch)
            {
                if (_queueCount == 0) break;

                PathRequest req = _requestQueue[_queueHead];
                _queueHead = (_queueHead + 1) % _requestQueue.Length;
                _queueCount--;

                if (!StartActivePlanning(world, req))
                {
                    continue;
                }
            }

            bool stageExhausted = AdvanceActivePlanning(world);
            if (stageExhausted)
            {
                break;
            }
        }
    }

    private void ProcessImmediateOrders(WorldState world)
    {
        if (_queueCount == 0) return;

        int remainingCount = 0;
        while (_queueCount > 0)
        {
            PathRequest req = _requestQueue[_queueHead];
            _queueHead = (_queueHead + 1) % _requestQueue.Length;
            _queueCount--;

            if (!world.TryGetUnit(req.Unit, out UnitState unit))
            {
                if (TryGetSlot(req.Unit, out int s)) ReleaseSlot(s);
                continue;
            }

            if (!TryGetSlot(req.Unit, out int slot))
            {
                continue;
            }

            if (req.OrderGeneration != _unitOrderGenerations[slot])
            {
                continue;
            }

            float radius = 1.0f;
            if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile))
            {
                radius = profile.Radius;
            }

            Vector2 start = req.IsChunkContinuation ? req.Start : unit.Position;
            Vector2 target = req.Target;

            if (!_grid.IsPointClear(target, radius, req.Capabilities, req.TargetSurface))
            {
                if (!TrySnapDestination(start, target, radius, req.Capabilities, req.TargetSurface, out Vector2 snapped))
                {
                    _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                    FailedSearches++;
                    _unitHasActiveRoutes[slot] = false;
                    _routeCounts[slot] = 0;
                    _routeIndices[slot] = 0;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                    continue;
                }
                target = snapped;
                if (!req.IsChunkContinuation)
                {
                    _unitFinalTargets[slot] = target;
                }
                req = req with { Target = target };
            }

            bool sameSurface = req.TargetSurface == unit.SupportSurface;

            if (sameSurface && Vector2.DistanceSquared(start, target) <= 1e-4f)
            {
                if (req.IsChunkContinuation)
                {
                    if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
                    {
                        _slotGlobalPortalIndices[slot]++;
                    }
                    _unitChunkPending[slot] = false;
                    continue;
                }

                _unitStatuses[slot] = PathRequestStatus.PathFound;
                _unitFinalTargets[slot] = target;
                CompletedSearches++;
                _routeCounts[slot] = 0;
                _routeIndices[slot] = 0;
                if (_unitHasFinalFacing[slot])
                {
                    _unitHasActiveRoutes[slot] = true;
                    _routeOrderGenerations[slot] = req.OrderGeneration;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, target, true, supportSurface: unit.SupportSurface);
                }
                else
                {
                    _unitHasActiveRoutes[slot] = false;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, target, false, supportSurface: unit.SupportSurface);
                }
                continue;
            }

            bool isWheeledWithFacing = sameSurface && !req.IsChunkContinuation && !profile.CanPivot && _unitHasFinalFacing[slot];
            if (isWheeledWithFacing)
            {
                float facing = _unitFinalFacings[slot];
                Vector2 forwardDir = new(-MathF.Sin(facing), -MathF.Cos(facing));
                Vector2 approachDir = _unitTargetMoveMode[slot] == MoveMode.Forward ? -forwardDir : forwardDir;
                float approachDist = MathF.Max(2.0f * profile.MinTurnRadius, 4.0f);
                Vector2 approachPoint = target + approachDir * approachDist;

                if (_grid.IsSegmentClear(start, approachPoint, radius, req.Capabilities, unit.SupportSurface) &&
                    _grid.IsSegmentClear(approachPoint, target, radius, req.Capabilities, unit.SupportSurface))
                {
                    int offset = slot * _tuning.MaxWaypointsPerRoute;
                    _routeWaypoints[offset] = approachPoint;
                    _routeWaypoints[offset + 1] = target;
                    _routeCounts[slot] = 2;
                    _routeIndices[slot] = 0;
                    _unitHasActiveRoutes[slot] = true;
                    _routeOrderGenerations[slot] = req.OrderGeneration;
                    _unitFinalTargets[slot] = target;
                    _unitStatuses[slot] = PathRequestStatus.PathFound;
                    _unitChunkPending[slot] = false;
                    CompletedSearches++;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, target, true, supportSurface: unit.SupportSurface);
                    continue;
                }
                else if (!_grid.IsSegmentClear(approachPoint, target, radius, req.Capabilities, unit.SupportSurface))
                {
                    _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                    FailedSearches++;
                    _unitHasActiveRoutes[slot] = false;
                    _routeCounts[slot] = 0;
                    _routeIndices[slot] = 0;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                    continue;
                }
            }

            if (sameSurface && _grid.IsSegmentClear(start, target, radius, req.Capabilities, unit.SupportSurface))
            {
                if (req.IsChunkContinuation)
                {
                    int offset = slot * _tuning.MaxWaypointsPerRoute;
                    if (_unitHasActiveRoutes[slot] && _routeIndices[slot] >= _routeCounts[slot])
                    {
                        _routeWaypoints[offset] = target;
                        _routeCounts[slot] = 1;
                        _routeIndices[slot] = 0;
                        _routeOrderGenerations[slot] = req.OrderGeneration;
                        _unitChunkWaitTicks[slot] = 0;
                        _unitClearanceWaitTicks[slot] = 0;
                        world.UpdateUnitNavigation(req.Unit, unit.Position, _unitFinalTargets[slot], true, supportSurface: unit.SupportSurface);
                    }
                    else
                    {
                        _slotNextChunkWaypoints[offset] = target;
                        _slotNextChunkCounts[slot] = 1;
                    }
                    _unitChunkPending[slot] = false;
                    _unitStatuses[slot] = PathRequestStatus.PathFound;
                    ChunkRequestsCompleted++;
                    if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
                    {
                        _slotGlobalPortalIndices[slot]++;
                    }
                }
                else
                {
                    SetUnitSingleWaypointRoute(slot, target, req.OrderGeneration);
                    _unitFinalTargets[slot] = target;
                    _unitStatuses[slot] = PathRequestStatus.PathFound;
                    _unitChunkPending[slot] = false;
                    CompletedSearches++;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, target, true, supportSurface: unit.SupportSurface);
                }
                continue;
            }

            _tempQueue[remainingCount++] = req;
        }

        for (int i = 0; i < remainingCount; i++)
        {
            _requestQueue[i] = _tempQueue[i];
        }
        _queueHead = 0;
        _queueTail = remainingCount % _requestQueue.Length;
        _queueCount = remainingCount;
    }

    private bool StartActivePlanning(WorldState world, PathRequest req)
    {
        if (!world.TryGetUnit(req.Unit, out UnitState unit))
        {
            if (TryGetSlot(req.Unit, out int s)) ReleaseSlot(s);
            return false;
        }

        if (!TryGetSlot(req.Unit, out int slot))
        {
            return false;
        }

        if (req.OrderGeneration != _unitOrderGenerations[slot])
        {
            return false;
        }

        float radius = 1.0f;
        if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile))
        {
            radius = profile.Radius;
        }

        Vector2 start = req.IsChunkContinuation ? req.Start : unit.Position;
        Vector2 target = req.Target;

        if (!_grid.IsPointClear(target, radius, req.Capabilities, req.TargetSurface))
        {
            if (!TrySnapDestination(start, target, radius, req.Capabilities, req.TargetSurface, out Vector2 snapped))
            {
                _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                FailedSearches++;
                _unitHasActiveRoutes[slot] = false;
                _routeCounts[slot] = 0;
                _routeIndices[slot] = 0;
                world.UpdateUnitNavigation(req.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                return false;
            }
            target = snapped;
            if (!req.IsChunkContinuation)
            {
                _unitFinalTargets[slot] = target;
            }
            req = req with { Target = target };
        }

        bool sameSurface = req.TargetSurface == unit.SupportSurface;

        if (sameSurface && Vector2.DistanceSquared(start, target) <= 1e-4f)
        {
            if (req.IsChunkContinuation)
            {
                if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
                {
                    _slotGlobalPortalIndices[slot]++;
                }
                _unitChunkPending[slot] = false;
                return false;
            }

            _unitStatuses[slot] = PathRequestStatus.PathFound;
            _unitFinalTargets[slot] = target;
            CompletedSearches++;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            if (_unitHasFinalFacing[slot])
            {
                _unitHasActiveRoutes[slot] = true;
                _routeOrderGenerations[slot] = req.OrderGeneration;
                world.UpdateUnitNavigation(req.Unit, unit.Position, target, true, supportSurface: unit.SupportSurface);
            }
            else
            {
                _unitHasActiveRoutes[slot] = false;
                world.UpdateUnitNavigation(req.Unit, unit.Position, target, false, supportSurface: unit.SupportSurface);
            }
            return false;
        }

        bool isWheeledWithFacing = sameSurface && !req.IsChunkContinuation && !profile.CanPivot && _unitHasFinalFacing[slot];
        if (isWheeledWithFacing)
        {
            float facing = _unitFinalFacings[slot];
            Vector2 forwardDir = new(-MathF.Sin(facing), -MathF.Cos(facing));
            Vector2 approachDir = _unitTargetMoveMode[slot] == MoveMode.Forward ? -forwardDir : forwardDir;
            float approachDist = MathF.Max(2.0f * profile.MinTurnRadius, 4.0f);
            Vector2 approachPoint = target + approachDir * approachDist;

            if (_grid.IsSegmentClear(start, approachPoint, radius, req.Capabilities, unit.SupportSurface) &&
                _grid.IsSegmentClear(approachPoint, target, radius, req.Capabilities, unit.SupportSurface))
            {
                int offset = slot * _tuning.MaxWaypointsPerRoute;
                _routeWaypoints[offset] = approachPoint;
                _routeWaypoints[offset + 1] = target;
                _routeCounts[slot] = 2;
                _routeIndices[slot] = 0;
                _unitHasActiveRoutes[slot] = true;
                _routeOrderGenerations[slot] = req.OrderGeneration;
                _unitFinalTargets[slot] = target;
                _unitStatuses[slot] = PathRequestStatus.PathFound;
                _unitChunkPending[slot] = false;
                CompletedSearches++;
                world.UpdateUnitNavigation(req.Unit, unit.Position, target, true, supportSurface: unit.SupportSurface);
                return false;
            }
            else if (_grid.IsSegmentClear(approachPoint, target, radius, req.Capabilities, unit.SupportSurface))
            {
                target = approachPoint;
                req = req with { Target = target };
            }
            else
            {
                _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                FailedSearches++;
                _unitHasActiveRoutes[slot] = false;
                _routeCounts[slot] = 0;
                _routeIndices[slot] = 0;
                world.UpdateUnitNavigation(req.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                return false;
            }
        }

        if (sameSurface && _grid.IsSegmentClear(start, target, radius, req.Capabilities, unit.SupportSurface))
        {
            if (req.IsChunkContinuation)
            {
                int offset = slot * _tuning.MaxWaypointsPerRoute;
                if (_unitHasActiveRoutes[slot] && _routeIndices[slot] >= _routeCounts[slot])
                {
                    _routeWaypoints[offset] = target;
                    _routeCounts[slot] = 1;
                    _routeIndices[slot] = 0;
                    _routeOrderGenerations[slot] = req.OrderGeneration;
                    _unitChunkWaitTicks[slot] = 0;
                    _unitClearanceWaitTicks[slot] = 0;
                    world.UpdateUnitNavigation(req.Unit, unit.Position, _unitFinalTargets[slot], true, supportSurface: unit.SupportSurface);
                }
                else
                {
                    _slotNextChunkWaypoints[offset] = target;
                    _slotNextChunkCounts[slot] = 1;
                }
                _unitChunkPending[slot] = false;
                _unitStatuses[slot] = PathRequestStatus.PathFound;
                ChunkRequestsCompleted++;
                if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
                {
                    _slotGlobalPortalIndices[slot]++;
                }
            }
            else
            {
                SetUnitSingleWaypointRoute(slot, target, req.OrderGeneration);
                _unitFinalTargets[slot] = target;
                _unitStatuses[slot] = PathRequestStatus.PathFound;
                _unitChunkPending[slot] = false;
                CompletedSearches++;
                world.UpdateUnitNavigation(req.Unit, unit.Position, target, true, supportSurface: unit.SupportSurface);
            }
            return false;
        }

        _activeRequest = req with { Start = start, Target = target, Radius = radius };
        _activeRadius = radius;
        _activeSurface = 0;
        if ((req.Capabilities & TraversabilityCapabilities.Bridge) != 0 && _grid.Bridges.Count > 0)
        {
            if (unit.SupportSurface > 0 && _grid.TryGetBridge(new StructureId((int)unit.SupportSurface), out BridgeStructure curBridge) && curBridge.Contains(start))
            {
                _activeSurface = unit.SupportSurface;
            }
            else
            {
                for (int b = 0; b < _grid.Bridges.Count; b++)
                {
                    BridgeStructure br = _grid.Bridges[b];
                    if (!_grid.IsBridgePassable(br.Id)) continue;
                    if (br.Contains(start) && _grid.IsPointClear(start, radius, req.Capabilities, (uint)br.Id.Value))
                    {
                        bool onBridgeDeck = req.TargetSurface == (uint)br.Id.Value ||
                                            !_grid.IsPointClear(start, radius, req.Capabilities, 0) ||
                                            (req.IsChunkContinuation && _slotGlobalPortalCounts[slot] > 0);
                        if (onBridgeDeck)
                        {
                            _activeSurface = (uint)br.Id.Value;
                            break;
                        }
                    }
                }
            }
        }
        _activeTotalExpansions = 0;
        _hasActiveSearch = true;
        if (!req.IsChunkContinuation)
        {
            _unitStatuses[slot] = PathRequestStatus.Searching;
        }

        if (_grid.IsFlatGrid)
        {
            // On bounded flat prototype grids, use full grid directly without intermediate portal approximation
            _localWinMinX = 0f;
            _localWinMinZ = 0f;
            _localWinCols = _grid.Columns;
            _localWinRows = _grid.Rows;
            _localWinTotalCells = _grid.TotalCells;
            _areaPrepCurrentRow = _localWinRows;
            InitLocalSearch();
            _activeStage = NavigationSearchStage.LocalPlanning;
            return true;
        }

        if (req.IsChunkContinuation)
        {
            SetupLocalWindow(start, target);
            _activeStage = NavigationSearchStage.AreaPreparation;
            return true;
        }

        // On large hierarchical maps, start high-level Region-Portal Graph planning
        HierarchicalNavGraph graph = _grid.GetHierarchicalGraph(radius, req.Capabilities);
        int startSector = graph.GetSectorIndex(start);
        int targetSector = graph.GetSectorIndex(target);
        int startComp = graph.GetComponentId(start, radius, unit.SupportSurface);
        int targetComp = graph.GetComponentId(target, radius, (byte)req.TargetSurface);

        if (!graph.AreComponentsConnected(startSector, startComp, targetSector, targetComp))
        {
            _unitStatuses[slot] = PathRequestStatus.NoPath;
            FailedSearches++;
            _unitHasActiveRoutes[slot] = false;
            _unitChunkPending[slot] = false;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            _slotGlobalPortalCounts[slot] = 0;
            world.UpdateUnitNavigation(req.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            CancelActiveSearch();
            return false;
        }

        if (startSector == targetSector && startComp == targetComp && startComp > 0)
        {
            _activeGlobalPortalCount = 0;
            SetupLocalWindow(start, target);
            _activeStage = NavigationSearchStage.AreaPreparation;
            return true;
        }

        _activePlanKey = new GlobalPlanKey(startSector, startComp, targetSector, targetComp, radius, req.Capabilities);
        if (TryLoadGlobalPlan())
        {
            InstallGlobalPlan(slot);
            return true;
        }
        graph.StartGlobalSearch(start, target, radius, unit.SupportSurface, (byte)req.TargetSurface);
        _activeStage = NavigationSearchStage.GlobalPlanning;
        return true;
    }

    private bool AdvanceActivePlanning(WorldState world)
    {
        EntityId unitId = _activeRequest.Unit;
        if (!world.TryGetUnit(unitId, out UnitState unit))
        {
            CancelActiveSearch();
            if (TryGetSlot(unitId, out int s)) ReleaseSlot(s);
            return false;
        }

        if (!TryGetSlot(unitId, out int slot))
        {
            CancelActiveSearch();
            return false;
        }

        switch (_activeStage)
        {
            case NavigationSearchStage.GlobalPlanning:
                {
                    if (_tuning.CollectStageTimings)
                    {
                        long start = Stopwatch.GetTimestamp();
                        bool res = AdvanceGlobalPlanning(world, slot, unit);
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        LastTickGlobalPlanMs += ms;
                        TotalGlobalPlanMs += ms;
                        return res;
                    }
                    return AdvanceGlobalPlanning(world, slot, unit);
                }

            case NavigationSearchStage.AreaPreparation:
                {
                    if (_tuning.CollectStageTimings)
                    {
                        long start = Stopwatch.GetTimestamp();
                        bool res = AdvanceAreaPreparation(world, slot, unit);
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        LastTickAreaPrepMs += ms;
                        TotalAreaPrepMs += ms;
                        return res;
                    }
                    return AdvanceAreaPreparation(world, slot, unit);
                }

            case NavigationSearchStage.LocalPlanning:
                {
                    if (_tuning.CollectStageTimings)
                    {
                        long start = Stopwatch.GetTimestamp();
                        bool res = AdvanceLocalPlanning(world, slot, unit);
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        LastTickLocalPlanMs += ms;
                        TotalLocalPlanMs += ms;
                        return res;
                    }
                    return AdvanceLocalPlanning(world, slot, unit);
                }

            case NavigationSearchStage.PathSmoothing:
                {
                    if (_tuning.CollectStageTimings)
                    {
                        long start = Stopwatch.GetTimestamp();
                        bool res = AdvancePathSmoothing(world, slot, unit);
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        LastTickSmoothingMs += ms;
                        TotalSmoothingMs += ms;
                        return res;
                    }
                    return AdvancePathSmoothing(world, slot, unit);
                }

            default:
                CancelActiveSearch();
                return false;
        }
    }

    private bool AdvanceGlobalPlanning(WorldState world, int slot, UnitState unit)
    {
        int remainingGlobalBudget = Math.Max(0, _tuning.MaxGlobalExpansionsPerTick - GlobalExpansionsThisTick);
        if (remainingGlobalBudget == 0) return true;

        HierarchicalNavGraph graph = _grid.GetHierarchicalGraph(_activeRadius, _activeRequest.Capabilities);
        PathRequestStatus status = graph.ResumeGlobalSearch(
            remainingGlobalBudget,
            _tuning.MaxTotalExpansionsPerRequest,
            out int used,
            _activeGlobalPortals,
            out _activeGlobalPortalCount);

        GlobalExpansionsThisTick += used;
        TotalGlobalExpansions += used;
        _activeTotalExpansions += used;

        if (status == PathRequestStatus.PathFound)
        {
            CacheGlobalPlan();
            InstallGlobalPlan(slot);
            return false;
        }
        else if (status == PathRequestStatus.NoPath)
        {
            _unitStatuses[slot] = PathRequestStatus.NoPath;
            FailedSearches++;
            _unitHasActiveRoutes[slot] = false;
            _unitLinearSpeed[slot] = 0f;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            CancelActiveSearch();
            return false;
        }
        else if (status == PathRequestStatus.CapacityExceeded)
        {
            _unitStatuses[slot] = PathRequestStatus.CapacityExceeded;
            CapacityExceeded++;
            _unitHasActiveRoutes[slot] = false;
            _unitLinearSpeed[slot] = 0f;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            CancelActiveSearch();
            return false;
        }

        return true;
    }

    private bool TryLoadGlobalPlan()
    {
        for (int i = 0; i < _cachedPlanCounts.Length; i++)
        {
            int count = _cachedPlanCounts[i];
            if (count == 0 || _cachedPlanVersions[i] != _grid.GeometryVersion || !_cachedPlanKeys[i].Matches(_activePlanKey)) continue;
            _cachedPlanPortals.AsSpan(i * MaxGlobalPlanPortals, count).CopyTo(_activeGlobalPortals);
            _activeGlobalPortalCount = count;
            GlobalPlanCacheHits++;
            return true;
        }
        GlobalPlanCacheMisses++;
        return false;
    }

    private void CacheGlobalPlan()
    {
        if (_cachedPlanCounts.Length == 0 || _activeGlobalPortalCount == 0) return;
        int index = _nextCachedPlan;
        _nextCachedPlan = (index + 1) % _cachedPlanCounts.Length;
        _cachedPlanKeys[index] = _activePlanKey;
        _cachedPlanCounts[index] = _activeGlobalPortalCount;
        _cachedPlanVersions[index] = _grid.GeometryVersion;
        _activeGlobalPortals.AsSpan(0, _activeGlobalPortalCount).CopyTo(_cachedPlanPortals.AsSpan(index * MaxGlobalPlanPortals));
    }

    private void InstallGlobalPlan(int slot)
    {
        _activeGlobalPortals.AsSpan(0, _activeGlobalPortalCount).CopyTo(_slotGlobalPortals.AsSpan(slot * MaxGlobalPlanPortals));
        _slotGlobalPortalCounts[slot] = _activeGlobalPortalCount;
        _slotGlobalPortalIndices[slot] = 0;
        Vector2 chunkTarget = _activeGlobalPortalCount > 0 ? _activeGlobalPortals[0] : _activeRequest.Target;
        SetupLocalWindow(_activeRequest.Start, chunkTarget);
        _activeStage = NavigationSearchStage.AreaPreparation;
    }

    private void SetupLocalWindow(Vector2 start, Vector2 target)
    {
        float margin = 15f;
        float minX = MathF.Max(0f, MathF.Min(start.X, target.X) - margin);
        float minZ = MathF.Max(0f, MathF.Min(start.Y, target.Y) - margin);
        float maxX = MathF.Min(_grid.MapWidth, MathF.Max(start.X, target.X) + margin);
        float maxZ = MathF.Min(_grid.MapDepth, MathF.Max(start.Y, target.Y) + margin);

        int maxDimCells = (int)MathF.Floor(MathF.Sqrt(_layerCapacity));
        float maxAllowedDim = maxDimCells * _grid.CellSize;
        float maxDim = MathF.Min(_tuning.MaxLocalWindowSize, maxAllowedDim);

        if (maxX - minX > maxDim)
        {
            if (start.X <= target.X)
            {
                maxX = minX + maxDim;
            }
            else
            {
                minX = maxX - maxDim;
            }
        }

        if (maxZ - minZ > maxDim)
        {
            if (start.Y <= target.Y)
            {
                maxZ = minZ + maxDim;
            }
            else
            {
                minZ = maxZ - maxDim;
            }
        }

        // Check if previously prepared static window fully covers the required bounds
        if (_preparedValid &&
            _preparedGeometryVersion == _grid.GeometryVersion &&
            _preparedCapabilities == _activeRequest.Capabilities &&
            minX >= _preparedWinMinX &&
            maxX <= _preparedWinMinX + _preparedWinCols * _grid.CellSize &&
            minZ >= _preparedWinMinZ &&
            maxZ <= _preparedWinMinZ + _preparedWinRows * _grid.CellSize)
        {
            _localWinMinX = _preparedWinMinX;
            _localWinMinZ = _preparedWinMinZ;
            _localWinCols = _preparedWinCols;
            _localWinRows = _preparedWinRows;
            _localWinTotalCells = _localWinCols * _localWinRows;
            _areaPrepCurrentRow = _localWinRows;
            _areaPrepCurrentCol = 0;
            return;
        }

        _preparedValid = false;

        _localWinMinX = minX;
        _localWinMinZ = minZ;
        _localWinCols = Math.Clamp((int)MathF.Ceiling((maxX - _localWinMinX) / _grid.CellSize), 1, maxDimCells);
        _localWinRows = Math.Clamp((int)MathF.Ceiling((maxZ - _localWinMinZ) / _grid.CellSize), 1, maxDimCells);

        if ((long)_localWinCols * _localWinRows > _layerCapacity)
        {
            int safeDim = (int)MathF.Floor(MathF.Sqrt(_layerCapacity));
            _localWinCols = Math.Min(_localWinCols, safeDim);
            _localWinRows = Math.Min(_localWinRows, safeDim);
        }

        _localWinTotalCells = _localWinCols * _localWinRows;
        _areaPrepCurrentRow = 0;
        _areaPrepCurrentCol = 0;
    }

    private bool AdvanceAreaPreparation(WorldState world, int slot, UnitState unit)
    {
        if (_grid.IsFlatGrid && _grid.TerrainObstacles.Count == 0 && _grid.Bridges.Count == 0)
        {
            InitLocalSearch();
            _activeStage = NavigationSearchStage.LocalPlanning;
            return false;
        }

        while (_areaPrepCurrentRow < _localWinRows && AreaPrepCellsThisTick < _tuning.MaxAreaPrepCellsPerTick)
        {
            float cz = _localWinMinZ + (_areaPrepCurrentRow + 0.5f) * _grid.CellSize;
            int baseIdx = _areaPrepCurrentRow * _localWinCols;

            while (_areaPrepCurrentCol < _localWinCols && AreaPrepCellsThisTick < _tuning.MaxAreaPrepCellsPerTick)
            {
                float cx = _localWinMinX + (_areaPrepCurrentCol + 0.5f) * _grid.CellSize;
                _localClearance[baseIdx + _areaPrepCurrentCol] = _grid.ComputePointClearance(new Vector2(cx, cz), _activeRequest.Capabilities, supportSurface: 0, maxClearance: 50.0f);
                _areaPrepCurrentCol++;
                AreaPrepCellsThisTick++;
                TotalAreaPrepCells++;
            }

            if (_areaPrepCurrentCol >= _localWinCols)
            {
                _areaPrepCurrentCol = 0;
                _areaPrepCurrentRow++;
            }
        }

        if (_areaPrepCurrentRow >= _localWinRows)
        {
            _preparedWinMinX = _localWinMinX;
            _preparedWinMinZ = _localWinMinZ;
            _preparedWinCols = _localWinCols;
            _preparedWinRows = _localWinRows;
            _preparedCapabilities = _activeRequest.Capabilities;
            _preparedGeometryVersion = _grid.GeometryVersion;
            _preparedValid = true;

            InitLocalSearch();
            _activeStage = NavigationSearchStage.LocalPlanning;
            bool spentMostOfBudget = AreaPrepCellsThisTick >= _tuning.MaxAreaPrepCellsPerTick / 2;
            return spentMostOfBudget;
        }

        return true;
    }

    private void InitLocalSearch()
    {
        _searchGeneration++;
        _heapCount = 0;

        Vector2 start = _activeRequest.Start;
        Vector2 target = _activeRequest.Target;
        float radius = _activeRadius;

        bool isIntermediatePortal = false;
        if (!_grid.IsFlatGrid && !_activeRequest.IsChunkContinuation && _slotGlobalPortalCounts[TryGetSlot(_activeRequest.Unit, out int s) ? s : 0] > 0)
        {
            int pIdx = _slotGlobalPortalIndices[s];
            if (pIdx < _slotGlobalPortalCounts[s])
            {
                target = _slotGlobalPortals[s * MaxGlobalPlanPortals + pIdx];
                isIntermediatePortal = true;
            }
        }

        _searchGen[_virtualGoalCell] = _searchGeneration;
        _gScore[_virtualGoalCell] = float.PositiveInfinity;
        _cameFrom[_virtualGoalCell] = -1;
        _heapPosition[_virtualGoalCell] = -1;

        uint targetSurface = _activeRequest.TargetSurface;
        if (isIntermediatePortal && _grid.Bridges.Count > 0)
        {
            for (int b = 0; b < _grid.Bridges.Count; b++)
            {
                BridgeStructure br = _grid.Bridges[b];
                if (!_grid.IsBridgePassable(br.Id)) continue;
                if (br.Contains(target))
                {
                    targetSurface = (uint)br.Id.Value;
                    break;
                }
            }
        }
        else if (targetSurface == 0 && _grid.Bridges.Count > 0 && (_activeRequest.Capabilities & TraversabilityCapabilities.Bridge) != 0)
        {
            TraversabilityCapabilities dryCapabilities = _activeRequest.Capabilities & ~TraversabilityCapabilities.Water;
            for (int b = 0; b < _grid.Bridges.Count; b++)
            {
                BridgeStructure br = _grid.Bridges[b];
                if (!_grid.IsBridgePassable(br.Id)) continue;
                if (br.Contains(target) &&
                    !_grid.IsPointClear(target, radius, dryCapabilities, 0) &&
                    _grid.IsPointClear(target, radius, _activeRequest.Capabilities, (uint)br.Id.Value))
                {
                    targetSurface = (uint)br.Id.Value;
                    break;
                }
            }
        }
        BridgeStructure targetBridge = default!;
        bool hasTargetBridge = false;
        if (targetSurface > 0 && _grid.Bridges.Count > 0)
        {
            hasTargetBridge = _grid.TryGetBridge(new StructureId((int)targetSurface), out targetBridge);
        }
        _cellSurface[_virtualGoalCell] = targetSurface;

        // 1. Goal anchor cells in local window
        (int goalCol, int goalRow) = LocalWorldToCell(target);
        int goalWindow = Math.Clamp((int)MathF.Ceiling((radius + 1.5f * _grid.CellSize) / _grid.CellSize), 2, 5);
        int goalAnchorCount = 0;

        for (int dr = -goalWindow; dr <= goalWindow; dr++)
        {
            int gr = goalRow + dr;
            if (gr < 0 || gr >= _localWinRows) continue;

            for (int dc = -goalWindow; dc <= goalWindow; dc++)
            {
                int gc = goalCol + dc;
                if (gc < 0 || gc >= _localWinCols) continue;

                Vector2 center = LocalCellCenter(gc, gr);
                uint anchorSurface = targetSurface;
                if (!IsLocalCellPassable(gc, gr, radius, anchorSurface)) continue;

                if (targetSurface > 0)
                {
                    if (!hasTargetBridge || !targetBridge.Contains(center))
                    {
                        continue;
                    }
                }

                if (!_grid.IsSegmentClear(center, target, radius, _activeRequest.Capabilities, anchorSurface)) continue;

                int cell = gr * _localWinCols + gc;
                int goalNode = ToNode(cell, anchorSurface);
                _goalAnchorGen[goalNode] = _searchGeneration;
                _cellSurface[goalNode] = anchorSurface;
                goalAnchorCount++;
            }
        }

        // 2. Start anchor cells in local window
        (int startCol, int startRow) = LocalWorldToCell(start);
        int startCell = startRow * _localWinCols + startCol;
        int startAnchorCount = 0;

        uint startSurface = _activeSurface;
        if (startSurface == 0 && _grid.Bridges.Count > 0 && (_activeRequest.Capabilities & TraversabilityCapabilities.Bridge) != 0)
        {
            for (int b = 0; b < _grid.Bridges.Count; b++)
            {
                BridgeStructure br = _grid.Bridges[b];
                if (!_grid.IsBridgePassable(br.Id)) continue;
                if (br.Contains(start) && _grid.IsPointClear(start, radius, _activeRequest.Capabilities, (uint)br.Id.Value))
                {
                    bool onBridgeDeck = targetSurface == (uint)br.Id.Value ||
                                        !_grid.IsPointClear(start, radius, _activeRequest.Capabilities, 0) ||
                                        (_activeRequest.IsChunkContinuation && _slotGlobalPortalCounts[TryGetSlot(_activeRequest.Unit, out int sSlot) ? sSlot : 0] > 0);
                    if (onBridgeDeck)
                    {
                        startSurface = (uint)br.Id.Value;
                        break;
                    }
                }
            }
        }
        BridgeStructure startBridge = default!;
        bool hasStartBridge = false;
        if (startSurface > 0 && _grid.Bridges.Count > 0)
        {
            if (_grid.TryGetBridge(new StructureId((int)startSurface), out startBridge))
            {
                if (startBridge.Contains(start))
                {
                    hasStartBridge = true;
                }
                else
                {
                    startSurface = 0;
                }
            }
            else
            {
                startSurface = 0;
            }
        }

        bool startCellValid = IsInLocalBounds(startCol, startRow) &&
            IsLocalCellPassable(startCol, startRow, radius, startSurface) &&
            (startSurface == 0 || (hasStartBridge && startBridge.Contains(LocalCellCenter(startCol, startRow)))) &&
            _grid.IsSegmentClear(start, LocalCellCenter(startCol, startRow), radius, _activeRequest.Capabilities, startSurface);

        if (startCellValid)
        {
            int startNode = ToNode(startCell, startSurface);
            _searchGen[startNode] = _searchGeneration;
            _gScore[startNode] = Vector2.Distance(start, LocalCellCenter(startCol, startRow));
            _cameFrom[startNode] = -1;
            _cellSurface[startNode] = startSurface;
            HeapPush(startNode);
            startAnchorCount++;

            if (_goalAnchorGen[startNode] == _searchGeneration && startSurface == targetSurface)
            {
                float distToTarget = Vector2.Distance(LocalCellCenter(startCol, startRow), target);
                _gScore[_virtualGoalCell] = _gScore[startNode] + distToTarget;
                _cameFrom[_virtualGoalCell] = startNode;
                HeapPush(_virtualGoalCell);
            }
        }
        else
        {
            int startWindow = Math.Clamp((int)MathF.Ceiling((radius + 1.5f * _grid.CellSize) / _grid.CellSize), 2, 5);
            for (int dr = -startWindow; dr <= startWindow; dr++)
            {
                int sr = startRow + dr;
                if (sr < 0 || sr >= _localWinRows) continue;

                for (int dc = -startWindow; dc <= startWindow; dc++)
                {
                    int sc = startCol + dc;
                    if (sc < 0 || sc >= _localWinCols) continue;

                    if (!IsLocalCellPassable(sc, sr, radius, startSurface)) continue;

                    Vector2 center = LocalCellCenter(sc, sr);
                    if (startSurface > 0 && (!hasStartBridge || !startBridge.Contains(center)))
                    {
                        continue;
                    }

                    uint centerStartSurface = startSurface;
                    if (!_grid.IsSegmentClear(start, center, radius, _activeRequest.Capabilities, centerStartSurface)) continue;

                    int cell = sr * _localWinCols + sc;
                    int startNode = ToNode(cell, centerStartSurface);
                    _searchGen[startNode] = _searchGeneration;
                    _gScore[startNode] = Vector2.Distance(start, center);
                    _cameFrom[startNode] = -1;
                    _cellSurface[startNode] = centerStartSurface;
                    HeapPush(startNode);
                    startAnchorCount++;

                    if (_goalAnchorGen[startNode] == _searchGeneration && centerStartSurface == targetSurface)
                    {
                        float distToTarget = Vector2.Distance(center, target);
                        float cost = _gScore[startNode] + distToTarget;
                        if (cost < _gScore[_virtualGoalCell])
                        {
                            _gScore[_virtualGoalCell] = cost;
                            _cameFrom[_virtualGoalCell] = startNode;
                        }
                    }
                }
            }

            if (startAnchorCount > 0 && _gScore[_virtualGoalCell] < float.PositiveInfinity)
            {
                HeapPush(_virtualGoalCell);
            }
        }
    }

    private bool AdvanceLocalPlanning(WorldState world, int slot, UnitState unit)
    {
        float radius = _activeRadius;
        Vector2 target = _activeRequest.Target;
        if (!_grid.IsFlatGrid && !_activeRequest.IsChunkContinuation && _slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
        {
            target = _slotGlobalPortals[slot * MaxGlobalPlanPortals + _slotGlobalPortalIndices[slot]];
        }

        int maxExpBudget = Math.Min(_tuning.MaxNodeExpansionsPerTick, _tuning.MaxLocalExpansionsPerTick);

        while (_heapCount > 0 && LocalExpansionsThisTick < maxExpBudget)
        {
            if (_activeTotalExpansions >= _tuning.MaxTotalExpansionsPerRequest)
            {
                _unitStatuses[slot] = PathRequestStatus.CapacityExceeded;
                CapacityExceeded++;
                _unitHasActiveRoutes[slot] = false;
                _routeCounts[slot] = 0;
                _routeIndices[slot] = 0;
                world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
                CancelActiveSearch();
                return false;
            }

            int current = HeapPop();
            if (_closedGen[current] == _searchGeneration) continue;
            _closedGen[current] = _searchGeneration;

            LocalExpansionsThisTick++;
            TotalLocalExpansions++;
            _activeTotalExpansions++;

            if (current == _virtualGoalCell)
            {
                InitPathSmoothing(slot, current, target, unit.Position);
                _activeStage = NavigationSearchStage.PathSmoothing;
                return false;
            }

            int currentCell = NodeToCell(current);
            int col = currentCell % _localWinCols;
            int row = currentCell / _localWinCols;
            Vector2 currentCenter = LocalCellCenter(col, row);
            float currentClearance = GetLocalCellClearance(col, row);
            float currentG = _gScore[current];

            if (_goalAnchorGen[current] == _searchGeneration && _cellSurface[current] == _cellSurface[_virtualGoalCell])
            {
                float distToTarget = Vector2.Distance(currentCenter, target);
                float tentativeGoalG = currentG + distToTarget;

                if (_searchGen[_virtualGoalCell] != _searchGeneration)
                {
                    _searchGen[_virtualGoalCell] = _searchGeneration;
                    _gScore[_virtualGoalCell] = float.PositiveInfinity;
                }

                if (tentativeGoalG < _gScore[_virtualGoalCell] - 1e-4f)
                {
                    _gScore[_virtualGoalCell] = tentativeGoalG;
                    _cameFrom[_virtualGoalCell] = current;
                    if (!IsInHeap(_virtualGoalCell))
                    {
                        HeapPush(_virtualGoalCell);
                    }
                    else
                    {
                        HeapDecreaseKey(_virtualGoalCell);
                    }
                }
            }

            for (int i = 0; i < s_neighbors.Length; i++)
            {
                var n = s_neighbors[i];
                int nextCol = col + n.dCol;
                int nextRow = row + n.dRow;

                if (!IsInLocalBounds(nextCol, nextRow)) continue;

                int nextCell = nextRow * _localWinCols + nextCol;
                uint currentSurface = _cellSurface[current];
                uint nextSurface = currentSurface;
                bool surfaceTransitionRejected = false;
                Vector2 nextCenter = LocalCellCenter(nextCol, nextRow);
                float stepCost = n.isDiagonal ? 1.41421356f * _grid.CellSize : _grid.CellSize;

                if (_grid.Bridges.Count > 0 && (_activeRequest.Capabilities & TraversabilityCapabilities.Bridge) != 0)
                {
                    for (int b = 0; b < _grid.Bridges.Count; b++)
                    {
                        BridgeStructure br = _grid.Bridges[b];
                        if (!_grid.IsBridgePassable(br.Id)) continue;
                        bool currentOnBridge = br.Contains(currentCenter);
                        bool nextOnBridge = br.Contains(nextCenter);

                        if (currentSurface == 0)
                        {
                            if (!currentOnBridge && nextOnBridge)
                            {
                                float threshold = MathF.Max(6.0f, br.Width * 0.5f + 1.0f);
                                float uCur = Vector2.Dot(currentCenter - br.Start, br.Direction);
                                float uNext = Vector2.Dot(nextCenter - br.Start, br.Direction);
                                bool crossesStartRamp = (uCur < 0f && uNext >= 0f) || (uCur >= 0f && uNext < 0f);
                                bool crossesEndRamp = (uCur > br.Length && uNext <= br.Length) || (uCur <= br.Length && uNext > br.Length);

                                if ((crossesStartRamp || crossesEndRamp) &&
                                    br.IsNearEntry(currentCenter, threshold) && br.IsNearEntry(nextCenter, threshold))
                                {
                                    int deckNode = ToNode(nextCell, (uint)br.Id.Value);
                                    if (_closedGen[deckNode] != _searchGeneration)
                                    {
                                        if (IsLocalCellPassable(nextCol, nextRow, radius, (uint)br.Id.Value) &&
                                            _grid.IsSegmentClear(currentCenter, nextCenter, radius, _activeRequest.Capabilities, (uint)br.Id.Value))
                                        {
                                            float tentativeDeckG = currentG + stepCost;
                                            if (_searchGen[deckNode] != _searchGeneration)
                                            {
                                                _searchGen[deckNode] = _searchGeneration;
                                                _gScore[deckNode] = float.PositiveInfinity;
                                            }
                                            if (tentativeDeckG < _gScore[deckNode] - 1e-4f)
                                            {
                                                _gScore[deckNode] = tentativeDeckG;
                                                _cameFrom[deckNode] = current;
                                                _cellSurface[deckNode] = (uint)br.Id.Value;
                                                if (!IsInHeap(deckNode))
                                                {
                                                    HeapPush(deckNode);
                                                }
                                                else
                                                {
                                                    HeapDecreaseKey(deckNode);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        else if (currentSurface == (uint)br.Id.Value)
                        {
                            if (!nextOnBridge)
                            {
                                float threshold = MathF.Max(6.0f, br.Width * 0.5f + 1.0f);
                                float uCur = Vector2.Dot(currentCenter - br.Start, br.Direction);
                                float uNext = Vector2.Dot(nextCenter - br.Start, br.Direction);
                                bool crossesStartRamp = (uCur < 0f && uNext >= 0f) || (uCur >= 0f && uNext < 0f);
                                bool crossesEndRamp = (uCur > br.Length && uNext <= br.Length) || (uCur <= br.Length && uNext > br.Length);

                                if (!crossesStartRamp && !crossesEndRamp ||
                                    !br.IsNearEntry(currentCenter, threshold) || !br.IsNearEntry(nextCenter, threshold))
                                {
                                    surfaceTransitionRejected = true;
                                    break;
                                }
                                nextSurface = 0;
                                break;
                            }
                        }
                    }
                }

                if (surfaceTransitionRejected) continue;

                if (n.isDiagonal)
                {
                    int c1Col = col + n.c1Col;
                    int c1Row = row + n.c1Row;
                    int c2Col = col + n.c2Col;
                    int c2Row = row + n.c2Row;
                    if (!IsLocalCellPassable(c1Col, c1Row, radius, currentSurface) || !IsLocalCellPassable(c2Col, c2Row, radius, currentSurface))
                        continue;
                }

                if (!IsLocalCellPassable(nextCol, nextRow, radius, nextSurface)) continue;

                float nextClearance = GetLocalCellClearance(nextCol, nextRow, nextSurface);
                float safeThreshold = radius + stepCost * 0.5f;

                int nextNode = ToNode(nextCell, nextSurface);
                if (_closedGen[nextNode] == _searchGeneration) continue;

                if (_grid.Bridges.Count > 0 || currentClearance < safeThreshold || nextClearance < safeThreshold)
                {
                    uint stepSurface = currentSurface > 0 ? currentSurface : nextSurface;
                    if (!_grid.IsSegmentClear(currentCenter, nextCenter, radius, _activeRequest.Capabilities, stepSurface))
                        continue;
                }

                float effectiveStepCost = stepCost;
                if (nextSurface == 0 &&
                    (_activeRequest.Capabilities & TraversabilityCapabilities.Water) != 0 &&
                    _grid.TerrainIndex.ContainsCapability(nextCenter, TraversabilityCapabilities.Water))
                {
                    // Swimming is substantially slower than driving on land or bridges, so prefer nearby bridges.
                    effectiveStepCost = stepCost * 2.5f;
                }

                float tentativeG = currentG + effectiveStepCost;

                if (_searchGen[nextNode] != _searchGeneration)
                {
                    _searchGen[nextNode] = _searchGeneration;
                    _gScore[nextNode] = float.PositiveInfinity;
                }

                if (tentativeG < _gScore[nextNode] - 1e-4f)
                {
                    _gScore[nextNode] = tentativeG;
                    _cameFrom[nextNode] = current;
                    _cellSurface[nextNode] = nextSurface;
                    if (!IsInHeap(nextNode))
                    {
                        HeapPush(nextNode);
                    }
                    else
                    {
                        HeapDecreaseKey(nextNode);
                    }
                }
            }
        }

        if (_heapCount == 0 && _hasActiveSearch)
        {
            _unitStatuses[slot] = PathRequestStatus.NoPath;
            FailedSearches++;
            _unitHasActiveRoutes[slot] = false;
            _unitLinearSpeed[slot] = 0f;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            CancelActiveSearch();
            return false;
        }

        return true;
    }

    private void InitPathSmoothing(int slot, int endNode, Vector2 target, Vector2 currentPos)
    {
        _rawPathCount = 0;
        int trace = (endNode == _virtualGoalCell) ? _cameFrom[_virtualGoalCell] : endNode;
        while (trace != -1 && _rawPathCount < _rawPathBuffer.Length - 4)
        {
            int cell = NodeToCell(trace);
            int col = cell % _localWinCols;
            int row = cell / _localWinCols;
            _rawPathSurfaceBuffer[_rawPathCount] = _cellSurface[trace];
            _rawPathBuffer[_rawPathCount++] = LocalCellCenter(col, row);
            trace = _cameFrom[trace];
        }

        if (_rawPathCount == 0)
        {
            _smoothingAnchorIdx = -1;
            return;
        }

        // Reverse raw path
        for (int i = 0; i < _rawPathCount / 2; i++)
        {
            (_rawPathBuffer[i], _rawPathBuffer[_rawPathCount - 1 - i]) = (_rawPathBuffer[_rawPathCount - 1 - i], _rawPathBuffer[i]);
            (_rawPathSurfaceBuffer[i], _rawPathSurfaceBuffer[_rawPathCount - 1 - i]) = (_rawPathSurfaceBuffer[_rawPathCount - 1 - i], _rawPathSurfaceBuffer[i]);
        }

        if (Vector2.DistanceSquared(_rawPathBuffer[_rawPathCount - 1], target) > 1e-4f)
        {
            _rawPathSurfaceBuffer[_rawPathCount] = _cellSurface[_virtualGoalCell];
            _rawPathBuffer[_rawPathCount++] = target;
        }
        else
        {
            _rawPathSurfaceBuffer[_rawPathCount - 1] = _cellSurface[_virtualGoalCell];
            _rawPathBuffer[_rawPathCount - 1] = target;
        }

        _smoothedCount = 0;

        // The first splice uses the same resumable ray budget as later shortcut searches.
        _smoothingCurrentAnchor = _activeRequest.IsChunkContinuation ? _activeRequest.Start : currentPos;
        _smoothingCurrentAnchorSurface = _activeSurface;
        _smoothingAnchorIdx = -1;

        _smoothingCandidateIdx = _rawPathCount - 1;
    }

    private bool AdvancePathSmoothing(WorldState world, int slot, UnitState unit)
    {
        while (_smoothingAnchorIdx < _rawPathCount - 1 &&
               _smoothedCount < _tuning.MaxWaypointsPerRoute &&
               SmoothingRaycastsThisTick < _tuning.MaxSmoothingRaycastsPerTick)
        {
            int farthest = -1;
            while (_smoothingCandidateIdx > _smoothingAnchorIdx)
            {
                if (SmoothingRaycastsThisTick >= _tuning.MaxSmoothingRaycastsPerTick) return true;
                int nextIdx = _smoothingCandidateIdx--;
                SmoothingRaycastsThisTick++;
                TotalSmoothingRaycasts++;

                uint candidateSurface = _rawPathSurfaceBuffer[nextIdx];
                if (_smoothingCurrentAnchorSurface != candidateSurface)
                {
                    // Transition between ground (0) and deck (> 0):
                    // A shortcut across surfaces is only allowed if near the bridge ramp entry/exit.
                    if (_grid.Bridges.Count > 0)
                    {
                        bool nearRamp = false;
                        for (int b = 0; b < _grid.Bridges.Count; b++)
                        {
                            BridgeStructure br = _grid.Bridges[b];
                            if (!_grid.IsBridgePassable(br.Id)) continue;
                            float threshold = MathF.Max(6.0f, br.Width * 0.5f + 1.0f);
                            if (br.IsNearEntry(_smoothingCurrentAnchor, threshold) && br.IsNearEntry(_rawPathBuffer[nextIdx], threshold))
                            {
                                float uAnchor = Vector2.Dot(_smoothingCurrentAnchor - br.Start, br.Direction);
                                float uCand = Vector2.Dot(_rawPathBuffer[nextIdx] - br.Start, br.Direction);
                                bool crossesStartRamp = (uAnchor < 0f && uCand >= 0f) || (uAnchor >= 0f && uCand < 0f);
                                bool crossesEndRamp = (uAnchor > br.Length && uCand <= br.Length) || (uAnchor <= br.Length && uCand > br.Length);
                                if (crossesStartRamp || crossesEndRamp)
                                {
                                    nearRamp = true;
                                    break;
                                }
                            }
                        }
                        if (!nearRamp) continue;
                    }
                }

                uint smoothSurface = _smoothingCurrentAnchorSurface > 0 ? _smoothingCurrentAnchorSurface : candidateSurface;
                if (_grid.IsSegmentClear(_smoothingCurrentAnchor, _rawPathBuffer[nextIdx], _activeRadius, _activeRequest.Capabilities, smoothSurface))
                {
                    farthest = nextIdx;
                    break;
                }
            }

            if (farthest == -1)
            {
                farthest = _smoothingAnchorIdx + 1;
            }

            _smoothingCurrentAnchor = _rawPathBuffer[farthest];
            _smoothingCurrentAnchorSurface = _rawPathSurfaceBuffer[farthest];
            _smoothedPathBuffer[_smoothedCount++] = _smoothingCurrentAnchor;
            _smoothingAnchorIdx = farthest;
            _smoothingCandidateIdx = _rawPathCount - 1;
        }

        if (SmoothingRaycastsThisTick >= _tuning.MaxSmoothingRaycastsPerTick && _smoothingAnchorIdx < _rawPathCount - 1)
        {
            return true;
        }

        bool reachedChunkEnd = _smoothingAnchorIdx >= _rawPathCount - 1;

        if (_grid.IsFlatGrid && !reachedChunkEnd)
        {
            // On flat prototype grid, overflowing MaxWaypointsPerRoute reports CapacityExceeded
            _unitStatuses[slot] = PathRequestStatus.CapacityExceeded;
            CapacityExceeded++;
            _unitHasActiveRoutes[slot] = false;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            CancelActiveSearch();
            return false;
        }

        if (_smoothedCount == 0 && _rawPathCount > 0)
        {
            int countToCopy = Math.Min(_rawPathCount, _tuning.MaxWaypointsPerRoute);
            for (int i = 0; i < countToCopy; i++)
            {
                _smoothedPathBuffer[i] = _rawPathBuffer[i];
            }
            _smoothedCount = countToCopy;
        }

        if (_smoothedCount == 0)
        {
            _unitStatuses[slot] = PathRequestStatus.CapacityExceeded;
            CapacityExceeded++;
            _unitHasActiveRoutes[slot] = false;
            _routeCounts[slot] = 0;
            _routeIndices[slot] = 0;
            world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, unit.Position, false, supportSurface: unit.SupportSurface);
            CancelActiveSearch();
            return false;
        }

        if (_activeRequest.IsChunkContinuation)
        {
            ChunkRequestsCompleted++;
            _unitStatuses[slot] = PathRequestStatus.PathFound;
            _unitChunkPending[slot] = false;

            if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
            {
                _slotGlobalPortalIndices[slot]++;
            }

            int offset = slot * _tuning.MaxWaypointsPerRoute;
            if (_unitHasActiveRoutes[slot] && _routeIndices[slot] >= _routeCounts[slot])
            {
                for (int i = 0; i < _smoothedCount; i++)
                {
                    _routeWaypoints[offset + i] = _smoothedPathBuffer[i];
                }
                _routeCounts[slot] = _smoothedCount;
                _routeIndices[slot] = 0;
                _unitChunkWaitTicks[slot] = 0;
                _unitClearanceWaitTicks[slot] = 0;
                _unitDetourCooldownTicks[slot] = 0;
                _unitStationaryBlockTicks[slot] = 0;
                world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, _unitFinalTargets[slot], true, supportSurface: unit.SupportSurface);
            }
            else if (_unitHasActiveRoutes[slot])
            {
                for (int i = 0; i < _smoothedCount; i++)
                {
                    _slotNextChunkWaypoints[offset + i] = _smoothedPathBuffer[i];
                }
                _slotNextChunkCounts[slot] = _smoothedCount;
            }
            else
            {
                for (int i = 0; i < _smoothedCount; i++)
                {
                    _routeWaypoints[offset + i] = _smoothedPathBuffer[i];
                }
                _routeCounts[slot] = _smoothedCount;
                _routeIndices[slot] = 0;
                _unitHasActiveRoutes[slot] = true;
                _routeOrderGenerations[slot] = _activeRequest.OrderGeneration;
                _unitChunkWaitTicks[slot] = 0;
                _unitClearanceWaitTicks[slot] = 0;
                _unitDetourCooldownTicks[slot] = 0;
                _unitStationaryBlockTicks[slot] = 0;
                world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, _unitFinalTargets[slot], true, supportSurface: unit.SupportSurface);
            }
        }
        else
        {
            int offset = slot * _tuning.MaxWaypointsPerRoute;
            for (int i = 0; i < _smoothedCount; i++)
            {
                _routeWaypoints[offset + i] = _smoothedPathBuffer[i];
            }
            int totalWaypoints = _smoothedCount;
            if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile unitProfile) &&
                !unitProfile.CanPivot && _unitHasFinalFacing[slot] && totalWaypoints < _tuning.MaxWaypointsPerRoute)
            {
                _routeWaypoints[offset + totalWaypoints] = _unitFinalTargets[slot];
                totalWaypoints++;
            }
            _routeCounts[slot] = totalWaypoints;
            _routeIndices[slot] = 0;
            _unitHasActiveRoutes[slot] = true;
            _routeOrderGenerations[slot] = _activeRequest.OrderGeneration;
            _unitOrderExecutionTicks[slot] = 0;
            _unitBestFinalDist[slot] = float.MaxValue;
            _unitChunkPending[slot] = false;
            _unitChunkWaitTicks[slot] = 0;

            if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
            {
                _slotGlobalPortalIndices[slot]++;
            }

            CompletedSearches++;
            _unitStatuses[slot] = PathRequestStatus.PathFound;
            world.UpdateUnitNavigation(_activeRequest.Unit, unit.Position, _unitFinalTargets[slot], true, supportSurface: unit.SupportSurface);
        }

        CancelActiveSearch();
        return false;
    }

    private void SetUnitSingleWaypointRoute(int slot, Vector2 target, uint orderGen)
    {
        int offset = slot * _tuning.MaxWaypointsPerRoute;
        _routeWaypoints[offset] = target;
        _routeCounts[slot] = 1;
        _routeIndices[slot] = 0;
        _unitHasActiveRoutes[slot] = true;
        _routeOrderGenerations[slot] = orderGen;
        _unitOrderExecutionTicks[slot] = 0;
        _unitBestFinalDist[slot] = float.MaxValue;
        _unitChunkPending[slot] = false;
    }

    private bool TrySnapDestination(Vector2 start, Vector2 target, float radius, out Vector2 snapped) =>
        TrySnapDestination(start, target, radius, TraversabilityCapabilities.DefaultVehicle, 0, out snapped);

    private bool TrySnapDestination(Vector2 start, Vector2 target, float radius, TraversabilityCapabilities capabilities, out Vector2 snapped) =>
        TrySnapDestination(start, target, radius, capabilities, 0, out snapped);

    private bool TrySnapDestination(Vector2 start, Vector2 target, float radius, TraversabilityCapabilities capabilities, uint targetSurface, out Vector2 snapped) =>
        _grid.TrySnapDestination(start, target, radius, capabilities, targetSurface, _tuning.MaxSnapDistance, out snapped);

    private uint UpdateSupportSurface(Vector2 from, Vector2 to, TraversabilityCapabilities capabilities, uint currentSurface, uint targetSurface = 0, Vector2 finalTarget = default)
    {
        if (currentSurface == 0)
        {
            if ((capabilities & TraversabilityCapabilities.Bridge) != 0 && _grid.Bridges.Count > 0)
            {
                for (int b = 0; b < _grid.Bridges.Count; b++)
                {
                    BridgeStructure bridge = _grid.Bridges[b];
                    if (!_grid.IsBridgePassable(bridge.Id)) continue;
                    if (bridge.Contains(to))
                    {
                        float uFrom = Vector2.Dot(from - bridge.Start, bridge.Direction);
                        float uTo = Vector2.Dot(to - bridge.Start, bridge.Direction);
                        bool crossesStartRamp = (uFrom < 0f && uTo >= 0f) || (uFrom >= 0f && uTo < 0f);
                        bool crossesEndRamp = (uFrom > bridge.Length && uTo <= bridge.Length) || (uFrom <= bridge.Length && uTo > bridge.Length);

                        if ((crossesStartRamp || crossesEndRamp) &&
                            (bridge.IsNearEntry(from) || bridge.IsNearEntry(to)))
                        {
                            bool groundUnderBridge = targetSurface == 0 && bridge.Contains(finalTarget);
                            bool groundBlocked = !_grid.IsSegmentClear(from, to, 0.5f, capabilities & ~TraversabilityCapabilities.Water, 0);
                            if (!groundUnderBridge || groundBlocked)
                            {
                                return (uint)bridge.Id.Value;
                            }
                        }
                    }
                }
            }
        }
        else
        {
            if (_grid.TryGetBridge(new StructureId((int)currentSurface), out BridgeStructure bridge))
            {
                if (!bridge.Contains(to))
                {
                    return 0;
                }
            }
            else
            {
                return 0;
            }
        }
        return currentSurface;
    }

    private void ProcessMovement(WorldState world)
    {
        float dt = Simulation.TickSeconds;
        int unitCount = world.Count;

        if (_tuning.CollectStageTimings)
        {
            long sepBeginStart = Stopwatch.GetTimestamp();
            _separation.BeginTick(world, _catalog);
            double sepBeginMs = Stopwatch.GetElapsedTime(sepBeginStart).TotalMilliseconds;
            LastTickSeparationMs += sepBeginMs;
            TotalSeparationMs += sepBeginMs;
        }
        else
        {
            _separation.BeginTick(world, _catalog);
        }
        EnsureCandidateArraysCapacity(unitCount);
        Array.Clear(_candidateDisplacements, 0, unitCount);
        Array.Clear(_candidateSpeeds, 0, unitCount);
        Array.Clear(_candidateStage, 0, unitCount);
        Array.Clear(_candidateBlockedAhead, 0, unitCount);
        Array.Clear(_candidateBlockedAheadByInfantry, 0, unitCount);

        for (int i = 0; i < unitCount; i++)
        {
            UnitState unit = world.GetUnitAt(i);
            if (world.IsAircraft(unit.Id) || world.IsSlung(unit.Id))
            {
                continue;
            }

            if (!TryGetSlot(unit.Id, out int slot))
            {
                continue;
            }

            uint supportSurface = unit.SupportSurface;
            float currentHeading = 0f;
            if (world.TryGetCombatState(unit.Id, out WorldState.CombatState cs))
            {
                currentHeading = cs.HullHeading;
            }

            float maxForwardSpeed = 6.0f;
            float maxReverseSpeed = 2.5f;
            float acceleration = 3.0f;
            float deceleration = 5.0f;
            float turnRateDeg = 45.0f;
            bool canPivot = true;
            float minTurnRadius = 0f;
            float radius = 1.0f;
            float effectiveColRadius = 0.0f;
            float vehicleHeight = 2.5f;
            TraversabilityCapabilities capabilities = TraversabilityCapabilities.DefaultVehicle;

            if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile))
            {
                maxForwardSpeed = profile.Speed;
                maxReverseSpeed = profile.ReverseSpeed;
                acceleration = profile.Acceleration;
                deceleration = profile.Deceleration;
                turnRateDeg = profile.TurnRate;
                canPivot = profile.CanPivot;
                minTurnRadius = profile.MinTurnRadius;
                radius = profile.Radius;
                effectiveColRadius = profile.EffectiveCollisionRadius;
                vehicleHeight = profile.Height;
                capabilities = profile.Capabilities;
                if (profile.IsAmphibious && supportSurface == 0 &&
                    _grid.TerrainIndex.ContainsCapability(unit.Position, TraversabilityCapabilities.Water))
                {
                    maxForwardSpeed = MathF.Min(maxForwardSpeed, profile.WaterSpeed);
                    maxReverseSpeed = MathF.Min(maxReverseSpeed, MathF.Max(0.8f, profile.WaterSpeed * 0.55f));
                    turnRateDeg *= 0.72f;
                    deceleration = MathF.Max(deceleration, 4.5f);
                }
            }

            float turnRateRad = turnRateDeg * (MathF.PI / 180f);
            float v = _unitLinearSpeed[slot];
            float prevLinearSpeed = v;
            MoveMode currentMode = _unitMoveMode[slot];
            MoveMode targetMode = _unitTargetMoveMode[slot];
            Vector2 forwardDir = new(-MathF.Sin(currentHeading), -MathF.Cos(currentHeading));
            Vector2 moveDir = currentMode == MoveMode.Forward ? forwardDir : -forwardDir;
            Vector2 step = Vector2.Zero;
            Vector2 nextPos = Vector2.Zero;
            float turnStep = 0f;
            float newHeading = currentHeading;

            if (!_unitHasActiveRoutes[slot])
            {
                if (v > 1e-4f && deceleration > 0f)
                {
                    v = MathF.Max(0f, v - deceleration * dt);
                    _unitLinearSpeed[slot] = v;

                    forwardDir = new Vector2(-MathF.Sin(currentHeading), -MathF.Cos(currentHeading));
                    moveDir = currentMode == MoveMode.Forward ? forwardDir : -forwardDir;
                    step = moveDir * (v * dt);
                    if (step.LengthSquared() > 1e-8f)
                    {
                        if (effectiveColRadius > 0f)
                        {
                            _separation.CheckAndResolveSweptStep(world, _catalog, i, unit.Position, ref step, ref v, supportSurface, effectiveColRadius, vehicleHeight, _candidateDisplacements, dt);
                        }
                        _candidateDisplacements[i] = step;
                    }
                    nextPos = unit.Position + step;

                    if (step.LengthSquared() > 1e-8f && _grid.IsSegmentClear(unit.Position, nextPos, radius, capabilities, supportSurface))
                    {
                        supportSurface = UpdateSupportSurface(unit.Position, nextPos, capabilities, supportSurface, _unitTargetSurfaces[slot], _unitFinalTargets[slot]);
                        world.UpdateUnitNavigation(unit.Id, nextPos, unit.Position, true, _currentTick, supportSurface, currentHeading);
                    }
                    else
                    {
                        _unitLinearSpeed[slot] = 0f;
                        world.UpdateUnitNavigation(unit.Id, unit.Position, unit.Position, false, _currentTick, supportSurface, currentHeading);
                    }
                }
                else
                {
                    _unitLinearSpeed[slot] = 0f;
                    if (unit.Moving)
                    {
                        world.UpdateUnitNavigation(unit.Id, unit.Position, unit.Position, false, _currentTick, supportSurface, currentHeading);
                    }
                }
                continue;
            }

            bool isPhysicalVehicle = !canPivot || acceleration > 0f || deceleration > 0f;
            if (!isPhysicalVehicle)
            {
                float remainingTurnBudget = turnRateRad * dt;
                float currentHeadingK = currentHeading;
                newHeading = currentHeadingK;
                Vector2 currentPosK = unit.Position;
                Vector2 finalTargetK = _unitFinalTargets[slot];
                bool hasFinalFacingK = _unitHasFinalFacing[slot];
                float finalFacingK = _unitFinalFacings[slot];
                uint currentSurface = supportSurface;
                MoveMode currentModeK = _unitTargetMoveMode[slot];
                _unitMoveMode[slot] = currentModeK;
                float maxCruiseSpeedK = currentModeK == MoveMode.Reverse ? maxReverseSpeed : maxForwardSpeed;

                bool reachedFinalDestination = Vector2.Distance(currentPosK, finalTargetK) <= 0.05f;
                if (reachedFinalDestination)
                {
                    _unitLinearSpeed[slot] = 0f;
                    if (!hasFinalFacingK)
                    {
                        _unitHasActiveRoutes[slot] = false;
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.PathFound;
                        }
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, false, _currentTick, currentSurface, newHeading);
                        continue;
                    }

                    float facingError = CombatSystem.ShorterArcDelta(currentHeadingK, finalFacingK);
                    float absFacingError = MathF.Abs(facingError);

                    if (absFacingError <= _tuning.FinalFacingTolerance && absFacingError <= remainingTurnBudget)
                    {
                        newHeading = finalFacingK;
                        _unitHasFinalFacing[slot] = false;
                        _unitHasActiveRoutes[slot] = false;
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.PathFound;
                        }
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, false, _currentTick, currentSurface, newHeading);
                        continue;
                    }
                    else
                    {
                        float turnStepK = MathF.Min(absFacingError, remainingTurnBudget);
                        newHeading = CombatSystem.NormalizeYaw(currentHeadingK + MathF.Sign(facingError) * turnStepK);
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, true, _currentTick, currentSurface, newHeading);
                        continue;
                    }
                }

                int offsetK = slot * _tuning.MaxWaypointsPerRoute;
                int countK = _routeCounts[slot];
                int idxK = _routeIndices[slot];

                while (idxK < countK && Vector2.DistanceSquared(currentPosK, _routeWaypoints[offsetK + idxK]) <= 1e-4f)
                {
                    idxK++;
                }

                if (idxK < countK)
                {
                    Vector2 targetWaypoint = _routeWaypoints[offsetK + idxK];
                    Vector2 toWaypoint = targetWaypoint - currentPosK;
                    float dist = toWaypoint.Length();

                    if (dist > 1e-4f)
                    {
                        float remainingDistance = maxCruiseSpeedK * dt;

                        while (remainingDistance > 1e-4f && idxK < countK)
                        {
                            targetWaypoint = _routeWaypoints[offsetK + idxK];
                            toWaypoint = targetWaypoint - currentPosK;
                            dist = toWaypoint.Length();

                            if (dist <= 1e-4f)
                            {
                                idxK++;
                                continue;
                            }

                            float desiredHeadingK = currentModeK == MoveMode.Forward
                                ? MathF.Atan2(-toWaypoint.X, -toWaypoint.Y)
                                : MathF.Atan2(toWaypoint.X, toWaypoint.Y);
                            float headingErrorK = CombatSystem.ShorterArcDelta(newHeading, desiredHeadingK);
                            float absHeadingErrorK = MathF.Abs(headingErrorK);

                            if (absHeadingErrorK > 1e-5f && remainingTurnBudget > 1e-5f)
                            {
                                float turnStepK = MathF.Min(absHeadingErrorK, remainingTurnBudget);
                                newHeading = CombatSystem.NormalizeYaw(newHeading + MathF.Sign(headingErrorK) * turnStepK);
                                remainingTurnBudget -= turnStepK;
                                headingErrorK = CombatSystem.ShorterArcDelta(newHeading, desiredHeadingK);
                                absHeadingErrorK = MathF.Abs(headingErrorK);
                            }

                            if (absHeadingErrorK > _tuning.PivotSteerAngleThreshold)
                            {
                                remainingDistance = 0f;
                                break;
                            }

                            Vector2 stepStart = currentPosK;
                            Vector2 stepEnd = currentPosK;
                            bool clear = false;

                            if (remainingDistance < dist)
                            {
                                Vector2 stepK = toWaypoint * (remainingDistance / dist);
                                Vector2 nextPosK = currentPosK + stepK;
                                if (_grid.IsSegmentClear(currentPosK, nextPosK, radius, capabilities, currentSurface))
                                {
                                    stepEnd = nextPosK;
                                    remainingDistance = 0f;
                                    clear = true;
                                }
                                else
                                {
                                    idxK = countK;
                                    remainingDistance = 0f;
                                    if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                                    {
                                        _unitStatuses[slot] = PathRequestStatus.NoPath;
                                    }
                                }
                            }
                            else
                            {
                                if (_grid.IsSegmentClear(currentPosK, targetWaypoint, radius, capabilities, currentSurface))
                                {
                                    stepEnd = targetWaypoint;
                                    remainingDistance -= dist;
                                    idxK++;
                                    clear = true;
                                }
                                else
                                {
                                    idxK = countK;
                                    remainingDistance = 0f;
                                    if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                                    {
                                        _unitStatuses[slot] = PathRequestStatus.NoPath;
                                    }
                                }
                            }

                            if (clear)
                            {
                                Vector2 kStep = stepEnd - stepStart;
                                float kSpeed = kStep.Length() / dt;
                                bool hasSeparation = false;
                                if (effectiveColRadius > 0f)
                                {
                                    if (_tuning.CollectStageTimings)
                                    {
                                        long sepStepStart = Stopwatch.GetTimestamp();
                                        hasSeparation = _separation.CheckAndResolveSweptStep(world, _catalog, i, stepStart, ref kStep, ref kSpeed, currentSurface, effectiveColRadius, vehicleHeight, _candidateDisplacements, dt);
                                        double sepStepMs = Stopwatch.GetElapsedTime(sepStepStart).TotalMilliseconds;
                                        LastTickSeparationMs += sepStepMs;
                                        TotalSeparationMs += sepStepMs;
                                    }
                                    else
                                    {
                                        hasSeparation = _separation.CheckAndResolveSweptStep(world, _catalog, i, stepStart, ref kStep, ref kSpeed, currentSurface, effectiveColRadius, vehicleHeight, _candidateDisplacements, dt);
                                    }
                                }
                                if (hasSeparation)
                                {
                                    stepEnd = stepStart + kStep;
                                    remainingDistance = 0f;
                                    if (kStep.LengthSquared() < 1e-8f)
                                    {
                                        clear = false;
                                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                                        {
                                            _unitStatuses[slot] = PathRequestStatus.WaitingForClearance;
                                        }
                                        _separation.WaitingUnits++;
                                    }
                                }
                                _candidateDisplacements[i] = kStep;
                                if (clear)
                                {
                                    currentSurface = UpdateSupportSurface(stepStart, stepEnd, capabilities, currentSurface, _unitTargetSurfaces[slot], _unitFinalTargets[slot]);
                                    currentPosK = stepEnd;
                                }
                            }
                        }
                    }
                }

                supportSurface = currentSurface;
                _routeIndices[slot] = idxK;
                bool reachedEndOfChunkK = idxK >= countK;

                if (reachedEndOfChunkK && _slotNextChunkCounts[slot] > 0)
                {
                    int nextCount = _slotNextChunkCounts[slot];
                    for (int w = 0; w < nextCount; w++)
                    {
                        _routeWaypoints[offsetK + w] = _slotNextChunkWaypoints[offsetK + w];
                    }
                    _routeCounts[slot] = nextCount;
                    _routeIndices[slot] = 0;
                    _slotNextChunkCounts[slot] = 0;
                    _unitChunkPending[slot] = false;
                    reachedEndOfChunkK = false;
                    idxK = 0;
                    countK = nextCount;
                }

                reachedFinalDestination = Vector2.Distance(currentPosK, finalTargetK) <= 0.05f &&
                    (currentSurface == _unitTargetSurfaces[slot]);

                if (reachedFinalDestination)
                {
                    _unitLinearSpeed[slot] = 0f;
                    if (!hasFinalFacingK)
                    {
                        _unitHasActiveRoutes[slot] = false;
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.PathFound;
                        }
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, false, _currentTick, supportSurface, newHeading);
                        continue;
                    }

                    float facingError = CombatSystem.ShorterArcDelta(newHeading, finalFacingK);
                    float absFacingError = MathF.Abs(facingError);

                    if (absFacingError <= _tuning.FinalFacingTolerance && absFacingError <= remainingTurnBudget)
                    {
                        newHeading = finalFacingK;
                        _unitHasFinalFacing[slot] = false;
                        _unitHasActiveRoutes[slot] = false;
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.PathFound;
                        }
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, false, _currentTick, supportSurface, newHeading);
                        continue;
                    }
                    else if (remainingTurnBudget > 1e-5f)
                    {
                        float turnStepK = MathF.Min(absFacingError, remainingTurnBudget);
                        newHeading = CombatSystem.NormalizeYaw(newHeading + MathF.Sign(facingError) * turnStepK);
                        remainingTurnBudget -= turnStepK;
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, true, _currentTick, supportSurface, newHeading);
                        continue;
                    }
                    else
                    {
                        world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, true, _currentTick, supportSurface, newHeading);
                        continue;
                    }
                }

                Vector2 chunkEndK = _routeWaypoints[offsetK + Math.Max(0, countK - 1)];
                bool chunkReachesFinalTargetK = Vector2.Distance(chunkEndK, finalTargetK) <= 0.05f;

                if (!chunkReachesFinalTargetK && !reachedFinalDestination && !_unitChunkPending[slot] && _slotNextChunkCounts[slot] == 0 && (reachedEndOfChunkK || idxK >= Math.Max(0, countK - _tuning.ChunkLookaheadWaypoints)))
                {
                    EnqueueNextChunkRequest(slot, unit, radius, capabilities);
                }

                float actualMoved = Vector2.Distance(unit.Position, currentPosK);
                bool isWaitingForClearanceK = _unitStatuses[slot] == PathRequestStatus.WaitingForClearance && actualMoved <= 1e-4f && !reachedFinalDestination;

                if (actualMoved > 1e-4f)
                {
                    _unitClearanceWaitTicks[slot] = 0;
                    if (_unitStatuses[slot] == PathRequestStatus.WaitingForClearance && _routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                    {
                        _unitStatuses[slot] = PathRequestStatus.PathFound;
                    }
                }

                if (isWaitingForClearanceK)
                {
                    if (_unitDetourCooldownTicks[slot] > 0) _unitDetourCooldownTicks[slot]--;
                    if ((effectiveColRadius <= 0.55f || _tuning.EnableVehicleStationaryBypass) && _unitDetourCooldownTicks[slot] == 0)
                    {
                        Vector2 fwdK = new(-MathF.Sin(newHeading), -MathF.Cos(newHeading));
                        if (_separation.TryFindBlockingStationaryUnit(
                            world,
                            _catalog,
                            i,
                            currentPosK,
                            fwdK,
                            supportSurface,
                            effectiveColRadius,
                            vehicleHeight,
                            maxLookahead: effectiveColRadius <= 0.55f ? 4.5f : 6.5f,
                            out _,
                            out Vector2 blockerPosK,
                            out float blockerColRadiusK,
                            out bool blockerIsWreckK) &&
                            (effectiveColRadius <= 0.55f || blockerIsWreckK || _tuning.EnableVehicleStationaryBypass))
                        {
                            TryInsertStationaryBlockerDetour(
                                world,
                                i,
                                slot,
                                currentPosK,
                                blockerPosK,
                                blockerColRadiusK,
                                radius,
                                effectiveColRadius,
                                vehicleHeight,
                                capabilities,
                                supportSurface,
                                canPivot,
                                minTurnRadius);
                        }
                    }

                    _unitClearanceWaitTicks[slot]++;
                    if (_unitClearanceWaitTicks[slot] >= 120)
                    {
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.NoPath;
                        }
                        _unitHasActiveRoutes[slot] = false;
                        _unitClearanceWaitTicks[slot] = 0;
                    }

                    _unitLinearSpeed[slot] = 0f;
                    world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, false, _currentTick, supportSurface, newHeading);
                }
                else if (reachedEndOfChunkK)
                {
                    _unitChunkWaitTicks[slot]++;
                    ChunkWaitTicks++;
                    _unitLinearSpeed[slot] = 0f;
                    world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, false, _currentTick, supportSurface, newHeading);
                }
                else
                {
                    _unitLinearSpeed[slot] = actualMoved > 1e-4f ? MathF.Min(maxCruiseSpeedK, actualMoved / dt) : maxCruiseSpeedK;
                    world.UpdateUnitNavigation(unit.Id, currentPosK, finalTargetK, true, _currentTick, supportSurface, newHeading);
                }
                continue;
            }

            if (targetMode != currentMode)
            {
                if (v > 1e-4f)
                {
                    v = MathF.Max(0f, v - deceleration * dt);
                    _unitLinearSpeed[slot] = v;

                    forwardDir = new Vector2(-MathF.Sin(currentHeading), -MathF.Cos(currentHeading));
                    moveDir = currentMode == MoveMode.Forward ? forwardDir : -forwardDir;
                    step = moveDir * (v * dt);
                    if (step.LengthSquared() > 1e-8f)
                    {
                        if (effectiveColRadius > 0f)
                        {
                            _separation.CheckAndResolveSweptStep(world, _catalog, i, unit.Position, ref step, ref v, supportSurface, effectiveColRadius, vehicleHeight, _candidateDisplacements, dt);
                        }
                        _candidateDisplacements[i] = step;
                    }
                    nextPos = unit.Position + step;

                    if (step.LengthSquared() > 1e-8f && _grid.IsSegmentClear(unit.Position, nextPos, radius, capabilities, supportSurface))
                    {
                        supportSurface = UpdateSupportSurface(unit.Position, nextPos, capabilities, supportSurface, _unitTargetSurfaces[slot], _unitFinalTargets[slot]);
                        world.UpdateUnitNavigation(unit.Id, nextPos, _unitFinalTargets[slot], true, _currentTick, supportSurface, currentHeading);
                    }
                    else
                    {
                        _unitLinearSpeed[slot] = 0f;
                        _unitMoveMode[slot] = targetMode;
                        world.UpdateUnitNavigation(unit.Id, unit.Position, _unitFinalTargets[slot], true, _currentTick, supportSurface, currentHeading);
                    }
                    continue;
                }
                else
                {
                    _unitMoveMode[slot] = targetMode;
                    currentMode = targetMode;
                    v = 0f;
                }
            }

            Vector2 currentPos = unit.Position;
            Vector2 finalTarget = _unitFinalTargets[slot];
            float distToFinal = Vector2.Distance(currentPos, finalTarget);
            bool hasFinalFacing = _unitHasFinalFacing[slot];
            float finalFacing = _unitFinalFacings[slot];

            float maxDecelStep = (deceleration <= 0f ? 1000f : deceleration * dt);
            bool nearTarget = ((distToFinal <= 0.05f && v <= maxDecelStep + 1e-4f) || (distToFinal <= 0.15f && v <= 1e-4f)) &&
                (supportSurface == _unitTargetSurfaces[slot]);

            if (nearTarget)
            {
                currentPos = finalTarget;
                v = 0f;
                _unitLinearSpeed[slot] = 0f;

                if (!hasFinalFacing)
                {
                    _unitHasActiveRoutes[slot] = false;
                    _routeCounts[slot] = 0;
                    _routeIndices[slot] = 0;
                    if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                    {
                        _unitStatuses[slot] = PathRequestStatus.PathFound;
                    }
                    world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, false, _currentTick, supportSurface, currentHeading);
                    continue;
                }

                float facingError = CombatSystem.ShorterArcDelta(currentHeading, finalFacing);
                float absFacingError = MathF.Abs(facingError);

                if (canPivot)
                {
                    if (absFacingError <= _tuning.FinalFacingTolerance)
                    {
                        _unitHasFinalFacing[slot] = false;
                        _unitHasActiveRoutes[slot] = false;
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.PathFound;
                        }
                        world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, false, _currentTick, supportSurface, finalFacing);
                        continue;
                    }

                    float maxTurn = turnRateRad * dt;
                    turnStep = MathF.Min(absFacingError, maxTurn);
                    newHeading = CombatSystem.NormalizeYaw(currentHeading + MathF.Sign(facingError) * turnStep);
                    world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, true, _currentTick, supportSurface, newHeading);
                    continue;
                }
                else
                {
                    newHeading = currentHeading;
                    _unitHasFinalFacing[slot] = false;
                    _unitHasActiveRoutes[slot] = false;
                    _routeCounts[slot] = 0;
                    _routeIndices[slot] = 0;

                    if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                    {
                        _unitStatuses[slot] = absFacingError <= _tuning.FinalFacingTolerance
                            ? PathRequestStatus.PathFound
                            : PathRequestStatus.InvalidDestination;
                    }
                    world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, false, _currentTick, supportSurface, newHeading);
                    continue;
                }
            }

            int offset = slot * _tuning.MaxWaypointsPerRoute;
            int count = _routeCounts[slot];
            int idx = _routeIndices[slot];

            while (idx < count - 1)
            {
                float distSq = Vector2.DistanceSquared(currentPos, _routeWaypoints[offset + idx]);
                Vector2 nextWp = _routeWaypoints[offset + idx + 1];

                if (distSq <= 0.04f)
                {
                    if (_grid.IsSegmentClear(currentPos, nextWp, radius, capabilities, supportSurface))
                    {
                        idx++;
                        continue;
                    }
                    break;
                }

                float maxAdvanceDist = canPivot
                    ? MathF.Max(1.0f, v * dt * 1.5f)
                    : MathF.Max(MathF.Max(1.0f, minTurnRadius * 1.2f), v * dt * 1.5f);
                if (distSq <= maxAdvanceDist * maxAdvanceDist && _grid.IsSegmentClear(currentPos, nextWp, radius, capabilities, supportSurface))
                {
                    if (_unitTargetSurfaces[slot] != supportSurface && _grid.Bridges.Count > 0)
                    {
                        bool curWpBridge = false;
                        bool nextWpBridge = false;
                        for (int b = 0; b < _grid.Bridges.Count; b++)
                        {
                            var br = _grid.Bridges[b];
                            if (!_grid.IsBridgePassable(br.Id)) continue;
                            if (br.Contains(_routeWaypoints[offset + idx])) curWpBridge = true;
                            if (br.Contains(nextWp)) nextWpBridge = true;
                        }
                        if (curWpBridge != nextWpBridge)
                        {
                            break;
                        }
                    }

                    Vector2 seg = nextWp - _routeWaypoints[offset + idx];
                    float segLenSq = seg.LengthSquared();
                    if (segLenSq > 1e-4f)
                    {
                        Vector2 toPos = currentPos - _routeWaypoints[offset + idx];
                        if (Vector2.Dot(toPos, seg) > 0f)
                        {
                            idx++;
                            continue;
                        }
                    }
                }
                break;
            }
            _routeIndices[slot] = idx;

            if (_slotNextChunkCounts[slot] > 0)
            {
                bool canHandoff = false;
                if (idx >= count)
                {
                    canHandoff = true;
                }
                else if (idx == count - 1)
                {
                    Vector2 chunkEnd = _routeWaypoints[offset + count - 1];
                    float distToChunkEnd = Vector2.Distance(currentPos, chunkEnd);

                    if (distToChunkEnd <= MathF.Max(0.5f, v * dt * 2f))
                    {
                        canHandoff = true;
                    }
                    else
                    {
                        float maxAdvanceDist = canPivot
                            ? MathF.Max(1.0f, v * dt * 2f)
                            : MathF.Max(MathF.Max(1.0f, minTurnRadius * 1.2f), v * dt * 2f);

                        if (distToChunkEnd <= maxAdvanceDist)
                        {
                            int nextChunkCount = _slotNextChunkCounts[slot];
                            Vector2 nextWp = _slotNextChunkWaypoints[offset];
                            if (Vector2.DistanceSquared(chunkEnd, nextWp) < 0.01f && nextChunkCount > 1)
                            {
                                nextWp = _slotNextChunkWaypoints[offset + 1];
                            }

                            bool bridgeCheckPassed = true;
                            if (_unitTargetSurfaces[slot] != supportSurface && _grid.Bridges.Count > 0)
                            {
                                bool curWpBridge = false;
                                bool nextWpBridge = false;
                                for (int b = 0; b < _grid.Bridges.Count; b++)
                                {
                                    var br = _grid.Bridges[b];
                                    if (!_grid.IsBridgePassable(br.Id)) continue;
                                    if (br.Contains(chunkEnd)) curWpBridge = true;
                                    if (br.Contains(nextWp)) nextWpBridge = true;
                                }
                                if (curWpBridge != nextWpBridge)
                                {
                                    bridgeCheckPassed = false;
                                }
                            }

                            if (bridgeCheckPassed && _grid.IsSegmentClear(currentPos, nextWp, radius, capabilities, supportSurface))
                            {
                                Vector2 seg = nextWp - chunkEnd;
                                float segLenSq = seg.LengthSquared();
                                if (segLenSq > 1e-4f)
                                {
                                    Vector2 toPos = currentPos - chunkEnd;
                                    if (Vector2.Dot(toPos, seg) > 0f)
                                    {
                                        canHandoff = true;
                                    }
                                    else if (count >= 2)
                                    {
                                        Vector2 inSeg = chunkEnd - _routeWaypoints[offset + count - 2];
                                        if (inSeg.LengthSquared() > 1e-4f && Vector2.Dot(toPos, inSeg) > 0f)
                                        {
                                            canHandoff = true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                if (canHandoff)
                {
                    int nextCount = _slotNextChunkCounts[slot];
                    for (int w = 0; w < nextCount; w++)
                    {
                        _routeWaypoints[offset + w] = _slotNextChunkWaypoints[offset + w];
                    }
                    _routeCounts[slot] = nextCount;
                    _routeIndices[slot] = 0;
                    _slotNextChunkCounts[slot] = 0;
                    _unitChunkPending[slot] = false;
                    idx = 0;
                    count = nextCount;
                }
            }

            float sRem = 0f;
            if (idx < count)
            {
                sRem = Vector2.Distance(currentPos, _routeWaypoints[offset + idx]);
                for (int k = idx; k < count - 1; k++)
                {
                    sRem += Vector2.Distance(_routeWaypoints[offset + k], _routeWaypoints[offset + k + 1]);
                }
                sRem += Vector2.Distance(_routeWaypoints[offset + count - 1], finalTarget);

                if (canPivot)
                {
                    Vector2 toWp0 = _routeWaypoints[offset + idx] - currentPos;
                    float distWp0 = toWp0.Length();
                    Vector2 prevDir = distWp0 > 1e-4f ? toWp0 / distWp0 : Vector2.Zero;
                    float accumulatedDist = distWp0;

                    for (int k = idx; k < count - 1; k++)
                    {
                        Vector2 nextSeg = _routeWaypoints[offset + k + 1] - _routeWaypoints[offset + k];
                        float nextSegLen = nextSeg.Length();
                        if (nextSegLen > 1e-4f && prevDir != Vector2.Zero)
                        {
                            Vector2 nextDir = nextSeg / nextSegLen;
                            float dot = Vector2.Dot(prevDir, nextDir);
                            if (dot < 0.92f)
                            {
                                sRem = MathF.Min(sRem, accumulatedDist);
                                break;
                            }
                            prevDir = nextDir;
                        }
                        accumulatedDist += nextSegLen;
                    }
                }
            }
            else
            {
                Vector2 toFinal = finalTarget - currentPos;
                Vector2 forwardVector = new(-MathF.Sin(currentHeading), -MathF.Cos(currentHeading));
                Vector2 moveDirection = currentMode == MoveMode.Forward ? forwardVector : -forwardVector;
                if (Vector2.Dot(moveDirection, toFinal) < 0f)
                {
                    sRem = 0f;
                }
                else
                {
                    sRem = distToFinal;
                }
            }

            float maxCruiseSpeed = currentMode == MoveMode.Reverse ? maxReverseSpeed : maxForwardSpeed;
            float decelStep = deceleration * dt;
            float vStop;
            if (deceleration <= 0f)
            {
                vStop = maxCruiseSpeed;
            }
            else if (sRem <= 0f)
            {
                vStop = 0f;
            }
            else
            {
                float aDt2 = decelStep * dt;
                float disc = 1f + (8f * sRem / aDt2);
                int n = (int)MathF.Ceiling(0.5f * (-1f + MathF.Sqrt(disc)));
                if (n <= 1)
                {
                    vStop = sRem / dt;
                }
                else
                {
                    vStop = (sRem / (n * dt)) + 0.5f * (n - 1) * decelStep;
                }
            }

            float lookaheadDist = Math.Clamp(v * _tuning.LookaheadTime, _tuning.MinLookaheadDistance, _tuning.MaxLookaheadDistance);
            Vector2 lookaheadPoint = finalTarget;

            if (idx < count)
            {
                float distToFirst = Vector2.Distance(currentPos, _routeWaypoints[offset + idx]);
                if (lookaheadDist <= distToFirst && distToFirst > 1e-4f)
                {
                    lookaheadPoint = currentPos + (lookaheadDist / distToFirst) * (_routeWaypoints[offset + idx] - currentPos);
                }
                else
                {
                    float remDist = lookaheadDist - distToFirst;
                    bool pointFound = false;
                    for (int k = idx; k < count - 1; k++)
                    {
                        Vector2 segStart = _routeWaypoints[offset + k];
                        Vector2 segEnd = _routeWaypoints[offset + k + 1];

                        if (_unitTargetSurfaces[slot] != supportSurface && _grid.Bridges.Count > 0)
                        {
                            bool startOnBr = false;
                            bool endOnBr = false;
                            for (int b = 0; b < _grid.Bridges.Count; b++)
                            {
                                var br = _grid.Bridges[b];
                                if (!_grid.IsBridgePassable(br.Id)) continue;
                                if (br.Contains(segStart)) startOnBr = true;
                                if (br.Contains(segEnd)) endOnBr = true;
                            }
                            if (startOnBr != endOnBr && k == idx)
                            {
                                lookaheadPoint = segStart;
                                pointFound = true;
                                break;
                            }
                        }

                        float segLen = Vector2.Distance(segStart, segEnd);
                        if (remDist <= segLen && segLen > 1e-4f)
                        {
                            lookaheadPoint = segStart + (remDist / segLen) * (segEnd - segStart);
                            pointFound = true;
                            break;
                        }
                        remDist -= segLen;
                    }
                    if (!pointFound && _slotNextChunkCounts[slot] > 0)
                    {
                        int nextCount = _slotNextChunkCounts[slot];
                        Vector2 prevWp = _routeWaypoints[offset + count - 1];
                        for (int k = 0; k < nextCount; k++)
                        {
                            Vector2 segStart = prevWp;
                            Vector2 segEnd = _slotNextChunkWaypoints[offset + k];
                            prevWp = segEnd;

                            if (_unitTargetSurfaces[slot] != supportSurface && _grid.Bridges.Count > 0)
                            {
                                bool startOnBr = false;
                                bool endOnBr = false;
                                for (int b = 0; b < _grid.Bridges.Count; b++)
                                {
                                    var br = _grid.Bridges[b];
                                    if (br.Contains(segStart)) startOnBr = true;
                                    if (br.Contains(segEnd)) endOnBr = true;
                                }
                                if (startOnBr != endOnBr)
                                {
                                    lookaheadPoint = segStart;
                                    pointFound = true;
                                    break;
                                }
                            }

                            float segLen = Vector2.Distance(segStart, segEnd);
                            if (segLen > 1e-4f)
                            {
                                if (remDist <= segLen)
                                {
                                    lookaheadPoint = segStart + (remDist / segLen) * (segEnd - segStart);
                                    pointFound = true;
                                    break;
                                }
                                remDist -= segLen;
                            }
                        }
                    }
                    if (!pointFound)
                    {
                        float lastSegLen = Vector2.Distance(_routeWaypoints[offset + count - 1], finalTarget);
                        if (lastSegLen > 1e-4f && remDist <= lastSegLen)
                        {
                            lookaheadPoint = _routeWaypoints[offset + count - 1] + (remDist / lastSegLen) * (finalTarget - _routeWaypoints[offset + count - 1]);
                        }
                        else
                        {
                            lookaheadPoint = finalTarget;
                        }
                    }
                }
            }

            bool directLookaheadClear = _grid.IsSegmentClear(currentPos, lookaheadPoint, radius, capabilities, supportSurface);
            if (!directLookaheadClear && idx < count)
            {
                lookaheadPoint = _routeWaypoints[offset + idx];
                directLookaheadClear = _grid.IsSegmentClear(currentPos, lookaheadPoint, radius, capabilities, supportSurface);
            }

            Vector2 toLookahead = lookaheadPoint - currentPos;
            float lookaheadLen = toLookahead.Length();

            float desiredHeading;
            if (idx >= count && distToFinal <= 0.15f)
            {
                desiredHeading = currentHeading;
            }
            else if (lookaheadLen > 1e-4f)
            {
                desiredHeading = currentMode == MoveMode.Forward
                    ? MathF.Atan2(-toLookahead.X, -toLookahead.Y)
                    : MathF.Atan2(toLookahead.X, toLookahead.Y);
            }
            else
            {
                desiredHeading = currentHeading;
            }

            float headingError = CombatSystem.ShorterArcDelta(currentHeading, desiredHeading);
            float absHeadingError = MathF.Abs(headingError);

            float vTarget = MathF.Min(maxCruiseSpeed, vStop);


            bool blockedAheadByVehicle = false;
            bool blockedAheadByInfantry = false;
            if (effectiveColRadius > 0f)
            {
                // Phase 1 Corridor Lookahead for dynamic vehicle separation
                ReadOnlySpan<Vector2> corridorWaypoints = ReadOnlySpan<Vector2>.Empty;
                if (idx < count)
                {
                    int remainingWps = Math.Min(4, count - idx);
                    corridorWaypoints = new ReadOnlySpan<Vector2>(_routeWaypoints, offset + idx, remainingWps);
                }
                else
                {
                    _singleTargetArray[0] = finalTarget;
                    corridorWaypoints = _singleTargetArray;
                }

                Vector2 moveLookaheadDir = currentMode == MoveMode.Forward
                    ? new Vector2(-MathF.Sin(currentHeading), -MathF.Cos(currentHeading))
                    : new Vector2(MathF.Sin(currentHeading), MathF.Cos(currentHeading));

                float sFree = _separation.ComputeLookaheadClearance(
                    world,
                    _catalog,
                    i,
                    currentPos,
                    supportSurface,
                    effectiveColRadius,
                    vehicleHeight,
                    moveLookaheadDir,
                    corridorWaypoints,
                    v,
                    deceleration,
                    dt,
                    out int blockingUnitIdx,
                    out float blockingForwardSpeed,
                    out bool blockedByWreck,
                    out Vector2 blockingObstaclePos,
                    out float blockingObstacleRadius);

                if (sFree < float.MaxValue)
                {
                    float vSafe = VehicleSeparationSystem.ComputeBrakingCeiling(sFree, deceleration, dt);
                    vTarget = MathF.Min(vTarget, vSafe);
                    if (sFree <= 0.05f && vSafe <= 1e-4f)
                    {
                        vTarget = 0f;
                        blockedAheadByVehicle = true;
                    }
                }

                if (blockingUnitIdx >= 0 && effectiveColRadius > 0.5f)
                {
                    UnitState blocker = world.GetUnitAt(blockingUnitIdx);
                    if (blocker.Owner == unit.Owner &&
                        !world.IsContained(blocker.Id) &&
                        _catalog.TryGetProfile(blocker.Definition, out UnitMovementProfile blockerProf) &&
                        blockerProf.EffectiveCollisionRadius <= 0.5f)
                    {
                        blockedAheadByInfantry = true;
                        if (!blocker.Moving && !world.TryGetBoardingTarget(blocker.Id, out _))
                        {
                            TryMakeInfantryStepAside(world, unit, currentPos, moveLookaheadDir, effectiveColRadius, blocker, blockerProf);
                        }
                    }
                }

                if (_unitDetourCooldownTicks[slot] > 0)
                {
                    _unitDetourCooldownTicks[slot]--;
                }

                // Proactive local flow-around for infantry and ground vehicles encountering a stationary blocker or wreck:
                // steer smoothly around parked hulls/wrecks instead of stalling indefinitely, while preserving column
                // following behind moving vehicles, reverse-gear halts, and narrow-corridor WaitingForClearance.
                const float InfantryMaxCollisionRadius = 0.55f;
                bool isInfantry = effectiveColRadius <= InfantryMaxCollisionRadius;
                bool canAttemptVehicleBypass = !isInfantry &&
                    currentMode == MoveMode.Forward &&
                    !blockedAheadByInfantry &&
                    (blockedByWreck || _tuning.EnableVehicleStationaryBypass);

                if (isInfantry || canAttemptVehicleBypass)
                {
                    float triggerLookahead = isInfantry
                        ? 6.5f
                        : (!canPivot && minTurnRadius > 0f
                            ? MathF.Max(9.5f, minTurnRadius * 2.25f)
                            : 8.5f);

                    bool hasStationaryBlocker = false;
                    if (sFree <= triggerLookahead && blockingObstacleRadius > 0f)
                    {
                        if (blockedByWreck)
                        {
                            hasStationaryBlocker = true;
                        }
                        else if (blockingUnitIdx >= 0 && MathF.Abs(blockingForwardSpeed) <= 0.35f)
                        {
                            UnitState blocker = world.GetUnitAt(blockingUnitIdx);
                            bool isOwnBoardingTarget = world.TryGetBoardingTarget(unit.Id, out EntityId boardTarget) && boardTarget == blocker.Id;
                            bool blockerInTransit = !isInfantry && IsUnitActivelyTransit(blocker.Id);
                            if (!blocker.Moving && !blockerInTransit && !isOwnBoardingTarget && !world.IsContained(blocker.Id))
                            {
                                float goalSkipDist = isInfantry
                                    ? effectiveColRadius + blockingObstacleRadius + 0.35f
                                    : effectiveColRadius + blockingObstacleRadius + 2.5f;
                                if (Vector2.DistanceSquared(finalTarget, blockingObstaclePos) > goalSkipDist * goalSkipDist)
                                {
                                    hasStationaryBlocker = true;
                                }
                            }
                        }
                    }

                    if (hasStationaryBlocker)
                    {
                        _unitStationaryBlockTicks[slot]++;
                        int requiredWaitTicks = isInfantry || blockedByWreck
                            ? 1
                            : (!canPivot ? 2 : (sFree <= 0.5f ? 2 : 6));

                        if (_unitDetourCooldownTicks[slot] == 0 &&
                            _unitStationaryBlockTicks[slot] >= requiredWaitTicks &&
                            TryInsertStationaryBlockerDetour(
                                world,
                                i,
                                slot,
                                currentPos,
                                blockingObstaclePos,
                                blockingObstacleRadius,
                                radius,
                                effectiveColRadius,
                                vehicleHeight,
                                capabilities,
                                supportSurface,
                                canPivot,
                                minTurnRadius))
                        {
                            count = _routeCounts[slot];
                            Vector2 detourWp = _routeWaypoints[offset + idx];
                            Vector2 toDetour = detourWp - currentPos;
                            if (toDetour.LengthSquared() > 1e-4f)
                            {
                                desiredHeading = currentMode == MoveMode.Forward
                                    ? MathF.Atan2(-toDetour.X, -toDetour.Y)
                                    : MathF.Atan2(toDetour.X, toDetour.Y);
                                headingError = CombatSystem.ShorterArcDelta(currentHeading, desiredHeading);
                                absHeadingError = MathF.Abs(headingError);
                                vTarget = MathF.Min(maxCruiseSpeed, vStop);
                                blockedAheadByVehicle = false;
                            }
                        }
                    }
                    else
                    {
                        _unitStationaryBlockTicks[slot] = 0;
                    }
                }
            }

            if (canPivot)
            {
                if (v <= 1e-4f && absHeadingError > _tuning.PivotSteerAngleThreshold)
                {
                    vTarget = 0f;
                }
                else if (!directLookaheadClear && absHeadingError > 0.15f)
                {
                    vTarget = 0f;
                }
                else if (absHeadingError > 0.70f)
                {
                    vTarget = 0f;
                }
                else if (absHeadingError > 0.15f)
                {
                    float turnFactor = MathF.Max(0.25f, 1f - (absHeadingError / MathF.PI));
                    vTarget = MathF.Min(vTarget, maxCruiseSpeed * turnFactor);
                }
            }
            else
            {
                float turnFactor = MathF.Max(0.25f, 1f - (absHeadingError / MathF.PI));
                vTarget = MathF.Min(vTarget, maxCruiseSpeed * turnFactor);
                if (sRem > 1.0f)
                {
                    vTarget = MathF.Max(vTarget, MathF.Min(maxCruiseSpeed, 1.0f));
                }
            }

            if (acceleration <= 0f)
            {
                if (v < vTarget) v = vTarget;
            }
            else if (v < vTarget)
            {
                v = MathF.Min(vTarget, v + acceleration * dt);
            }

            if (deceleration <= 0f)
            {
                if (v > vTarget) v = vTarget;
            }
            else if (v > vTarget)
            {
                v = MathF.Max(vTarget, v - deceleration * dt);
            }

            float maxTurnRateThisTick;
            if (canPivot)
            {
                maxTurnRateThisTick = turnRateRad * dt;
            }
            else
            {
                if (v <= 1e-4f)
                {
                    maxTurnRateThisTick = 0f;
                }
                else
                {
                    float minRadius = MathF.Max(0.1f, minTurnRadius);
                    float radiusTurnRate = v / minRadius;
                    maxTurnRateThisTick = MathF.Min(turnRateRad, radiusTurnRate) * dt;
                }
            }

            turnStep = MathF.Min(absHeadingError, maxTurnRateThisTick);
            newHeading = CombatSystem.NormalizeYaw(currentHeading + MathF.Sign(headingError) * turnStep);

            Vector2 forwardUnit = new(-MathF.Sin(newHeading), -MathF.Cos(newHeading));
            moveDir = currentMode == MoveMode.Forward ? forwardUnit : -forwardUnit;
            float stepDist = v * dt;
            if (idx >= count && supportSurface == _unitTargetSurfaces[slot] && distToFinal <= stepDist && v <= maxDecelStep + 1e-4f)
            {
                stepDist = distToFinal;
                float minV = prevLinearSpeed - maxDecelStep;
                v = MathF.Max(minV, stepDist / dt);
            }

            step = moveDir * stepDist;

            _candidateDisplacements[i] = step;
            _candidateSpeeds[i] = v;
            _candidateHeadings[i] = newHeading;
            _candidateHeadingErrors[i] = headingError;
            _candidateModes[i] = currentMode;
            _candidateIndices[i] = idx;
            _candidateBlockedAhead[i] = blockedAheadByVehicle;
            _candidateBlockedAheadByInfantry[i] = blockedAheadByInfantry;
            _candidateSurfaces[i] = supportSurface;
            _candidateInitialDist[i] = stepDist;
            _candidateStage[i] = 3;
        }

        // Phase 2: Multi-vehicle displacement reconciliation
        _separation.ReconcileDisplacements(
            world,
            _catalog,
            _candidateDisplacements.AsSpan(0, unitCount),
            _candidateSpeeds.AsSpan(0, unitCount),
            dt);

        // Phase 3: Dynamic commitment of physical vehicle steps
        for (int i = 0; i < unitCount; i++)
        {
            if (_candidateStage[i] != 3) continue;

            UnitState unit = world.GetUnitAt(i);
            if (!TryGetSlot(unit.Id, out int slot)) continue;

            Vector2 step = _candidateDisplacements[i];
            float v = _candidateSpeeds[i];
            float newHeading = _candidateHeadings[i];
            MoveMode currentMode = _candidateModes[i];
            int idx = _candidateIndices[i];
            bool blockedAheadByVehicle = _candidateBlockedAhead[i];
            bool blockedAheadByInfantry = _candidateBlockedAheadByInfantry[i];
            uint supportSurface = _candidateSurfaces[i];
            float initialStepDist = _candidateInitialDist[i];
            float stepDist = step.Length();
            bool sweptClamped = (stepDist < initialStepDist - 1e-4f);

            float currentHeading = world.TryGetCombatState(unit.Id, out WorldState.CombatState cs) ? cs.HullHeading : 0f;
            float maxForwardSpeed = 6.0f;
            float maxReverseSpeed = 2.5f;
            float deceleration = 5.0f;
            float turnRateDeg = 45.0f;
            bool canPivot = true;
            float minTurnRadius = 0f;
            float radius = 1.0f;
            float effectiveColRadius = 1.0f;
            float vehicleHeight = 2.5f;
            TraversabilityCapabilities capabilities = TraversabilityCapabilities.DefaultVehicle;
            if (_catalog.TryGetProfile(unit.Definition, out UnitMovementProfile profile))
            {
                maxForwardSpeed = profile.Speed;
                maxReverseSpeed = profile.ReverseSpeed;
                deceleration = profile.Deceleration;
                turnRateDeg = profile.TurnRate;
                canPivot = profile.CanPivot;
                minTurnRadius = profile.MinTurnRadius;
                radius = profile.Radius;
                effectiveColRadius = profile.EffectiveCollisionRadius;
                vehicleHeight = profile.Height;
                capabilities = profile.Capabilities;
                if (profile.IsAmphibious && supportSurface == 0 &&
                    _grid.TerrainIndex.ContainsCapability(unit.Position, TraversabilityCapabilities.Water))
                {
                    maxForwardSpeed = MathF.Min(maxForwardSpeed, profile.WaterSpeed);
                    maxReverseSpeed = MathF.Min(maxReverseSpeed, MathF.Max(0.8f, profile.WaterSpeed * 0.55f));
                    turnRateDeg *= 0.72f;
                    deceleration = MathF.Max(deceleration, 4.5f);
                }
            }


            if (!canPivot)
            {
                if (stepDist <= 1e-6f)
                {
                    newHeading = currentHeading;
                    step = Vector2.Zero;
                    v = 0f;
                    stepDist = 0f;
                }
                else if (minTurnRadius > 0.05f)
                {
                    float minRadius = MathF.Max(0.1f, minTurnRadius);
                    float turnRateRadVal = turnRateDeg * (MathF.PI / 180f);
                    float maxTurnStep = MathF.Min(turnRateRadVal * dt, stepDist / minRadius);
                    float headingErr = _candidateHeadingErrors[i];
                    float absErr = MathF.Abs(headingErr);
                    float turn = MathF.Min(absErr, maxTurnStep);
                    newHeading = CombatSystem.NormalizeYaw(currentHeading + MathF.Sign(headingErr) * turn);

                    Vector2 forwardUnit = new(-MathF.Sin(newHeading), -MathF.Cos(newHeading));
                    Vector2 moveDir = currentMode == MoveMode.Forward ? forwardUnit : -forwardUnit;
                    step = moveDir * stepDist;
                }
            }

            float maxCruiseSpeed = currentMode == MoveMode.Reverse ? maxReverseSpeed : maxForwardSpeed;
            float turnRateRad = turnRateDeg * (MathF.PI / 180f);
            float maxTurnRateThisTick = canPivot ? turnRateRad * dt : (minTurnRadius > 0.05f && v > 1e-4f ? MathF.Min(turnRateRad, v / minTurnRadius) * dt : 0f);
            float maxDecelStep = (deceleration <= 0f ? 1000f : deceleration * dt);

            Vector2 currentPos = unit.Position;
            Vector2 finalTarget = _unitFinalTargets[slot];
            float distToFinal = Vector2.Distance(currentPos, finalTarget);
            bool hasFinalFacing = _unitHasFinalFacing[slot];
            int offset = slot * _tuning.MaxWaypointsPerRoute;
            int count = _routeCounts[slot];

            Vector2 nextPos = currentPos + step;

            if (step.LengthSquared() > 1e-8f)
            {
                if (_grid.IsSegmentClear(currentPos, nextPos, radius, capabilities, supportSurface))
                {
                    supportSurface = UpdateSupportSurface(currentPos, nextPos, capabilities, supportSurface, _unitTargetSurfaces[slot], _unitFinalTargets[slot]);
                    currentPos = nextPos;
                    if (idx < count)
                    {
                        float distToWp = Vector2.Distance(currentPos, _routeWaypoints[offset + idx]);
                        if (distToWp <= MathF.Max(0.2f, stepDist))
                        {
                            idx++;
                            _routeIndices[slot] = idx;
                        }
                    }
                }
                else if (canPivot)
                {
                    Vector2 targetWp = idx < count ? _routeWaypoints[offset + idx] : finalTarget;
                    Vector2 toWp = targetWp - currentPos;
                    float d = toWp.Length();

                    if (d > 1e-4f)
                    {
                        float desiredWpHeading = currentMode == MoveMode.Forward
                            ? MathF.Atan2(-toWp.X, -toWp.Y)
                            : MathF.Atan2(toWp.X, toWp.Y);
                        float wpHeadingError = CombatSystem.ShorterArcDelta(currentHeading, desiredWpHeading);
                        float absWpHeadingError = MathF.Abs(wpHeadingError);

                        float turnStepWp = MathF.Min(absWpHeadingError, maxTurnRateThisTick);
                        newHeading = CombatSystem.NormalizeYaw(currentHeading + MathF.Sign(wpHeadingError) * turnStepWp);
                        float remainingError = MathF.Abs(CombatSystem.ShorterArcDelta(newHeading, desiredWpHeading));

                        if (remainingError > _tuning.PivotSteerAngleThreshold)
                        {
                            v = 0f;
                        }
                        else
                        {
                            float remDist = stepDist;
                            while (remDist > 1e-4f && idx < count)
                            {
                                targetWp = _routeWaypoints[offset + idx];
                                toWp = targetWp - currentPos;
                                d = toWp.Length();
                                if (d <= 1e-4f)
                                {
                                    idx++;
                                    continue;
                                }

                                if (remDist < d)
                                {
                                    Vector2 subStep = toWp * (remDist / d);
                                    Vector2 subNext = currentPos + subStep;
                                    if (_grid.IsSegmentClear(currentPos, subNext, radius, capabilities, supportSurface))
                                    {
                                        supportSurface = UpdateSupportSurface(currentPos, subNext, capabilities, supportSurface, _unitTargetSurfaces[slot], _unitFinalTargets[slot]);
                                        currentPos = subNext;
                                    }
                                    remDist = 0f;
                                    break;
                                }
                                else
                                {
                                    if (_grid.IsSegmentClear(currentPos, targetWp, radius, capabilities, supportSurface))
                                    {
                                        supportSurface = UpdateSupportSurface(currentPos, targetWp, capabilities, supportSurface, _unitTargetSurfaces[slot], _unitFinalTargets[slot]);
                                        currentPos = targetWp;
                                        remDist -= d;
                                        idx++;
                                    }
                                    else
                                    {
                                        break;
                                    }
                                }
                            }
                            _routeIndices[slot] = idx;
                            if (remDist < stepDist)
                            {
                                v = (stepDist - remDist) / dt;
                            }
                            else
                            {
                                v = 0f;
                            }
                        }
                    }
                    else
                    {
                        v = 0f;
                    }
                }
                else
                {
                    v = 0f;
                    if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                    {
                        _unitStatuses[slot] = PathRequestStatus.NoPath;
                    }
                    _unitHasActiveRoutes[slot] = false;
                }
            }

            _unitLinearSpeed[slot] = v;

            bool isWaitingForClearance = (blockedAheadByVehicle || sweptClamped) && v <= 1e-4f && distToFinal > 0.15f;
            if (isWaitingForClearance)
            {
                // Fallback detour for units stopped at an angle or by swept clamping against a stationary unit or wreck
                bool isInfantryWait = effectiveColRadius <= 0.55f;
                bool canTryWaitDetour = isInfantryWait || (currentMode == MoveMode.Forward && !blockedAheadByInfantry);
                if (canTryWaitDetour && _unitDetourCooldownTicks[slot] == 0)
                {
                    Vector2 fwdLook = new(-MathF.Sin(newHeading), -MathF.Cos(newHeading));
                    float waitLookahead = isInfantryWait ? 4.5f : 6.5f;
                    if (_separation.TryFindBlockingStationaryUnit(
                        world,
                        _catalog,
                        i,
                        currentPos,
                        fwdLook,
                        supportSurface,
                        effectiveColRadius,
                        vehicleHeight,
                        maxLookahead: waitLookahead,
                        out int waitBlockerIdx,
                        out Vector2 blockerPos,
                        out float blockerColRadius,
                        out bool blockerIsWreck))
                    {
                        bool blockerInTransit = !isInfantryWait && !blockerIsWreck && waitBlockerIdx >= 0 &&
                            IsUnitActivelyTransit(world.GetUnitAt(waitBlockerIdx).Id);
                        bool allowBypass = isInfantryWait || blockerIsWreck || (_tuning.EnableVehicleStationaryBypass && !blockerInTransit);
                        float goalSkipDist = isInfantryWait
                            ? effectiveColRadius + blockerColRadius + 0.35f
                            : effectiveColRadius + blockerColRadius + 2.5f;
                        bool goalClearOfBlocker = Vector2.DistanceSquared(finalTarget, blockerPos) > goalSkipDist * goalSkipDist;

                        bool detourInserted = false;
                        if (allowBypass && goalClearOfBlocker)
                        {
                            detourInserted = TryInsertStationaryBlockerDetour(
                                world,
                                i,
                                slot,
                                currentPos,
                                blockerPos,
                                blockerColRadius,
                                radius,
                                effectiveColRadius,
                                vehicleHeight,
                                capabilities,
                                supportSurface,
                                canPivot,
                                minTurnRadius);
                        }

                        if (!detourInserted && isInfantryWait && distToFinal <= effectiveColRadius + blockerColRadius + 0.75f)
                        {
                            // If final destination itself sits inside the parked blocker, settle cleanly beside it
                            _unitClearanceWaitTicks[slot]++;
                            if (_unitClearanceWaitTicks[slot] >= 15)
                            {
                                _unitHasActiveRoutes[slot] = false;
                                _routeCounts[slot] = 0;
                                _routeIndices[slot] = 0;
                                _unitClearanceWaitTicks[slot] = 0;
                                if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                                {
                                    _unitStatuses[slot] = PathRequestStatus.PathFound;
                                }
                                world.UpdateUnitNavigation(unit.Id, currentPos, currentPos, false, _currentTick, supportSurface, newHeading);
                                continue;
                            }
                        }
                    }
                }

                if (blockedAheadByInfantry)
                {
                    _unitClearanceWaitTicks[slot]++;
                    if (_unitClearanceWaitTicks[slot] >= 80)
                    {
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.NoPath;
                        }
                        _unitHasActiveRoutes[slot] = false;
                        _unitClearanceWaitTicks[slot] = 0;
                        _unitLinearSpeed[slot] = 0f;
                        world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, false, _currentTick, supportSurface, newHeading);
                        continue;
                    }
                }
                else
                {
                    _unitClearanceWaitTicks[slot] = 0;
                }

                if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                {
                    _unitStatuses[slot] = PathRequestStatus.WaitingForClearance;
                }
                _separation.WaitingUnits++;
                world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, false, _currentTick, supportSurface, newHeading);
                continue;
            }
            else if (v > 1e-4f)
            {
                _unitClearanceWaitTicks[slot] = 0;
                if (_unitStatuses[slot] == PathRequestStatus.WaitingForClearance && _routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                {
                    _unitStatuses[slot] = PathRequestStatus.PathFound;
                }
            }

            bool inFinalManeuver = !canPivot && (idx >= count || (_unitHasFinalFacing[slot] && idx >= count - 1));
            if (inFinalManeuver)
            {
                if (v <= 1e-4f && distToFinal > 0.15f)
                {
                    if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                    {
                        _unitStatuses[slot] = PathRequestStatus.NoPath;
                    }
                    _unitHasActiveRoutes[slot] = false;
                    _routeCounts[slot] = 0;
                    _routeIndices[slot] = 0;
                    world.UpdateUnitNavigation(unit.Id, currentPos, currentPos, false, _currentTick, supportSurface, newHeading);
                    continue;
                }

                if (distToFinal < _unitBestFinalDist[slot] - 0.01f)
                {
                    _unitBestFinalDist[slot] = distToFinal;
                    _unitOrderExecutionTicks[slot] = 0;
                }
                else
                {
                    _unitOrderExecutionTicks[slot]++;
                    float circleTime = 2f * MathF.PI * MathF.Max(1f, minTurnRadius) / MathF.Max(0.5f, maxCruiseSpeed);
                    int maxStuckTicks = Math.Max(150, (int)MathF.Ceiling((circleTime + 2f) / dt));
                    if (_unitOrderExecutionTicks[slot] > maxStuckTicks)
                    {
                        if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                        {
                            _unitStatuses[slot] = PathRequestStatus.InvalidDestination;
                        }
                        _unitHasActiveRoutes[slot] = false;
                        _routeCounts[slot] = 0;
                        _routeIndices[slot] = 0;
                        world.UpdateUnitNavigation(unit.Id, currentPos, currentPos, v > 1e-4f, _currentTick, supportSurface, newHeading);
                        continue;
                    }
                }
            }
            else
            {
                _unitOrderExecutionTicks[slot] = 0;
                _unitBestFinalDist[slot] = float.MaxValue;
            }

            float distToFinalNow = Vector2.Distance(currentPos, finalTarget);
            bool reachedDestinationThisTick = canPivot && distToFinalNow <= 0.05f && v <= maxDecelStep + 1e-4f &&
                (supportSurface == _unitTargetSurfaces[slot]);
            if (reachedDestinationThisTick && !hasFinalFacing)
            {
                _unitHasActiveRoutes[slot] = false;
                _routeCounts[slot] = 0;
                _routeIndices[slot] = 0;
                if (_routeOrderGenerations[slot] == _unitOrderGenerations[slot])
                {
                    _unitStatuses[slot] = PathRequestStatus.PathFound;
                }
                world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, false, _currentTick, supportSurface, newHeading);
                continue;
            }

            bool reachedEndOfChunk = idx >= count;
            Vector2 chunkEnd = _routeWaypoints[offset + Math.Max(0, count - 1)];
            bool chunkReachesFinalTarget = Vector2.Distance(chunkEnd, finalTarget) <= 0.05f;

            if (!chunkReachesFinalTarget && !_unitChunkPending[slot] && _slotNextChunkCounts[slot] == 0 && (reachedEndOfChunk || idx >= Math.Max(0, count - _tuning.ChunkLookaheadWaypoints)))
            {
                EnqueueNextChunkRequest(slot, unit, radius, capabilities);
            }

            world.UpdateUnitNavigation(unit.Id, currentPos, finalTarget, true, _currentTick, supportSurface, newHeading);
        }
    }

    private void EnqueueNextChunkRequest(int slot, in UnitState unit, float radius, TraversabilityCapabilities capabilities)
    {
        if (_queueCount >= _requestQueue.Length) return;

        Vector2 chunkStart = _routeWaypoints[slot * _tuning.MaxWaypointsPerRoute + Math.Max(0, _routeCounts[slot] - 1)];
        Vector2 nextTarget = _unitFinalTargets[slot];
        uint targetSurface = _unitTargetSurfaces[slot];

        if (_slotGlobalPortalCounts[slot] > 0 && _slotGlobalPortalIndices[slot] < _slotGlobalPortalCounts[slot])
        {
            nextTarget = _slotGlobalPortals[slot * MaxGlobalPlanPortals + _slotGlobalPortalIndices[slot]];
            if (_grid.Bridges.Count > 0)
            {
                for (int b = 0; b < _grid.Bridges.Count; b++)
                {
                    BridgeStructure br = _grid.Bridges[b];
                    if (!_grid.IsBridgePassable(br.Id)) continue;
                    if (br.Contains(nextTarget))
                    {
                        targetSurface = (uint)br.Id.Value;
                        break;
                    }
                }
            }
        }

        uint orderGen = _unitOrderGenerations[slot];
        _unitChunkPending[slot] = true;

        _requestQueue[_queueTail] = new PathRequest(
            unit.Owner, unit.Id, chunkStart, nextTarget, radius, orderGen, IsChunkContinuation: true, Capabilities: capabilities, TargetSurface: targetSurface);
        _queueTail = (_queueTail + 1) % _requestQueue.Length;
        _queueCount++;
    }

    private void TryMakeInfantryStepAside(
        WorldState world,
        UnitState vehicle,
        Vector2 vehiclePos,
        Vector2 vehicleDir,
        float vehicleCollisionRadius,
        UnitState infantry,
        UnitMovementProfile infantryProf)
    {
        if (!GetOrCreateSlot(infantry.Id, out int slot) || _unitHasActiveRoutes[slot])
            return;

        Vector2 perp = new(-vehicleDir.Y, vehicleDir.X);
        Vector2 toInfantry = infantry.Position - vehiclePos;
        float lateral = Vector2.Dot(toInfantry, perp);
        if (lateral < 0f)
        {
            perp = -perp;
        }

        float clearDistance = vehicleCollisionRadius + infantryProf.EffectiveCollisionRadius + 0.8f;
        float neededShift = MathF.Max(1.2f, clearDistance - MathF.Abs(lateral));

        Vector2 candidate1 = infantry.Position + perp * neededShift;
        if (_grid.Evaluator.IsPointClear(candidate1, infantryProf.Radius, infantryProf.Capabilities, infantry.SupportSurface))
        {
            MoveCommand stepCmd = new(
                Sequence: checked(++_unitOrderSequences[slot]),
                ClientTick: _currentTick,
                Unit: infantry.Id,
                Target: candidate1,
                TargetSurface: infantry.SupportSurface);
            EnqueueCommand(infantry.Owner, stepCmd, world);
            return;
        }

        float neededShiftOpposite = MathF.Abs(lateral) + clearDistance;
        Vector2 candidate2 = infantry.Position - perp * neededShiftOpposite;
        if (_grid.Evaluator.IsPointClear(candidate2, infantryProf.Radius, infantryProf.Capabilities, infantry.SupportSurface))
        {
            MoveCommand stepCmd = new(
                Sequence: checked(++_unitOrderSequences[slot]),
                ClientTick: _currentTick,
                Unit: infantry.Id,
                Target: candidate2,
                TargetSurface: infantry.SupportSurface);
            EnqueueCommand(infantry.Owner, stepCmd, world);
        }
    }

    private bool IsUnitActivelyTransit(EntityId unitId)
    {
        if (!TryGetSlot(unitId, out int bSlot))
            return false;

        PathRequestStatus status = _unitStatuses[bSlot];
        if (status == PathRequestStatus.Pending || status == PathRequestStatus.Searching)
            return true;

        return _unitHasActiveRoutes[bSlot] && status != PathRequestStatus.WaitingForClearance;
    }

    /// <summary>
    /// Inserts 1-2 deterministic local detour waypoints around a stationary blocking unit or wreck
    /// so infantry and ground vehicles flow smoothly around parked hulls/wrecks without stalling.
    /// Strictly zero heap allocations.
    /// </summary>
    private bool TryInsertStationaryBlockerDetour(
        WorldState world,
        int unitIndex,
        int slot,
        Vector2 currentPos,
        Vector2 blockerPos,
        float blockerColRadius,
        float navRadius,
        float selfColRadius,
        float selfHeight,
        TraversabilityCapabilities capabilities,
        uint supportSurface,
        bool canPivot = true,
        float minTurnRadius = 0f)
    {
        int count = _routeCounts[slot];
        int idx = _routeIndices[slot];
        if (count <= 0 || idx >= count || count + 2 > _tuning.MaxWaypointsPerRoute)
            return false;

        Vector2 finalTarget = _unitFinalTargets[slot];
        float minGoalClearance = selfColRadius + blockerColRadius + 0.35f;
        if (Vector2.DistanceSquared(finalTarget, blockerPos) <= minGoalClearance * minGoalClearance)
            return false;

        Vector2 toBlocker = blockerPos - currentPos;
        float distToBlocker = toBlocker.Length();
        Vector2 fwd = distToBlocker > 1e-4f
            ? toBlocker / distToBlocker
            : Vector2.Normalize(_routeWaypoints[slot * _tuning.MaxWaypointsPerRoute + idx] - currentPos);
        if (!float.IsFinite(fwd.X) || !float.IsFinite(fwd.Y) || fwd.LengthSquared() < 0.5f)
            return false;

        Vector2 right = new(-fwd.Y, fwd.X);

        // Prefer the side the unit is already offset toward relative to the goal line;
        // for infantry tie-break by EntityId parity so squads split both flanks, while vehicles
        // default to passing right so head-on vehicles peel to opposite flanks cleanly.
        Vector2 goalVec = finalTarget - currentPos;
        float goalLen = goalVec.Length();
        float lateralBias = 0f;
        if (goalLen > 1e-3f)
        {
            Vector2 goalRight = new(-goalVec.Y / goalLen, goalVec.X / goalLen);
            lateralBias = Vector2.Dot(currentPos - blockerPos, goalRight);
        }

        bool isInfantry = selfColRadius <= 0.55f;
        UnitState unit = world.GetUnitAt(unitIndex);
        float preferredSign = MathF.Abs(lateralBias) > 0.20f
            ? (lateralBias >= 0f ? 1f : -1f)
            : (isInfantry ? ((unit.Id.Value & 1u) == 0u ? 1f : -1f) : 1f);

        // Clearance must exceed separation lateral margin (0.5m) + separation buffer (1.0m)
        // so the detour arc never re-triggers LookaheadClearance braking against the parked hull.
        float baseLateral = selfColRadius + blockerColRadius + (isInfantry ? 2.0f : 2.3f);
        float desiredBack = isInfantry
            ? MathF.Min(blockerColRadius * 0.45f, 1.5f)
            : (!canPivot && minTurnRadius > 0f
                ? MathF.Max(blockerColRadius * 0.8f, minTurnRadius * 0.75f)
                : MathF.Max(2.0f, selfColRadius * 0.7f + blockerColRadius * 0.45f));
        float entryBackOffset = (!isInfantry && distToBlocker < selfColRadius + blockerColRadius + 3.5f)
            ? MathF.Max(desiredBack, distToBlocker * 0.75f)
            : MathF.Min(distToBlocker * 0.65f, desiredBack);
        float pastAdvance = selfColRadius + blockerColRadius + (isInfantry
            ? 2.0f
            : (!canPivot && minTurnRadius > 0f ? MathF.Max(2.5f, minTurnRadius * 0.5f) : 2.3f));
        float segmentMargin = isInfantry ? 0.65f : 0.75f;

        for (int m = 0; m < 4; m++)
        {
            float mult = m switch
            {
                0 => 1.0f,
                1 => 1.55f,
                2 => 2.25f,
                _ => 3.10f
            };
            float lateral = baseLateral * mult;

            for (int sidePass = 0; sidePass < 2; sidePass++)
            {
                float sideSign = sidePass == 0 ? preferredSign : -preferredSign;
                Vector2 entryPt = blockerPos - fwd * entryBackOffset + right * (sideSign * lateral);

                if (!_grid.IsPointClear(entryPt, navRadius, capabilities, supportSurface))
                    continue;
                if (!_grid.IsSegmentClear(currentPos, entryPt, navRadius, capabilities, supportSurface))
                    continue;
                if (!_separation.IsSegmentClearOfUnits(world, _catalog, unitIndex, currentPos, entryPt, supportSurface, selfColRadius, selfHeight, extraMargin: segmentMargin))
                    continue;

                Vector2 exitPt = blockerPos + fwd * pastAdvance + right * (sideSign * lateral);
                bool includeExit =
                    Vector2.DistanceSquared(exitPt, finalTarget) < Vector2.DistanceSquared(entryPt, finalTarget) &&
                    Vector2.DistanceSquared(exitPt, finalTarget) > 1.0f &&
                    _grid.IsPointClear(exitPt, navRadius, capabilities, supportSurface) &&
                    _grid.IsSegmentClear(entryPt, exitPt, navRadius, capabilities, supportSurface) &&
                    _separation.IsSegmentClearOfUnits(world, _catalog, unitIndex, entryPt, exitPt, supportSurface, selfColRadius, selfHeight, extraMargin: segmentMargin);

                int insertCount = includeExit ? 2 : 1;
                Vector2 anchorPt = includeExit ? exitPt : entryPt;
                int offset = slot * _tuning.MaxWaypointsPerRoute;

                // Prune obsolete intermediate waypoints that now lie behind the detour anchor
                // (or inside the blocker's clearance radius) as long as the segment to the next
                // waypoint remains clear of static geometry. Never prune the final chunk waypoint.
                int resumeIdx = idx;
                float minWpClearSq = (selfColRadius + blockerColRadius + 1.0f) * (selfColRadius + blockerColRadius + 1.0f);
                while (resumeIdx < count - 1)
                {
                    Vector2 wp = _routeWaypoints[offset + resumeIdx];
                    bool behindAnchor = Vector2.Dot(wp - anchorPt, fwd) <= 0.5f;
                    bool insideBlocker = Vector2.DistanceSquared(wp, blockerPos) < minWpClearSq;
                    if (!behindAnchor && !insideBlocker)
                        break;

                    Vector2 nextWp = _routeWaypoints[offset + resumeIdx + 1];
                    if (!_grid.IsSegmentClear(anchorPt, nextWp, navRadius, capabilities, supportSurface))
                        break;

                    resumeIdx++;
                }

                int tailCount = count - resumeIdx;
                int newCount = idx + insertCount + tailCount;
                if (newCount > _tuning.MaxWaypointsPerRoute)
                    continue;

                int shift = (idx + insertCount) - resumeIdx;
                if (shift > 0)
                {
                    for (int w = count - 1; w >= resumeIdx; w--)
                    {
                        _routeWaypoints[offset + w + shift] = _routeWaypoints[offset + w];
                    }
                }
                else if (shift < 0)
                {
                    for (int w = resumeIdx; w < count; w++)
                    {
                        _routeWaypoints[offset + w + shift] = _routeWaypoints[offset + w];
                    }
                }

                _routeWaypoints[offset + idx] = entryPt;
                if (includeExit)
                {
                    _routeWaypoints[offset + idx + 1] = exitPt;
                }
                _routeCounts[slot] = newCount;
                _unitDetourCooldownTicks[slot] = isInfantry ? 14 : 18;
                _unitStationaryBlockTicks[slot] = 0;
                StationaryDetoursInserted++;
                return true;
            }
        }

        _unitDetourCooldownTicks[slot] = 10;
        return false;
    }

    // Local window coordinate calculations
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsInLocalBounds(int col, int row) =>
        (uint)col < (uint)_localWinCols && (uint)row < (uint)_localWinRows;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ToNode(int cell, uint surface) => surface > 0 ? _layerCapacity + cell : cell;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int NodeToCell(int node) => node == _virtualGoalCell ? node : (node >= _layerCapacity ? node - _layerCapacity : node);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Vector2 LocalCellCenter(int col, int row) =>
        new(_localWinMinX + (col + 0.5f) * _grid.CellSize, _localWinMinZ + (row + 0.5f) * _grid.CellSize);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (int Col, int Row) LocalWorldToCell(Vector2 pos)
    {
        int col = Math.Clamp((int)((pos.X - _localWinMinX) / _grid.CellSize), 0, _localWinCols - 1);
        int row = Math.Clamp((int)((pos.Y - _localWinMinZ) / _grid.CellSize), 0, _localWinRows - 1);
        return (col, row);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float GetLocalCellClearance(int col, int row, uint surface = 0)
    {
        if (!IsInLocalBounds(col, row)) return 0f;
        if (surface > 0 && _grid.TryGetBridge(new StructureId((int)surface), out BridgeStructure bridge))
        {
            Vector2 p = LocalCellCenter(col, row);
            if (bridge.Contains(p))
            {
                return bridge.GetSideClearance(p);
            }
            return 0f;
        }
        if (_grid.IsFlatGrid)
        {
            if (_grid.TerrainObstacles.Count == 0 && _grid.Bridges.Count == 0)
            {
                (int gCol, int gRow) = _grid.WorldToCell(LocalCellCenter(col, row));
                return _grid.GetCellClearance(gCol, gRow);
            }
            return _grid.ComputePointClearance(LocalCellCenter(col, row), _activeRequest.Capabilities, surface);
        }
        return _localClearance[row * _localWinCols + col];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsLocalCellPassable(int col, int row, float radius, uint surface = 0) =>
        GetLocalCellClearance(col, row, surface) >= radius;

    // Indexed min-heap operations
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsInHeap(int cell) =>
        _heapGen[cell] == _searchGeneration && _heapPosition[cell] >= 0;

    private void HeapPush(int cell)
    {
        int i = _heapCount++;
        _heap[i] = cell;
        _heapPosition[cell] = i;
        _heapGen[cell] = _searchGeneration;
        BubbleUp(i);
    }

    private void HeapDecreaseKey(int cell)
    {
        if (IsInHeap(cell))
        {
            BubbleUp(_heapPosition[cell]);
        }
    }

    private int HeapPop()
    {
        int result = _heap[0];
        _heapPosition[result] = -1;
        _heapCount--;
        if (_heapCount > 0)
        {
            _heap[0] = _heap[_heapCount];
            _heapPosition[_heap[0]] = 0;
            BubbleDown(0);
        }
        return result;
    }

    private void BubbleUp(int i)
    {
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            if (ComesBefore(_heap[i], _heap[parent]))
            {
                SwapHeap(i, parent);
                i = parent;
            }
            else break;
        }
    }

    private void BubbleDown(int i)
    {
        while (true)
        {
            int left = (i << 1) + 1;
            int right = left + 1;
            if (left >= _heapCount) break;
            int best = left;
            if (right < _heapCount && ComesBefore(_heap[right], _heap[left]))
                best = right;
            if (ComesBefore(_heap[best], _heap[i]))
            {
                SwapHeap(i, best);
                i = best;
            }
            else break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SwapHeap(int i, int j)
    {
        int cellI = _heap[i];
        int cellJ = _heap[j];
        _heap[i] = cellJ;
        _heap[j] = cellI;
        _heapPosition[cellI] = j;
        _heapPosition[cellJ] = i;
    }

    private bool ComesBefore(int cellA, int cellB)
    {
        float fA = _gScore[cellA] + Heuristic(cellA);
        float fB = _gScore[cellB] + Heuristic(cellB);
        if (MathF.Abs(fA - fB) > 1e-4f) return fA < fB;

        float gA = _gScore[cellA];
        float gB = _gScore[cellB];
        if (MathF.Abs(gA - gB) > 1e-4f) return gA > gB;

        return cellA < cellB;
    }

    private float Heuristic(int node)
    {
        if (node == _virtualGoalCell) return 0f;
        int cell = NodeToCell(node);
        int col = cell % _localWinCols;
        int row = cell / _localWinCols;
        return Vector2.Distance(LocalCellCenter(col, row), _activeRequest.Target);
    }
}
