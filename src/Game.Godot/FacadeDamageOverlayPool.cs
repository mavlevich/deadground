using DeadGround.Engine;
using Godot;

namespace DeadGround.Client;

/// <summary>
/// Pre-allocated MultiMesh pool for progressive building facade battle damage prior to floor collapse:
/// - Shattered, blackened window openings with jagged frame splinters and rising lintel soot plumes (1 draw call).
/// - Scorched precast concrete blast craters and spalling scars placed at projectile impact points (1 draw call).
/// Shares the panelka PBR ShaderMaterial so Fog of War, rain wetness, and triplanar normals apply automatically.
/// Zero managed heap allocations during runtime updates.
/// </summary>
internal sealed class FacadeDamageOverlayPool : IDisposable
{
    internal const int MaxShatteredWindows = 512;
    internal const int MaxBlastScars = 512;
    private const int MaxScarsPerSection = 10;

    private const float ReferenceWidth = 14.4f;
    private const float ReferenceDepth = 11.8f;
    private const float ReferenceHalfW = ReferenceWidth * 0.5f;
    private const float ReferenceHalfD = ReferenceDepth * 0.5f;

    internal readonly record struct WindowSpec(
        byte SlotId,
        byte BayIndex,
        bool IsFront,
        float LocalX,
        float LocalY,
        float Width,
        float Height);

    // Exact Series 1-464 window centers and dimensions matching build_panelka_1_464.py
    private static readonly WindowSpec[] GroundFloorWindows =
    [
        new(0, 0, true,  -5.40f, 1.42f, 1.68f, 1.30f),
        new(1, 2, true,   1.80f, 1.42f, 1.68f, 1.30f),
        new(2, 3, true,   5.40f, 1.42f, 1.68f, 1.30f),
        new(3, 0, false, -5.40f, 1.42f, 1.68f, 1.30f),
        new(4, 1, false, -1.80f, 1.42f, 1.68f, 1.30f),
        new(5, 2, false,  1.80f, 1.42f, 1.68f, 1.30f),
        new(6, 3, false,  5.40f, 1.42f, 1.68f, 1.30f),
    ];

    private static readonly WindowSpec[] UpperFloorWindows =
    [
        new(0, 0, true,  -4.92f, 1.42f, 1.12f, 1.28f), // Bay 0 balcony window
        new(1, 1, true,  -1.80f, 1.14f, 1.26f, 1.76f), // Bay 1 stairwell tall window
        new(2, 2, true,   2.28f, 1.42f, 1.12f, 1.28f), // Bay 2 balcony window
        new(3, 3, true,   5.40f, 1.42f, 1.68f, 1.30f), // Bay 3 full window
        new(4, 0, false, -5.40f, 1.42f, 1.68f, 1.30f), // Rear bay 0 full window
        new(5, 1, false, -1.32f, 1.42f, 1.12f, 1.28f), // Rear bay 1 balcony window
        new(6, 2, false,  1.80f, 1.42f, 1.68f, 1.30f), // Rear bay 2 full window
        new(7, 3, false,  5.88f, 1.42f, 1.12f, 1.28f), // Rear bay 3 balcony window
    ];

    private struct WindowEntry
    {
        public StructureId StructureId;
        public int FloorIndex;
        public byte SlotId;
        public byte BayIndex;
        public bool IsFront;
        public Transform3D Transform;
    }

    private struct ScarEntry
    {
        public StructureId StructureId;
        public int FloorIndex;
        public byte BayIndex;
        public bool IsFront;
        public Transform3D Transform;
    }

    private readonly MultiMesh _windowMultiMesh;
    private readonly MultiMeshInstance3D _windowInstance;
    private readonly MultiMesh _scarMultiMesh;
    private readonly MultiMeshInstance3D _scarInstance;

    private readonly WindowEntry[] _windows = new WindowEntry[MaxShatteredWindows];
    private readonly ScarEntry[] _scars = new ScarEntry[MaxBlastScars];
    private int _windowCount;
    private int _scarCount;
    private bool _disposed;

    internal int ActiveShatteredWindowCount => _windowCount;
    internal int ActiveBlastScarCount => _scarCount;
    internal int ActiveDrawCallCount => (_windowCount > 0 ? 1 : 0) + (_scarCount > 0 ? 1 : 0);

