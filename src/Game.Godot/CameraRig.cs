using DeadGround.Sandbox;
using Godot;
using NumericsVector3 = System.Numerics.Vector3;

namespace DeadGround.Client;

/// <summary>
/// Connects the frame-rate independent CameraModel to Godot's Camera3D.
/// Eliminates double input processing and provides smooth zoom and panning.
/// </summary>
internal sealed class CameraRig
{
    public const float DefaultPerspectiveFov = 43f;
    public const float MinGroundClickRayDownY = -0.035f;

    private readonly Camera3D _camera;
    private readonly CameraModel _model;
    private readonly OrbitCameraPose _orbit = new();
    private Vector3 _defaultFocus;
    private float _defaultSize;
    private float _shakeTrauma;
    private float _shakePhase;
    private float _effectivePitch = OrbitCameraPose.DefaultPitch;

    public CameraModel Model => _model;
    public Vector3 Focus => new(_model.Focus.X, _model.Focus.Y, _model.Focus.Z);
    public float Size => _model.CurrentSize;
    public float TargetSize => _model.TargetSize;
    public Vector3 DefaultFocus => _defaultFocus;
    public float DefaultSize => _defaultSize;
    public float ViewYaw => _orbit.Yaw;
    public float ViewPitch => _orbit.Pitch;
    public float EffectivePitch => _effectivePitch;
    public float Fov => _camera.Fov;
    public bool IsPerspective => _camera.Projection == Camera3D.ProjectionType.Perspective;
    public Func<float, float, float>? GroundHeight { get; set; }

    public void SetPerspective(bool enabled, float fov = DefaultPerspectiveFov)
    {
        _camera.Projection = enabled ? Camera3D.ProjectionType.Perspective : Camera3D.ProjectionType.Orthogonal;
        _camera.Fov = Math.Clamp(fov, 25f, 80f);
        SyncCamera();
    }

    public static float ComputeEffectiveCameraSize(Camera3D camera, Vector3 worldPos)
    {
        if (camera.Projection != Camera3D.ProjectionType.Perspective)
        {
            return camera.Size;
        }
        float twoTanHalfFov = 2f * MathF.Tan(camera.Fov * (MathF.PI / 360f));
        return ComputeEffectiveCameraSize(camera.Position, worldPos, twoTanHalfFov);
    }

    internal static float ComputeEffectiveCameraSize(Vector3 cameraPos, Vector3 worldPos, float twoTanHalfFov)
    {
        float dist = cameraPos.DistanceTo(worldPos);
        return dist * twoTanHalfFov;
    }

    public static bool TryIntersectHorizontalPlane(
        Camera3D camera,
        Vector2 screenPos,
        float planeY,
        float maxRayDistance,
        out Vector3 hit)
    {
        hit = default;
        Vector3 origin = camera.ProjectRayOrigin(screenPos);
        Vector3 dir = camera.ProjectRayNormal(screenPos);
        if (camera.Projection == Camera3D.ProjectionType.Perspective)
        {
            if (dir.Y > MinGroundClickRayDownY) return false;
        }
        else if (MathF.Abs(dir.Y) < 1e-5f)
        {
            return false;
        }

        float t = (planeY - origin.Y) / dir.Y;
        if (t < 0f || t > maxRayDistance) return false;
        hit = origin + dir * t;
        return true;
    }

    public void DragOrbit(Vector2 relative)
    {
        _orbit.Drag(relative.X, relative.Y);
        SyncCamera();
    }

    public float FarClipMargin { get; set; } = 1000f;

    public void Orbit(float yawDelta, float pitchDelta)
    {
        _orbit.Rotate(yawDelta, pitchDelta);
        SyncCamera();
    }

    public void ResetOrbit()
    {
        _orbit.Reset();
        SyncCamera();
    }

    public bool HandleZoomInput(InputEvent input)
    {
        if (input is InputEventMagnifyGesture magnify)
        {
            ZoomByScale(magnify.Factor);
            return true;
        }
        if (input is InputEventMouseButton { Pressed: true } wheel &&
            wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            float steps = wheel.Factor > 0f ? wheel.Factor : 1f;
            ZoomSteps(wheel.ButtonIndex == MouseButton.WheelUp ? steps : -steps);
            return true;
        }
        return false;
    }

    public CameraRig(Camera3D camera, Vector3 initialFocus, float initialSize, float mapWidth, float mapDepth)
    {
        _camera = camera;
        _defaultFocus = initialFocus;
        _defaultSize = initialSize;

        _model = new CameraModel(new NumericsVector3(initialFocus.X, initialFocus.Y, initialFocus.Z), initialSize);
        _model.SetBounds(0f, mapWidth, 0f, mapDepth);
        float maxSize = Mathf.Max(175f, mapWidth * 1.25f);
        _model.SetSizeLimits(35f, maxSize);

        SyncCamera();
    }

    public void SetDefaultView(Vector3 defaultFocus, float defaultSize)
    {
        _defaultFocus = defaultFocus;
        _defaultSize = defaultSize;
    }

    public void ResetToDefault()
    {
        _shakeTrauma = 0f;
        _orbit.Reset();
        _model.Reset(new NumericsVector3(_defaultFocus.X, _defaultFocus.Y, _defaultFocus.Z), _defaultSize);
        SyncCamera();
    }

