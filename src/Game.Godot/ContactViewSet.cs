using DeadGround.Engine;
using DeadGround.Engine.Net;
using Godot;

namespace DeadGround.Client;

internal sealed class ContactViewSet(
    Node3D parent,
    HeightMap map,
    Func<string?>? hostileFactionProvider = null,
    Func<ushort, string?>? unitIdProvider = null,
    StaticGeometry? geometry = null)
{
    internal Dictionary<ContactId, ContactView> Views { get; } = new();
    internal HashSet<ContactId> Selected { get; } = new();
    private readonly HashSet<ContactId> _present = new(WireProtocol.MaxContacts);
    private readonly List<ContactId> _removed = new(WireProtocol.MaxContacts);
    private float _cameraSize;

    public ContactViewSet(
        Node3D parent,
        HeightMap map,
        DeadGround.Rules.Ops.UnitCatalog catalog,
        Func<string?>? hostileFactionProvider = null,
        StaticGeometry? geometry = null)
        : this(parent, map, hostileFactionProvider, def => def < catalog.Units.Length ? catalog.Units[def].Id : null, geometry)
    {
    }

    internal void Sync(ClientReplica replica, double renderTick = 0, float deltaSeconds = Simulation.TickSeconds, bool externalGarrisonVisuals = false)
    {
        _present.Clear();
        foreach (ContactObservation contact in replica.Contacts)
        {
            _present.Add(contact.Id);
            if (!Views.TryGetValue(contact.Id, out ContactView? view))
            {
                view = new ContactView(hostileFactionProvider, unitIdProvider);
                if (_cameraSize > 0f) view.UpdateLod(_cameraSize);
                Views.Add(contact.Id, view);
                parent.AddChild(view.Root);
            }
            if (contact.GarrisonStructureId != default)
            {
                // Strict FoW: LastKnown garrison contacts never render a live 3D model or ground marker.
                // Spotted Current hostile garrison contacts are positioned on windows/roof by BuildingGarrisonView.
                if (!externalGarrisonVisuals || contact.State != ContactState.Current)
                {
                    if (view.Root.Visible)
                    {
                        view.Root.Visible = false;
                    }
                }
                continue;
            }
            if (!view.Root.Visible)
            {
                view.Root.Visible = true;
            }
            System.Numerics.Vector2 position = replica.SampleContactPosition(contact.Id, renderTick);
            replica.SampleContactYaws(contact.Id, renderTick, out float turretYaw, out float hullHeading);
            float altitude = replica.SampleContactAltitude(contact.Id, renderTick);
            float gunPitchRad = replica.SampleContactGunPitch(contact.Id, renderTick);
            float groundY = geometry is not null
                ? geometry.GetSurfaceHeight(position, contact.SupportSurface)
                : map.GetHeight(position.X, position.Y);
            view.Update(contact, position, groundY, Selected.Contains(contact.Id), turretYaw, hullHeading, altitude, gunPitchRad, deltaSeconds);
        }

        _removed.Clear();
        foreach (ContactId id in Views.Keys)
        {
            if (!_present.Contains(id))
                _removed.Add(id);
        }

        foreach (ContactId id in _removed)
        {
            ContactView view = Views[id];
            parent.RemoveChild(view.Root);
            view.Root.QueueFree();
            Views.Remove(id);
            Selected.Remove(id);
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
        foreach (ContactView view in Views.Values)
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
        if (camera.Projection != Camera3D.ProjectionType.Perspective)
        {
            return UpdateLod(camera.Size, ref remainingInstantiations);
        }

        Vector3 camPos = camera.Position;
        float twoTanHalfFov = 2f * MathF.Tan(camera.Fov * (MathF.PI / 360f));
        int switches = 0;
        foreach (ContactView view in Views.Values)
        {
            float effectiveSize = CameraRig.ComputeEffectiveCameraSize(camPos, view.Root.Position, twoTanHalfFov);
            if (view.UpdateLod(effectiveSize, ref remainingInstantiations)) switches++;
        }
        return switches;
    }

    internal void Clear()
    {
        foreach (ContactView view in Views.Values)
        {
            parent.RemoveChild(view.Root);
            view.Root.QueueFree();
        }
        Views.Clear();
        Selected.Clear();
        _present.Clear();
        _removed.Clear();
    }
}