    internal FacadeDamageOverlayPool(Node3D parent, Material? sharedMaterial)
    {
        ArgumentNullException.ThrowIfNull(parent);

        Material resolvedMat = sharedMaterial ?? CreateFallbackMaterial();
        Aabb generousAabb = new(new Vector3(-4000f, -64f, -4000f), new Vector3(8000f, 512f, 8000f));

        _windowMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            InstanceCount = MaxShatteredWindows,
            VisibleInstanceCount = 0,
            Mesh = BuildShatteredWindowMesh()
        };
        _windowInstance = new MultiMeshInstance3D
        {
            Name = "PanelkaShatteredWindowsBatch",
            Multimesh = _windowMultiMesh,
            MaterialOverride = resolvedMat,
            CustomAabb = generousAabb,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        parent.AddChild(_windowInstance);

        _scarMultiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            InstanceCount = MaxBlastScars,
            VisibleInstanceCount = 0,
            Mesh = BuildConcreteBlastScarMesh()
        };
        _scarInstance = new MultiMeshInstance3D
        {
            Name = "PanelkaBlastScarsBatch",
            Multimesh = _scarMultiMesh,
            MaterialOverride = resolvedMat,
            CustomAabb = generousAabb,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        parent.AddChild(_scarInstance);
    }

    internal int RecordImpactDamage(
        StructureId structureId,
        Vector3 baseCenter,
        float yawRad,
        Vector3 floorScale,
        float floorHeight,
        int standingFloors,
        byte breachMask,
        Vector3 hitWorldPos,
        bool heavyHit)
    {
        if (_disposed || standingFloors <= 0)
            return 0;

        // Transform world impact point into building local coordinates (undo baseCenter + yawRad)
        float dx = hitWorldPos.X - baseCenter.X;
        float dz = hitWorldPos.Z - baseCenter.Z;
        float cos = MathF.Cos(yawRad);
        float sin = MathF.Sin(yawRad);
        float localX = (dx * cos - dz * sin) / MathF.Max(0.25f, floorScale.X);
        float localZ = (dx * sin + dz * cos) / MathF.Max(0.25f, floorScale.Z);
        float localY = hitWorldPos.Y - baseCenter.Y;

        int struckFloor = Math.Clamp((int)MathF.Floor(localY / MathF.Max(0.5f, floorHeight)), 0, standingFloors - 1);
        bool struckFloorBreached = (breachMask & (1 << struckFloor)) != 0;

        // Snap impact crater onto the nearest outer facade wall
        float distFront = MathF.Abs(ReferenceHalfD - localZ);
        float distBack = MathF.Abs(-ReferenceHalfD - localZ);
        float distRight = MathF.Abs(ReferenceHalfW - localX);
        float distLeft = MathF.Abs(-ReferenceHalfW - localX);

        bool onFrontOrBack = MathF.Min(distFront, distBack) <= MathF.Min(distRight, distLeft) + 0.8f;
        bool isFront = distFront <= distBack;

        // Place concrete blast crater / spall scar on the struck wall (skip open center breach hole on breached floor)
        int bayIdx = ResolveBayIndex(localX);
        if (onFrontOrBack)
        {
            if (!(struckFloorBreached && isFront && (bayIdx == 1 || bayIdx == 2)))
            {
                float clampedX = Math.Clamp(localX, -ReferenceHalfW + 1.15f, ReferenceHalfW - 1.15f);
                float clampedY = Math.Clamp(localY - struckFloor * floorHeight, 0.75f, floorHeight - 0.55f);
                float signZ = isFront ? 1f : -1f;
                float scarScale = heavyHit ? 1.18f : 0.86f;
                TryAddBlastScar(
                    structureId,
                    baseCenter,
                    yawRad,
                    floorScale,
                    floorHeight,
                    struckFloor,
                    (byte)bayIdx,
                    isFront,
                    new Vector3(clampedX, clampedY, signZ * (ReferenceHalfD + 0.035f)),
                    isFront ? 0f : MathF.PI,
                    scarScale);
            }
        }
        else
        {
            float signX = distRight <= distLeft ? 1f : -1f;
            float clampedZ = Math.Clamp(localZ, -ReferenceHalfD + 1.15f, ReferenceHalfD - 1.15f);
            float clampedY = Math.Clamp(localY - struckFloor * floorHeight, 0.75f, floorHeight - 0.55f);
            float scarScale = heavyHit ? 1.12f : 0.82f;
            TryAddBlastScar(
                structureId,
                baseCenter,
                yawRad,
                floorScale,
                floorHeight,
                struckFloor,
                (byte)bayIdx,
                isFront: false,
                new Vector3(signX * (ReferenceHalfW + 0.035f), clampedY, clampedZ),
                signX > 0f ? MathF.PI * 0.5f : -MathF.PI * 0.5f,
                scarScale);
        }

        // Shatter 2 nearest intact windows on the struck floor (+ 1 on an adjacent floor for heavy tank/rocket hits)
        int shattered = 0;
        int wantOnStruck = heavyHit ? 2 : 1;
        for (int n = 0; n < wantOnStruck; n++)
        {
            if (TryShatterNearestWindow(structureId, baseCenter, yawRad, floorScale, floorHeight, struckFloor, struckFloorBreached, localX, isFront))
            {
                shattered++;
            }
        }
        if (heavyHit && standingFloors > 1)
        {
            int adjFloor = struckFloor + 1 < standingFloors ? struckFloor + 1 : struckFloor - 1;
            bool adjBreached = (breachMask & (1 << adjFloor)) != 0;
            if (TryShatterNearestWindow(structureId, baseCenter, yawRad, floorScale, floorHeight, adjFloor, adjBreached, localX, isFront))
            {
                shattered++;
            }
        }

        return shattered;
    }

