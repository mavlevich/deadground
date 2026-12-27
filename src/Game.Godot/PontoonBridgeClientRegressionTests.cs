using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;

namespace DeadGround.Client;

/// <summary>
/// Headless/runtime Godot regression tests for pontoon bridging client visuals, carrier rig
/// articulation across LODs, dynamic bridge surface elevation, bank placement ghost, and HUD
/// bridge controls (including steady-state zero-allocation guards).
/// </summary>
internal static class PontoonBridgeClientRegressionTests
{
    internal static void Run(Node3D scene)
    {
        CheckCarrierRigAnimationAcrossLods(scene);
        CheckPontoonBridgeViewLifecycleAndZeroAlloc(scene);
        CheckDynamicBridgeSurfaceHeightAndWaterDepth();
        CheckBridgePlacementGhostAndHudZeroAlloc(scene);
        CheckBridgeDustSuppressionAndPontoonAudio(scene);
        GD.Print("PONTOON_BRIDGE_CLIENT_REGRESSIONS_OK 5/5 passed: carrier_rig_all_lods pontoon_view_lifecycle_zero_alloc client_surface_height bank_ghost_and_hud_zero_alloc bridge_dust_and_audio");
    }

    private static void CheckCarrierRigAnimationAcrossLods(Node3D scene)
    {
        Node3D parent = new() { Name = "PontoonCarrierRigTestRoot" };
        scene.AddChild(parent);
        try
        {
            (string UnitId, string Faction)[] carriers =
            [
                ("pmp_kraz255", "soviet"),
                ("m812_ribbon", "us"),
            ];

            foreach ((string unitId, string faction) in carriers)
            {
                UnitView view = new(unitId, faction: faction, classification: "support");
                parent.AddChild(view.Root);

                Require(view.HasVehicleModel, $"{unitId} must resolve to an authored 3D model.");
                Require(view.HasBridgeLayerRig, $"{unitId} must expose LaunchCradle and PontoonCargo rig nodes.");
                Require(view.IsPontoonCargoVisible, $"{unitId} packed carrier must show PontoonCargo.");
                Require(MathF.Abs(view.LaunchCradleTiltDeg) < 0.1f, $"{unitId} packed carrier LaunchCradle must be level.");

                // Deploying at 24%: cradle tilted up, folded pontoon sliding backward on rollers
                view.UpdateBridgeLayerState(BridgeLayerPhase.Deploying, 24);
                Require(view.LaunchCradleTiltDeg > 18f, $"{unitId} expected tilted LaunchCradle (>18 deg), got {view.LaunchCradleTiltDeg:F1}.");
                Require(view.PontoonCargoSlideMeters > 0.3f, $"{unitId} expected sliding PontoonCargo, got {view.PontoonCargoSlideMeters:F2}m.");
                Require(view.IsPontoonCargoVisible, $"{unitId} PontoonCargo must still be visible while sliding off rollers at 24%.");

                // Deploying at 55%: pontoon launched into river, cargo hidden on truck, cradle returning toward level
                view.UpdateBridgeLayerState(BridgeLayerPhase.Deploying, 55);
                Require(!view.IsPontoonCargoVisible, $"{unitId} PontoonCargo must hide after launching into river (>=42%).");

                // Deployed: empty level launch cradle across all 3 LODs
                view.UpdateBridgeLayerState(BridgeLayerPhase.Deployed, 100);
                Require(MathF.Abs(view.LaunchCradleTiltDeg) < 0.1f, $"{unitId} deployed carrier cradle must return level.");
                Require(!view.IsPontoonCargoVisible, $"{unitId} deployed carrier must hide PontoonCargo on LOD0.");

                int budget = 10;
                view.UpdateLod(UnitView.Lod1CameraSize + 5f, ref budget);
                Require(view.ActiveLod == 1, $"{unitId} expected switch to LOD1.");
                Require(!view.IsPontoonCargoVisible, $"{unitId} deployed carrier must hide PontoonCargo on LOD1.");

                view.UpdateLod(UnitView.Lod2CameraSize + 5f, ref budget);
                Require(view.ActiveLod == 2, $"{unitId} expected switch to LOD2.");
                Require(!view.IsPontoonCargoVisible, $"{unitId} deployed carrier must hide PontoonCargo on LOD2.");

                // Retrieving at 70%: tilted cradle with pontoon winching back onto bed
                view.UpdateBridgeLayerState(BridgeLayerPhase.Retrieving, 70);
                Require(view.LaunchCradleTiltDeg > 14f, $"{unitId} retrieving carrier cradle must tilt up.");
                Require(view.IsPontoonCargoVisible, $"{unitId} retrieving carrier must show PontoonCargo winching back onto bed.");

                // Back to Packed
                view.UpdateBridgeLayerState(BridgeLayerPhase.Packed, 0);
                Require(MathF.Abs(view.LaunchCradleTiltDeg) < 0.1f, $"{unitId} repacked carrier cradle must be level.");
                Require(view.IsPontoonCargoVisible, $"{unitId} repacked carrier must show stowed PontoonCargo.");
            }
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckPontoonBridgeViewLifecycleAndZeroAlloc(Node3D scene)
    {
        Node3D parent = new() { Name = "PontoonViewTestRoot" };
        scene.AddChild(parent);
        PontoonBridgeView? view = null;
        try
        {
            HeightMap map = CreateTestRiverHeightMap();
            StaticGeometry geom = new(map, [], [], [], [], [], waterSurfaceLevel: 2.0f);
            view = new PontoonBridgeView(parent, geom, combatEffects: null);

            StructureId sovId = new(1001);
            StructureId usId = new(1002);
            BridgeObservation[] buffer = new BridgeObservation[2];

            // 1. Deploying Soviet PMP + US Ribbon Bridge
            buffer[0] = new BridgeObservation(
                sovId, BridgeDamageState.Deploying, IntegrityPercent: 100, IsDynamic: true,
                LayerKind: BridgeLayerKind.PontoonRibbon, OwnerSide: 1, DeployProgressPercent: 45,
                Start: new NumericsVector2(30f, 50f), End: new NumericsVector2(90f, 50f),
                Width: 6.5f, StartHeight: 2.5f, EndHeight: 2.5f);
            buffer[1] = new BridgeObservation(
                usId, BridgeDamageState.Intact, IntegrityPercent: 100, IsDynamic: true,
                LayerKind: BridgeLayerKind.PontoonRibbon, OwnerSide: 2, DeployProgressPercent: 100,
                Start: new NumericsVector2(30f, 80f), End: new NumericsVector2(90f, 80f),
                Width: 6.75f, StartHeight: 2.5f, EndHeight: 2.5f);

            view.Sync(buffer, deltaSeconds: 0.05f, snapImmediate: true);
            Require(view.ActiveBridgeCount == 2, $"Expected 2 active pontoon bridges, got {view.ActiveBridgeCount}.");
            Require(view.TryGetVisual(sovId, out PontoonBridgeView.PontoonSpanVisual sovSpan), "Missing Soviet pontoon visual.");
            Require(sovSpan.Bays.Length >= 4, $"Expected modular river bays, got {sovSpan.Bays.Length}.");
            Require(sovSpan.Bays[0].Pivot.Visible, "Near bay should be visible at 45% deploy.");
            Require(!sovSpan.Bays[^1].Pivot.Visible, "Far bay should still be hidden at 45% deploy.");

            // 2. Finish deploy -> Intact, warm up and verify zero steady-state allocations
            buffer[0] = buffer[0] with { State = BridgeDamageState.Intact, DeployProgressPercent = 100 };
            view.Sync(buffer, deltaSeconds: 0.05f, snapImmediate: true);
            Require(sovSpan.Bays[^1].Pivot.Visible, "All bays must be visible once Intact.");
            Require(MathF.Abs(sovSpan.Bays[0].LeftPontoon.Rotation.Z) < 0.05f, "Outer pontoons must be fully unfolded at Intact.");

            for (int w = 0; w < 8; w++)
                view.Sync(buffer, 0.016f);

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 120; f++)
                view.Sync(buffer, 0.016f);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Require(allocAfter - allocBefore == 0,
                $"PontoonBridgeView.Sync allocated {allocAfter - allocBefore} bytes across 120 steady-state frames.");

            // 3. Damaged -> scorch overlay + list
            buffer[0] = buffer[0] with { State = BridgeDamageState.Damaged, IntegrityPercent = 50 };
            view.Sync(buffer, 0.05f);
            Require(sovSpan.Bays[sovSpan.Bays.Length / 2].ScorchPatch?.Visible == true,
                "Center bay scorch patch should be visible in Damaged state.");

            // 4. Destroyed -> breakup/sinking animation & reflection exclusion
            buffer[0] = buffer[0] with { State = BridgeDamageState.Destroyed, IntegrityPercent = 0 };
            view.Sync(buffer, 0.05f);
            for (int f = 0; f < 30; f++)
                view.Sync(buffer, 0.08f);
            Require(sovSpan.SubmergedExcluded, "Destroyed pontoon bridge must exclude sunken debris from planar reflections.");
            bool anyBreachSunk = false;
            for (int b = 0; b < sovSpan.Bays.Length; b++)
            {
                if (sovSpan.Bays[b].Pivot.Position.Y < -0.35f)
                {
                    anyBreachSunk = true;
                    break;
                }
            }
            Require(anyBreachSunk, "Destroyed pontoon bridge must sink breached center bay below waterline.");

            // 5. Removal cleanup when bridge vanishes from snapshot
            view.Sync(ReadOnlySpan<BridgeObservation>.Empty, 0.05f);
            Require(view.ActiveBridgeCount == 0, "Removing all bridges from snapshot must free all pontoon visuals.");
        }
        finally
        {
            view?.Dispose();
            parent.QueueFree();
        }
    }

    private static void CheckDynamicBridgeSurfaceHeightAndWaterDepth()
    {
        HeightMap map = CreateTestRiverHeightMap();
        StaticGeometry geom = new(map, [], [], [], [], [], waterSurfaceLevel: 2.0f);
        ClientReplica replica = new();
        byte[] bytes = new byte[WireProtocol.MaxMessageSize];

        StructureId dynId = new(1024);
        BridgeObservation dynBridge = new(
            dynId, BridgeDamageState.Intact, IntegrityPercent: 100, IsDynamic: true,
            LayerKind: BridgeLayerKind.PontoonRibbon, OwnerSide: 1, DeployProgressPercent: 100,
            Start: new NumericsVector2(30f, 50f), End: new NumericsVector2(90f, 50f),
            Width: 6.5f, StartHeight: 2.6f, EndHeight: 3.0f);

        int len = WireProtocol.WriteSnapshot(
            bytes, sequence: 1, tick: 10,
            units: ReadOnlySpan<OwnUnitObservation>.Empty,
            contacts: ReadOnlySpan<ContactObservation>.Empty,
            events: ReadOnlySpan<CombatEventObservation>.Empty,
            bridges: [dynBridge]);
        Require(replica.TryApply(bytes.AsSpan(0, len)), "Failed to apply dynamic bridge snapshot.");

        NumericsVector2 midRiver = new(60f, 50f);
        float riverbedY = map.GetHeight(midRiver.X, midRiver.Y);
        Require(riverbedY < 1.0f, $"Test riverbed expected <1m, got {riverbedY:F2}m.");

        float onDeckY = ClientBridgeSurface.GetSurfaceHeight(geom, map, replica, midRiver, (uint)dynId.Value);
        float onDeckWaterDepth = ClientBridgeSurface.GetWaterDepth(geom, replica, midRiver, (uint)dynId.Value);

        Require(MathF.Abs(onDeckY - 2.8f) < 0.05f, $"Expected dynamic bridge deck height 2.80m, got {onDeckY:F2}m.");
        Require(onDeckWaterDepth == 0f, $"Unit on dynamic pontoon bridge must have 0 water depth, got {onDeckWaterDepth:F2}m.");
    }

    private static void CheckBridgePlacementGhostAndHudZeroAlloc(Node3D scene)
    {
        Node3D parent = new() { Name = "PontoonGhostHudTestRoot" };
        scene.AddChild(parent);
        try
        {
            OrderDestinationView dest = new();
            parent.AddChild(dest);

            Vector3 s = new(30f, 2.5f, 50f);
            Vector3 e = new(90f, 2.5f, 50f);
            Vector3 app = new(24f, 2.6f, 50f);

            dest.ShowBridgePlacementGhost(s, e, 6.5f, valid: true, approachWorld: app);
            Require(dest.IsBridgeGhostVisible && dest.IsBridgeGhostValid, "Valid bridge placement ghost must be visible and green.");

            // Warm up and verify zero allocations on repeated ghost updates
            for (int w = 0; w < 5; w++)
                dest.ShowBridgePlacementGhost(s, e, 6.5f, valid: true, approachWorld: app);
            long ghostBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 100; f++)
                dest.ShowBridgePlacementGhost(s, e, 6.5f, valid: true, approachWorld: app);
            long ghostAfter = GC.GetAllocatedBytesForCurrentThread();
            Require(ghostAfter - ghostBefore == 0,
                $"OrderDestinationView.ShowBridgePlacementGhost allocated {ghostAfter - ghostBefore} bytes.");

            dest.ShowBridgePlacementGhost(s, e, 6.5f, valid: false);
            Require(dest.IsBridgeGhostVisible && !dest.IsBridgeGhostValid, "Blocked bridge ghost must switch to invalid state.");
            dest.HideBridgePlacementGhost();
            Require(!dest.IsBridgeGhostVisible, "HideBridgePlacementGhost must hide ghost.");

            // HUD ContextActionPanel bridge layer transitions + zero-alloc steady state
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort pmpDef = catalog.RequireDefinitionIndex("pmp_kraz255");
            ContextActionPanel panel = new(catalog);
            parent.AddChild(panel);

            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];
            EntityId unitId = new(77);
            HashSet<EntityId> selected = [unitId];

            void ApplyPhase(uint seq, int tick, BridgeLayerPhase phase, byte prog)
            {
                OwnUnitObservation obs = new(unitId, pmpDef, new NumericsVector2(20f, 50f), 0u, Health: 45,
                    BridgeLayerPhase: phase, BridgeLayerProgressPercent: prog);
                int len = WireProtocol.WriteSnapshot(bytes, seq, tick, [obs], ReadOnlySpan<ContactObservation>.Empty, ReadOnlySpan<CombatEventObservation>.Empty);
                Require(replica.TryApply(bytes.AsSpan(0, len)), "Failed to apply bridge-layer unit snapshot.");
                panel.UpdateContext(selected, replica);
            }

            ApplyPhase(1, 10, BridgeLayerPhase.Packed, 0);
            Require(panel.Visible && panel.BridgeButton.Visible && !panel.BridgeButton.Disabled, "Packed carrier must enable LAY BRIDGE button.");
            Require(panel.BridgeButton.Text == "LAY BRIDGE [B]", $"Unexpected packed button text: {panel.BridgeButton.Text}");

            // Zero-alloc steady-state check on ContextActionPanel
            for (int w = 0; w < 5; w++)
                panel.UpdateContext(selected, replica);
            long hudBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 100; f++)
                panel.UpdateContext(selected, replica);
            long hudAfter = GC.GetAllocatedBytesForCurrentThread();
            Require(hudAfter - hudBefore == 0,
                $"ContextActionPanel.UpdateContext allocated {hudAfter - hudBefore} bytes for bridge layer.");

