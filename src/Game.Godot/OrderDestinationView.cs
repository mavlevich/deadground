using Godot;

namespace DeadGround.Client;

public enum OrderMarkerVisualState : byte
{
    Hidden = 0,
    Sent = 1,
    Processing = 2,
    PathFound = 3,
    Failed = 4,
    Partial = 5
}

/// <summary>
/// 3D destination marker showing order status (sent, route searching, path found, failed, partial).
/// Includes ghost preview ring for adjusted target positions.
/// Allocation-free during per-frame updates.
/// </summary>
internal sealed partial class OrderDestinationView : Node3D
{
    private readonly Node3D _markerRoot;
    private readonly MeshInstance3D _ring;
    private readonly MeshInstance3D _centerDot;
    private readonly MeshInstance3D _ghostRing;
    private readonly Node3D _facingArrowRoot;
    private readonly MeshInstance3D _facingArrowShaft;
    private readonly MeshInstance3D _facingArrowHead;

    private readonly StandardMaterial3D _matSent;
    private readonly StandardMaterial3D _matProcessing;
    private readonly StandardMaterial3D _matSuccess;
    private readonly StandardMaterial3D _matFailed;
    private readonly StandardMaterial3D _matPartial;
    private readonly StandardMaterial3D _matGhost;
    private readonly ImmediateMesh _zoneCircleMesh = new();
    private readonly MeshInstance3D _zoneCircle;
    private readonly StandardMaterial3D _matZoneValid;
    private readonly StandardMaterial3D _matZoneBlocked;
    private readonly StandardMaterial3D _matZoneOuterValid;
    private readonly StandardMaterial3D _matZoneOuterBlocked;
    private float _cachedZoneX = float.NaN;
    private float _cachedZoneZ = float.NaN;
    private float _cachedZoneRadius = -1f;
    private float _cachedZoneOuterRadius = -1f;
    private float _cachedZoneElevOffset = float.NaN;
    private bool _cachedZoneValid;

    private readonly Node3D _bridgeGhostRoot;
    private readonly MeshInstance3D _bridgeGhostDeck;
    private readonly MeshInstance3D _bridgeGhostRailLeft;
    private readonly MeshInstance3D _bridgeGhostRailRight;
    private readonly MeshInstance3D _bridgeGhostCapNear;
    private readonly MeshInstance3D _bridgeGhostCapFar;
    private readonly MeshInstance3D _bridgeApproachRing;
    private readonly ShaderMaterial _matBridgeDeckValid;
    private readonly ShaderMaterial _matBridgeDeckBlocked;
    private readonly StandardMaterial3D _matBridgeRailValid;
    private readonly StandardMaterial3D _matBridgeRailBlocked;
    private bool _cachedBridgeGhostValid;
    private static readonly StringName GhostSpanLengthParam = "span_length";

    internal bool IsZoneCircleVisible => _zoneCircle.Visible;
    internal bool IsZoneCircleValid => _cachedZoneValid;
    internal bool IsBridgeGhostVisible => _bridgeGhostRoot.Visible;
    internal bool IsBridgeGhostValid => _cachedBridgeGhostValid;

    private OrderMarkerVisualState _state = OrderMarkerVisualState.Hidden;
    private double _timeInState;
    private Vector3 _targetPosition;

    public const int MaxGroupSlots = 128;

    internal sealed class PooledMarker
    {
        public readonly Node3D Root;
        public readonly MeshInstance3D Ring;
        public readonly MeshInstance3D CenterDot;
        public readonly MeshInstance3D GhostRing;
        public readonly Node3D FacingArrowRoot;
        public readonly MeshInstance3D FacingArrowShaft;
        public readonly MeshInstance3D FacingArrowHead;

        public OrderMarkerVisualState State = OrderMarkerVisualState.Hidden;
        public double TimeInState;
        public bool IsActive;