    internal bool RecordCqbWindowShatter(
        StructureId structureId,
        Vector3 baseCenter,
        float yawRad,
        Vector3 floorScale,
        float floorHeight,
        int standingFloors,
        byte breachMask,
        Vector3 windowWorldPos)
    {
        if (_disposed || standingFloors <= 0)
            return false;

        float dx = windowWorldPos.X - baseCenter.X;
        float dz = windowWorldPos.Z - baseCenter.Z;
        float cos = MathF.Cos(yawRad);
        float sin = MathF.Sin(yawRad);
        float localX = (dx * cos - dz * sin) / MathF.Max(0.25f, floorScale.X);
        float localZ = (dx * sin + dz * cos) / MathF.Max(0.25f, floorScale.Z);
        float localY = windowWorldPos.Y - baseCenter.Y;

        int floor = Math.Clamp((int)MathF.Floor(localY / MathF.Max(0.5f, floorHeight)), 0, standingFloors - 1);
        bool isBreached = (breachMask & (1 << floor)) != 0;
        bool isFront = localZ >= 0f;
        return TryShatterNearestWindow(structureId, baseCenter, yawRad, floorScale, floorHeight, floor, isBreached, localX, isFront);
    }

    /// <summary>
    /// Deterministically synchronizes shattered windows and wall blast scars to observed structure health
    /// (ensuring buildings revealed from Fog of War already partially damaged show authentic battle scars).
    /// Zero allocations.
    /// </summary>
    internal void SyncFromObservedHealth(
        StructureId structureId,
        Vector3 baseCenter,
        float yawRad,
        Vector3 floorScale,
        float floorHeight,
        int standingFloors,
        byte breachMask,
        ushort health,
        ushort maxHealth)
    {
        if (_disposed || standingFloors <= 0 || maxHealth == 0)
            return;

        if (health >= maxHealth)
            return;

        float damageRatio = Math.Clamp(1f - (float)health / maxHealth, 0f, 1f);
        int targetWindows = Math.Clamp((int)MathF.Ceiling(damageRatio * standingFloors * 3.6f), 1, standingFloors * 6);
        int existingWindows = CountWindowsForStructure(structureId);

        int seed = structureId.Value * 31 + 7;
        for (int attempt = 0; existingWindows < targetWindows && attempt < standingFloors * 8; attempt++)
        {
            int floor = (seed + attempt * 3) % standingFloors;
            bool breached = (breachMask & (1 << floor)) != 0;
            WindowSpec[] specs = floor == 0 ? GroundFloorWindows : UpperFloorWindows;
            int idx = (seed + attempt * 5) % specs.Length;
            WindowSpec ws = specs[idx];
            if (breached && ws.IsFront && (ws.BayIndex == 1 || ws.BayIndex == 2))
                continue;
            if (TryAddWindowOverlay(structureId, baseCenter, yawRad, floorScale, floorHeight, floor, ws))
            {
                existingWindows++;
            }
        }

        int targetScars = Math.Clamp((int)MathF.Floor(damageRatio * standingFloors * 1.4f), damageRatio > 0.08f ? 1 : 0, Math.Min(6, MaxScarsPerSection));
        int existingScars = CountScarsForStructure(structureId);
        for (int attempt = 0; existingScars < targetScars && attempt < 16; attempt++)
        {
            int floor = (seed + attempt * 7) % standingFloors;
            bool breached = (breachMask & (1 << floor)) != 0;
            bool isFront = ((seed + attempt) & 1) == 0;
            int bay = (seed + attempt * 3) & 3;
            if (breached && isFront && (bay == 1 || bay == 2))
                continue;
            float lx = (-5.4f + bay * 3.6f) + (((attempt & 1) == 0) ? -0.65f : 0.65f);
            float ly = 1.15f + ((attempt % 3) * 0.35f);
            float signZ = isFront ? 1f : -1f;
            if (TryAddBlastScar(
                structureId,
                baseCenter,
                yawRad,
                floorScale,
                floorHeight,
                floor,
                (byte)bay,
                isFront,
                new Vector3(lx, ly, signZ * (ReferenceHalfD + 0.035f)),
                isFront ? 0f : MathF.PI,
                0.92f + (attempt % 3) * 0.14f))
            {
                existingScars++;
            }
        }
    }