            ApplyPhase(2, 20, BridgeLayerPhase.Deploying, 42);
            Require(panel.BridgeButton.Disabled && panel.BridgeButton.Text == "DEPLOYING 42%",
                $"Unexpected deploying button state: disabled={panel.BridgeButton.Disabled}, text='{panel.BridgeButton.Text}'");

            ApplyPhase(3, 30, BridgeLayerPhase.Deployed, 100);
            Require(!panel.BridgeButton.Disabled && panel.BridgeButton.Text == "RETRIEVE [B]",
                $"Unexpected deployed button state: disabled={panel.BridgeButton.Disabled}, text='{panel.BridgeButton.Text}'");

            ApplyPhase(4, 40, BridgeLayerPhase.Expended, 0);
            Require(panel.BridgeButton.Disabled && panel.BridgeButton.Text == "BRIDGE LOST",
                $"Unexpected expended button state: disabled={panel.BridgeButton.Disabled}, text='{panel.BridgeButton.Text}'");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckBridgeDustSuppressionAndPontoonAudio(Node3D scene)
    {
        Node3D parent = new() { Name = "PontoonDustAudioTestRoot" };
        scene.AddChild(parent);
        try
        {
            // Verify ground dust is suppressed when driving across a bridge deck
            UnitView tank = new("t62", faction: "soviet", classification: "tank");
            parent.AddChild(tank.Root);
            tank.SetDustSpeedForTesting(6.0f);
            tank.UpdateWaterState(0f, 2.0f, onBridge: false);
            tank.UpdateEffects(0.016);
            Require(tank.LeftDust?.Emitting == true, "Tank moving on dirt terrain should emit movement dust.");

            tank.SetDustSpeedForTesting(6.0f);
            tank.UpdateWaterState(0f, 2.0f, onBridge: true);
            tank.UpdateEffects(0.016);
            Require(tank.LeftDust?.Emitting != true, "Tank crossing a steel pontoon or concrete bridge must not emit dirt dust.");

            // Verify all three procedural pontoon audio streams synthesize valid PCM WAV data
            HeightMap map = CreateTestRiverHeightMap();
            StaticGeometry geom = new(map, [], [], [], [], [], waterSurfaceLevel: 2.0f);
            CombatEffects fx = new(map, geom);
            parent.AddChild(fx);
            Require(fx.PontoonHydraulicAudio is not null && fx.PontoonHydraulicAudio.Data.Length > 40000,
                "Pontoon hydraulic launch audio stream must contain valid synthesized PCM samples.");
            Require(fx.PontoonBaySplashLatchAudio is not null && fx.PontoonBaySplashLatchAudio.Data.Length > 40000,
                "Pontoon bay splash/latch audio stream must contain valid synthesized PCM samples.");
            Require(fx.PontoonBreakupAudio is not null && fx.PontoonBreakupAudio.Data.Length > 40000,
                "Pontoon breakup audio stream must contain valid synthesized PCM samples.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static HeightMap CreateTestRiverHeightMap()
    {
        const int cols = 65;
        const int rows = 65;
        ushort[] heights = new ushort[cols * rows];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                float x = c * 2.0f;
                float h = (x >= 36f && x <= 84f) ? 0.4f : 2.6f;
                heights[r * cols + c] = (ushort)MathF.Round(h * 100f);
            }
        }
        return new HeightMap(cols, rows, 2.0f, 0.01f, heights);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"PontoonBridgeClientRegressionTests failed: {message}");
    }
}
