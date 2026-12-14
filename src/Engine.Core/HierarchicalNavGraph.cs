using System.Numerics;
using System.Runtime.CompilerServices;

namespace DeadGround.Engine;

/// <summary>
/// Server-authoritative Region-Portal Graph representing high-level spatial connectivity across large maps.
/// Partitions static geometry into sectors with border portals and intra-sector connected components.
/// Provides time-sliced, allocation-free global A* search with bounded work per tick.
/// </summary>
public sealed class HierarchicalNavGraph
{
    private readonly NavigationBuildLimits _buildLimits;
    private readonly record struct Portal(Vector2 Position, float Clearance, int SectorA, int SectorB);

    private static readonly (int dr, int dc)[] s_cardinalNeighbors = [(-1, 0), (1, 0), (0, -1), (0, 1)];

    private readonly NavigationGrid _grid;
    private readonly float _sectorSize;
    private readonly float _cellSize;
    private readonly int _sectorCols;
    private readonly int _sectorRows;
    private readonly int _totalSectors;

    public MovementClass MovementClass { get; }
    public TraversabilityCapabilities Capabilities { get; }
    public float ClassRadius { get; }

    // Portal data
    private Vector2[] _portalPositions = null!;
    private float[] _portalClearances = null!;
    private int[] _portalSectorA = null!;
    private int[] _portalSectorB = null!;
    private int[] _portalCompA = null!;
    private int[] _portalCompB = null!;
    private bool[] _portalIsDynamicBridge = null!;
    private int _portalCount;

    // Per-sector portal indices (CSR format, no fixed cap)
    private int[] _sectorPortalOffsets = null!;
    private int[] _sectorPortalCounts = null!;
    private int[] _sectorPortalList = null!;

    // Intra-sector edges connecting portals sharing the same connected component
    public readonly record struct IntraEdge(int TargetPortal, float Cost, float BottleneckClearance);
    private IntraEdge[] _intraEdges = null!;
    private int[] _portalEdgeOffsets = null!;
    private int[] _portalEdgeCounts = null!;

    // Per-sector local component maps for fast sector component query
    // Only obstacle-adjacent sectors have stored cells. Offset -1 means implicit open terrain.
    private readonly int[] _sectorCellsOffset;
    private readonly int[] _sectorGridCols;
    private readonly int[] _sectorGridRows;
    private ushort[] _sectorComponentGrid;
    private ushort[]?[]? _dynamicSectorGrids;
    // Prefix sums index each (sector, local component) into its load-time global connectivity label.
    private readonly int[] _sectorRegionOffsets;
    private readonly int[] _sectorRegionCounts;
    private int[] _globalRegionIds = null!;

    // Preallocated Global A* scratch buffers
    private int _virtualStartNode;
    private int _virtualGoalNode;
    private int _totalGraphNodes;

    private int[] _heap = null!;
    private int _heapCount;
    private int[] _heapPosition = null!;
    private uint[] _heapGen = null!;
    private float[] _gScore = null!;
    private int[] _cameFrom = null!;
    private uint[] _searchGen = null!;
    private uint[] _closedGen = null!;
    private int[] _portalTraceBuffer = null!;
    private uint _globalSearchGeneration;

    // In-flight resumable global search state
    private bool _hasActiveGlobalSearch;
    private Vector2 _activeStart;
    private Vector2 _activeTarget;
    private float _activeRadius;
    private uint _activeStartSupportSurface;
    private uint _activeTargetSupportSurface;
    private int _activeTotalExpansions;
    private readonly bool[] _sectorHasBridges;

    public int SectorCols => _sectorCols;
    public int SectorRows => _sectorRows;
    public int TotalSectors => _totalSectors;
    public float SectorSize => _sectorSize;
    public int PortalCount => _portalCount;
    public int DetailedSectorCount { get; private set; }
    public int DetailedCellCount => _sectorComponentGrid.Length;
    public int IntraEdgeCount => _intraEdges.Length;
    public int GlobalSearchesStarted { get; private set; }
    // Array payload only, excluding object headers and load-time temporary collections.
    public long EstimatedMemoryBytes =>
        (long)_portalPositions.Length * 8 + (long)_portalClearances.Length * 4 +
        (long)(_portalSectorA.Length + _portalSectorB.Length + _portalCompA.Length + _portalCompB.Length) * 4 +
        (long)(_sectorPortalOffsets.Length + _sectorPortalCounts.Length + _sectorPortalList.Length) * 4 +
        (long)_intraEdges.Length * Unsafe.SizeOf<IntraEdge>() +
        (long)(_portalEdgeOffsets.Length + _portalEdgeCounts.Length) * 4 +
        (long)(_sectorCellsOffset.Length + _sectorGridCols.Length + _sectorGridRows.Length) * 4 +
        (long)_sectorComponentGrid.Length * 2 + (long)(_sectorRegionOffsets.Length + _globalRegionIds.Length) * 4 +
        (long)_totalGraphNodes * 28 + (long)_portalTraceBuffer.Length * 4 + (long)_sectorHasBridges.Length;
    public bool HasActiveGlobalSearch => _hasActiveGlobalSearch;

    public HierarchicalNavGraph(
        NavigationGrid grid,
        float sectorSize = NavigationTuning.DefaultSectorSize,
        float cellSize = NavigationTuning.DefaultCellSize,
        NavigationBuildLimits? buildLimits = null)
        : this(grid, MovementClass.Tracked, TraversabilityCapabilities.DefaultVehicle, sectorSize, cellSize, buildLimits)
    {
    }

    public HierarchicalNavGraph(
        NavigationGrid grid,
        MovementClass movementClass,
        float sectorSize = NavigationTuning.DefaultSectorSize,
        float cellSize = NavigationTuning.DefaultCellSize,
        NavigationBuildLimits? buildLimits = null)
        : this(grid, movementClass, TraversabilityCapabilities.DefaultVehicle, sectorSize, cellSize, buildLimits)
    {
    }

