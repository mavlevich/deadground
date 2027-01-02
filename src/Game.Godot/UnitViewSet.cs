using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;

namespace DeadGround.Client;

internal sealed class UnitViewSet(Node3D parent, HeightMap map, Func<ushort, int>? maxHealthProvider = null,
    Func<ushort, string?>? unitIdProvider = null, Func<string?>? factionProvider = null, StaticGeometry? geometry = null)
{
    internal const int ControlGroupCount = 9;

    internal Dictionary<EntityId, UnitView> Views { get; } = new();
    internal HashSet<EntityId> Selected { get; } = new();
    private readonly HashSet<EntityId>[] _controlGroups = CreateControlGroups();
    private readonly HashSet<EntityId> _present = new(WireProtocol.MaxUnits);
    private readonly List<EntityId> _removed = new(WireProtocol.MaxUnits);
    private readonly Func<ushort, int>? _maxHealthProvider = maxHealthProvider;
    private readonly Func<ushort, string?>? _unitIdProvider = unitIdProvider;
    // Own faction from the match setup; read when a view is created, after the side is assigned.
    private readonly Func<string?>? _factionProvider = factionProvider;
    private readonly UnitCatalog? _catalog;
    public UnitCatalog? Catalog => _catalog;
    private float _cameraSize;
    private bool _rangeIndicatorsVisible = true;
    internal bool RangeIndicatorsVisible => _rangeIndicatorsVisible;
    private Basis _healthBarBasis;
    private bool _hasHealthBarBasis;
    private BuildingGarrisonView? _garrisonView;
    private static readonly Lazy<UnitCatalog> DefaultCatalog = new(() => PrototypeScenario.LoadCatalog());

    public UnitViewSet(Node3D parent, HeightMap map, UnitCatalog catalog, Func<string?>? factionProvider = null, StaticGeometry? geometry = null)
        : this(parent, map, def => def < catalog.Units.Length ? catalog.Units[def].MaxHealth : 100,
            def => def < catalog.Units.Length ? catalog.Units[def].Id : null, factionProvider, geometry)
    {
        _catalog = catalog;
    }

    internal void SetBuildingGarrisonView(BuildingGarrisonView? garrisonView) => _garrisonView = garrisonView;

    private static HashSet<EntityId>[] CreateControlGroups()
    {
        HashSet<EntityId>[] groups = new HashSet<EntityId>[ControlGroupCount];
        for (int i = 0; i < ControlGroupCount; i++)
            groups[i] = new HashSet<EntityId>();
        return groups;
    }

    internal HashSet<EntityId> GetControlGroup(int groupNumber)
    {
        if (groupNumber < 1 || groupNumber > ControlGroupCount)
            throw new ArgumentOutOfRangeException(nameof(groupNumber));
        return _controlGroups[groupNumber - 1];
    }

    internal int GetLowestControlGroup(EntityId id)
    {
        for (int i = 0; i < ControlGroupCount; i++)
        {
            if (_controlGroups[i].Contains(id))
                return i + 1;
        }
        return 0;
    }

    internal int GetSelectedControlGroup()
    {
        if (Selected.Count == 0) return 0;
        for (int i = 0; i < ControlGroupCount; i++)
        {
            HashSet<EntityId> group = _controlGroups[i];
            if (group.Count != Selected.Count) continue;
            bool allMatch = true;
            foreach (EntityId id in Selected)
            {
                if (!group.Contains(id))
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch) return i + 1;
        }
        return 0;
    }

    public static int GetDefaultMaxHealth(ushort definition)
    {
        UnitCatalog catalog = DefaultCatalog.Value;
        return definition < catalog.Units.Length ? catalog.Units[definition].MaxHealth : 100;
    }

    internal static string? GetDefaultUnitId(ushort definition)
    {
        UnitCatalog catalog = DefaultCatalog.Value;
        return definition < catalog.Units.Length ? catalog.Units[definition].Id : null;
    }

    internal static string? GetDefaultClassification(ushort definition)
    {
        UnitCatalog catalog = DefaultCatalog.Value;
        if (definition < catalog.Units.Length)
            return catalog.Units[definition].Classification;

        UnitCatalog cw = ColdWarContent.LoadCatalog();
        if (definition < cw.Units.Length)
            return cw.Units[definition].Classification;

        return null;
    }

    internal static string? GetDefaultClassification(string? unitId)
    {
        if (unitId is null) return null;
        UnitCatalog catalog = DefaultCatalog.Value;
        for (int i = 0; i < catalog.Units.Length; i++)
        {
            if (string.Equals(catalog.Units[i].Id, unitId, StringComparison.OrdinalIgnoreCase))
                return catalog.Units[i].Classification;
        }

        UnitCatalog cw = ColdWarContent.LoadCatalog();
        for (int i = 0; i < cw.Units.Length; i++)
        {
            if (string.Equals(cw.Units[i].Id, unitId, StringComparison.OrdinalIgnoreCase))
                return cw.Units[i].Classification;
        }

        return null;
    }

    internal static UnitCatalog GetDefaultCatalog() => DefaultCatalog.Value;

    internal static (float SensorRange, float WeaponRange) GetRanges(UnitCatalog catalog, ushort definition)
    {
        if (definition >= catalog.Units.Length) return (60f, 0f);
        UnitDefinition def = catalog.Units[definition];
        float sensorRange = def.SensorRange;
        float weaponRange = 0f;
        if (def.Weapon is not null && catalog.Weapons is not null)
        {
            foreach (WeaponData w in catalog.Weapons)
            {
                if (w.Id == def.Weapon)
                {
                    weaponRange = w.Range;
                    break;
                }
            }
        }
        return (sensorRange, weaponRange);
    }

    internal void Sync(ClientReplica replica, double renderTick, bool externalGarrisonVisuals = false)
    {
        _present.Clear();
        foreach (OwnUnitObservation unit in replica.OwnUnits)
        {
            _present.Add(unit.Id);
            if (!Views.TryGetValue(unit.Id, out UnitView? view))
            {
                UnitCatalog effectiveCatalog = _catalog ?? DefaultCatalog.Value;
                string? unitId = _unitIdProvider is null ? GetDefaultUnitId(unit.Definition) : _unitIdProvider(unit.Definition);
                string? classification = unit.Definition < effectiveCatalog.Units.Length ? effectiveCatalog.Units[unit.Definition].Classification : null;
                float? initialSize = _cameraSize > 0f ? _cameraSize : null;
                view = new UnitView(unitId, _factionProvider?.Invoke(), classification, initialSize);
                view.SetRangeIndicatorsVisible(_rangeIndicatorsVisible);
                var (sensorRange, weaponRange) = GetRanges(effectiveCatalog, unit.Definition);
                view.ConfigureRanges(sensorRange, weaponRange, map);
                Views.Add(unit.Id, view);
                parent.AddChild(view.Root);
                if (_hasHealthBarBasis) view.FaceHealthBar(_healthBarBasis);
            }
            if (unit.ContainerId != default)
            {
                view.WasContainedInTransport = true;
                Selected.Remove(unit.Id);
                if (view.IsGarrisonedVisual)
                {
                    view.ClearGarrisonPresentation();
                }
                if (view.Root.Visible)
                {
                    view.SetContainedHidden();
                }
                continue;
            }
            bool justDisembarked = view.WasContainedInTransport;
            if (justDisembarked)
            {
                view.WasContainedInTransport = false;
                TryStartFastRopeSlideFromNearbyHelicopter(unit, view);
            }
            if (unit.GarrisonStructureId != default)
            {
                int garrMaxHealth = _maxHealthProvider?.Invoke(unit.Definition) ?? GetDefaultMaxHealth(unit.Definition);
                view.UpdateHealth(unit.Health, garrMaxHealth);
                if (unit.AttackStatus == AttackExecutionStatus.Aiming || unit.ReloadTicksRemaining > 0 || unit.TargetContactId.Value != 0)
                {
                    view.SetAiming(true);
                }
                // When BuildingGarrisonView drives garrison visuals, keep the real UnitView model
                // alive so it positions at windows/roof with wall-occluded X-Ray silhouette.
                if (!externalGarrisonVisuals && view.Root.Visible)
                {
                    view.SetContainedHidden();
                }
                continue;
            }
            if (view.IsGarrisonedVisual)
            {
                view.ClearGarrisonPresentation();
            }
            System.Numerics.Vector2 position = replica.SamplePosition(unit.Id, renderTick);
            float groundY = ClientBridgeSurface.GetSurfaceHeight(geometry, map, replica, position, unit.SupportSurface);
            view.UpdatePosition(new Vector3(position.X, groundY, position.Y));
            float waterDepth = ClientBridgeSurface.GetWaterDepth(geometry, replica, position, unit.SupportSurface);
            float waterY = geometry is { HasWaterSurface: true } ? geometry.WaterSurfaceLevel : groundY;
            view.UpdateWaterState(waterDepth, waterY, onBridge: unit.SupportSurface > 0);
            view.UpdateBridgeLayerState(unit.BridgeLayerPhase, unit.BridgeLayerProgressPercent);
            replica.SampleYaws(unit.Id, renderTick, out float turretYaw, out float hullHeading);
            view.SetHullHeading(hullHeading);
            view.SetTurretYaw(turretYaw);
            view.SetGunPitch(replica.SampleGunPitch(unit.Id, renderTick));
            if (unit.HasFlightCapability || view.IsHelicopter)
            {
                replica.SampleFlightPose(unit.Id, renderTick, out float altitude, out float pitchRad, out float rollRad);
                view.UpdateFlightState(altitude, pitchRad, rollRad, unit.FlightPhase, unit.FlightFlags, unit.SlingLoadId != default);
            }
            else
            {
                bool isSlung = unit.SlungById != default;
                float slungAlt = 0f;
                if (isSlung)
                {
                    replica.SampleFlightPose(unit.Id, renderTick, out slungAlt, out _, out _);
                }
                view.UpdateSlungState(slungAlt, isSlung);
            }
            if (unit.AttackStatus == AttackExecutionStatus.Aiming || unit.ReloadTicksRemaining > 0 || unit.TargetContactId.Value != 0)
            {
                view.SetAiming(true);
            }
            int maxHealth = _maxHealthProvider?.Invoke(unit.Definition) ?? GetDefaultMaxHealth(unit.Definition);
            view.UpdateHealth(unit.Health, maxHealth);
            view.UpdateAmmunition(unit.TotalAmmunition);
            if (!view.Root.Visible)
            {
                view.Root.Visible = true;
                if (_hasHealthBarBasis) view.FaceHealthBar(_healthBarBasis);
            }
            view.SetSelected(Selected.Contains(unit.Id));
        }
        _removed.Clear();
        foreach (EntityId id in Views.Keys)
            if (!_present.Contains(id)) _removed.Add(id);
        foreach (EntityId id in _removed)
        {
            UnitView view = Views[id];
            parent.RemoveChild(view.Root);
            view.Root.QueueFree();
            Views.Remove(id);
            Selected.Remove(id);
            for (int i = 0; i < ControlGroupCount; i++)
                _controlGroups[i].Remove(id);
        }
    }

    internal void FaceHealthBars(Basis cameraBasis)
    {
        if (_hasHealthBarBasis && _healthBarBasis.IsEqualApprox(cameraBasis)) return;
        _healthBarBasis = cameraBasis;
        _hasHealthBarBasis = true;
        foreach (UnitView view in Views.Values)
        {
            if (view.Root.Visible) view.FaceHealthBar(cameraBasis);
        }
    }

    private void TryStartFastRopeSlideFromNearbyHelicopter(in OwnUnitObservation unit, UnitView soldierView)
    {
        if (!soldierView.IsInfantry) return;
        const float maxDistSq = 18.0f * 18.0f;
        UnitView? bestHeli = null;
        float bestDistSq = maxDistSq;
        foreach (UnitView candidate in Views.Values)
        {
            if (!candidate.IsHelicopter || !candidate.AreFastRopesVisible) continue;
            float dx = candidate.Root.Position.X - unit.Position.X;
            float dz = candidate.Root.Position.Z - unit.Position.Y;
            float dSq = dx * dx + dz * dz;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestHeli = candidate;
            }
        }
        if (bestHeli is null) return;
        bool leftRope = (unit.Id.Value & 1u) == 0u;
        if (bestHeli.TryGetFastRopeWorldEndpoints(leftRope, out Vector3 ropeTop, out Vector3 ropeBottom))
        {
            Vector3 landingTarget;
            if (unit.GarrisonSlotKind == GarrisonSlotKind.Roof &&
                unit.GarrisonStructureId != default &&
                _garrisonView is not null &&
                _garrisonView.TryGetRoofAccessDoorWorldPos(unit.GarrisonStructureId, (int)(unit.Id.Value % 6u), out Vector3 doorSpot, out _))
            {
                landingTarget = new Vector3(doorSpot.X, ropeBottom.Y, doorSpot.Z);
            }
            else
            {
                float landingY = unit.GarrisonSlotKind == GarrisonSlotKind.Roof
                    ? ropeBottom.Y
                    : (geometry is not null ? geometry.GetSurfaceHeight(unit.Position, unit.SupportSurface) : map.GetHeight(unit.Position.X, unit.Position.Y));
                landingTarget = new Vector3(unit.Position.X, landingY, unit.Position.Y);
            }
            soldierView.StartFastRopeDescent(ropeTop, ropeBottom, landingTarget, bestHeli.Heading);
        }
    }

    internal int UpdateLod(float cameraSize)
    {
        int unlimited = int.MaxValue;
        return UpdateLod(cameraSize, ref unlimited);
    }

    internal int UpdateLod(float cameraSize, ref int remainingInstantiations)
    {
        _cameraSize = cameraSize;
        int switches = 0;
        foreach (UnitView view in Views.Values)
        {
            if (view.UpdateLod(cameraSize, ref remainingInstantiations)) switches++;
        }
        return switches;
    }

    internal int UpdateLod(Camera3D camera)
    {
        int unlimited = int.MaxValue;
        return UpdateLod(camera, ref unlimited);
    }

    internal int UpdateLod(Camera3D camera, ref int remainingInstantiations)
    {
        _cameraSize = camera.Size;
        bool isPerspective = camera.Projection == Camera3D.ProjectionType.Perspective;
        if (!isPerspective)
        {
            return UpdateLod(camera.Size, ref remainingInstantiations);
        }

        Vector3 camPos = camera.Position;
        float twoTanHalfFov = 2f * MathF.Tan(camera.Fov * (MathF.PI / 360f));
        int switches = 0;
        foreach (UnitView view in Views.Values)
        {
            float effectiveSize = CameraRig.ComputeEffectiveCameraSize(camPos, view.Root.Position, twoTanHalfFov);
            if (view.UpdateLod(effectiveSize, ref remainingInstantiations)) switches++;
        }
        return switches;
    }

    internal void UpdateSelectionVisuals()
    {
        foreach ((EntityId id, UnitView view) in Views)
            view.SetSelected(Selected.Contains(id));
    }

    internal void SetRangeIndicatorsVisible(bool visible)
    {
        if (_rangeIndicatorsVisible == visible) return;
        _rangeIndicatorsVisible = visible;
        foreach (UnitView view in Views.Values) view.SetRangeIndicatorsVisible(visible);
    }

    internal void UpdateEffects(double delta)
    {
        foreach (UnitView view in Views.Values)
        {
            if (view.Root.Visible) view.UpdateEffects(delta);
        }
    }

    internal void UpdateRecoil(double delta)
    {
        foreach (UnitView view in Views.Values)
        {
            if (view.Root.Visible) view.UpdateRecoil(delta);
        }
    }

    internal void ResetRecoil()
    {
        foreach (UnitView view in Views.Values)
            view.ResetRecoil();
    }

    internal void Clear()
    {
        foreach (UnitView view in Views.Values)
        {
            parent.RemoveChild(view.Root);
            view.Root.QueueFree();
        }
        Views.Clear();
        Selected.Clear();
        for (int i = 0; i < ControlGroupCount; i++)
            _controlGroups[i].Clear();
        _present.Clear();
        _removed.Clear();
    }
}