    internal void PruneForFloorState(StructureId structureId, int standingFloors, byte breachMask)
    {
        if (_disposed)
            return;

        bool windowsChanged = false;
        int wi = 0;
        while (wi < _windowCount)
        {
            WindowEntry e = _windows[wi];
            bool remove = e.StructureId == structureId &&
                (e.FloorIndex >= standingFloors ||
                 (((breachMask & (1 << e.FloorIndex)) != 0) && e.IsFront && (e.BayIndex == 1 || e.BayIndex == 2)));
            if (remove)
            {
                int last = --_windowCount;
                if (wi < last)
                {
                    _windows[wi] = _windows[last];
                    _windowMultiMesh.SetInstanceTransform(wi, _windows[wi].Transform);
                    _windowMultiMesh.SetInstanceCustomData(wi, Colors.White);
                }
                windowsChanged = true;
                continue;
            }
            wi++;
        }
        if (windowsChanged)
        {
            _windowMultiMesh.VisibleInstanceCount = _windowCount;
            _windowInstance.Visible = _windowCount > 0;
        }

        bool scarsChanged = false;
        int si = 0;
        while (si < _scarCount)
        {
            ScarEntry e = _scars[si];
            bool remove = e.StructureId == structureId &&
                (e.FloorIndex >= standingFloors ||
                 (((breachMask & (1 << e.FloorIndex)) != 0) && e.IsFront && (e.BayIndex == 1 || e.BayIndex == 2)));
            if (remove)
            {
                int last = --_scarCount;
                if (si < last)
                {
                    _scars[si] = _scars[last];
                    _scarMultiMesh.SetInstanceTransform(si, _scars[si].Transform);
                    _scarMultiMesh.SetInstanceCustomData(si, Colors.White);
                }
                scarsChanged = true;
                continue;
            }
            si++;
        }
        if (scarsChanged)
        {
            _scarMultiMesh.VisibleInstanceCount = _scarCount;
            _scarInstance.Visible = _scarCount > 0;
        }
    }

    internal void Clear()
    {
        _windowCount = 0;
        _scarCount = 0;
        _windowMultiMesh.VisibleInstanceCount = 0;
        _windowInstance.Visible = false;
        _scarMultiMesh.VisibleInstanceCount = 0;
        _scarInstance.Visible = false;
    }