    public void CenterOn(Vector3 focus)
    {
        _shakeTrauma = 0f;
        float x = Mathf.Clamp(focus.X, _model.MinX, _model.MaxX);
        float z = Mathf.Clamp(focus.Z, _model.MinZ, _model.MaxZ);
        _model.Focus = new NumericsVector3(x, focus.Y, z);
        SyncCamera();
    }

    // Subtle distance-attenuated camera shockwave impulse for nearby artillery impacts and vehicle explosions.
    public void AddBlastShake(Vector3 worldPos, float strength)
    {
        if (strength <= 0f) return;
        float dx = worldPos.X - _model.Focus.X;
        float dz = worldPos.Z - _model.Focus.Z;
        float dist = MathF.Sqrt(dx * dx + dz * dz);
        float maxRadius = MathF.Max(220f, _model.CurrentSize * 1.45f);
        if (dist >= maxRadius) return;
        float falloff = 1f - dist / maxRadius;
        float impulse = strength * falloff * falloff;
        _shakeTrauma = MathF.Min(1.0f, _shakeTrauma + impulse * 0.62f);
    }

    public void ClearInput()
    {
        _model.ClearInput();
    }

    public void ZoomIn()
    {
        _model.ZoomIn();
    }

    public void ZoomOut()
    {
        _model.ZoomOut();
    }

    public void ZoomSteps(float steps) => _model.ZoomSteps(steps);

    public void ZoomByScale(float scale) => _model.ZoomByScale(scale);

    public void Update(double delta, bool allowInput = true)
    {
        // Clamp delta to prevent massive warps after resuming from background or long stalls
        float clampedDelta = (float)Mathf.Clamp(delta, 0.0, 0.1);

        if (allowInput)
        {
            float dx = 0f, dz = 0f;
            if (Input.IsPhysicalKeyPressed(Key.A) || Input.IsKeyPressed(Key.A) || Input.IsPhysicalKeyPressed(Key.Left) || Input.IsKeyPressed(Key.Left)) dx--;
            if (Input.IsPhysicalKeyPressed(Key.D) || Input.IsKeyPressed(Key.D) || Input.IsPhysicalKeyPressed(Key.Right) || Input.IsKeyPressed(Key.Right)) dx++;
            if (Input.IsPhysicalKeyPressed(Key.W) || Input.IsKeyPressed(Key.W) || Input.IsPhysicalKeyPressed(Key.Up) || Input.IsKeyPressed(Key.Up)) dz--;
            if (Input.IsPhysicalKeyPressed(Key.S) || Input.IsKeyPressed(Key.S) || Input.IsPhysicalKeyPressed(Key.Down) || Input.IsKeyPressed(Key.Down)) dz++;
            System.Numerics.Vector2 direction = _orbit.GroundInput(dx, dz);
            _model.SetInput(direction.X, direction.Y);
        }
        else
        {
            _model.ClearInput();
        }

        _model.Update(clampedDelta);
        if (_shakeTrauma > 0f)
        {
            _shakeTrauma = MathF.Max(0f, _shakeTrauma - clampedDelta * 2.6f);
            _shakePhase += clampedDelta * 58f;
        }
        SyncCamera();
    }

    internal static float CameraDistance(float size) => OrbitCameraPose.Distance(size, OrbitCameraPose.DefaultPitch);

    private void SyncCamera()
    {
        float size = _model.CurrentSize;
        float distance = IsPerspective
            ? MathF.Max(size / (2f * MathF.Tan(_camera.Fov * MathF.PI / 360f)), 12f / MathF.Sin(_orbit.Pitch))
            : OrbitCameraPose.Distance(size, _orbit.Pitch);
        _camera.Size = size;
        Vector3 focus = new(_model.Focus.X, _model.Focus.Y, _model.Focus.Z);
        if (_shakeTrauma > 0.001f)
        {
            float amp = _shakeTrauma * _shakeTrauma * Math.Clamp(size * 0.0085f, 0.25f, 1.35f);
            float sx = MathF.Sin(_shakePhase) * 0.72f + MathF.Sin(_shakePhase * 2.31f + 1.1f) * 0.28f;
            float sy = MathF.Cos(_shakePhase * 1.47f + 0.4f) * 0.65f + MathF.Sin(_shakePhase * 2.93f) * 0.35f;
            float sz = MathF.Cos(_shakePhase * 1.13f + 2.2f) * 0.72f + MathF.Cos(_shakePhase * 2.17f) * 0.28f;
            focus += new Vector3(sx * amp, sy * amp * 0.45f, sz * amp);
        }
        System.Numerics.Vector3 offset = _orbit.OffsetDirection;
        Vector3 position = focus + new Vector3(offset.X, offset.Y, offset.Z) * distance;
        if (GroundHeight is not null)
            position.Y = MathF.Max(position.Y, GroundHeight(position.X, position.Z) + 6f);
        Vector3 toCamera = position - focus;
        float horizDist = MathF.Sqrt(toCamera.X * toCamera.X + toCamera.Z * toCamera.Z);
        _effectivePitch = MathF.Atan2(MathF.Max(0f, toCamera.Y), MathF.Max(1e-4f, horizDist));
        _camera.Position = position;
        _camera.Near = IsPerspective ? Math.Clamp(distance * 0.005f, 0.25f, 8.0f) : 0.05f;
        float sinPitch = MathF.Sin(MathF.Max(_effectivePitch, 0.15f));
        _camera.Far = distance + size / sinPitch + FarClipMargin;
        _camera.LookAt(focus, Vector3.Up);
    }
}