    public HierarchicalNavGraph(
        NavigationGrid grid,
        MovementClass movementClass,
        TraversabilityCapabilities capabilities,
        float sectorSize = NavigationTuning.DefaultSectorSize,
        float cellSize = NavigationTuning.DefaultCellSize,
        NavigationBuildLimits? buildLimits = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        _buildLimits = buildLimits ?? new NavigationBuildLimits();
        _buildLimits.Validate();
        if (!float.IsFinite(sectorSize) || sectorSize < 10f)
            throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be finite and at least 10 m.");
        if (!float.IsFinite(cellSize) || cellSize < 0.1f)
            throw new ArgumentOutOfRangeException(nameof(cellSize), "Cell size must be finite and at least 0.1 m.");
        _buildLimits.CheckSectors(grid.MapWidth, grid.MapDepth, sectorSize);
        _grid = grid;
        MovementClass = movementClass;
        Capabilities = capabilities;
        ClassRadius = movementClass.GetClearanceRadius();
        _sectorSize = MathF.Max(10f, sectorSize);
        _cellSize = MathF.Max(0.1f, cellSize);

        _sectorCols = Math.Max(1, (int)MathF.Ceiling(grid.MapWidth / _sectorSize));
        _sectorRows = Math.Max(1, (int)MathF.Ceiling(grid.MapDepth / _sectorSize));
        _totalSectors = _sectorCols * _sectorRows;

        _sectorPortalOffsets = new int[_totalSectors];
        _sectorPortalCounts = new int[_totalSectors];
        _sectorPortalList = [];
        _intraEdges = [];

        _sectorCellsOffset = new int[_totalSectors];
        _sectorGridCols = new int[_totalSectors];
        _sectorGridRows = new int[_totalSectors];
        _sectorRegionOffsets = new int[_totalSectors + 1];
        _sectorRegionCounts = new int[_totalSectors];
        _sectorHasBridges = new bool[_totalSectors];

        // Sizing sector component grids
        int totalSectorCells = 0;
        for (int s = 0; s < _totalSectors; s++)
        {
            var bounds = GetSectorBounds(s);
            int cols = Math.Max(1, (int)MathF.Ceiling((bounds.MaxX - bounds.MinX) / _cellSize));
            int rows = Math.Max(1, (int)MathF.Ceiling((bounds.MaxZ - bounds.MinZ) / _cellSize));
            int cellCount = cols * rows;
            bool hasBridgesInSector = (Capabilities & TraversabilityCapabilities.Bridge) != 0 &&
                                      _grid.Bridges.Count > 0 &&
                                      _grid.HasBridgesInBox(bounds.MinX, bounds.MinZ, bounds.MaxX, bounds.MaxZ);
            _sectorHasBridges[s] = hasBridgesInSector;
            bool needsDetail = _grid.HasObstaclesInBox(bounds.MinX - ClassRadius, bounds.MinZ - ClassRadius,
                bounds.MaxX + ClassRadius, bounds.MaxZ + ClassRadius) ||
                _grid.HasTerrainObstaclesInBox(bounds.MinX - ClassRadius, bounds.MinZ - ClassRadius,
                bounds.MaxX + ClassRadius, bounds.MaxZ + ClassRadius, Capabilities) ||
                hasBridgesInSector;
            _sectorCellsOffset[s] = needsDetail ? totalSectorCells : -1;
            _sectorGridCols[s] = cols;
            _sectorGridRows[s] = rows;
            if (needsDetail)
            {
                long sectorCellPayload = hasBridgesInSector ? (long)cellCount * 2 : (long)cellCount;
                long required = (long)totalSectorCells + sectorCellPayload;
                if (required > _buildLimits.MaxDetailedCells)
                    throw new InvalidOperationException($"Navigation detailed-cell budget exceeded for {MovementClass}: {required}, limit {_buildLimits.MaxDetailedCells}.");
                totalSectorCells = (int)required;
                DetailedSectorCount++;
            }
        }
        _sectorComponentGrid = new ushort[totalSectorCells];

        BuildConnectivityGraph(bridgeSectorsOnly: false);
    }

    public void RebuildAfterBridgeChange(BridgeStructure changedBridge, bool isAddition = false)
    {
        if ((Capabilities & TraversabilityCapabilities.Bridge) == 0)
            return;

        _hasActiveGlobalSearch = false;
        _heapCount = 0;
        _globalSearchGeneration++;

        if (isAddition)
        {
            EnsureBridgeSectorLayers(changedBridge);
            EnsureDynamicBridgeBoundaryPortals(changedBridge);
        }
        else
        {
            PruneDynamicBridgeBoundaryPortals(changedBridge);
        }

        // Fast incremental rebuild: only re-flood the 1-2 sectors overlapping the changed bridge,
        // then re-bind existing portal components, intra-sector edges, and union-find regions
        // without scanning all 180 map boundaries in DiscoverPortals (cuts rebuild from ~1.5s to <5ms).
        BuildSectorComponents(changedBridge);
        AssignPortalComponents();
        BuildIntraSectorEdges();
        _globalRegionIds = BuildGlobalConnectivity();
    }

    private void EnsureBridgeSectorLayers(BridgeStructure bridge)
    {
        for (int s = 0; s < _totalSectors; s++)
        {
            if (_sectorHasBridges[s]) continue;
            var bnd = GetSectorBounds(s);
            if (!(bridge.MaxX + 8f >= bnd.MinX && bridge.MinX - 8f <= bnd.MaxX &&
                  bridge.MaxZ + 8f >= bnd.MinZ && bridge.MinZ - 8f <= bnd.MaxZ))
                continue;

            int cellPayload = _sectorGridCols[s] * _sectorGridRows[s] * 2;
            _dynamicSectorGrids ??= new ushort[_totalSectors][];
            _dynamicSectorGrids[s] = new ushort[cellPayload];
            if (_sectorCellsOffset[s] < 0)
            {
                _sectorCellsOffset[s] = 0;
                DetailedSectorCount++;
            }
            _sectorHasBridges[s] = true;
        }
    }

    private void EnsureDynamicBridgeBoundaryPortals(BridgeStructure bridge)
    {
        List<Portal>? addedPortals = null;
        float clearance = MathF.Max(ClassRadius, bridge.Width * 0.5f);

        void TryAddBridgePortal(Vector2 pt, int sA, int sB)
        {
            if ((uint)sA >= (uint)_totalSectors || (uint)sB >= (uint)_totalSectors || sA == sB)
                return;
            for (int p = 0; p < _portalCount; p++)
            {
                bool samePair = (_portalSectorA[p] == sA && _portalSectorB[p] == sB) ||
                                (_portalSectorA[p] == sB && _portalSectorB[p] == sA);
                if (samePair && Vector2.DistanceSquared(_portalPositions[p], pt) <= 9.0f)
                    return;
            }
            addedPortals ??= new List<Portal>(2);
            addedPortals.Add(new Portal(pt, clearance, sA, sB));
        }

        // Check vertical sector boundaries crossed by the bridge centerline
        float dx = bridge.End.X - bridge.Start.X;
        if (MathF.Abs(dx) > 1e-3f)
        {
            int minSx = Math.Clamp((int)(MathF.Min(bridge.Start.X, bridge.End.X) / _sectorSize), 0, _sectorCols - 1);
            int maxSx = Math.Clamp((int)(MathF.Max(bridge.Start.X, bridge.End.X) / _sectorSize), 0, _sectorCols - 1);
            for (int sx = minSx; sx < maxSx; sx++)
            {
                float xBorder = (sx + 1) * _sectorSize;
                float t = (xBorder - bridge.Start.X) / dx;
                if (t > 0.01f && t < 0.99f)
                {
                    float zCross = bridge.Start.Y + t * (bridge.End.Y - bridge.Start.Y);
                    int sy = Math.Clamp((int)(zCross / _sectorSize), 0, _sectorRows - 1);
                    TryAddBridgePortal(new Vector2(xBorder, zCross), sy * _sectorCols + sx, sy * _sectorCols + (sx + 1));
                }
            }
        }

        // Check horizontal sector boundaries crossed by the bridge centerline
        float dz = bridge.End.Y - bridge.Start.Y;
        if (MathF.Abs(dz) > 1e-3f)
        {
            int minSy = Math.Clamp((int)(MathF.Min(bridge.Start.Y, bridge.End.Y) / _sectorSize), 0, _sectorRows - 1);
            int maxSy = Math.Clamp((int)(MathF.Max(bridge.Start.Y, bridge.End.Y) / _sectorSize), 0, _sectorRows - 1);
            for (int sy = minSy; sy < maxSy; sy++)
            {
                float zBorder = (sy + 1) * _sectorSize;
                float t = (zBorder - bridge.Start.Y) / dz;
                if (t > 0.01f && t < 0.99f)
                {
                    float xCross = bridge.Start.X + t * (bridge.End.X - bridge.Start.X);
                    int sx = Math.Clamp((int)(xCross / _sectorSize), 0, _sectorCols - 1);
                    TryAddBridgePortal(new Vector2(xCross, zBorder), sy * _sectorCols + sx, (sy + 1) * _sectorCols + sx);
                }
            }
        }

        if (addedPortals is null || addedPortals.Count == 0)
            return;

        int oldCount = _portalCount;
        int newCount = oldCount + addedPortals.Count;
        if (newCount > _portalPositions.Length)
        {
            Array.Resize(ref _portalPositions, newCount);
            Array.Resize(ref _portalClearances, newCount);
            Array.Resize(ref _portalSectorA, newCount);
            Array.Resize(ref _portalSectorB, newCount);
            Array.Resize(ref _portalCompA, newCount);
            Array.Resize(ref _portalCompB, newCount);
            Array.Resize(ref _portalIsDynamicBridge, newCount);
            Array.Resize(ref _portalEdgeOffsets, newCount);
            Array.Resize(ref _portalEdgeCounts, newCount);
        }

        for (int i = 0; i < addedPortals.Count; i++)
        {
            int p = oldCount + i;
            Portal portal = addedPortals[i];
            _portalPositions[p] = portal.Position;
            _portalClearances[p] = portal.Clearance;
            _portalSectorA[p] = portal.SectorA;
            _portalSectorB[p] = portal.SectorB;
            _portalIsDynamicBridge[p] = true;
        }
        _portalCount = newCount;
        RebuildPortalCsrAndScratchBuffers();
    }