    private bool TryShatterNearestWindow(
        StructureId structureId,
        Vector3 baseCenter,
        float yawRad,
        Vector3 floorScale,
        float floorHeight,
        int floorIndex,
        bool floorBreached,
        float localX,
        bool preferFront)
    {
        WindowSpec[] specs = floorIndex == 0 ? GroundFloorWindows : UpperFloorWindows;
        int bestIdx = -1;
        float bestScore = float.MaxValue;
        for (int i = 0; i < specs.Length; i++)
        {
            WindowSpec ws = specs[i];
            if (floorBreached && ws.IsFront && (ws.BayIndex == 1 || ws.BayIndex == 2))
                continue;
            if (HasWindowOverlay(structureId, floorIndex, ws.SlotId))
                continue;
            float sidePenalty = ws.IsFront == preferFront ? 0f : 18.0f;
            float score = MathF.Abs(ws.LocalX - localX) + sidePenalty;
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }
        if (bestIdx < 0)
            return false;

        return TryAddWindowOverlay(structureId, baseCenter, yawRad, floorScale, floorHeight, floorIndex, specs[bestIdx]);
    }

    private bool TryAddWindowOverlay(
        StructureId structureId,
        Vector3 baseCenter,
        float yawRad,
        Vector3 floorScale,
        float floorHeight,
        int floorIndex,
        WindowSpec ws)
    {
        if (_windowCount >= MaxShatteredWindows || HasWindowOverlay(structureId, floorIndex, ws.SlotId))
            return false;

        float signZ = ws.IsFront ? 1f : -1f;
        // Sit slightly proud of intact window glass/mullions (z = +0.036) so broken void never z-fights
        Vector3 localPos = new(
            ws.LocalX * floorScale.X,
            floorIndex * floorHeight + ws.LocalY * floorScale.Y,
            signZ * (ReferenceHalfD * floorScale.Z + 0.048f));
        Basis bldgRot = new(Vector3.Up, yawRad);
        Vector3 worldPos = baseCenter + bldgRot * localPos;
        Basis faceRot = bldgRot * new Basis(Vector3.Up, ws.IsFront ? 0f : MathF.PI);
        Basis scaled = faceRot.ScaledLocal(new Vector3(ws.Width * floorScale.X, ws.Height * floorScale.Y, 1f));
        Transform3D tr = new(scaled, worldPos);

        int slot = _windowCount++;
        _windows[slot] = new WindowEntry
        {
            StructureId = structureId,
            FloorIndex = floorIndex,
            SlotId = ws.SlotId,
            BayIndex = ws.BayIndex,
            IsFront = ws.IsFront,
            Transform = tr
        };
        _windowMultiMesh.SetInstanceTransform(slot, tr);
        _windowMultiMesh.SetInstanceCustomData(slot, Colors.White);
        _windowMultiMesh.VisibleInstanceCount = _windowCount;
        if (!_windowInstance.Visible) _windowInstance.Visible = true;
        return true;
    }

    private bool TryAddBlastScar(
        StructureId structureId,
        Vector3 baseCenter,
        float yawRad,
        Vector3 floorScale,
        float floorHeight,
        int floorIndex,
        byte bayIndex,
        bool isFront,
        Vector3 localOffset,
        float localFaceYaw,
        float scale)
    {
        if (_scarCount >= MaxBlastScars || CountScarsForStructure(structureId) >= MaxScarsPerSection)
            return false;

        Vector3 scaledLocal = new(
            localOffset.X * floorScale.X,
            floorIndex * floorHeight + localOffset.Y * floorScale.Y,
            localOffset.Z * floorScale.Z);
        Basis bldgRot = new(Vector3.Up, yawRad);
        Vector3 worldPos = baseCenter + bldgRot * scaledLocal;
        float roll = ((structureId.Value * 17 + _scarCount * 29) % 11 - 5) * 0.11f;
        Basis faceRot = bldgRot * new Basis(Vector3.Up, localFaceYaw) * new Basis(Vector3.Back, roll);
        Basis finalBasis = faceRot.ScaledLocal(new Vector3(scale, scale, 1f));
        Transform3D tr = new(finalBasis, worldPos);

        int slot = _scarCount++;
        _scars[slot] = new ScarEntry
        {
            StructureId = structureId,
            FloorIndex = floorIndex,
            BayIndex = bayIndex,
            IsFront = isFront,
            Transform = tr
        };
        _scarMultiMesh.SetInstanceTransform(slot, tr);
        _scarMultiMesh.SetInstanceCustomData(slot, Colors.White);
        _scarMultiMesh.VisibleInstanceCount = _scarCount;
        if (!_scarInstance.Visible) _scarInstance.Visible = true;
        return true;
    }

