using DeadGround.Engine;
using DeadGround.Engine.Net;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;

namespace DeadGround.Client;

/// <summary>
/// Shared zero-allocation surface-height and water-depth queries on the client that resolve
/// dynamically deployed pontoon/military bridges from the replicated snapshot in addition to
/// static map bridges. Ensures vehicles crossing a dynamic pontoon ride cleanly on the steel deck.
/// </summary>
internal static class ClientBridgeSurface
{
    internal static float GetSurfaceHeight(
        StaticGeometry? geometry,
        HeightMap map,
        ClientReplica replica,
        NumericsVector2 position,
        uint supportSurface)
    {
        if (supportSurface > 0 &&
            replica.TryGetBridge(new StructureId((int)supportSurface), out BridgeObservation br) &&
            br.IsDynamic)
        {
            return SampleDynamicDeckHeight(in br, position);
        }

        return geometry is not null
            ? geometry.GetSurfaceHeight(position, supportSurface)
            : map.GetHeight(position.X, position.Y);
    }

    internal static float GetWaterDepth(
        StaticGeometry? geometry,
        ClientReplica replica,
        NumericsVector2 position,
        uint supportSurface)
    {
        if (supportSurface > 0 &&
            replica.TryGetBridge(new StructureId((int)supportSurface), out BridgeObservation br) &&
            br.IsDynamic)
        {
            return 0f;
        }

        return geometry is not null
            ? geometry.GetWaterDepth(position, supportSurface)
            : 0f;
    }

    internal static float SampleDynamicDeckHeight(in BridgeObservation br, NumericsVector2 position)
    {
        NumericsVector2 span = br.End - br.Start;
        float lenSq = span.LengthSquared();
        if (lenSq < 1e-4f)
            return br.StartHeight;
        float t = Math.Clamp(NumericsVector2.Dot(position - br.Start, span) / lenSq, 0f, 1f);
        return br.StartHeight + (br.EndHeight - br.StartHeight) * t;
    }
}

/// <summary>
/// Procedural 3D renderer and animator for dynamically deployed military pontoon ribbon bridges.
/// Authors weathered vertex-colored steel treadways, beveled river-bow buoyancy pontoons,
/// faction styling (Soviet 4BO PMP vs US NATO Ribbon Bridge), natural river-current unfolding
/// with outboard splashes, and physically grounded destruction (two broken floating arms swinging
/// downstream from the banks around a blown-out mid-river breach with capsized hulks).
/// Zero steady-state per-frame heap allocations.
/// </summary>
internal sealed class PontoonBridgeView : IDisposable
{
    private const uint ReflectionExcludeLayer = 1u << 2;
    private const float BayNominalLengthMeters = 6.75f;
    private const float ShoreRampNominalLengthMeters = 5.4f;
    private const float DestroyAnimDurationSec = 2.15f;
    private const int MaxTrackedBridges = 16;

    internal sealed class BayVisual
    {
        internal Node3D Pivot = null!;
        internal Node3D LeftPontoon = null!;
        internal Node3D RightPontoon = null!;
        internal MeshInstance3D CenterDeckMesh = null!;
        internal MeshInstance3D FoamMesh = null!;
        internal MeshInstance3D? ScorchPatch;
        internal float ZCenter;
        internal float BayLength;
        internal float DeckYOffset;
        internal float FoldStart;
        internal float FoldEnd;
        internal bool SplashPlayed;
        internal bool IsBreachBay;
        internal bool IsFullySunk;
        internal float DeploySwingSign;
        // Precomputed final resting pose for connected broken arms & mid-river breach wrecks
        internal Vector3 DestroyTargetPos;
        internal Vector3 DestroyTargetRot;
        internal float DestroyLeftFoldRad;
        internal float DestroyRightFoldRad;
        internal float BobPhaseOffset;
    }

    internal sealed class PontoonSpanVisual
    {
        internal StructureId Id;
        internal byte OwnerSide;
        internal BridgeLayerKind LayerKind;
        internal Node3D Root = null!;
        internal Node3D NearRamp = null!;
        internal Node3D FarRamp = null!;
        internal Vector3 NearRampBindPos;
        internal Vector3 FarRampBindPos;
        internal float NearRampDestroyYawRad;
        internal float FarRampDestroyYawRad;
        internal BayVisual[] Bays = [];
        internal Vector3 StartWorld;
        internal Vector3 EndWorld;
        internal float SpanLength;
        internal float Width;
        internal float WaterY;
        internal float StartHeight;
        internal float EndHeight;
        internal float DeckFloatY;
        internal float RampLength;
        internal BridgeDamageState AppliedState;
        internal float SmoothedProgress;
        internal float DestroyAnimTime = -1f;
        internal bool SeenThisFrame;
        internal bool HydraulicSoundPlayed;
        internal bool DestructionBurstPlayed;
        internal bool SubmergedExcluded;
    }

    private readonly Node3D _parent;
    private readonly Node3D _root;
    private readonly StaticGeometry? _geometry;
    private readonly CombatEffects? _combatEffects;
    private readonly Dictionary<StructureId, PontoonSpanVisual> _spans = new(MaxTrackedBridges);
    private readonly List<StructureId> _removeBuffer = new(MaxTrackedBridges);
    private float _elapsedSec;

    // Shared vertex-colored PBR materials (per-vertex AO, grime, and waterline darkening)
    private readonly StandardMaterial3D _hullPaintMat;
    private readonly StandardMaterial3D _deckSteelMat;
    private readonly StandardMaterial3D _darkHardwareMat;
    private readonly StandardMaterial3D _charredMat;
    private readonly ShaderMaterial _waterFoamMat;

    internal int ActiveBridgeCount => _spans.Count;