    private void PruneDynamicBridgeBoundaryPortals(BridgeStructure removedBridge)
    {
        int write = 0;
        bool removedAny = false;
        for (int p = 0; p < _portalCount; p++)
        {
            if (_portalIsDynamicBridge[p] && removedBridge.Contains(_portalPositions[p], 2.0f))
            {
                removedAny = true;
                continue;
            }
            if (write != p)
            {
                _portalPositions[write] = _portalPositions[p];
                _portalClearances[write] = _portalClearances[p];
                _portalSectorA[write] = _portalSectorA[p];
                _portalSectorB[write] = _portalSectorB[p];
                _portalCompA[write] = _portalCompA[p];
                _portalCompB[write] = _portalCompB[p];
                _portalIsDynamicBridge[write] = _portalIsDynamicBridge[p];
                _portalEdgeOffsets[write] = _portalEdgeOffsets[p];
                _portalEdgeCounts[write] = _portalEdgeCounts[p];
            }
            write++;
        }

        if (!removedAny)
            return;

        _portalCount = write;
        RebuildPortalCsrAndScratchBuffers();
    }

    private void RebuildPortalCsrAndScratchBuffers()
    {
        // Rebuild per-sector CSR portal index list
        int[] counts = new int[_totalSectors];
        for (int p = 0; p < _portalCount; p++)
        {
            counts[_portalSectorA[p]]++;
            counts[_portalSectorB[p]]++;
        }
        int totalEntries = 0;
        for (int s = 0; s < _totalSectors; s++)
        {
            _sectorPortalOffsets[s] = totalEntries;
            _sectorPortalCounts[s] = counts[s];
            totalEntries += counts[s];
        }
        if (_sectorPortalList.Length < totalEntries)
        {
            _sectorPortalList = new int[totalEntries];
        }
        int[] cursor = new int[_totalSectors];
        for (int p = 0; p < _portalCount; p++)
        {
            int sA = _portalSectorA[p];
            int sB = _portalSectorB[p];
            _sectorPortalList[_sectorPortalOffsets[sA] + cursor[sA]++] = p;
            _sectorPortalList[_sectorPortalOffsets[sB] + cursor[sB]++] = p;
        }

        // Keep Global A* node indices in sync and only grow scratch buffers when needed
        _virtualStartNode = _portalCount;
        _virtualGoalNode = _portalCount + 1;
        _totalGraphNodes = _portalCount + 2;
        if (_heap.Length < _totalGraphNodes)
        {
            _heap = new int[_totalGraphNodes];
            _heapPosition = new int[_totalGraphNodes];
            _heapGen = new uint[_totalGraphNodes];
            _gScore = new float[_totalGraphNodes];
            _cameFrom = new int[_totalGraphNodes];
            _searchGen = new uint[_totalGraphNodes];
            _closedGen = new uint[_totalGraphNodes];
        }
        if (_portalTraceBuffer.Length < _portalCount)
        {
            _portalTraceBuffer = new int[_portalCount];
        }
    }

    private void BuildConnectivityGraph(bool bridgeSectorsOnly)
    {
        BuildSectorComponents(bridgeFilter: null);
        List<Portal> portals = DiscoverPortals();
        _portalCount = portals.Count;
        _portalPositions = new Vector2[_portalCount];
        _portalClearances = new float[_portalCount];
        _portalSectorA = new int[_portalCount];
        _portalSectorB = new int[_portalCount];
        _portalCompA = new int[_portalCount];
        _portalCompB = new int[_portalCount];
        _portalIsDynamicBridge = new bool[_portalCount];
        _portalEdgeOffsets = new int[_portalCount];
        _portalEdgeCounts = new int[_portalCount];
        for (int p = 0; p < _portalCount; p++)
        {
            Portal portal = portals[p];
            _portalPositions[p] = portal.Position;
            _portalClearances[p] = portal.Clearance;
            _portalSectorA[p] = portal.SectorA;
            _portalSectorB[p] = portal.SectorB;
        }
        AssignPortalComponents();
        BuildIntraSectorEdges();
        _globalRegionIds = BuildGlobalConnectivity();

        // Global A* scratch buffers
        _virtualStartNode = _portalCount;
        _virtualGoalNode = _portalCount + 1;
        _totalGraphNodes = _portalCount + 2;

        _heap = new int[_totalGraphNodes];
        _heapPosition = new int[_totalGraphNodes];
        _heapGen = new uint[_totalGraphNodes];
        _gScore = new float[_totalGraphNodes];
        _cameFrom = new int[_totalGraphNodes];
        _searchGen = new uint[_totalGraphNodes];
        _closedGen = new uint[_totalGraphNodes];
        _portalTraceBuffer = new int[_portalCount];
    }

    public (float MinX, float MinZ, float MaxX, float MaxZ) GetSectorBounds(int sectorIndex)
    {
        int sx = sectorIndex % _sectorCols;
        int sy = sectorIndex / _sectorCols;
        float minX = sx * _sectorSize;
        float minZ = sy * _sectorSize;
        float maxX = MathF.Min(_grid.MapWidth, (sx + 1) * _sectorSize);
        float maxZ = MathF.Min(_grid.MapDepth, (sy + 1) * _sectorSize);
        return (minX, minZ, maxX, maxZ);
    }

    public int GetSectorIndex(Vector2 position)
    {
        int sx = Math.Clamp((int)(position.X / _sectorSize), 0, _sectorCols - 1);
        int sy = Math.Clamp((int)(position.Y / _sectorSize), 0, _sectorRows - 1);
        return sy * _sectorCols + sx;
    }