        public PooledMarker(
            Node3D parent,
            TorusMesh ringMesh,
            CylinderMesh dotMesh,
            TorusMesh ghostMesh,
            BoxMesh shaftMesh,
            CylinderMesh headMesh,
            StandardMaterial3D initialMat,
            StandardMaterial3D ghostMat)
        {
            Root = new Node3D { Visible = false };
            parent.AddChild(Root);

            Ring = new MeshInstance3D
            {
                Mesh = ringMesh,
                Scale = new Vector3(1f, 0.15f, 1f),
                MaterialOverride = initialMat
            };
            Root.AddChild(Ring);

            CenterDot = new MeshInstance3D
            {
                Mesh = dotMesh,
                MaterialOverride = initialMat
            };
            Root.AddChild(CenterDot);

            GhostRing = new MeshInstance3D
            {
                Mesh = ghostMesh,
                Scale = new Vector3(1f, 0.15f, 1f),
                MaterialOverride = ghostMat,
                Visible = false
            };
            Root.AddChild(GhostRing);

            FacingArrowRoot = new Node3D { Visible = false };
            Root.AddChild(FacingArrowRoot);

            FacingArrowShaft = new MeshInstance3D
            {
                Mesh = shaftMesh,
                Position = new Vector3(0f, 0.05f, -1.0f),
                MaterialOverride = initialMat
            };
            FacingArrowRoot.AddChild(FacingArrowShaft);

            FacingArrowHead = new MeshInstance3D
            {
                Mesh = headMesh,
                Rotation = new Vector3(-Mathf.Pi / 2f, 0f, 0f),
                Position = new Vector3(0f, 0.05f, -2.4f),
                MaterialOverride = initialMat
            };
            FacingArrowRoot.AddChild(FacingArrowHead);
        }

        public void ApplyMaterial(StandardMaterial3D mat)
        {
            Ring.MaterialOverride = mat;
            CenterDot.MaterialOverride = mat;
            FacingArrowShaft.MaterialOverride = mat;
            FacingArrowHead.MaterialOverride = mat;
        }

        public void Hide()
        {
            Root.Visible = false;
            GhostRing.Visible = false;
            FacingArrowRoot.Visible = false;
            IsActive = false;
            State = OrderMarkerVisualState.Hidden;
            TimeInState = 0;
        }
    }

    private readonly PooledMarker[] _markerPool = new PooledMarker[MaxGroupSlots];
    private int _activeGroupSlotCount;
    public int ActiveGroupSlotCount => _activeGroupSlotCount;

    private readonly PooledMarker[] _previewPool = new PooledMarker[MaxGroupSlots];
    private int _activePreviewSlotCount;
    public int ActivePreviewSlotCount => _activePreviewSlotCount;

    public OrderMarkerVisualState CurrentState => _state;
    public Vector3 TargetPosition => _targetPosition;
    internal bool IsGhostVisible => _ghostRing.Visible;
    internal bool IsGhostVisibleInTree => _ghostRing.IsVisibleInTree();
    internal bool IsSubmittedMarkerVisible => _markerRoot.Visible;
    internal bool IsSubmittedMarkerVisibleInTree => _markerRoot.IsVisibleInTree();
    internal Vector3 GhostPosition => _ghostRing.Position;
    internal bool IsFacingArrowVisible => _facingArrowRoot.Visible;
    internal bool IsFacingArrowVisibleInTree => _facingArrowRoot.IsVisibleInTree();
    internal float FacingArrowYaw => _facingArrowRoot.Rotation.Y;
    internal Vector3 FacingArrowPosition => _facingArrowRoot.Position;
    internal float ZoneCircleElevationOffset => _cachedZoneElevOffset;

    public OrderDestinationView()
    {
        _matSent = CreateUnshadedMaterial(HudTheme.Accent);
        _matProcessing = CreateUnshadedMaterial(HudTheme.Muted);
        _matSuccess = CreateUnshadedMaterial(HudTheme.Text);
        _matFailed = CreateUnshadedMaterial(HudTheme.Danger);
        _matPartial = CreateUnshadedMaterial(HudTheme.Accent);

        _matGhost = new StandardMaterial3D
        {
            AlbedoColor = new Color(HudTheme.Accent, 0.5f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };

        _matZoneValid = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.28f, 0.92f, 0.46f, 0.85f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };

        _matZoneBlocked = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.96f, 0.28f, 0.24f, 0.85f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };

        _matZoneOuterValid = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.96f, 0.72f, 0.24f, 0.42f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };

        _matZoneOuterBlocked = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.96f, 0.28f, 0.24f, 0.35f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };

        _zoneCircle = new MeshInstance3D
        {
            Name = "ZonePreviewCircle",
            Mesh = _zoneCircleMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        AddChild(_zoneCircle);

        _matBridgeDeckValid = CreateBridgeGhostBlueprintMaterial(new Color(0.28f, 0.80f, 0.56f, 1.0f), valid: true);
        _matBridgeDeckBlocked = CreateBridgeGhostBlueprintMaterial(new Color(0.90f, 0.28f, 0.24f, 1.0f), valid: false);
        _matBridgeRailValid = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.32f, 0.84f, 0.60f, 0.72f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };
        _matBridgeRailBlocked = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.92f, 0.30f, 0.25f, 0.76f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true
        };

        _bridgeGhostRoot = new Node3D { Name = "BridgePlacementGhostRoot", Visible = false };
        AddChild(_bridgeGhostRoot);

        PlaneMesh deckQuad = new() { Size = Vector2.One };
        BoxMesh unitBox = new() { Size = Vector3.One };
        _bridgeGhostDeck = new MeshInstance3D
        {
            Name = "BridgeGhostDeck",
            Mesh = deckQuad,
            MaterialOverride = _matBridgeDeckValid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _bridgeGhostRoot.AddChild(_bridgeGhostDeck);

        _bridgeGhostRailLeft = new MeshInstance3D
        {
            Name = "BridgeGhostRailLeft",
            Mesh = unitBox,
            MaterialOverride = _matBridgeRailValid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _bridgeGhostRoot.AddChild(_bridgeGhostRailLeft);

        _bridgeGhostRailRight = new MeshInstance3D
        {
            Name = "BridgeGhostRailRight",
            Mesh = unitBox,
            MaterialOverride = _matBridgeRailValid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _bridgeGhostRoot.AddChild(_bridgeGhostRailRight);

        _bridgeGhostCapNear = new MeshInstance3D
        {
            Name = "BridgeGhostCapNear",
            Mesh = unitBox,
            MaterialOverride = _matBridgeRailValid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _bridgeGhostRoot.AddChild(_bridgeGhostCapNear);

        _bridgeGhostCapFar = new MeshInstance3D
        {
            Name = "BridgeGhostCapFar",
            Mesh = unitBox,
            MaterialOverride = _matBridgeRailValid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _bridgeGhostRoot.AddChild(_bridgeGhostCapFar);

        _bridgeApproachRing = new MeshInstance3D
        {
            Name = "BridgeApproachRing",
            Mesh = new TorusMesh { InnerRadius = 2.15f, OuterRadius = 2.40f, Rings = 28, RingSegments = 8 },
            Scale = new Vector3(1f, 0.12f, 1f),
            MaterialOverride = _matBridgeRailValid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        AddChild(_bridgeApproachRing);

        TorusMesh ringMesh = new()
        {
            InnerRadius = 1.35f,
            OuterRadius = 1.65f,
            Rings = 24,
            RingSegments = 8
        };

        CylinderMesh dotMesh = new()
        {
            TopRadius = 0.25f,
            BottomRadius = 0.25f,
            Height = 0.08f
        };

        TorusMesh ghostMesh = new()
        {
            InnerRadius = 1.0f,
            OuterRadius = 1.25f,
            Rings = 20,
            RingSegments = 8
        };

        _markerRoot = new Node3D { Name = "SubmittedMarkerRoot", Visible = false };
        AddChild(_markerRoot);

        _ring = new MeshInstance3D
        {
            Mesh = ringMesh,
            Scale = new Vector3(1f, 0.15f, 1f),
            MaterialOverride = _matSent
        };
        _markerRoot.AddChild(_ring);

        _centerDot = new MeshInstance3D
        {
            Mesh = dotMesh,
            MaterialOverride = _matSent
        };
        _markerRoot.AddChild(_centerDot);

        _ghostRing = new MeshInstance3D
        {
            Mesh = ghostMesh,
            Scale = new Vector3(1f, 0.15f, 1f),
            MaterialOverride = _matGhost,
            Visible = false
        };
        AddChild(_ghostRing);

        _facingArrowRoot = new Node3D { Name = "FacingArrowRoot", Visible = false };
        AddChild(_facingArrowRoot);

        BoxMesh shaftMesh = new()
        {
            Size = new Vector3(0.24f, 0.08f, 2.0f)
        };
        _facingArrowShaft = new MeshInstance3D
        {
            Mesh = shaftMesh,
            Position = new Vector3(0f, 0.05f, -1.0f),
            MaterialOverride = _matSent
        };
        _facingArrowRoot.AddChild(_facingArrowShaft);

        CylinderMesh headMesh = new()
        {
            TopRadius = 0.0f,
            BottomRadius = 0.45f,
            Height = 0.8f
        };
        _facingArrowHead = new MeshInstance3D
        {
            Mesh = headMesh,
            Rotation = new Vector3(-Mathf.Pi / 2f, 0f, 0f),
            Position = new Vector3(0f, 0.05f, -2.4f),
            MaterialOverride = _matSent
        };
        _facingArrowRoot.AddChild(_facingArrowHead);

        for (int i = 0; i < MaxGroupSlots; i++)
        {
            _markerPool[i] = new PooledMarker(
                this,
                ringMesh,
                dotMesh,
                ghostMesh,
                shaftMesh,
                headMesh,
                _matSent,
                _matGhost);

            _previewPool[i] = new PooledMarker(
                this,
                ringMesh,
                dotMesh,
                ghostMesh,
                shaftMesh,
                headMesh,
                _matSent,
                _matGhost);
        }

        Visible = true;
    }

    private static StandardMaterial3D CreateUnshadedMaterial(Color color) => new()
    {
        AlbedoColor = color,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        DisableFog = true
    };

    public void Show(Vector3 worldPos, OrderMarkerVisualState state)
    {
        _targetPosition = worldPos;
        _markerRoot.Position = worldPos;
        _state = state;
        _timeInState = 0;
        _markerRoot.Visible = state != OrderMarkerVisualState.Hidden;
        ApplyMaterialForState(state);
    }

    public void SetState(OrderMarkerVisualState state)
    {
        _state = state;
        _timeInState = 0;
        _markerRoot.Visible = state != OrderMarkerVisualState.Hidden;
        ApplyMaterialForState(state);
        SetGroupState(state);
    }

    public StandardMaterial3D GetMaterialForState(OrderMarkerVisualState state) => state switch
    {
        OrderMarkerVisualState.Sent => _matSent,
        OrderMarkerVisualState.Processing => _matProcessing,
        OrderMarkerVisualState.PathFound => _matSuccess,
        OrderMarkerVisualState.Failed => _matFailed,
        OrderMarkerVisualState.Partial => _matPartial,
        _ => _matSent
    };

    private void ApplyMaterialForState(OrderMarkerVisualState state)
    {
        StandardMaterial3D mat = GetMaterialForState(state);
        _ring.MaterialOverride = mat;
        _centerDot.MaterialOverride = mat;
    }

    public void ShowGroupSlots(
        ReadOnlySpan<Vector3> targets,
        ReadOnlySpan<bool> isAdjusted,
        ReadOnlySpan<Vector3> originalTargets,
        float? facing,
        OrderMarkerVisualState state)
    {
        _state = state;
        _activeGroupSlotCount = Math.Min(targets.Length, MaxGroupSlots);
        StandardMaterial3D mat = GetMaterialForState(state);

        for (int i = 0; i < _activeGroupSlotCount; i++)
        {
            PooledMarker marker = _markerPool[i];
            marker.Root.Position = targets[i];
            marker.Root.Visible = true;
            marker.IsActive = true;
            marker.State = state;
            marker.TimeInState = 0;
            marker.ApplyMaterial(mat);

            if (isAdjusted.Length > i && isAdjusted[i] && originalTargets.Length > i)
            {
                marker.GhostRing.Position = originalTargets[i] - targets[i];
                marker.GhostRing.Visible = true;
            }
            else
            {
                marker.GhostRing.Visible = false;
            }

            if (facing.HasValue)
            {
                marker.FacingArrowRoot.Rotation = new Vector3(0f, facing.Value, 0f);
                marker.FacingArrowRoot.Visible = true;
            }
            else
            {
                marker.FacingArrowRoot.Visible = false;
            }
        }

        for (int i = _activeGroupSlotCount; i < MaxGroupSlots; i++)
        {
            _markerPool[i].Hide();
        }
    }

    public void SetGroupState(OrderMarkerVisualState state)
    {
        _state = state;
        StandardMaterial3D mat = GetMaterialForState(state);
        for (int i = 0; i < _activeGroupSlotCount; i++)
        {
            _markerPool[i].State = state;
            _markerPool[i].TimeInState = 0;
            _markerPool[i].ApplyMaterial(mat);
        }
    }

    public void ClearGroupSlots()
    {
        for (int i = 0; i < _activeGroupSlotCount; i++)
        {
            _markerPool[i].Hide();
        }
        _activeGroupSlotCount = 0;
    }

    public void ShowGroupPreviewSlots(
        ReadOnlySpan<Vector3> targets,
        ReadOnlySpan<bool> isAdjusted,
        ReadOnlySpan<Vector3> originalTargets,
        float? facing)
    {
        _activePreviewSlotCount = Math.Min(targets.Length, MaxGroupSlots);
        StandardMaterial3D mat = _matSent;

        for (int i = 0; i < _activePreviewSlotCount; i++)
        {
            PooledMarker marker = _previewPool[i];
            marker.Root.Position = targets[i];
            marker.Root.Visible = true;
            marker.IsActive = true;
            marker.State = OrderMarkerVisualState.Sent;
            marker.TimeInState = 0;
            marker.ApplyMaterial(mat);

            if (isAdjusted.Length > i && isAdjusted[i] && originalTargets.Length > i)
            {
                marker.GhostRing.Position = originalTargets[i] - targets[i];
                marker.GhostRing.Visible = true;
            }
            else
            {
                marker.GhostRing.Visible = false;
            }

            if (facing.HasValue)
            {
                marker.FacingArrowRoot.Rotation = new Vector3(0f, facing.Value, 0f);
                marker.FacingArrowRoot.Visible = true;
            }
            else
            {
                marker.FacingArrowRoot.Visible = false;
            }
        }

        for (int i = _activePreviewSlotCount; i < MaxGroupSlots; i++)
        {
            if (_previewPool[i].IsActive)
            {
                _previewPool[i].Hide();
            }
        }
    }

    public void ClearGroupPreviewSlots()
    {
        for (int i = 0; i < _activePreviewSlotCount; i++)
        {
            _previewPool[i].Hide();
        }
        _activePreviewSlotCount = 0;
    }

    public void ShowGhost(Vector3 worldPos)
    {
        _ghostRing.Position = worldPos;
        _ghostRing.Visible = true;
    }

    public void HideGhost()
    {
        _ghostRing.Visible = false;
    }

    public void Update(double delta)
    {
        if (_activeGroupSlotCount > 0)
        {
            for (int i = 0; i < _activeGroupSlotCount; i++)
            {
                PooledMarker marker = _markerPool[i];
                if (!marker.IsActive) continue;

                marker.TimeInState += delta;
                switch (marker.State)
                {
                    case OrderMarkerVisualState.Sent:
                        {
                            float pulse = 1.0f + 0.08f * MathF.Sin((float)marker.TimeInState * 8.0f);
                            marker.Ring.Scale = new Vector3(pulse, 0.15f, pulse);
                            break;
                        }
                    case OrderMarkerVisualState.Processing:
                        {
                            float pulse = 1.0f + 0.14f * MathF.Sin((float)marker.TimeInState * 10.0f);
                            marker.Ring.Scale = new Vector3(pulse, 0.15f, pulse);
                            break;
                        }
                    case OrderMarkerVisualState.PathFound:
                        {
                            float pulse = 1.0f + 0.03f * MathF.Sin((float)marker.TimeInState * 3.0f);
                            marker.Ring.Scale = new Vector3(pulse, 0.15f, pulse);
                            if (marker.TimeInState > 3.0)
                            {
                                float fade = (float)Math.Clamp(1.0 - (marker.TimeInState - 3.0) / 1.5, 0.0, 1.0);
                                if (fade <= 0f)
                                {
                                    marker.Hide();
                                }
                            }
                            break;
                        }
                    case OrderMarkerVisualState.Failed:
                        {
                            marker.Ring.Scale = new Vector3(1.1f, 0.15f, 1.1f);
                            if (marker.TimeInState > 1.2)
                            {
                                float fade = (float)Math.Clamp(1.0 - (marker.TimeInState - 1.2) / 0.8, 0.0, 1.0);
                                if (fade <= 0f)
                                {
                                    marker.Hide();
                                }
                            }
                            break;
                        }
                    case OrderMarkerVisualState.Partial:
                        {
                            float pulse = 1.0f + 0.06f * MathF.Sin((float)marker.TimeInState * 5.0f);
                            marker.Ring.Scale = new Vector3(pulse, 0.15f, pulse);
                            if (marker.TimeInState > 4.0)
                            {
                                float fade = (float)Math.Clamp(1.0 - (marker.TimeInState - 4.0) / 1.5, 0.0, 1.0);
                                if (fade <= 0f)
                                {
                                    marker.Hide();
                                }
                            }
                            break;
                        }
                }

                if (marker.GhostRing.Visible)
                {
                    float ghostPulse = 1.0f + 0.05f * MathF.Sin((float)marker.TimeInState * 6.0f);
                    marker.GhostRing.Scale = new Vector3(ghostPulse, 0.15f, ghostPulse);
                }
            }
        }

        if (_activePreviewSlotCount > 0)
        {
            for (int i = 0; i < _activePreviewSlotCount; i++)
            {
                PooledMarker marker = _previewPool[i];
                if (!marker.IsActive) continue;

                marker.TimeInState += delta;
                float pulse = 1.0f + 0.08f * MathF.Sin((float)marker.TimeInState * 8.0f);
                marker.Ring.Scale = new Vector3(pulse, 0.15f, pulse);

                if (marker.GhostRing.Visible)
                {
                    float ghostPulse = 1.0f + 0.05f * MathF.Sin((float)marker.TimeInState * 6.0f);
                    marker.GhostRing.Scale = new Vector3(ghostPulse, 0.15f, ghostPulse);
                }
            }
        }

        if (!_markerRoot.Visible && !_ghostRing.Visible) return;

        _timeInState += delta;

        if (_markerRoot.Visible)
        {
            switch (_state)
            {
                case OrderMarkerVisualState.Sent:
                    {
                        float pulse = 1.0f + 0.08f * MathF.Sin((float)_timeInState * 8.0f);
                        _ring.Scale = new Vector3(pulse, 0.15f, pulse);
                        break;
                    }
                case OrderMarkerVisualState.Processing:
                    {
                        float pulse = 1.0f + 0.14f * MathF.Sin((float)_timeInState * 10.0f);
                        _ring.Scale = new Vector3(pulse, 0.15f, pulse);
                        break;
                    }
                case OrderMarkerVisualState.PathFound:
                    {
                        float pulse = 1.0f + 0.03f * MathF.Sin((float)_timeInState * 3.0f);
                        _ring.Scale = new Vector3(pulse, 0.15f, pulse);
                        if (_timeInState > 3.0)
                        {
                            float fade = (float)Math.Clamp(1.0 - (_timeInState - 3.0) / 1.5, 0.0, 1.0);
                            if (fade <= 0f)
                            {
                                ClearSubmittedMarker();
                            }
                        }
                        break;
                    }
                case OrderMarkerVisualState.Failed:
                    {
                        // Flash red 3 times in 1.2s, then fade out
                        float flash = (MathF.Sin((float)_timeInState * 16.0f) > 0f) ? 1.0f : 0.35f;
                        _ring.Scale = new Vector3(1.1f, 0.15f, 1.1f);
                        if (_timeInState > 1.2)
                        {
                            float fade = (float)Math.Clamp(1.0 - (_timeInState - 1.2) / 0.8, 0.0, 1.0);
                            if (fade <= 0f)
                            {
                                ClearSubmittedMarker();
                            }
                        }
                        break;
                    }
                case OrderMarkerVisualState.Partial:
                    {
                        float pulse = 1.0f + 0.06f * MathF.Sin((float)_timeInState * 5.0f);
                        _ring.Scale = new Vector3(pulse, 0.15f, pulse);
                        if (_timeInState > 4.0)
                        {
                            float fade = (float)Math.Clamp(1.0 - (_timeInState - 4.0) / 1.5, 0.0, 1.0);
                            if (fade <= 0f)
                            {
                                ClearSubmittedMarker();
                            }
                        }
                        break;
                    }
            }
        }

        if (_ghostRing.Visible)
        {
            float ghostPulse = 1.0f + 0.05f * MathF.Sin((float)_timeInState * 6.0f);
            _ghostRing.Scale = new Vector3(ghostPulse, 0.15f, ghostPulse);
        }
    }

    public void ShowFacingArrow(Vector3 origin, float yaw)
    {
        _facingArrowRoot.Position = origin;
        _facingArrowRoot.Rotation = new Vector3(0f, yaw, 0f);
        _facingArrowRoot.Visible = true;
    }

    public void HideFacingArrow()
    {
        _facingArrowRoot.Visible = false;
    }

    public void ClearSubmittedMarker()
    {
        _markerRoot.Visible = false;
        _state = OrderMarkerVisualState.Hidden;
        _timeInState = 0;
        HideFacingArrow();
    }

    public void ShowZoneCircle(
        DeadGround.Engine.HeightMap map,
        float centerX,
        float centerZ,
        float radius,
        bool valid,
        float outerSplashRadius = 0f,
        float elevationOffset = 0f)
    {
        float effectiveOuter = outerSplashRadius > radius + 0.5f ? outerSplashRadius : 0f;
        if (_zoneCircle.Visible &&
            MathF.Abs(centerX - _cachedZoneX) < 0.15f &&
            MathF.Abs(centerZ - _cachedZoneZ) < 0.15f &&
            MathF.Abs(radius - _cachedZoneRadius) < 0.05f &&
            MathF.Abs(effectiveOuter - _cachedZoneOuterRadius) < 0.05f &&
            MathF.Abs(elevationOffset - _cachedZoneElevOffset) < 0.05f &&
            valid == _cachedZoneValid)
        {
            return;
        }

        _cachedZoneX = centerX;
        _cachedZoneZ = centerZ;
        _cachedZoneRadius = radius;
        _cachedZoneOuterRadius = effectiveOuter;
        _cachedZoneElevOffset = elevationOffset;
        _cachedZoneValid = valid;

        _zoneCircleMesh.ClearSurfaces();
        const int segments = 48;
        const float step = Mathf.Tau / segments;
        float halfBand = Math.Clamp(radius * 0.016f, 0.35f, 0.80f);
        float innerR = MathF.Max(0.25f, radius - halfBand);
        float outerR = radius + halfBand;
        StandardMaterial3D mat = valid ? _matZoneValid : _matZoneBlocked;

        _zoneCircleMesh.SurfaceBegin(Mesh.PrimitiveType.TriangleStrip, mat);
        for (int i = 0; i <= segments; i++)
        {
            float ang = i * step;
            float cos = MathF.Cos(ang);
            float sin = MathF.Sin(ang);
            float ix = Math.Clamp(centerX + cos * innerR, 0f, map.Width);
            float iz = Math.Clamp(centerZ + sin * innerR, 0f, map.Depth);
            float ox = Math.Clamp(centerX + cos * outerR, 0f, map.Width);
            float oz = Math.Clamp(centerZ + sin * outerR, 0f, map.Depth);
            float iy = map.GetHeight(ix, iz) + elevationOffset + 0.25f;
            float oy = map.GetHeight(ox, oz) + elevationOffset + 0.25f;
            _zoneCircleMesh.SurfaceAddVertex(new Vector3(ix, iy, iz));
            _zoneCircleMesh.SurfaceAddVertex(new Vector3(ox, oy, oz));
        }
        _zoneCircleMesh.SurfaceEnd();

        if (effectiveOuter > 0f)
        {
            float outerBand = Math.Clamp(effectiveOuter * 0.012f, 0.30f, 0.65f);
            float sInnerR = MathF.Max(0.25f, effectiveOuter - outerBand);
            float sOuterR = effectiveOuter + outerBand;
            StandardMaterial3D outerMat = valid ? _matZoneOuterValid : _matZoneOuterBlocked;
            _zoneCircleMesh.SurfaceBegin(Mesh.PrimitiveType.TriangleStrip, outerMat);
            for (int i = 0; i <= segments; i++)
            {
                float ang = i * step;
                float cos = MathF.Cos(ang);
                float sin = MathF.Sin(ang);
                float ix = Math.Clamp(centerX + cos * sInnerR, 0f, map.Width);
                float iz = Math.Clamp(centerZ + sin * sInnerR, 0f, map.Depth);
                float ox = Math.Clamp(centerX + cos * sOuterR, 0f, map.Width);
                float oz = Math.Clamp(centerZ + sin * sOuterR, 0f, map.Depth);
                float iy = map.GetHeight(ix, iz) + 0.24f;
                float oy = map.GetHeight(ox, oz) + 0.24f;
                _zoneCircleMesh.SurfaceAddVertex(new Vector3(ix, iy, iz));
                _zoneCircleMesh.SurfaceAddVertex(new Vector3(ox, oy, oz));
            }
            _zoneCircleMesh.SurfaceEnd();
        }

        _zoneCircle.Visible = true;
    }

    public void HideZoneCircle()
    {
        if (_zoneCircle.Visible)
        {
            _zoneCircle.Visible = false;
        }
    }

    public void ShowBridgePlacementGhost(
        Vector3 startWorld,
        Vector3 endWorld,
        float width,
        bool valid,
        Vector3? approachWorld = null)
    {
        Vector3 span = endWorld - startWorld;
        float length = MathF.Max(span.Length(), 4.0f);
        float w = Math.Clamp(width > 0.5f ? width : 6.5f, 3.5f, 10.5f);
        Vector3 mid = (startWorld + endWorld) * 0.5f + new Vector3(0f, 0.35f, 0f);
        Vector3 flatDir = new Vector3(span.X, 0f, span.Z);
        if (flatDir.LengthSquared() < 1e-4f)
            flatDir = Vector3.Forward;
        else
            flatDir = flatDir.Normalized();

        Vector3 right = Vector3.Up.Cross(flatDir).Normalized();
        float pitch = MathF.Atan2(-(endWorld.Y - startWorld.Y), MathF.Max(1f, new Vector2(span.X, span.Z).Length()));
        Basis basis = new Basis(right, Vector3.Up, flatDir) * new Basis(Vector3.Right, pitch);

        _bridgeGhostRoot.Position = mid;
        _bridgeGhostRoot.Basis = basis;
        _bridgeGhostDeck.Position = new Vector3(0f, 0.05f, 0f);
        _bridgeGhostDeck.Scale = new Vector3(w, 1f, length);
        _bridgeGhostDeck.SetInstanceShaderParameter(GhostSpanLengthParam, length);
        _bridgeGhostRailLeft.Position = new Vector3(-w * 0.5f, 0.08f, 0f);
        _bridgeGhostRailLeft.Scale = new Vector3(0.14f, 0.08f, length);
        _bridgeGhostRailRight.Position = new Vector3(w * 0.5f, 0.08f, 0f);
        _bridgeGhostRailRight.Scale = new Vector3(0.14f, 0.08f, length);
        _bridgeGhostCapNear.Position = new Vector3(0f, 0.08f, -length * 0.5f);
        _bridgeGhostCapNear.Scale = new Vector3(w + 0.24f, 0.09f, 0.22f);
        _bridgeGhostCapFar.Position = new Vector3(0f, 0.08f, length * 0.5f);
        _bridgeGhostCapFar.Scale = new Vector3(w + 0.24f, 0.09f, 0.22f);

        if (!_bridgeGhostRoot.Visible || _cachedBridgeGhostValid != valid)
        {
            _cachedBridgeGhostValid = valid;
            ShaderMaterial deckMat = valid ? _matBridgeDeckValid : _matBridgeDeckBlocked;
            StandardMaterial3D railMat = valid ? _matBridgeRailValid : _matBridgeRailBlocked;
            _bridgeGhostDeck.MaterialOverride = deckMat;
            _bridgeGhostRailLeft.MaterialOverride = railMat;
            _bridgeGhostRailRight.MaterialOverride = railMat;
            _bridgeGhostCapNear.MaterialOverride = railMat;
            _bridgeGhostCapFar.MaterialOverride = railMat;
            _bridgeApproachRing.MaterialOverride = railMat;
        }

        if (!_bridgeGhostRoot.Visible)
        {
            _bridgeGhostRoot.Visible = true;
        }

        if (approachWorld.HasValue)
        {
            _bridgeApproachRing.Position = approachWorld.Value + new Vector3(0f, 0.22f, 0f);
            if (!_bridgeApproachRing.Visible)
                _bridgeApproachRing.Visible = true;
        }
        else if (_bridgeApproachRing.Visible)
        {
            _bridgeApproachRing.Visible = false;
        }
    }

    public void HideBridgePlacementGhost()
    {
        if (_bridgeGhostRoot.Visible)
            _bridgeGhostRoot.Visible = false;
        if (_bridgeApproachRing.Visible)
            _bridgeApproachRing.Visible = false;
    }

    private static ShaderMaterial CreateBridgeGhostBlueprintMaterial(Color tint, bool valid)
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, fog_disabled;

uniform vec3 tint_color : source_color = vec3(0.28, 0.80, 0.56);
uniform float is_valid = 1.0;
instance uniform float span_length = 80.0;

void fragment() {
    // UV.x across bridge width [0..1], UV.y along bridge span [0..1]
    float u = UV.x;
    float z_m = UV.y * max(span_length, 4.0);

    // Subtle bay divider lines every 6.75m (authentic pontoon bay length)
    float bay_frac = fract(z_m / 6.75);
    float bay_line = smoothstep(0.035, 0.0, bay_frac) + smoothstep(0.965, 1.0, bay_frac);

    // Thin longitudinal trackway guides at 26% and 74% across width
    float track_l = smoothstep(0.035, 0.0, abs(u - 0.26));
    float track_r = smoothstep(0.035, 0.0, abs(u - 0.74));

    // Directional engineering chevrons moving gently from near bank to far bank
    float chev_coord = fract((z_m - TIME * 4.5 * is_valid) / 9.0 + abs(u - 0.5) * 0.72);
    float chev = smoothstep(0.08, 0.0, abs(chev_coord - 0.5)) * smoothstep(0.46, 0.34, abs(u - 0.5));

    // Diagonal hatch when blocked
    float hatch = (1.0 - is_valid) * smoothstep(0.10, 0.0, abs(fract((z_m * 0.25 + u * 2.5)) - 0.5));

    float edge_band = smoothstep(0.14, 0.0, u) + smoothstep(0.86, 1.0, u);
    float base_fill = 0.09 + 0.07 * edge_band;
    float lines = clamp(bay_line * 0.28 + (track_l + track_r) * 0.16 + chev * 0.34 + hatch * 0.30, 0.0, 0.65);

    ALBEDO = tint_color * (0.85 + 0.35 * lines);
    ALPHA = clamp(base_fill + lines * 0.65, 0.0, 0.68);
}
"""
        };
        ShaderMaterial mat = new() { Shader = shader };
        mat.SetShaderParameter("tint_color", new Vector3(tint.R, tint.G, tint.B));
        mat.SetShaderParameter("is_valid", valid ? 1.0f : 0.0f);
        return mat;
    }

    public void Clear()
    {
        ClearSubmittedMarker();
        HideGhost();
        HideFacingArrow();
        HideZoneCircle();
        HideBridgePlacementGhost();
        ClearGroupSlots();
        ClearGroupPreviewSlots();
    }
}