    public PontoonBridgeView(Node3D parent, StaticGeometry? geometry, CombatEffects? combatEffects)
    {
        _parent = parent ?? throw new ArgumentNullException(nameof(parent));
        _geometry = geometry;
        _combatEffects = combatEffects;

        _root = new Node3D { Name = "PontoonBridgesRoot" };
        _parent.AddChild(_root);

        _hullPaintMat = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true,
            Roughness = 0.74f,
            Metallic = 0.18f
        };
        _deckSteelMat = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true,
            Roughness = 0.58f,
            Metallic = 0.42f
        };
        _darkHardwareMat = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true,
            Roughness = 0.56f,
            Metallic = 0.48f
        };
        _charredMat = new StandardMaterial3D
        {
            AlbedoColor = new Color("191a17"),
            Roughness = 0.92f,
            Metallic = 0.20f
        };
        _waterFoamMat = CreatePontoonFoamMaterial();
    }

    internal bool TryGetVisual(StructureId id, out PontoonSpanVisual visual) =>
        _spans.TryGetValue(id, out visual!);

    internal void Sync(ReadOnlySpan<BridgeObservation> bridges, float deltaSeconds, bool snapImmediate = false)
    {
        _elapsedSec += MathF.Max(0f, deltaSeconds);

        foreach (PontoonSpanVisual span in _spans.Values)
        {
            span.SeenThisFrame = false;
        }

        for (int i = 0; i < bridges.Length; i++)
        {
            ref readonly BridgeObservation obs = ref bridges[i];
            if (!obs.IsDynamic)
                continue;

            if (!_spans.TryGetValue(obs.Id, out PontoonSpanVisual? span))
            {
                span = CreateSpanVisual(in obs, snapImmediate);
                _spans.Add(obs.Id, span);
                _root.AddChild(span.Root);
            }

            span.SeenThisFrame = true;
            UpdateSpanVisual(span, in obs, deltaSeconds, snapImmediate);
        }

        _removeBuffer.Clear();
        foreach (KeyValuePair<StructureId, PontoonSpanVisual> kvp in _spans)
        {
            if (!kvp.Value.SeenThisFrame)
            {
                _removeBuffer.Add(kvp.Key);
            }
        }

        for (int i = 0; i < _removeBuffer.Count; i++)
        {
            StructureId removeId = _removeBuffer[i];
            PontoonSpanVisual removed = _spans[removeId];
            _root.RemoveChild(removed.Root);
            removed.Root.QueueFree();
            _spans.Remove(removeId);
        }
    }

    private PontoonSpanVisual CreateSpanVisual(in BridgeObservation obs, bool snapImmediate)
    {
        float waterY = _geometry is { HasWaterSurface: true }
            ? _geometry.WaterSurfaceLevel
            : MathF.Min(obs.StartHeight, obs.EndHeight) - BridgeLayerSystem.PontoonDeckFreeboardMeters;
        float deckFloatY = waterY + BridgeLayerSystem.PontoonDeckFreeboardMeters;

        NumericsVector2 span2 = obs.End - obs.Start;
        float spanLength = MathF.Max(span2.Length(), 6.0f);
        float width = Math.Clamp(obs.Width > 0.5f ? obs.Width : 6.5f, 3.8f, 10.0f);
        NumericsVector2 dir2 = span2 / spanLength;

        Vector3 forward = new(dir2.X, 0f, dir2.Y);
        Vector3 up = Vector3.Up;
        Vector3 right = up.Cross(forward).Normalized();
        Basis rootBasis = new(right, up, forward);

        Node3D root = new()
        {
            Name = $"PontoonBridge_{obs.Id.Value}",
            Position = new Vector3(obs.Start.X, waterY, obs.Start.Y),
            Basis = rootBasis
        };

        // Faction palette: Soviet 4BO deep weathered olive vs US NATO Olive/Aluminum Ribbon Bridge
        bool isUsStyle = obs.OwnerSide == 2;
        Color hullBaseColor = isUsStyle ? new Color("3d4736") : new Color("424b33");
        Color deckBaseColor = isUsStyle ? new Color("535a52") : new Color("343931");
        Color trackWearColor = isUsStyle ? new Color("697067") : new Color("454b42");
        Color curbSteelColor = new Color("292d26");
        Color markerAccent = isUsStyle ? new Color("b07e24") : new Color("8c2d23");

        float rampLen = MathF.Min(ShoreRampNominalLengthMeters, spanLength * 0.24f);
        float riverSpan = MathF.Max(spanLength - rampLen * 2f, 4.0f);
        int bayCount = Math.Clamp((int)MathF.Round(riverSpan / BayNominalLengthMeters), 2, 26);
        float bayLen = riverSpan / bayCount;

        // 1. Shore abutment ramps anchored cleanly on their bank hinge pivots
        float nearY = obs.StartHeight - waterY;
        float farY = obs.EndHeight - waterY;
        float deckLocalY = deckFloatY - waterY;

        Vector3 nearBindPos = new(0f, nearY, 0f);
        Node3D nearRamp = BuildShoreRamp(
            "NearShoreRamp",
            localZStart: 0f,
            localZEnd: rampLen,
            localYStart: 0f,
            localYEnd: deckLocalY - nearY,
            width: width,
            hullColor: hullBaseColor,
            deckColor: deckBaseColor,
            trackColor: trackWearColor,
            curbColor: curbSteelColor);
        nearRamp.Position = nearBindPos;
        root.AddChild(nearRamp);

        Vector3 farBindPos = new(0f, farY, spanLength);
        Node3D farRamp = BuildShoreRamp(
            "FarShoreRamp",
            localZStart: -rampLen,
            localZEnd: 0f,
            localYStart: deckLocalY - farY,
            localYEnd: 0f,
            width: width,
            hullColor: hullBaseColor,
            deckColor: deckBaseColor,
            trackColor: trackWearColor,
            curbColor: curbSteelColor);
        farRamp.Position = farBindPos;
        root.AddChild(farRamp);

        // 2. Modular floating river bays with beveled river-bow outer pontoons
        BayVisual[] bays = new BayVisual[bayCount];
        float deckHalfW = width * 0.35f;
        float outerPontoonW = width * 0.24f;
        float freeboard = BridgeLayerSystem.PontoonDeckFreeboardMeters;
        uint baseSeed = unchecked((uint)obs.Id.Value * 2654435761u + 17u);

        // Determine mid-river breach zone (2-3 bays severed by artillery/HE) and downstream current direction
        int breachCenter = Math.Clamp((int)(bayCount * 0.54f), 1, Math.Max(1, bayCount - 2));
        int breachStart = bayCount >= 6 ? Math.Max(2, breachCenter - 1) : Math.Max(1, breachCenter);
        int breachEnd = bayCount >= 6 ? Math.Min(bayCount - 3, breachCenter + 1) : Math.Min(bayCount - 1, breachCenter);
        // Downstream river flow in local +X (or -X) so both broken shore arms swing coherently together!
        float currentSign = (baseSeed & 1u) == 0u ? 1f : -1f;
        float nearArmTotalSwingRad = currentSign * Mathf.DegToRad(13.5f);
        float farArmTotalSwingRad = -currentSign * Mathf.DegToRad(16.5f);

        for (int b = 0; b < bayCount; b++)
        {
            float z0 = rampLen + b * bayLen;
            float zCenter = z0 + bayLen * 0.5f;
            float tBay = (b + 0.5f) / bayCount;
            float interpDeckY = (obs.StartHeight + (obs.EndHeight - obs.StartHeight) * tBay) - waterY;
            float deckYOffset = MathF.Max(freeboard, interpDeckY);

            uint h1 = HashUInt(baseSeed + (uint)b * 7919u);
            uint h2 = HashUInt(baseSeed + (uint)b * 15485863u + 3u);
            float r1 = (h1 & 0xFFFFu) / 65535f;
            float r2 = (h2 & 0xFFFFu) / 65535f;
            // Subtle per-bay paint/steel weathering variation so bays never look like plastic clones
            float bayShade = 0.93f + 0.13f * r1;
            Color bayHullColor = ScaleColor(hullBaseColor, bayShade);
            Color bayDeckColor = ScaleColor(deckBaseColor, 0.94f + 0.11f * r2);
            Color bayTrackColor = ScaleColor(trackWearColor, 0.95f + 0.10f * r1);

            Node3D bayPivot = new()
            {
                Name = $"Bay_{b}",
                Position = new Vector3(0f, 0f, zCenter)
            };
            root.AddChild(bayPivot);

            MeshInstance3D centerMesh = BuildBayCenterDeck(
                $"BayDeck_{b}",
                bayLen,
                deckHalfW * 2f,
                deckYOffset,
                bayDeckColor,
                bayTrackColor,
                curbSteelColor,
                markerAccent,
                showMarker: (b & 1) == 0);
            bayPivot.AddChild(centerMesh);

            Node3D leftPontoon = BuildBeveledOuterPontoon(
                $"BayLeftPontoon_{b}",
                sideSign: -1f,
                bayLen: bayLen,
                deckHalfW: deckHalfW,
                pontoonW: outerPontoonW,
                deckYOffset: deckYOffset,
                hullColor: bayHullColor,
                hardwareColor: curbSteelColor);
            bayPivot.AddChild(leftPontoon);

            Node3D rightPontoon = BuildBeveledOuterPontoon(
                $"BayRightPontoon_{b}",
                sideSign: 1f,
                bayLen: bayLen,
                deckHalfW: deckHalfW,
                pontoonW: outerPontoonW,
                deckYOffset: deckYOffset,
                hullColor: bayHullColor,
                hardwareColor: curbSteelColor);
            bayPivot.AddChild(rightPontoon);

            MeshInstance3D foamMesh = BuildBayWaterFoam($"BayFoam_{b}", bayLen, width);
            foamMesh.Position = new Vector3(0f, 0.035f, zCenter);
            root.AddChild(foamMesh);

            MeshInstance3D scorchPatch = new()
            {
                Name = $"BayScorch_{b}",
                Mesh = new BoxMesh { Size = new Vector3(deckHalfW * 1.45f, 0.03f, bayLen * 0.52f) },
                Position = new Vector3(0f, deckYOffset + 0.025f, 0f),
                MaterialOverride = _charredMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Visible = false
            };
            bayPivot.AddChild(scorchPatch);

            float foldWindow = 1.0f / Math.Max(1, bayCount);
            float foldStart = b * foldWindow * 0.80f;
            float foldEnd = MathF.Min(1.0f, foldStart + foldWindow * 1.65f);

            // Compute physically coherent destruction resting pose:
            // - West arm (b < breachStart): stays linked as a gently curving chain anchored at near bank,
            //   swinging downstream with river current; torn tip dips into water.
            // - East arm (b > breachEnd): stays linked as a second broken chain anchored at far bank,
            //   swinging downstream in the SAME river current direction; torn tip dips into water.
            // - Mid-river breach (breachStart..breachEnd): center bay completely sunk leaving an open river gap,
            //   flanking hit bay(s) capsized & drifting downstream in the current.
            bool isBreach = b >= breachStart && b <= breachEnd;
            bool isFullySunk = isBreach && b == breachCenter;
            Vector3 destroyPos;
            Vector3 destroyRot;
            float destroyLeftFold = 0f;
            float destroyRightFold = 0f;

            if (!isBreach && b < breachStart)
            {
                // Connected west broken arm swinging smoothly around near shoreline anchor (z = 0)
                float armFrac = (b + 0.5f) / Math.Max(1f, breachStart);
                float bendAngle = nearArmTotalSwingRad * (0.45f + 0.55f * armFrac);
                float armRadius = zCenter;
                float swingX = MathF.Sin(bendAngle * 0.65f) * armRadius;
                float swingZ = MathF.Cos(bendAngle * 0.65f) * armRadius;
                bool isTornTip = (b == breachStart - 1);
                float sinkY = isTornTip ? -0.34f : -0.04f - 0.08f * armFrac;
                float pitch = isTornTip ? Mathf.DegToRad(9.5f) : Mathf.DegToRad(1.5f * armFrac);
                float roll = currentSign * Mathf.DegToRad(isTornTip ? 11f : 2.2f * armFrac);

                destroyPos = new Vector3(swingX, sinkY, swingZ);
                destroyRot = new Vector3(pitch, bendAngle, roll);
                if (isTornTip)
                {
                    destroyLeftFold = Mathf.DegToRad(-12f);
                    destroyRightFold = Mathf.DegToRad(16f);
                }
            }
            else if (!isBreach && b > breachEnd)
            {
                // Connected east broken arm swinging smoothly around far shoreline anchor (z = spanLength)
                int eastArmLen = Math.Max(1, bayCount - 1 - breachEnd);
                float armFrac = ((bayCount - 1 - b) + 0.5f) / eastArmLen;
                float bendAngle = farArmTotalSwingRad * (0.45f + 0.55f * armFrac);
                float distFromFar = spanLength - zCenter;
                // Note: local +X downstream corresponds to positive sin when rotating around far anchor
                float swingX = MathF.Sin(-bendAngle * 0.65f) * distFromFar;
                float swingZ = spanLength - MathF.Cos(-bendAngle * 0.65f) * distFromFar;
                bool isTornTip = (b == breachEnd + 1);
                float sinkY = isTornTip ? -0.38f : -0.04f - 0.08f * armFrac;
                float pitch = isTornTip ? Mathf.DegToRad(-10.5f) : Mathf.DegToRad(-1.6f * armFrac);
                float roll = currentSign * Mathf.DegToRad(isTornTip ? 13f : 2.5f * armFrac);

                destroyPos = new Vector3(swingX, sinkY, swingZ);
                destroyRot = new Vector3(pitch, bendAngle, roll);
                if (isTornTip)
                {
                    destroyLeftFold = Mathf.DegToRad(-15f);
                    destroyRightFold = Mathf.DegToRad(10f);
                }
            }
            else if (isFullySunk)
            {
                // Direct-hit center bay blown open & sunk deep below waterline (leaves unmistakable river breach)
                destroyPos = new Vector3(currentSign * (3.8f + 2.5f * r1), -1.35f, zCenter + (r2 - 0.5f) * 2.2f);
                destroyRot = new Vector3(Mathf.DegToRad(24f), currentSign * Mathf.DegToRad(34f), currentSign * Mathf.DegToRad(48f));
                destroyLeftFold = Mathf.DegToRad(-38f);
                destroyRightFold = Mathf.DegToRad(42f);
            }
            else
            {
                // Adjacent ruptured pontoon hulk half-capsized & drifting downstream in the river current
                float driftX = currentSign * (4.2f + 4.0f * r1);
                float driftZ = (b < breachCenter ? -1.4f : 1.8f) + (r2 - 0.5f) * 1.5f;
                destroyPos = new Vector3(driftX, -0.62f - 0.25f * r2, zCenter + driftZ);
                destroyRot = new Vector3(
                    (r1 > 0.5f ? 1f : -1f) * Mathf.DegToRad(14f + 12f * r2),
                    currentSign * Mathf.DegToRad(26f + 28f * r1),
                    currentSign * Mathf.DegToRad(28f + 22f * r2));
                destroyLeftFold = Mathf.DegToRad(-28f);
                destroyRightFold = Mathf.DegToRad(32f);
            }

            bays[b] = new BayVisual
            {
                Pivot = bayPivot,
                LeftPontoon = leftPontoon,
                RightPontoon = rightPontoon,
                CenterDeckMesh = centerMesh,
                FoamMesh = foamMesh,
                ScorchPatch = scorchPatch,
                ZCenter = zCenter,
                BayLength = bayLen,
                DeckYOffset = deckYOffset,
                FoldStart = foldStart,
                FoldEnd = foldEnd,
                SplashPlayed = obs.State != BridgeDamageState.Deploying,
                IsBreachBay = isBreach,
                IsFullySunk = isFullySunk,
                DeploySwingSign = currentSign,
                DestroyTargetPos = destroyPos,
                DestroyTargetRot = destroyRot,
                DestroyLeftFoldRad = destroyLeftFold,
                DestroyRightFoldRad = destroyRightFold,
                BobPhaseOffset = b * 0.72f + r1 * 1.4f
            };
        }

        PontoonSpanVisual visual = new()
        {
            Id = obs.Id,
            OwnerSide = obs.OwnerSide,
            LayerKind = obs.LayerKind,
            Root = root,
            NearRamp = nearRamp,
            FarRamp = farRamp,
            NearRampBindPos = nearBindPos,
            FarRampBindPos = farBindPos,
            NearRampDestroyYawRad = nearArmTotalSwingRad * 0.28f,
            FarRampDestroyYawRad = farArmTotalSwingRad * 0.28f,
            Bays = bays,
            StartWorld = new Vector3(obs.Start.X, obs.StartHeight, obs.Start.Y),
            EndWorld = new Vector3(obs.End.X, obs.EndHeight, obs.End.Y),
            SpanLength = spanLength,
            Width = width,
            WaterY = waterY,
            StartHeight = obs.StartHeight,
            EndHeight = obs.EndHeight,
            DeckFloatY = deckFloatY,
            RampLength = rampLen,
            AppliedState = obs.State,
            SmoothedProgress = obs.State is BridgeDamageState.Intact or BridgeDamageState.Damaged or BridgeDamageState.Destroyed
                ? 1f
                : obs.DeployProgressPercent / 100f,
            DestroyAnimTime = obs.State == BridgeDamageState.Destroyed
                ? (snapImmediate ? DestroyAnimDurationSec : 0f)
                : -1f,
            HydraulicSoundPlayed = obs.State is not (BridgeDamageState.Deploying or BridgeDamageState.Retrieving) || snapImmediate,
            DestructionBurstPlayed = obs.State == BridgeDamageState.Destroyed && snapImmediate
        };

        return visual;
    }

    private void UpdateSpanVisual(PontoonSpanVisual span, in BridgeObservation obs, float deltaSeconds, bool snapImmediate)
    {
        BridgeDamageState prevState = span.AppliedState;
        span.AppliedState = obs.State;

        float targetProgress = obs.State switch
        {
            BridgeDamageState.Deploying or BridgeDamageState.Retrieving => Math.Clamp(obs.DeployProgressPercent / 100f, 0f, 1f),
            _ => 1f
        };

        if (snapImmediate || deltaSeconds <= 0f)
        {
            span.SmoothedProgress = targetProgress;
        }
        else
        {
            float blend = 1f - MathF.Exp(-10f * deltaSeconds);
            span.SmoothedProgress += (targetProgress - span.SmoothedProgress) * blend;
        }

        if (obs.State is BridgeDamageState.Deploying or BridgeDamageState.Retrieving)
        {
            if (prevState != obs.State)
                span.HydraulicSoundPlayed = false;
            if (!span.HydraulicSoundPlayed && !snapImmediate)
            {
                span.HydraulicSoundPlayed = true;
                _combatEffects?.PlayPontoonHydraulicLaunch(span.StartWorld);
            }
        }

        if (obs.State == BridgeDamageState.Destroyed)
        {
            if (prevState != BridgeDamageState.Destroyed)
            {
                span.DestroyAnimTime = snapImmediate ? DestroyAnimDurationSec : 0f;
            }

            if (!span.DestructionBurstPlayed && !snapImmediate)
            {
                span.DestructionBurstPlayed = true;
                _combatEffects?.SpawnPontoonDestructionBurst(span.StartWorld, span.EndWorld, span.WaterY);
            }

            if (!span.SubmergedExcluded)
            {
                span.SubmergedExcluded = true;
                SetSubtreeRenderLayer(span.Root, ReflectionExcludeLayer);
            }

            if (span.DestroyAnimTime < DestroyAnimDurationSec)
            {
                span.DestroyAnimTime = MathF.Min(DestroyAnimDurationSec, span.DestroyAnimTime + MathF.Max(0f, deltaSeconds));
            }

            ApplyDestroyedPose(span);
            return;
        }

        bool isDamaged = obs.State == BridgeDamageState.Damaged;
        float progress = span.SmoothedProgress;

        float nearT = Math.Clamp(progress / 0.14f, 0f, 1f);
        float farT = Math.Clamp((progress - 0.84f) / 0.16f, 0f, 1f);
        ApplyRampPose(span.NearRamp, span.NearRampBindPos, nearT, isNear: true, isDamaged: isDamaged);
        ApplyRampPose(span.FarRamp, span.FarRampBindPos, farT, isNear: false, isDamaged: isDamaged);

        for (int b = 0; b < span.Bays.Length; b++)
        {
            BayVisual bay = span.Bays[b];
            float localT = bay.FoldEnd > bay.FoldStart
                ? Math.Clamp((progress - bay.FoldStart) / (bay.FoldEnd - bay.FoldStart), 0f, 1f)
                : 1f;

            if (localT <= 0.01f)
            {
                if (bay.Pivot.Visible) bay.Pivot.Visible = false;
                if (bay.FoamMesh.Visible) bay.FoamMesh.Visible = false;
                if (obs.State == BridgeDamageState.Retrieving) bay.SplashPlayed = false;
                continue;
            }

            if (!bay.Pivot.Visible) bay.Pivot.Visible = true;
            if (!bay.FoamMesh.Visible) bay.FoamMesh.Visible = true;

            if (obs.State == BridgeDamageState.Deploying && !bay.SplashPlayed && localT >= 0.28f)
            {
                bay.SplashPlayed = true;
                if (!snapImmediate && _combatEffects is not null)
                {
                    // Fire water splashes outboard at the unfolding pontoon sides, NOT on top of the roadway!
                    float sideOff = span.Width * 0.48f;
                    Vector3 leftWater = span.Root.ToGlobal(new Vector3(-sideOff, 0f, bay.ZCenter));
                    Vector3 rightWater = span.Root.ToGlobal(new Vector3(sideOff, 0f, bay.ZCenter));
                    _combatEffects.SpawnPontoonWaterSplash(leftWater, scale: 0.56f, playAudio: (b % 2) == 0);
                    _combatEffects.SpawnPontoonWaterSplash(rightWater, scale: 0.56f, playAudio: false);
                }
            }

            // Organic river-current assisted deployment:
            // Folded bay drops onto water, drifts slightly with river current and yaws into alignment
            // while unfolding its beveled outer pontoons into the water and locking onto the previous bay.
            float slideT = SmoothStep(Math.Clamp(localT / 0.44f, 0f, 1f));
            float unfoldT = SmoothStep(Math.Clamp((localT - 0.16f) / 0.72f, 0f, 1f));
            float alignT = SmoothStep(Math.Clamp((localT - 0.35f) / 0.65f, 0f, 1f));

            float zOffset = (1f - slideT) * (-bay.BayLength * 0.65f);
            float currentSwing = (1f - alignT) * MathF.Sin(Math.Clamp(localT * 1.15f, 0f, 1f) * MathF.PI);
            float xDrift = bay.DeploySwingSign * currentSwing * 1.15f;
            float deployYaw = bay.DeploySwingSign * currentSwing * Mathf.DegToRad(11f);
            // Splashdown buoyancy dip and damped recovery
            float splashDip = MathF.Sin(Math.Clamp(localT * 1.6f, 0f, 1f) * MathF.PI) * -0.20f * (1f - unfoldT);
            float dropY = (1f - slideT) * 0.40f + splashDip;

            float wave = MathF.Sin(_elapsedSec * 1.40f + bay.BobPhaseOffset);
            float heaveY = wave * 0.018f * unfoldT;
            float rollRad = MathF.Cos(_elapsedSec * 1.10f + bay.BobPhaseOffset) * 0.004f * unfoldT;

            if (isDamaged)
            {
                bool centerBay = Math.Abs(b - span.Bays.Length / 2) <= 1;
                if (centerBay)
                {
                    heaveY -= 0.09f;
                    rollRad += ((b & 1) == 0 ? 1f : -1f) * Mathf.DegToRad(3.6f);
                }
                if (bay.ScorchPatch is not null)
                {
                    bay.ScorchPatch.Visible = centerBay;
                }
            }
            else if (bay.ScorchPatch is not null && bay.ScorchPatch.Visible)
            {
                bay.ScorchPatch.Visible = false;
            }

            bay.Pivot.Position = new Vector3(xDrift, dropY + heaveY, bay.ZCenter + zOffset);
            bay.Pivot.Rotation = new Vector3(0f, deployYaw, rollRad);

            float foldAngle = (1f - unfoldT) * Mathf.DegToRad(126f);
            bay.LeftPontoon.Rotation = new Vector3(0f, 0f, -foldAngle);
            bay.RightPontoon.Rotation = new Vector3(0f, 0f, foldAngle);

            bay.FoamMesh.Position = new Vector3(xDrift, 0.035f, bay.ZCenter + zOffset);
            bay.FoamMesh.Rotation = new Vector3(0f, deployYaw, 0f);
            float foamScale = 0.65f + 0.35f * unfoldT;
            bay.FoamMesh.Scale = new Vector3(foamScale, 1f, 0.90f + 0.10f * slideT);
        }
    }

    private void ApplyDestroyedPose(PontoonSpanVisual span)
    {
        float u = Math.Clamp(span.DestroyAnimTime / DestroyAnimDurationSec, 0f, 1f);
        // Fast blast separation on hit bays, slower water-drag current swing for the connected shore arms
        float blastEase = SmoothStep(Math.Clamp(u / 0.58f, 0f, 1f));
        float swingEase = SmoothStep(u);

        span.NearRamp.Visible = true;
        span.NearRamp.Position = span.NearRampBindPos + new Vector3(0f, -0.08f * swingEase, 0f);
        span.NearRamp.Rotation = new Vector3(Mathf.DegToRad(4.5f * swingEase), span.NearRampDestroyYawRad * swingEase, 0f);

        span.FarRamp.Visible = true;
        span.FarRamp.Position = span.FarRampBindPos + new Vector3(0f, -0.09f * swingEase, 0f);
        span.FarRamp.Rotation = new Vector3(Mathf.DegToRad(-5.0f * swingEase), span.FarRampDestroyYawRad * swingEase, 0f);

        for (int b = 0; b < span.Bays.Length; b++)
        {
            BayVisual bay = span.Bays[b];
            bay.Pivot.Visible = true;
            float t = bay.IsBreachBay ? blastEase : swingEase;
            float sway = MathF.Sin(_elapsedSec * 0.85f + bay.BobPhaseOffset) * 0.015f;

            Vector3 startPos = new(0f, 0f, bay.ZCenter);
            Vector3 curPos = startPos.Lerp(bay.DestroyTargetPos, t);
            curPos.Y += sway;
            Vector3 curRot = bay.DestroyTargetRot * t;

            bay.Pivot.Position = curPos;
            bay.Pivot.Rotation = curRot;

            bay.LeftPontoon.Rotation = new Vector3(0f, 0f, bay.DestroyLeftFoldRad * t);
            bay.RightPontoon.Rotation = new Vector3(0f, 0f, bay.DestroyRightFoldRad * t);

            if (bay.ScorchPatch is not null)
            {
                // Show blast charring on the breached bays and torn arm tips
                bay.ScorchPatch.Visible = bay.IsBreachBay || MathF.Abs(bay.DestroyLeftFoldRad) > 0.05f;
            }

            // Hide foam for the fully sunken center bay so the blown-out river breach looks clean and deep
            bool showFoam = !bay.IsFullySunk || u < 0.75f;
            if (bay.FoamMesh.Visible != showFoam)
                bay.FoamMesh.Visible = showFoam;
            if (showFoam)
            {
                bay.FoamMesh.Position = new Vector3(curPos.X, 0.035f, curPos.Z);
                bay.FoamMesh.Rotation = new Vector3(0f, curRot.Y, 0f);
                bay.FoamMesh.Scale = new Vector3(1.06f + 0.14f * t, 1f, 1.02f);
            }
        }
    }

    private static void ApplyRampPose(Node3D ramp, Vector3 bindPos, float t, bool isNear, bool isDamaged)
    {
        if (t <= 0.01f)
        {
            if (ramp.Visible) ramp.Visible = false;
            return;
        }
        if (!ramp.Visible) ramp.Visible = true;
        float smooth = SmoothStep(t);
        float dropY = (1f - smooth) * 0.25f;
        float pitch = (1f - smooth) * Mathf.DegToRad(isNear ? -12f : 12f);
        float roll = isDamaged ? Mathf.DegToRad(isNear ? 1.5f : -1.5f) : 0f;
        ramp.Position = bindPos + new Vector3(0f, dropY, 0f);
        ramp.Rotation = new Vector3(pitch, 0f, roll);
    }

    private Node3D BuildShoreRamp(
        string name,
        float localZStart,
        float localZEnd,
        float localYStart,
        float localYEnd,
        float width,
        Color hullColor,
        Color deckColor,
        Color trackColor,
        Color curbColor)
    {
        Node3D rampRoot = new() { Name = name };
        float len = MathF.Max(localZEnd - localZStart, 1.0f);
        float zMid = (localZStart + localZEnd) * 0.5f;
        float yMid = (localYStart + localYEnd) * 0.5f;
        float slopePitch = MathF.Atan2(-(localYEnd - localYStart), len);
        float rampRealLen = MathF.Sqrt(len * len + (localYEnd - localYStart) * (localYEnd - localYStart));

        Basis slopeBasis = new(Vector3.Right, slopePitch);
        Vector3 center = new(0f, yMid, zMid);

        SurfaceTool deckSt = new();
        deckSt.Begin(Mesh.PrimitiveType.Triangles);
        AppendBox(deckSt, slopeBasis, center + slopeBasis * new Vector3(0f, -0.14f, 0f), new Vector3(width * 0.78f, 0.28f, rampRealLen), deckColor, waterlineDarken: false);
        for (int s = -1; s <= 1; s += 2)
        {
            AppendBox(deckSt, slopeBasis, center + slopeBasis * new Vector3(s * (width * 0.20f), 0.008f, 0f), new Vector3(width * 0.22f, 0.020f, rampRealLen * 0.98f), trackColor, waterlineDarken: false);
        }
        int ribCount = 6;
        for (int r = 0; r < ribCount; r++)
        {
            float rz = -rampRealLen * 0.44f + r * (rampRealLen * 0.88f / (ribCount - 1));
            AppendBox(deckSt, slopeBasis, center + slopeBasis * new Vector3(0f, 0.015f, rz), new Vector3(width * 0.72f, 0.016f, 0.08f), ScaleColor(trackColor, 0.86f), waterlineDarken: false);
        }
        // Shore abutment mud-apron toe-plate angled smoothly into the riverbank soil at the landward end
        float landSign = localZEnd > 0f ? -1f : 1f;
        float toeZ = landSign < 0f ? localZStart - 0.52f : localZEnd + 0.52f;
        float toePitch = landSign < 0f ? Mathf.DegToRad(-11f) : Mathf.DegToRad(11f);
        Basis toeBasis = new(Vector3.Right, toePitch);
        AppendBox(deckSt, toeBasis, new Vector3(0f, -0.09f, toeZ), new Vector3(width * 0.78f, 0.10f, 1.15f), ScaleColor(deckColor, 0.82f), waterlineDarken: true);

        rampRoot.AddChild(new MeshInstance3D
        {
            Name = $"{name}_Deck",
            Mesh = deckSt.Commit(),
            MaterialOverride = _deckSteelMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On
        });

        SurfaceTool hullSt = new();
        hullSt.Begin(Mesh.PrimitiveType.Triangles);
        for (int s = -1; s <= 1; s += 2)
        {
            float sx = s * (width * 0.43f);
            AppendBox(hullSt, slopeBasis, center + slopeBasis * new Vector3(sx, -0.08f, 0f), new Vector3(0.42f, 0.36f, rampRealLen * 0.96f), hullColor, waterlineDarken: true);
            AppendBox(hullSt, slopeBasis, center + slopeBasis * new Vector3(s * (width * 0.36f), 0.09f, 0f), new Vector3(0.18f, 0.16f, rampRealLen * 0.94f), curbColor, waterlineDarken: false);
        }
        rampRoot.AddChild(new MeshInstance3D
        {
            Name = $"{name}_Curbs",
            Mesh = hullSt.Commit(),
            MaterialOverride = _hullPaintMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On
        });

        return rampRoot;
    }

    private MeshInstance3D BuildBayCenterDeck(
        string name,
        float bayLen,
        float deckWidth,
        float deckY,
        Color deckColor,
        Color trackColor,
        Color curbColor,
        Color markerAccent,
        bool showMarker)
    {
        float halfW = deckWidth * 0.5f;
        float hullDepth = deckY + 0.62f;
        float centerY = deckY - hullDepth * 0.5f;

        // Flush continuous roadway barge (tiny 1.5cm expansion joint instead of big LEGO gaps!)
        SurfaceTool deckSt = new();
        deckSt.Begin(Mesh.PrimitiveType.Triangles);
        AppendBox(deckSt, Basis.Identity, new Vector3(0f, centerY, 0f), new Vector3(deckWidth, hullDepth, bayLen - 0.015f), deckColor, waterlineDarken: true);

        // Twin continuous worn metallic trackway plates running flush from bay to bay
        for (int s = -1; s <= 1; s += 2)
        {
            AppendBox(deckSt, Basis.Identity, new Vector3(s * (halfW * 0.50f), deckY + 0.008f, 0f), new Vector3(halfW * 0.64f, 0.018f, bayLen - 0.015f), trackColor, waterlineDarken: false);
        }
        // Subtle recessed transverse grip ribs & center fold seam line
        AppendBox(deckSt, Basis.Identity, new Vector3(0f, deckY + 0.007f, 0f), new Vector3(0.10f, 0.014f, bayLen - 0.02f), ScaleColor(deckColor, 0.72f), waterlineDarken: false);
        int ribs = 6;
        for (int i = 0; i < ribs; i++)
        {
            float rz = -bayLen * 0.42f + i * (bayLen * 0.84f / (ribs - 1));
            AppendBox(deckSt, Basis.Identity, new Vector3(0f, deckY + 0.014f, rz), new Vector3(deckWidth * 0.90f, 0.014f, 0.07f), ScaleColor(trackColor, 0.84f), waterlineDarken: false);
        }

        MeshInstance3D root = new()
        {
            Name = name,
            Mesh = deckSt.Commit(),
            MaterialOverride = _deckSteelMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On
        };

        // Low-profile continuous steel wheel-guide curbs + flush inter-bay deck lock latches
        SurfaceTool steelSt = new();
        steelSt.Begin(Mesh.PrimitiveType.Triangles);
        for (int s = -1; s <= 1; s += 2)
        {
            float cx = s * (halfW - 0.12f);
            AppendBox(steelSt, Basis.Identity, new Vector3(cx, deckY + 0.085f, 0f), new Vector3(0.18f, 0.16f, bayLen - 0.02f), curbColor, waterlineDarken: false);
            for (int e = -1; e <= 1; e += 2)
            {
                AppendBox(steelSt, Basis.Identity, new Vector3(s * (halfW - 0.42f), deckY + 0.03f, e * (bayLen * 0.485f)), new Vector3(0.24f, 0.08f, 0.18f), ScaleColor(curbColor, 1.15f), waterlineDarken: false);
            }
            if (showMarker)
            {
                // Subtle low-profile steel curb reflector strip on the outer curb face (grounded, not toy poles!)
                AppendBox(steelSt, Basis.Identity, new Vector3(s * (halfW - 0.02f), deckY + 0.12f, 0f), new Vector3(0.05f, 0.10f, 0.28f), markerAccent, waterlineDarken: false);
            }
        }
        root.AddChild(new MeshInstance3D
        {
            Name = $"{name}_Curbs",
            Mesh = steelSt.Commit(),
            MaterialOverride = _darkHardwareMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On
        });

        return root;
    }

    private Node3D BuildBeveledOuterPontoon(
        string name,
        float sideSign,
        float bayLen,
        float deckHalfW,
        float pontoonW,
        float deckYOffset,
        Color hullColor,
        Color hardwareColor)
    {
        Node3D pivot = new()
        {
            Name = name,
            Position = new Vector3(sideSign * deckHalfW, deckYOffset - 0.04f, 0f)
        };

        float hullDepth = deckYOffset + 0.50f;
        float topY = 0.02f;
        float botY = topY - hullDepth * 0.84f;
        float chineY = topY - hullDepth * 0.42f;
        float xIn = 0.0f;
        float xMid = sideSign * pontoonW;
        float xBow = sideSign * (pontoonW + 0.68f);
        float hz = bayLen * 0.485f;
        float hzBow = bayLen * 0.34f;

        // Authentic PMP / Ribbon Bridge beveled boat-hull outer pontoon:
        // flat upper deck shoulder, angled river-current prow nose, and tapered underwater bilge!
        SurfaceTool hullSt = new();
        hullSt.Begin(Mesh.PrimitiveType.Triangles);

        Color topCol = ScaleColor(hullColor, 1.05f);
        Color sideCol = ScaleColor(hullColor, 0.90f);
        Color wetCol = ScaleColor(hullColor, 0.56f);

        // Build 6-vertex cross-section swept along Z (tapered at ends so adjacent bays form distinct prows)
        // Center body box (from xIn to xMid)
        AppendBox(hullSt, Basis.Identity, new Vector3((xIn + xMid) * 0.5f, (topY + botY) * 0.5f, 0f), new Vector3(MathF.Abs(xMid - xIn), topY - botY, hz * 2f), hullColor, waterlineDarken: true);

        // Outboard beveled boat-bow wedge pointing upstream/downstream (xMid -> xBow, tapered in Z from hz -> hzBow)
        Vector3 mTL = new(xMid, topY, -hz);
        Vector3 mTR = new(xMid, topY, hz);
        Vector3 mBL = new(xMid, botY, -hz);
        Vector3 mBR = new(xMid, botY, hz);
        Vector3 bTL = new(xBow, chineY + 0.12f, -hzBow);
        Vector3 bTR = new(xBow, chineY + 0.12f, hzBow);
        Vector3 bBL = new(xBow * 0.88f, botY + 0.10f, -hzBow);
        Vector3 bBR = new(xBow * 0.88f, botY + 0.10f, hzBow);

        if (sideSign > 0f)
        {
            EmitColoredQuad(hullSt, mTL, bTL, bTR, mTR, topCol, sideCol);     // Sloped upper bow deck
            EmitColoredQuad(hullSt, bTL, bBL, bBR, bTR, sideCol, wetCol);     // Outer bow freeboard
            EmitColoredQuad(hullSt, mTL, mBL, bBL, bTL, sideCol, wetCol);     // -Z angled cheek
            EmitColoredQuad(hullSt, mTR, bTR, bBR, mBR, sideCol, wetCol);     // +Z angled cheek
            EmitColoredQuad(hullSt, mBR, bBR, bBL, mBL, wetCol, wetCol);      // Underwater chine
        }
        else
        {
            EmitColoredQuad(hullSt, mTR, bTR, bTL, mTL, topCol, sideCol);
            EmitColoredQuad(hullSt, bTR, bBR, bBL, bTL, sideCol, wetCol);
            EmitColoredQuad(hullSt, mTR, mBR, bBR, bTR, sideCol, wetCol);
            EmitColoredQuad(hullSt, mTL, bTL, bBL, mBL, sideCol, wetCol);
            EmitColoredQuad(hullSt, mBL, bBL, bBR, mBR, wetCol, wetCol);
        }

        pivot.AddChild(new MeshInstance3D
        {
            Name = $"{name}_Hull",
            Mesh = hullSt.Commit(),
            MaterialOverride = _hullPaintMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.On
        });

        // Fold hinge knuckles, longitudinal rub-strake, inspection hatch lid, and mooring cleats
        SurfaceTool hwSt = new();
        hwSt.Begin(Mesh.PrimitiveType.Triangles);
        for (int k = -1; k <= 1; k++)
        {
            float kz = k * (bayLen * 0.34f);
            AppendBox(hwSt, Basis.Identity, new Vector3(sideSign * 0.05f, 0.03f, kz), new Vector3(0.20f, 0.09f, 0.24f), hardwareColor, waterlineDarken: false);
        }
        // Circular-looking octagonal inspection hatch plate & twin mooring bollards
        AppendBox(hwSt, Basis.Identity, new Vector3(sideSign * (pontoonW * 0.56f), 0.035f, 0f), new Vector3(0.36f, 0.04f, 0.36f), ScaleColor(hullColor, 0.80f), waterlineDarken: false);
        AppendBox(hwSt, Basis.Identity, new Vector3(sideSign * (pontoonW * 0.72f), 0.07f, -bayLen * 0.33f), new Vector3(0.14f, 0.12f, 0.14f), hardwareColor, waterlineDarken: false);
        AppendBox(hwSt, Basis.Identity, new Vector3(sideSign * (pontoonW * 0.72f), 0.07f, bayLen * 0.33f), new Vector3(0.14f, 0.12f, 0.14f), hardwareColor, waterlineDarken: false);

        pivot.AddChild(new MeshInstance3D
        {
            Name = $"{name}_Hardware",
            Mesh = hwSt.Commit(),
            MaterialOverride = _darkHardwareMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });

        return pivot;
    }

    private MeshInstance3D BuildBayWaterFoam(string name, float bayLen, float width)
    {
        SurfaceTool st = new();
        st.Begin(Mesh.PrimitiveType.Triangles);
        float halfW = width * 0.56f;
        float stripW = 1.65f;
        float z0 = -bayLen * 0.52f;
        float z1 = bayLen * 0.52f;
        for (int s = -1; s <= 1; s += 2)
        {
            float xInner = s * (halfW - 0.10f);
            float xOuter = s * (halfW + stripW);
            float x0 = MathF.Min(xInner, xOuter);
            float x1 = MathF.Max(xInner, xOuter);
            float u0 = s > 0 ? 0f : 1f;
            float u1 = s > 0 ? 1f : 0f;

            st.SetNormal(Vector3.Up);
            st.SetUV(new Vector2(u0, 0f)); st.AddVertex(new Vector3(x0, 0f, z0));
            st.SetUV(new Vector2(u1, 0f)); st.AddVertex(new Vector3(x1, 0f, z0));
            st.SetUV(new Vector2(u1, 1f)); st.AddVertex(new Vector3(x1, 0f, z1));

            st.SetUV(new Vector2(u0, 0f)); st.AddVertex(new Vector3(x0, 0f, z0));
            st.SetUV(new Vector2(u1, 1f)); st.AddVertex(new Vector3(x1, 0f, z1));
            st.SetUV(new Vector2(u0, 1f)); st.AddVertex(new Vector3(x0, 0f, z1));
        }
        return new MeshInstance3D
        {
            Name = name,
            Mesh = st.Commit(),
            MaterialOverride = _waterFoamMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Layers = ReflectionExcludeLayer
        };
    }

    private static ShaderMaterial CreatePontoonFoamMaterial()
    {
        Shader shader = new()
        {
            Code = """
shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_lambert;

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.5);
    return fract(p.x * p.y);
}

float vnoise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

void fragment() {
    vec2 uv = UV;
    float edgeOut = smoothstep(1.0, 0.14, uv.x);
    float edgeIn = smoothstep(0.0, 0.16, uv.x);
    float endFade = smoothstep(0.0, 0.20, uv.y) * smoothstep(1.0, 0.80, uv.y);
    float n1 = vnoise(vec2(uv.x * 4.5 - TIME * 0.42, uv.y * 5.5 + TIME * 0.22));
    float n2 = vnoise(vec2(uv.x * 10.5 - TIME * 0.65, uv.y * 12.0 - TIME * 0.28));
    float wisp = smoothstep(0.36, 0.84, n1 * 0.62 + n2 * 0.38);
    float foam = edgeOut * edgeIn * endFade * wisp;
    ALBEDO = vec3(0.70, 0.75, 0.76);
    ROUGHNESS = 0.90;
    METALLIC = 0.0;
    ALPHA = clamp(foam * 0.24, 0.0, 0.26);
}
"""
        };
        return new ShaderMaterial { Shader = shader };
    }

    private static void SetSubtreeRenderLayer(Node node, uint layers)
    {
        if (node is VisualInstance3D vi)
        {
            vi.Layers = layers;
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            SetSubtreeRenderLayer(node.GetChild(i), layers);
        }
    }

    private static Color ScaleColor(Color c, float factor) =>
        new(Math.Clamp(c.R * factor, 0f, 1f), Math.Clamp(c.G * factor, 0f, 1f), Math.Clamp(c.B * factor, 0f, 1f), c.A);

    private static void AppendBox(SurfaceTool st, Basis basis, Vector3 center, Vector3 size, Color baseColor, bool waterlineDarken)
    {
        Vector3 hx = basis.X * (size.X * 0.5f);
        Vector3 hy = basis.Y * (size.Y * 0.5f);
        Vector3 hz = basis.Z * (size.Z * 0.5f);

        Vector3 p000 = center - hx - hy - hz;
        Vector3 p100 = center + hx - hy - hz;
        Vector3 p110 = center + hx + hy - hz;
        Vector3 p010 = center - hx + hy - hz;
        Vector3 p001 = center - hx - hy + hz;
        Vector3 p101 = center + hx - hy + hz;
        Vector3 p111 = center + hx + hy + hz;
        Vector3 p011 = center - hx + hy + hz;

        Vector3 nx = basis.X.Normalized();
        Vector3 ny = basis.Y.Normalized();
        Vector3 nz = basis.Z.Normalized();

        Color topCol = ScaleColor(baseColor, 1.04f);
        Color sideTopCol = ScaleColor(baseColor, 0.92f);
        Color sideBotCol = ScaleColor(baseColor, waterlineDarken ? 0.56f : 0.80f);
        Color botCol = ScaleColor(baseColor, 0.50f);

        EmitQuad(st, p010, p110, p111, p011, ny, topCol, topCol);          // +Y top
        EmitQuad(st, p001, p101, p100, p000, -ny, botCol, botCol);         // -Y bottom
        EmitQuad(st, p100, p101, p111, p110, nx, sideBotCol, sideTopCol);  // +X right
        EmitQuad(st, p001, p000, p010, p011, -nx, sideBotCol, sideTopCol); // -X left
        EmitQuad(st, p001, p011, p111, p101, nz, sideBotCol, sideTopCol);  // +Z front
        EmitQuad(st, p100, p110, p010, p000, -nz, sideBotCol, sideTopCol); // -Z back
    }

    private static void EmitQuad(SurfaceTool st, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Color colAB, Color colCD)
    {
        st.SetNormal(normal); st.SetColor(colAB); st.AddVertex(a);
        st.SetNormal(normal); st.SetColor(colAB); st.AddVertex(b);
        st.SetNormal(normal); st.SetColor(colCD); st.AddVertex(c);

        st.SetNormal(normal); st.SetColor(colAB); st.AddVertex(a);
        st.SetNormal(normal); st.SetColor(colCD); st.AddVertex(c);
        st.SetNormal(normal); st.SetColor(colCD); st.AddVertex(d);
    }

    private static void EmitColoredQuad(SurfaceTool st, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color colA, Color colB)
    {
        Vector3 n = (c - a).Cross(b - a);
        n = n.LengthSquared() > 1e-8f ? n.Normalized() : Vector3.Up;
        st.SetNormal(n); st.SetColor(colA); st.AddVertex(a);
        st.SetNormal(n); st.SetColor(colB); st.AddVertex(b);
        st.SetNormal(n); st.SetColor(colB); st.AddVertex(c);

        st.SetNormal(n); st.SetColor(colA); st.AddVertex(a);
        st.SetNormal(n); st.SetColor(colB); st.AddVertex(c);
        st.SetNormal(n); st.SetColor(colA); st.AddVertex(d);
    }

    private static float SmoothStep(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static uint HashUInt(uint x)
    {
        x ^= x >> 16;
        x *= 0x7feb352du;
        x ^= x >> 15;
        x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }

    public void Dispose()
    {
        foreach (PontoonSpanVisual span in _spans.Values)
        {
            if (GodotObject.IsInstanceValid(span.Root))
            {
                span.Root.QueueFree();
            }
        }
        _spans.Clear();
        if (GodotObject.IsInstanceValid(_root))
        {
            _root.GetParent()?.RemoveChild(_root);
            _root.QueueFree();
        }
    }
}