    private void BuildSectorComponents(BridgeStructure? bridgeFilter)
    {
        // Temporary BFS queue for flood filling components within a sector
        int maxSectorCells = 0;
        for (int s = 0; s < _totalSectors; s++)
        {
            if (_sectorCellsOffset[s] < 0) continue;
            if (bridgeFilter is not null)
            {
                if (!_sectorHasBridges[s]) continue;
                var bnd = GetSectorBounds(s);
                if (changedOverlaps(bnd, bridgeFilter) == false) continue;
            }
            int cellCount = _sectorGridCols[s] * _sectorGridRows[s];
            if (_sectorHasBridges[s]) cellCount *= 2;
            if (cellCount > maxSectorCells) maxSectorCells = cellCount;
        }

        static bool changedOverlaps((float MinX, float MinZ, float MaxX, float MaxZ) bnd, BridgeStructure br) =>
            br.MaxX + 8f >= bnd.MinX && br.MinX - 8f <= bnd.MaxX &&
            br.MaxZ + 8f >= bnd.MinZ && br.MinZ - 8f <= bnd.MaxZ;

        int[] bfsQueue = maxSectorCells > 0 ? new int[maxSectorCells] : [];
        int[] sectorObstacles = new int[_grid.GroundedObstacleCount];

        for (int s = 0; s < _totalSectors; s++)
        {
            var bounds = GetSectorBounds(s);
            if (bridgeFilter is not null && (!_sectorHasBridges[s] || !changedOverlaps(bounds, bridgeFilter)))
                continue;
            int cols = _sectorGridCols[s];
            int rows = _sectorGridRows[s];
            ushort[]? dynGrid = _dynamicSectorGrids is not null ? _dynamicSectorGrids[s] : null;
            ushort[] compGrid = dynGrid ?? _sectorComponentGrid;
            int baseOffset = dynGrid is not null ? 0 : _sectorCellsOffset[s];
            if (baseOffset < 0)
            {
                _sectorRegionCounts[s] = 1;
                continue;
            }
            int cellCount = cols * rows;
            bool hasBridges = _sectorHasBridges[s];
            int numLayers = hasBridges ? 2 : 1;

            bool isMapBoundarySector = bounds.MinX < ClassRadius || bounds.MaxX > _grid.MapWidth - ClassRadius ||
                                       bounds.MinZ < ClassRadius || bounds.MaxZ > _grid.MapDepth - ClassRadius;

            int localObsCount = _grid.QueryObstacles(
                bounds.MinX - ClassRadius, bounds.MinZ - ClassRadius,
                bounds.MaxX + ClassRadius, bounds.MaxZ + ClassRadius,
                sectorObstacles);

            // Mark passable (0) vs impassable (ushort.MaxValue)
            // Account for grid-cell discretization offset (up to half a cell) so corridors of intended clearance connect
            float effectiveRadius = MathF.Max(0.2f, ClassRadius - _cellSize * 0.5f);
            float radiusSq = (effectiveRadius - 1e-4f) * (effectiveRadius - 1e-4f);

            Array.Clear(compGrid, baseOffset, cellCount * numLayers);

            // Layer 0 (Ground): Map boundaries
            if (isMapBoundarySector)
            {
                for (int r = 0; r < rows; r++)
                {
                    float cz = bounds.MinZ + (r + 0.5f) * _cellSize;
                    int rowIdx = baseOffset + r * cols;
                    for (int c = 0; c < cols; c++)
                    {
                        float cx = bounds.MinX + (c + 0.5f) * _cellSize;
                        if (cx < ClassRadius || cx > _grid.MapWidth - ClassRadius ||
                            cz < ClassRadius || cz > _grid.MapDepth - ClassRadius)
                        {
                            compGrid[rowIdx + c] = ushort.MaxValue;
                        }
                    }
                }
            }

            // Layer 0 (Ground): Grounded buildings
            for (int o = 0; o < localObsCount; o++)
            {
                ref readonly NavigationGrid.GroundedObstacle obs = ref _grid.GroundedObstacles[sectorObstacles[o]];
                int minC = Math.Clamp((int)((obs.MinX - effectiveRadius - bounds.MinX) / _cellSize), 0, cols - 1);
                int maxC = Math.Clamp((int)((obs.MaxX + effectiveRadius - bounds.MinX) / _cellSize), 0, cols - 1);
                int minR = Math.Clamp((int)((obs.MinZ - effectiveRadius - bounds.MinZ) / _cellSize), 0, rows - 1);
                int maxR = Math.Clamp((int)((obs.MaxZ + effectiveRadius - bounds.MinZ) / _cellSize), 0, rows - 1);

                for (int r = minR; r <= maxR; r++)
                {
                    float cz = bounds.MinZ + (r + 0.5f) * _cellSize;
                    int rowIdx = baseOffset + r * cols;
                    for (int c = minC; c <= maxC; c++)
                    {
                        if (compGrid[rowIdx + c] == ushort.MaxValue) continue;
                        float cx = bounds.MinX + (c + 0.5f) * _cellSize;

                        if (cx >= obs.MinX && cx <= obs.MaxX && cz >= obs.MinZ && cz <= obs.MaxZ)
                        {
                            compGrid[rowIdx + c] = ushort.MaxValue;
                            continue;
                        }

                        float dx = MathF.Max(0f, MathF.Max(obs.MinX - cx, cx - obs.MaxX));
                        float dz = MathF.Max(0f, MathF.Max(obs.MinZ - cz, cz - obs.MaxZ));
                        if (dx * dx + dz * dz < radiusSq)
                        {
                            compGrid[rowIdx + c] = ushort.MaxValue;
                        }
                    }
                }
            }

            // Layer 0 (Ground): Terrain obstacles (water/dense forest)
            for (int t = 0; t < _grid.TerrainObstacles.Count; t++)
            {
                TerrainObstacle tobs = _grid.TerrainObstacles[t];
                if (!tobs.Blocks(Capabilities)) continue;

                int minC = Math.Clamp((int)((tobs.MinX - effectiveRadius - bounds.MinX) / _cellSize), 0, cols - 1);
                int maxC = Math.Clamp((int)((tobs.MaxX + effectiveRadius - bounds.MinX) / _cellSize), 0, cols - 1);
                int minR = Math.Clamp((int)((tobs.MinZ - effectiveRadius - bounds.MinZ) / _cellSize), 0, rows - 1);
                int maxR = Math.Clamp((int)((tobs.MaxZ + effectiveRadius - bounds.MinZ) / _cellSize), 0, rows - 1);

                for (int r = minR; r <= maxR; r++)
                {
                    float cz = bounds.MinZ + (r + 0.5f) * _cellSize;
                    int rowIdx = baseOffset + r * cols;
                    for (int c = minC; c <= maxC; c++)
                    {
                        if (compGrid[rowIdx + c] == ushort.MaxValue) continue;
                        float cx = bounds.MinX + (c + 0.5f) * _cellSize;

                        if (cx >= tobs.MinX && cx <= tobs.MaxX && cz >= tobs.MinZ && cz <= tobs.MaxZ)
                        {
                            compGrid[rowIdx + c] = ushort.MaxValue;
                            continue;
                        }

                        float dx = MathF.Max(0f, MathF.Max(tobs.MinX - cx, cx - tobs.MaxX));
                        float dz = MathF.Max(0f, MathF.Max(tobs.MinZ - cz, cz - tobs.MaxZ));
                        if (dx * dx + dz * dz < radiusSq)
                        {
                            compGrid[rowIdx + c] = ushort.MaxValue;
                        }
                    }
                }
            }

            // Bridges: configure Layer 0 (under-bridge ground headroom) and Layer 1 (bridge deck)
            if (hasBridges)
            {
                int layer1Offset = baseOffset + cellCount;
                // Layer 1 is impassable by default except on bridge decks
                Array.Fill(compGrid, ushort.MaxValue, layer1Offset, cellCount);

                for (int r = 0; r < rows; r++)
                {
                    float cz = bounds.MinZ + (r + 0.5f) * _cellSize;
                    int rowIdx0 = baseOffset + r * cols;
                    int rowIdx1 = layer1Offset + r * cols;

                    for (int c = 0; c < cols; c++)
                    {
                        float cx = bounds.MinX + (c + 0.5f) * _cellSize;
                        Vector2 pt = new(cx, cz);

                        for (int b = 0; b < _grid.Bridges.Count; b++)
                        {
                            BridgeStructure br = _grid.Bridges[b];
                            if (!_grid.IsBridgePassable(br.Id)) continue;
                            if (br.Contains(pt))
                            {
                                // Bridge deck in Layer 1
                                if (br.GetSideClearance(pt) >= effectiveRadius)
                                {
                                    compGrid[rowIdx1 + c] = 0;
                                }

                                // Ground in Layer 0: if clearance under bridge is < 3.0m, ground is blocked
                                float deckH = br.GetHeight(pt);
                                float groundH = _grid.HeightMap?.GetHeight(cx, cz) ?? 0f;
                                if (deckH - groundH < 3.0f)
                                {
                                    compGrid[rowIdx0 + c] = ushort.MaxValue;
                                }
                                break;
                            }
                        }
                    }
                }
            }

            // BFS flood fill to label connected components (1, 2, 3...) across Layer 0 and Layer 1
            ushort currentComponent = 1;
            for (int layer = 0; layer < numLayers; layer++)
            {
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        int cellIdx = layer * cellCount + r * cols + c;
                        int idx = baseOffset + cellIdx;
                        if (compGrid[idx] != 0) continue; // Already labeled or impassable

                        int head = 0;
                        int tail = 0;
                        bfsQueue[tail++] = cellIdx;
                        compGrid[idx] = currentComponent;

                        while (head < tail)
                        {
                            int curr = bfsQueue[head++];
                            int curLayer = curr / cellCount;
                            int inIdx = curr % cellCount;
                            int cr = inIdx / cols;
                            int cc = inIdx % cols;
                            Vector2 posCur = new(bounds.MinX + (cc + 0.5f) * _cellSize, bounds.MinZ + (cr + 0.5f) * _cellSize);

                            // 1. Cardinal neighbors in SAME layer
                            for (int i = 0; i < s_cardinalNeighbors.Length; i++)
                            {
                                int nr = cr + s_cardinalNeighbors[i].dr;
                                int nc = cc + s_cardinalNeighbors[i].dc;
                                if (nr < 0 || nr >= rows || nc < 0 || nc >= cols) continue;

                                int nIdx = baseOffset + curLayer * cellCount + nr * cols + nc;
                                if (compGrid[nIdx] == 0)
                                {
                                    compGrid[nIdx] = currentComponent;
                                    bfsQueue[tail++] = curLayer * cellCount + nr * cols + nc;
                                }
                            }

                            // 2. Cross-layer ramp transitions between Layer 0 and Layer 1
                            if (hasBridges)
                            {
                                int otherLayer = 1 - curLayer;
                                for (int i = 0; i < s_cardinalNeighbors.Length; i++)
                                {
                                    int nr = cr + s_cardinalNeighbors[i].dr;
                                    int nc = cc + s_cardinalNeighbors[i].dc;
                                    if (nr < 0 || nr >= rows || nc < 0 || nc >= cols) continue;

                                    int nIdx = baseOffset + otherLayer * cellCount + nr * cols + nc;
                                    if (compGrid[nIdx] == 0)
                                    {
                                        Vector2 posNext = new(bounds.MinX + (nc + 0.5f) * _cellSize, bounds.MinZ + (nr + 0.5f) * _cellSize);
                                        bool canCrossRamp = false;
                                        for (int b = 0; b < _grid.Bridges.Count; b++)
                                        {
                                            BridgeStructure br = _grid.Bridges[b];
                                            if (!_grid.IsBridgePassable(br.Id)) continue;
                                            float threshold = MathF.Max(6.0f, br.Width * 0.5f + 1.0f);
                                            if (br.IsNearEntry(posCur, threshold) && br.IsNearEntry(posNext, threshold))
                                            {
                                                float uCur = Vector2.Dot(posCur - br.Start, br.Direction);
                                                float uNext = Vector2.Dot(posNext - br.Start, br.Direction);
                                                bool crossesStartRamp = (uCur < 0f && uNext >= 0f) || (uCur >= 0f && uNext < 0f);
                                                bool crossesEndRamp = (uCur > br.Length && uNext <= br.Length) || (uCur <= br.Length && uNext > br.Length);
                                                if (crossesStartRamp || crossesEndRamp)
                                                {
                                                    canCrossRamp = true;
                                                    break;
                                                }
                                            }
                                        }

                                        if (canCrossRamp)
                                        {
                                            compGrid[nIdx] = currentComponent;
                                            bfsQueue[tail++] = otherLayer * cellCount + nr * cols + nc;
                                        }
                                    }
                                }
                            }
                        }

                        if (currentComponent == ushort.MaxValue - 1)
                        {
                            throw new InvalidOperationException($"Sector {s} exceeded maximum supported connected components ({ushort.MaxValue - 1}).");
                        }
                        currentComponent++;
                    }
                }
            }
            _sectorRegionCounts[s] = currentComponent - 1;
        }
        _sectorRegionOffsets[0] = 0;
        for (int s = 1; s <= _totalSectors; s++)
            _sectorRegionOffsets[s] = _sectorRegionOffsets[s - 1] + _sectorRegionCounts[s - 1];
    }

    private List<Portal> DiscoverPortals()
    {
        List<Portal> portals = new();
        List<int>[] sectorPortals = new List<int>[_totalSectors];
        for (int s = 0; s < _totalSectors; s++) sectorPortals[s] = new List<int>();

        // Sample interval along boundary
        float sampleStep = MathF.Max(0.5f, _cellSize);

        // 1. Vertical boundaries: between (sx, sy) and (sx + 1, sy)
        for (int sy = 0; sy < _sectorRows; sy++)
        {
            for (int sx = 0; sx < _sectorCols - 1; sx++)
            {
                int sA = sy * _sectorCols + sx;
                int sB = sy * _sectorCols + (sx + 1);

                var boundsA = GetSectorBounds(sA);
                var boundsB = GetSectorBounds(sB);
                float xBorder = boundsA.MaxX;
                float zStart = MathF.Max(boundsA.MinZ, boundsB.MinZ);
                float zEnd = MathF.Min(boundsA.MaxZ, boundsB.MaxZ);

                ExtractPortalsAlongSegment(
                    new Vector2(xBorder, zStart),
                    new Vector2(xBorder, zEnd),
                    sA, sB, sampleStep, sectorPortals, portals);
            }
        }

        // 2. Horizontal boundaries: between (sx, sy) and (sx, sy + 1)
        for (int sy = 0; sy < _sectorRows - 1; sy++)
        {
            for (int sx = 0; sx < _sectorCols; sx++)
            {
                int sA = sy * _sectorCols + sx;
                int sB = (sy + 1) * _sectorCols + sx;

                var boundsA = GetSectorBounds(sA);
                var boundsB = GetSectorBounds(sB);
                float zBorder = boundsA.MaxZ;
                float xStart = MathF.Max(boundsA.MinX, boundsB.MinX);
                float xEnd = MathF.Min(boundsA.MaxX, boundsB.MaxX);

                ExtractPortalsAlongSegment(
                    new Vector2(xStart, zBorder),
                    new Vector2(xEnd, zBorder),
                    sA, sB, sampleStep, sectorPortals, portals);
            }
        }

        int totalSectorPortals = 0;
        for (int s = 0; s < _totalSectors; s++)
        {
            _sectorPortalOffsets[s] = totalSectorPortals;
            _sectorPortalCounts[s] = sectorPortals[s].Count;
            totalSectorPortals += sectorPortals[s].Count;
        }

        _sectorPortalList = new int[totalSectorPortals];
        for (int s = 0; s < _totalSectors; s++)
        {
            var list = sectorPortals[s];
            int offset = _sectorPortalOffsets[s];
            for (int i = 0; i < list.Count; i++)
            {
                _sectorPortalList[offset + i] = list[i];
            }
        }
        return portals;
    }

    private void ExtractPortalsAlongSegment(
        Vector2 start,
        Vector2 end,
        int sectorA,
        int sectorB,
        float step,
        List<int>[] sectorPortals, List<Portal> portals)
    {
        Vector2 dir = end - start;
        float len = dir.Length();
        if (len < step) return;
        Vector2 normalDir = dir / len;

        var boundsA = GetSectorBounds(sectorA);
        var boundsB = GetSectorBounds(sectorB);
        bool hasObsA = _grid.HasObstaclesInBox(boundsA.MinX - ClassRadius, boundsA.MinZ - ClassRadius, boundsA.MaxX + ClassRadius, boundsA.MaxZ + ClassRadius) ||
                       _grid.HasTerrainObstaclesInBox(boundsA.MinX - ClassRadius, boundsA.MinZ - ClassRadius, boundsA.MaxX + ClassRadius, boundsA.MaxZ + ClassRadius, Capabilities) ||
                       _grid.HasBridgesInBox(boundsA.MinX, boundsA.MinZ, boundsA.MaxX, boundsA.MaxZ);
        bool hasObsB = _grid.HasObstaclesInBox(boundsB.MinX - ClassRadius, boundsB.MinZ - ClassRadius, boundsB.MaxX + ClassRadius, boundsB.MaxZ + ClassRadius) ||
                       _grid.HasTerrainObstaclesInBox(boundsB.MinX - ClassRadius, boundsB.MinZ - ClassRadius, boundsB.MaxX + ClassRadius, boundsB.MaxZ + ClassRadius, Capabilities) ||
                       _grid.HasBridgesInBox(boundsB.MinX, boundsB.MinZ, boundsB.MaxX, boundsB.MaxZ);

        if (!hasObsA && !hasObsB)
        {
            AddPortal((start + end) * 0.5f, len * 0.5f, sectorA, sectorB, sectorPortals, portals);
            return;
        }

        int samples = (int)MathF.Floor(len / step);
        bool inOpening = false;
        float openingStartDist = 0f;
        float bestClearance = 0f;
        float bestDist = 0f;

        float effectiveThreshold = MathF.Max(0.2f, ClassRadius - step * 0.5f);

        for (int i = 0; i <= samples; i++)
        {
            float d = MathF.Min(len, i * step);
            Vector2 samplePos = start + normalDir * d;

            float clearance = ComputePointClearance(samplePos);
            bool inClearTerrain = clearance > 0.05f;

            if (inClearTerrain)
            {
                if (!inOpening)
                {
                    inOpening = true;
                    openingStartDist = d;
                    bestClearance = clearance;
                    bestDist = d;
                }
                else if (clearance > bestClearance)
                {
                    bestClearance = clearance;
                    bestDist = d;
                }
            }

            if (!inClearTerrain || i == samples)
            {
                if (inOpening)
                {
                    float width = d - openingStartDist;
                    if (bestClearance >= effectiveThreshold)
                    {
                        AddPortal(start + normalDir * bestDist, MathF.Max(bestClearance, width * 0.5f),
                            sectorA, sectorB, sectorPortals, portals);
                    }
                    inOpening = false;
                }
            }
        }
    }

    private void AddPortal(Vector2 position, float clearance, int sectorA, int sectorB,
        List<int>[] sectorPortals, List<Portal> portals)
    {
        if (portals.Count >= _buildLimits.MaxPortals)
            throw new InvalidOperationException($"Navigation portal budget exceeded for {MovementClass}: limit {_buildLimits.MaxPortals}.");
        int index = portals.Count;
        portals.Add(new Portal(position, clearance, sectorA, sectorB));
        sectorPortals[sectorA].Add(index);
        sectorPortals[sectorB].Add(index);
    }

    private ushort GetSectorCellComponent(int sector, int col, int row, int layer = 0)
    {
        if (_dynamicSectorGrids is not null && _dynamicSectorGrids[sector] is ushort[] dynGrid)
        {
            int dCols = _sectorGridCols[sector];
            int dRows = _sectorGridRows[sector];
            return dynGrid[layer * (dCols * dRows) + row * dCols + col];
        }
        int offset = _sectorCellsOffset[sector];
        if (offset >= 0)
        {
            int cols = _sectorGridCols[sector];
            int rows = _sectorGridRows[sector];
            int cellCount = cols * rows;
            return _sectorComponentGrid[offset + layer * cellCount + row * cols + col];
        }
        // Obstacle-free sectors are implicit, including boundary sectors. Preserve map-edge clearance.
        var bounds = GetSectorBounds(sector);
        float x = bounds.MinX + (col + 0.5f) * _cellSize;
        float z = bounds.MinZ + (row + 0.5f) * _cellSize;
        return x >= ClassRadius && x <= _grid.MapWidth - ClassRadius &&
               z >= ClassRadius && z <= _grid.MapDepth - ClassRadius ? (ushort)1 : ushort.MaxValue;
    }

    private void AssignPortalComponents()
    {
        for (int p = 0; p < _portalCount; p++)
        {
            Vector2 pos = _portalPositions[p];
            int sA = _portalSectorA[p];
            int sB = _portalSectorB[p];

            uint bridgeSurf = 0;
            bool onDestroyedBridge = false;
            if ((Capabilities & TraversabilityCapabilities.Bridge) != 0 && _grid.Bridges.Count > 0)
            {
                for (int b = 0; b < _grid.Bridges.Count; b++)
                {
                    BridgeStructure br = _grid.Bridges[b];
                    if (_grid.IsBridgePassable(br.Id))
                    {
                        if (br.Contains(pos))
                        {
                            bridgeSurf = (uint)br.Id.Value;
                            break;
                        }
                    }
                    else if (br.Contains(pos, 2.0f))
                    {
                        onDestroyedBridge = true;
                        break;
                    }
                }
            }

            if ((onDestroyedBridge || (_portalIsDynamicBridge[p] && bridgeSurf == 0)) &&
                !_grid.IsPointClear(pos, ClassRadius, Capabilities, supportSurface: 0))
            {
                _portalCompA[p] = -1;
                _portalCompB[p] = -1;
                continue;
            }

            _portalCompA[p] = FindClosestComponentInSector(sA, pos, bridgeSurf);
            _portalCompB[p] = FindClosestComponentInSector(sB, pos, bridgeSurf);
        }
    }

    private int FindClosestComponentInSector(int sector, Vector2 point, uint supportSurface = 0)
    {
        var bounds = GetSectorBounds(sector);
        int cols = _sectorGridCols[sector];
        int rows = _sectorGridRows[sector];

        bool hasBridges = _sectorHasBridges[sector];
        int preferredLayer = 0;
        int pointBridge = -1;

        if (hasBridges)
        {
            if (supportSurface > 0)
            {
                if (_grid.IsBridgePassable(new StructureId((int)supportSurface)))
                {
                    preferredLayer = 1;
                    for (int b = 0; b < _grid.Bridges.Count; b++)
                    {
                        if (_grid.Bridges[b].Id.Value == supportSurface)
                        {
                            pointBridge = b;
                            break;
                        }
                    }
                }
            }
            else
            {
                // If supportSurface == 0, check if ground is impassable at point (e.g. over river) but bridge deck is present
                int c0 = Math.Clamp((int)((point.X - bounds.MinX) / _cellSize), 0, cols - 1);
                int r0 = Math.Clamp((int)((point.Y - bounds.MinZ) / _cellSize), 0, rows - 1);
                ushort groundComp = GetSectorCellComponent(sector, c0, r0, 0);
                if (groundComp == 0 || groundComp == ushort.MaxValue)
                {
                    for (int b = 0; b < _grid.Bridges.Count; b++)
                    {
                        if (!_grid.IsBridgePassable(_grid.Bridges[b].Id)) continue;
                        if (_grid.Bridges[b].Contains(point))
                        {
                            preferredLayer = 1;
                            pointBridge = b;
                            break;
                        }
                    }
                }
            }
        }

        int c = Math.Clamp((int)((point.X - bounds.MinX) / _cellSize), 0, cols - 1);
        int r = Math.Clamp((int)((point.Y - bounds.MinZ) / _cellSize), 0, rows - 1);

        ushort directComp = GetSectorCellComponent(sector, c, r, preferredLayer);
        if (directComp > 0 && directComp != ushort.MaxValue)
        {
            if (preferredLayer == 1 && pointBridge >= 0)
            {
                Vector2 directPt = new(bounds.MinX + (c + 0.5f) * _cellSize, bounds.MinZ + (r + 0.5f) * _cellSize);
                if (_grid.Bridges[pointBridge].Contains(directPt))
                    return directComp;
            }
            else
            {
                return directComp;
            }
        }

        // Search small window for closest clear component cell in preferredLayer
        int bestComp = -1;
        float bestDistSq = float.MaxValue;

        for (int dr = -4; dr <= 4; dr++)
        {
            int nr = r + dr;
            if (nr < 0 || nr >= rows) continue;
            for (int dc = -4; dc <= 4; dc++)
            {
                int nc = c + dc;
                if (nc < 0 || nc >= cols) continue;

                ushort comp = GetSectorCellComponent(sector, nc, nr, preferredLayer);
                if (comp > 0 && comp != ushort.MaxValue)
                {
                    float cx = bounds.MinX + (nc + 0.5f) * _cellSize;
                    float cz = bounds.MinZ + (nr + 0.5f) * _cellSize;
                    Vector2 cellPt = new(cx, cz);
                    if (preferredLayer == 1 && pointBridge >= 0)
                    {
                        if (!_grid.Bridges[pointBridge].Contains(cellPt)) continue;
                    }

                    float dSq = Vector2.DistanceSquared(point, cellPt);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestComp = comp;
                    }
                }
            }
        }

        if (bestComp > 0) return bestComp;

        // Fallback to Layer 0 if preferredLayer was 1 and no valid cell was found
        if (preferredLayer == 1)
        {
            for (int dr = -4; dr <= 4; dr++)
            {
                int nr = r + dr;
                if (nr < 0 || nr >= rows) continue;
                for (int dc = -4; dc <= 4; dc++)
                {
                    int nc = c + dc;
                    if (nc < 0 || nc >= cols) continue;

                    ushort comp = GetSectorCellComponent(sector, nc, nr, 0);
                    if (comp > 0 && comp != ushort.MaxValue)
                    {
                        float cx = bounds.MinX + (nc + 0.5f) * _cellSize;
                        float cz = bounds.MinZ + (nr + 0.5f) * _cellSize;
                        Vector2 cellPt = new(cx, cz);
                        float dSq = Vector2.DistanceSquared(point, cellPt);
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestComp = comp;
                        }
                    }
                }
            }
        }

        return bestComp;
    }

    private void BuildIntraSectorEdges()
    {
        List<IntraEdge> edges = new();

        for (int p = 0; p < _portalCount; p++)
        {
            _portalEdgeOffsets[p] = edges.Count;
            int startCount = edges.Count;

            int sA = _portalSectorA[p];
            int compA = _portalCompA[p];
            int sB = _portalSectorB[p];
            int compB = _portalCompB[p];

            if (compA > 0 && compB > 0)
            {
                // 1. Connect across sector boundary to the other sector's portals
                // In sector A
                ConnectPortalsInSector(p, sA, compA, edges);

                // In sector B
                ConnectPortalsInSector(p, sB, compB, edges);
            }

            _portalEdgeCounts[p] = edges.Count - startCount;
        }

        _intraEdges = edges.ToArray();
    }

    private void ConnectPortalsInSector(int sourcePortal, int sector, int component, List<IntraEdge> edges)
    {
        if (component <= 0) return;

        int offset = _sectorPortalOffsets[sector];
        int count = _sectorPortalCounts[sector];

        for (int i = 0; i < count; i++)
        {
            int targetPortal = _sectorPortalList[offset + i];
            if (targetPortal == sourcePortal) continue;

            int targetComp = (_portalSectorA[targetPortal] == sector)
                ? _portalCompA[targetPortal]
                : _portalCompB[targetPortal];

            if (targetComp == component)
            {
                // Portals belong to the same connected component within this sector!
                float dist = Vector2.Distance(_portalPositions[sourcePortal], _portalPositions[targetPortal]);
                float bottleneck = MathF.Min(_portalClearances[sourcePortal], _portalClearances[targetPortal]);

                if (edges.Count >= _buildLimits.MaxIntraEdges)
                    throw new InvalidOperationException($"Navigation edge budget exceeded for {MovementClass}: limit {_buildLimits.MaxIntraEdges}.");
                edges.Add(new IntraEdge(targetPortal, dist, bottleneck));
            }
        }
    }

    private int[] BuildGlobalConnectivity()
    {
        int[] parents = new int[_sectorRegionOffsets[_totalSectors]];
        for (int i = 0; i < parents.Length; i++) parents[i] = i;
        byte[] ranks = new byte[parents.Length];
        for (int p = 0; p < _portalCount; p++)
        {
            if (_portalCompA[p] <= 0 || _portalCompB[p] <= 0) continue;
            int a = FindRoot(parents, _sectorRegionOffsets[_portalSectorA[p]] + _portalCompA[p] - 1);
            int b = FindRoot(parents, _sectorRegionOffsets[_portalSectorB[p]] + _portalCompB[p] - 1);
            if (a == b) continue;
            if (ranks[a] < ranks[b]) (a, b) = (b, a);
            parents[b] = a;
            if (ranks[a] == ranks[b]) ranks[a]++;
        }
        // Flatten every label at load. Runtime lookups do not traverse union-find trees.
        for (int i = 0; i < parents.Length; i++) parents[i] = FindRoot(parents, i);
        return parents;
    }

    private static int FindRoot(int[] parents, int node)
    {
        while (parents[node] != node)
        {
            parents[node] = parents[parents[node]];
            node = parents[node];
        }
        return node;
    }

    /// <summary>
    /// Constant-time rejection of disconnected coarse components. Connectivity is optimistic:
    /// portals are not filtered by exact radius here, so narrow-passage clearance still requires search.
    /// This must not reject a smaller vehicle that maps to the same coarse movement class.
    /// </summary>
    public bool AreComponentsConnected(int startSector, int startComponent, int targetSector, int targetComponent)
    {
        if ((uint)startSector >= (uint)_totalSectors || (uint)targetSector >= (uint)_totalSectors ||
            startComponent <= 0 || targetComponent <= 0 ||
            startComponent > _sectorRegionOffsets[startSector + 1] - _sectorRegionOffsets[startSector] ||
            targetComponent > _sectorRegionOffsets[targetSector + 1] - _sectorRegionOffsets[targetSector]) return false;
        return _globalRegionIds[_sectorRegionOffsets[startSector] + startComponent - 1] ==
               _globalRegionIds[_sectorRegionOffsets[targetSector] + targetComponent - 1];
    }

    public int GetComponentId(Vector2 point, float radius, uint supportSurface = 0)
    {
        int sector = GetSectorIndex(point);
        return FindClosestComponentInSector(sector, point, supportSurface);
    }

    private float ComputePointClearance(Vector2 point)
    {
        if ((Capabilities & TraversabilityCapabilities.Bridge) != 0 && _grid.Bridges.Count > 0)
        {
            for (int b = 0; b < _grid.Bridges.Count; b++)
            {
                BridgeStructure br = _grid.Bridges[b];
                if (!_grid.IsBridgePassable(br.Id)) continue;
                if (br.Contains(point))
                {
                    return br.GetSideClearance(point);
                }
            }
        }
        return _grid.ComputePointClearance(point, Capabilities);
    }

    public void StartGlobalSearch(Vector2 start, Vector2 target, float radius, uint startSupportSurface = 0, uint targetSupportSurface = 0)
    {
        _globalSearchGeneration++;
        _heapCount = 0;
        _activeStart = start;
        _activeTarget = target;
        _activeRadius = radius;
        _activeStartSupportSurface = startSupportSurface;
        _activeTargetSupportSurface = targetSupportSurface;
        _activeTotalExpansions = 0;

        int startSector = GetSectorIndex(start);
        int targetSector = GetSectorIndex(target);
        int startComp = FindClosestComponentInSector(startSector, start, startSupportSurface);
        int targetComp = FindClosestComponentInSector(targetSector, target, targetSupportSurface);

        if (!AreComponentsConnected(startSector, startComp, targetSector, targetComp))
        {
            _hasActiveGlobalSearch = false;
            return;
        }

        GlobalSearchesStarted++;

        // Initialize virtual goal node
        _searchGen[_virtualGoalNode] = _globalSearchGeneration;
        _gScore[_virtualGoalNode] = float.PositiveInfinity;
        _cameFrom[_virtualGoalNode] = -1;
        _heapPosition[_virtualGoalNode] = -1;

        // Connect virtual start to portals in start sector with matching component and clearance
        int startOffset = _sectorPortalOffsets[startSector];
        int startCount = _sectorPortalCounts[startSector];
        int connectedPortals = 0;

        for (int i = 0; i < startCount; i++)
        {
            int p = _sectorPortalList[startOffset + i];
            int pComp = (_portalSectorA[p] == startSector) ? _portalCompA[p] : _portalCompB[p];

            if (pComp == startComp && _portalClearances[p] >= radius)
            {
                float cost = Vector2.Distance(start, _portalPositions[p]);
                _searchGen[p] = _globalSearchGeneration;
                _gScore[p] = cost;
                _cameFrom[p] = _virtualStartNode;
                HeapPush(p);
                connectedPortals++;
            }
        }

        _hasActiveGlobalSearch = connectedPortals > 0;
    }

    public PathRequestStatus ResumeGlobalSearch(
        int maxExpansions,
        int maxTotalExpansions,
        out int expansionsUsed,
        Span<Vector2> outPortals,
        out int portalCount)
    {
        expansionsUsed = 0;
        portalCount = 0;

        if (!_hasActiveGlobalSearch)
        {
            return PathRequestStatus.NoPath;
        }

        int targetSector = GetSectorIndex(_activeTarget);
        int targetComp = FindClosestComponentInSector(targetSector, _activeTarget, _activeTargetSupportSurface);

        while (_heapCount > 0 && expansionsUsed < maxExpansions)
        {
            if (_activeTotalExpansions >= maxTotalExpansions)
            {
                _hasActiveGlobalSearch = false;
                return PathRequestStatus.CapacityExceeded;
            }

            int current = HeapPop();
            if (_closedGen[current] == _globalSearchGeneration) continue;
            _closedGen[current] = _globalSearchGeneration;

            expansionsUsed++;
            _activeTotalExpansions++;

            if (current == _virtualGoalNode)
            {
                _hasActiveGlobalSearch = false;
                return TryReconstructPortalPlan(outPortals, out portalCount)
                    ? PathRequestStatus.PathFound : PathRequestStatus.CapacityExceeded;
            }

            Vector2 currentPos = _portalPositions[current];
            float currentG = _gScore[current];

            // If current portal is in target sector with matching component, evaluate connection to virtual goal
            int curSectorA = _portalSectorA[current];
            int curSectorB = _portalSectorB[current];

            bool reachesTargetComp =
                (curSectorA == targetSector && _portalCompA[current] == targetComp) ||
                (curSectorB == targetSector && _portalCompB[current] == targetComp);

            if (reachesTargetComp)
            {
                float distToTarget = Vector2.Distance(currentPos, _activeTarget);
                float tentativeGoalG = currentG + distToTarget;

                if (_searchGen[_virtualGoalNode] != _globalSearchGeneration)
                {
                    _searchGen[_virtualGoalNode] = _globalSearchGeneration;
                    _gScore[_virtualGoalNode] = float.PositiveInfinity;
                }

                if (tentativeGoalG < _gScore[_virtualGoalNode] - 1e-4f)
                {
                    _gScore[_virtualGoalNode] = tentativeGoalG;
                    _cameFrom[_virtualGoalNode] = current;
                    if (!IsInHeap(_virtualGoalNode))
                    {
                        HeapPush(_virtualGoalNode);
                    }
                    else
                    {
                        HeapDecreaseKey(_virtualGoalNode);
                    }
                }
            }

            // Expand intra-sector edges
            int edgeOffset = _portalEdgeOffsets[current];
            int edgeCount = _portalEdgeCounts[current];

            for (int i = 0; i < edgeCount; i++)
            {
                IntraEdge edge = _intraEdges[edgeOffset + i];
                if (edge.BottleneckClearance < _activeRadius) continue;

                int nextPortal = edge.TargetPortal;
                if (_closedGen[nextPortal] == _globalSearchGeneration) continue;

                float tentativeG = currentG + edge.Cost;

                if (_searchGen[nextPortal] != _globalSearchGeneration)
                {
                    _searchGen[nextPortal] = _globalSearchGeneration;
                    _gScore[nextPortal] = float.PositiveInfinity;
                }

                if (tentativeG < _gScore[nextPortal] - 1e-4f)
                {
                    _gScore[nextPortal] = tentativeG;
                    _cameFrom[nextPortal] = current;
                    if (!IsInHeap(nextPortal))
                    {
                        HeapPush(nextPortal);
                    }
                    else
                    {
                        HeapDecreaseKey(nextPortal);
                    }
                }
            }
        }

        if (_heapCount == 0 && _hasActiveGlobalSearch)
        {
            _hasActiveGlobalSearch = false;
            return PathRequestStatus.NoPath;
        }

        return PathRequestStatus.Searching;
    }

    private bool TryReconstructPortalPlan(Span<Vector2> outPortals, out int portalCount)
    {
        portalCount = 0;
        int trace = _cameFrom[_virtualGoalNode];
        int count = 0;

        while (trace != _virtualStartNode && trace >= 0 && trace < _portalCount && count < _portalTraceBuffer.Length)
        {
            _portalTraceBuffer[count++] = trace;
            trace = _cameFrom[trace];
        }

        if (trace != _virtualStartNode) return false;

        int written = 0;
        Vector2 lastPos = _activeStart;
        for (int i = count - 1; i >= 0; i--)
        {
            Vector2 pos = _portalPositions[_portalTraceBuffer[i]];
            if (Vector2.DistanceSquared(pos, lastPos) > 1.0f && Vector2.DistanceSquared(pos, _activeTarget) > 1.0f)
            {
                if (written == outPortals.Length) return false;
                outPortals[written++] = pos;
                lastPos = pos;
            }
        }

        portalCount = written;
        return true;
    }

    public void CancelGlobalSearch()
    {
        _hasActiveGlobalSearch = false;
    }

    // Min-heap indexed operations
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsInHeap(int node) =>
        _heapGen[node] == _globalSearchGeneration && _heapPosition[node] >= 0;

    private void HeapPush(int node)
    {
        int i = _heapCount++;
        _heap[i] = node;
        _heapPosition[node] = i;
        _heapGen[node] = _globalSearchGeneration;
        BubbleUp(i);
    }

    private void HeapDecreaseKey(int node)
    {
        if (IsInHeap(node))
        {
            BubbleUp(_heapPosition[node]);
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
        int nodeI = _heap[i];
        int nodeJ = _heap[j];
        _heap[i] = nodeJ;
        _heap[j] = nodeI;
        _heapPosition[nodeI] = j;
        _heapPosition[nodeJ] = i;
    }

    private bool ComesBefore(int nodeA, int nodeB)
    {
        float fA = _gScore[nodeA] + Heuristic(nodeA);
        float fB = _gScore[nodeB] + Heuristic(nodeB);
        if (MathF.Abs(fA - fB) > 1e-4f) return fA < fB;

        float gA = _gScore[nodeA];
        float gB = _gScore[nodeB];
        if (MathF.Abs(gA - gB) > 1e-4f) return gA > gB;

        return nodeA < nodeB;
    }

    private float Heuristic(int node)
    {
        if (node == _virtualGoalNode) return 0f;
        return Vector2.Distance(_portalPositions[node], _activeTarget);
    }
}