    private bool HasWindowOverlay(StructureId structureId, int floorIndex, byte slotId)
    {
        for (int i = 0; i < _windowCount; i++)
        {
            if (_windows[i].StructureId == structureId &&
                _windows[i].FloorIndex == floorIndex &&
                _windows[i].SlotId == slotId)
            {
                return true;
            }
        }
        return false;
    }

    private int CountWindowsForStructure(StructureId structureId)
    {
        int count = 0;
        for (int i = 0; i < _windowCount; i++)
        {
            if (_windows[i].StructureId == structureId) count++;
        }
        return count;
    }

    private int CountScarsForStructure(StructureId structureId)
    {
        int count = 0;
        for (int i = 0; i < _scarCount; i++)
        {
            if (_scars[i].StructureId == structureId) count++;
        }
        return count;
    }

    private static int ResolveBayIndex(float localX)
    {
        if (localX < -3.6f) return 0;
        if (localX < 0.0f) return 1;
        if (localX < 3.6f) return 2;
        return 3;
    }

    private static StandardMaterial3D CreateFallbackMaterial() => new()
    {
        VertexColorUseAsAlbedo = true,
        Roughness = 0.92f
    };

    /// <summary>
    /// Builds a unit-sized (1x1 m, facing +Z) shattered window opening mesh with:
    /// - Deep charred soot hollow covering intact glass and mullions
    /// - Jagged splintered frame teeth along broken corners
    /// - Upward smoke/soot scorching tongue above the window lintel
    /// </summary>
    private static ArrayMesh BuildShatteredWindowMesh()
    {
        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);

        Color sootVoid = new(0.022f, 0.021f, 0.020f);
        Color sootLintel = new(0.044f, 0.041f, 0.038f);
        Color splinterWood = new(0.32f, 0.28f, 0.23f);
        Color brokenConcrete = new(0.46f, 0.44f, 0.41f);
        Color glassShard = new(0.11f, 0.14f, 0.18f);

        // Main blackened blown-out rectangular window hollow
        AddQuad(st, new Vector3(-0.48f, -0.46f, 0.020f), new Vector3(0.48f, -0.46f, 0.020f),
            new Vector3(0.48f, 0.46f, 0.020f), new Vector3(-0.48f, 0.46f, 0.020f), Vector3.Back, sootVoid);

        // Subtle low-profile charred lintel scorch band (flat urban blast smudge, no tall gothic peak)
        AddQuad(st, new Vector3(-0.46f, 0.46f, 0.014f), new Vector3(0.46f, 0.46f, 0.014f),
            new Vector3(0.38f, 0.62f, 0.014f), new Vector3(-0.40f, 0.60f, 0.014f), Vector3.Back, sootLintel);

        // Jagged splintered wooden casement remnants & broken pane corners jutting into the void
        AddTri(st, new Vector3(-0.48f, 0.46f, 0.036f), new Vector3(-0.14f, 0.46f, 0.036f),
            new Vector3(-0.45f, 0.16f, 0.036f), Vector3.Back, glassShard);
        AddTri(st, new Vector3(0.48f, -0.46f, 0.036f), new Vector3(0.48f, -0.08f, 0.036f),
            new Vector3(0.16f, -0.44f, 0.036f), Vector3.Back, glassShard);
        AddTri(st, new Vector3(-0.48f, -0.46f, 0.038f), new Vector3(-0.28f, -0.46f, 0.038f),
            new Vector3(-0.46f, -0.22f, 0.038f), Vector3.Back, splinterWood);
        AddQuad(st, new Vector3(-0.04f, -0.46f, 0.038f), new Vector3(0.03f, -0.46f, 0.038f),
            new Vector3(0.01f, -0.06f, 0.038f), new Vector3(-0.05f, -0.14f, 0.038f), Vector3.Back, splinterWood);

        // Chipped concrete sill spall along bottom edge
        AddQuad(st, new Vector3(-0.50f, -0.54f, 0.032f), new Vector3(0.50f, -0.54f, 0.032f),
            new Vector3(0.46f, -0.45f, 0.032f), new Vector3(-0.47f, -0.45f, 0.032f), Vector3.Back, brokenConcrete);

        return st.Commit();
    }

    /// <summary>
    /// Builds an irregular 3D concrete blast-spall crater (~1.9 m x 1.5 m, facing +Z)
    /// showing fractured precast rim + charred central shell impact cavity.
    /// </summary>
    private static ArrayMesh BuildConcreteBlastScarMesh()
    {
        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);

        Color craterCore = new(0.028f, 0.026f, 0.024f);
        Color sootRing = new(0.050f, 0.048f, 0.045f);
        Color spallConcrete = new(0.49f, 0.47f, 0.44f);

        // Outer fractured concrete spall octagon (irregular radii for authentic blast chip silhouette)
        ReadOnlySpan<(float X, float Y)> outer =
        [
            ( 0.96f,  0.04f),
            ( 0.72f,  0.58f),
            ( 0.06f,  0.78f),
            (-0.68f,  0.62f),
            (-0.98f,  0.08f),
            (-0.74f, -0.56f),
            (-0.08f, -0.74f),
            ( 0.66f, -0.52f),
        ];

        Vector3 centerOuter = new(0f, 0f, 0.020f);
        for (int i = 0; i < outer.Length; i++)
        {
            (float x0, float y0) = outer[i];
            (float x1, float y1) = outer[(i + 1) % outer.Length];
            AddTri(st, centerOuter, new Vector3(x0, y0, 0.020f), new Vector3(x1, y1, 0.020f), Vector3.Back, spallConcrete);
        }

        // Scorched soot blast ring
        Vector3 centerMid = new(0f, 0f, 0.034f);
        for (int i = 0; i < outer.Length; i++)
        {
            (float x0, float y0) = outer[i];
            (float x1, float y1) = outer[(i + 1) % outer.Length];
            AddTri(st, centerMid, new Vector3(x0 * 0.74f, y0 * 0.72f, 0.034f), new Vector3(x1 * 0.74f, y1 * 0.72f, 0.034f), Vector3.Back, sootRing);
        }

        // Deep blackened shell impact pit
        Vector3 centerInner = new(0f, 0f, 0.050f);
        for (int i = 0; i < outer.Length; i++)
        {
            (float x0, float y0) = outer[i];
            (float x1, float y1) = outer[(i + 1) % outer.Length];
            AddTri(st, centerInner, new Vector3(x0 * 0.44f, y0 * 0.42f, 0.050f), new Vector3(x1 * 0.44f, y1 * 0.42f, 0.050f), Vector3.Back, craterCore);
        }

        return st.Commit();
    }

    private static void AddQuad(SurfaceTool st, Vector3 bl, Vector3 br, Vector3 tr, Vector3 tl, Vector3 normal, Color color)
    {
        AddTri(st, bl, br, tr, normal, color);
        AddTri(st, bl, tr, tl, normal, color);
    }

    private static void AddTri(SurfaceTool st, Vector3 a, Vector3 b, Vector3 c, Vector3 normal, Color color)
    {
        // Godot front-face winding is clockwise when viewed from the front (+normal): emit (a, c, b)
        st.SetNormal(normal);
        st.SetColor(color);
        st.AddVertex(a);

        st.SetNormal(normal);
        st.SetColor(color);
        st.AddVertex(c);

        st.SetNormal(normal);
        st.SetColor(color);
        st.AddVertex(b);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (GodotObject.IsInstanceValid(_windowInstance))
        {
            _windowInstance.GetParent()?.RemoveChild(_windowInstance);
            _windowInstance.QueueFree();
        }
        if (GodotObject.IsInstanceValid(_scarInstance))
        {
            _scarInstance.GetParent()?.RemoveChild(_scarInstance);
            _scarInstance.QueueFree();
        }
    }
}
