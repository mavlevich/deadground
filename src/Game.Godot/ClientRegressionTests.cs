using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using DeadGround.Sandbox;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;

namespace DeadGround.Client;

// Runs inside the real Godot runtime with --smoke-test, including --headless.
internal static class ClientRegressionTests
{
    internal static bool Run(Node3D scene)
    {
        try
        {
            CheckViewLifecycle(scene);
            CheckContactViewLifecycle(scene);
            CheckRemoteHudSideAssignment(scene);
            CheckRectangularGrid(5, 3);
            CheckRectangularGrid(3, 5);
            CheckCombatEffectsAndLifecycle(scene);
            CheckConfiguredUnitHealthBars(scene);
            CheckHealthBarsFaceCamera(scene);
            CheckVehicleModels(scene);
            CheckCameraRig(scene);
            CheckDisplaySettings(scene);
            CheckCombatEffectsFramePacing(scene);
            CheckMissionPanelLifecycle(scene);
            CheckCombatReadability(scene);
            CombatFeedbackRegressionTests.Run(scene);
            VehiclePreviewRegressionTests.Run(scene);
            FactionVehicleRegressionTests.Run(scene);
            SelectionRegressionTests.Run(scene);
            HistoricalUnitsRegressionTests.Run();
            VehicleEffectsRegressionTests.Run(scene);
            CannonSoundRegressionTests.Run(scene);
            CheckSeenMeansKnownContactPresentation(scene);
            FogOfWarRegressionTests.Run(scene);
            TurretTraverseRegressionTests.Run(scene);
            InfantryAssetRegressionTests.Run(scene);
            OrderPreviewRegressionTests.Run(scene);
            VisualPrewarmRegressionTests.Run(scene);
            TacticalMinimapRegressionTests.Run(scene);
            VehicleWreckRegressionTests.Run(scene);
            CheckNetworkSessionUi(scene);
            CheckForestVisibilityCleanStartup(scene);
            InfantryPlaygroundRegressionTests.Run(scene);
            InfantryTransportRegressionTests.Run(scene);
            EnvironmentProfileRegressionTests.Run(scene);
            ViewportAspectRegressionTests.Run(scene);
            GraphiteHudRegressionTests.Run(scene);
            SmokeRegressionTests.Run(scene);
            HelicopterFlightRegressionTests.Run(scene);
            ArtilleryRegressionTests.Run(scene);
            AirDefenseRegressionTests.Run(scene);
            BuildingDestructionRegressionTests.Run(scene);
            BuildingGarrisonRegressionTests.Run(scene);
            PontoonBridgeClientRegressionTests.Run(scene);
            GD.Print("M0_CLIENT_REGRESSIONS_OK view_lifecycle contact_lifecycle hud_assignment rectangular_grids combat_effects configured_health vehicle_models camera_rig display_settings combat_frame_pacing mission_panel combat_readability combat_feedback vehicle_preview faction_vehicles rts_selection vehicle_effects cannon_sound historical_units seen_means_known fog_of_war relief contact_turrets infantry_assets order_preview visual_prewarm tactical_minimap vehicle_wrecks network_session_ui forest_visibility_startup infantry_playable infantry_transport environment_profile viewport_aspect graphite_hud tactical_smoke helicopter_flight bm21_artillery air_defense_sam_flares building_destruction building_garrison pontoon_bridge_client");
            return true;
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            return false;
        }
    }

    private static void CheckViewLifecycle(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitViewSet views = new(parent, HeightMap.CreatePrototype());
            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];
            OwnUnitObservation a = new(new EntityId(1), 0, new NumericsVector2(10, 10), 0);
            OwnUnitObservation b = new(new EntityId(2), 0, new NumericsVector2(20, 20), 0);
            Apply(replica, bytes, 1, 0, [a]);
            views.Sync(replica, 0);
            Require(views.Views.Count == 1 && parent.GetChildCount() == 1, "Initial view was not created.");
            Node3D original = views.Views[a.Id].Root;
            views.Selected.Add(a.Id);
            Apply(replica, bytes, 2, 2, [a, b]);
            views.Sync(replica, 2);
            Require(views.Views.Count == 2 && parent.GetChildCount() == 2, "Spawn was not rendered.");
            Require(ReferenceEquals(original, views.Views[a.Id].Root), "An unchanged view was replaced.");
            Apply(replica, bytes, 3, 4, [b]);
            views.Sync(replica, 4);
            Require(views.Views.Count == 1 && !views.Views.ContainsKey(a.Id) && original.GetParent() is null,
                "Removed unit still has an attached view.");
            Require(views.Selected.Count == 0, "Removed unit stayed selected.");
            Require(views.Views[b.Id].Root.Position.X == 20, "Spawned unit did not receive its position.");
            Apply(replica, bytes, 4, 6, []);
            views.Sync(replica, 6);
            Require(views.Views.Count == 0 && parent.GetChildCount() == 0, "Empty snapshot did not clear views.");
        }
        finally { parent.QueueFree(); }
    }

    private static void CheckVehicleModels(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        UnitViewSet? views = null;
        try
        {
            // Catalog order must not select the wrong vehicle scene.
            DeadGround.Rules.Ops.UnitCatalog source = DeadGround.Rules.Ops.PrototypeScenario.LoadCatalog();
            DeadGround.Rules.Ops.UnitCatalog reordered = source with
            {
                Units = [source.RequireDefinition("prototype_tank"), source.RequireDefinition("recon_vehicle"),
                    source.RequireDefinition("prototype_vehicle")]
            };
            views = new UnitViewSet(parent, HeightMap.CreatePrototype(), reordered);
            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];
            OwnUnitObservation tank = new(new EntityId(301), 0, new NumericsVector2(10, 10), 0, Health: 120);
            OwnUnitObservation recon = new(new EntityId(302), 1, new NumericsVector2(20, 10), 0, Health: 60);
            OwnUnitObservation otherTank = new(new EntityId(303), 0, new NumericsVector2(20, 20), 0, Health: 120);
            Apply(replica, bytes, 1, 0, [tank, recon, otherTank]);
            views.Sync(replica, 0);
            UnitView tankView = views.Views[tank.Id];
            UnitView reconView = views.Views[recon.Id];
            Require(tankView.HasVehicleModel && reconView.HasVehicleModel, "Vehicle assets did not load.");
            Node3D? turret = tankView.Model.FindChild("TurretYaw", true, false) as Node3D;
            Require(turret is not null, "Reordered tank definition did not instantiate the tank scene.");
            Require(reconView.Model.FindChild("SensorYaw", true, false) is not null,
                "Reordered recon definition did not instantiate the recon scene.");
            Require(!ReferenceEquals(tankView.Model, views.Views[otherTank.Id].Model), "Vehicle instances share a node.");

            ContactObservation target = new(new ContactId(801), ContactState.Current, ContactClassification.Unknown, 0,
                new NumericsVector2(12, 0), 2);
            tank = tank with { Position = new NumericsVector2(12, 10), TargetContactId = target.Id, HullHeading = -MathF.PI / 2f };
            ApplyWithContacts(replica, bytes, 2, 2, [tank, recon, otherTank], [target]);
            views.Sync(replica, 2);
            Require((-tankView.Model.GlobalBasis.Z.Normalized()).Dot(Vector3.Right) > 0.99f,
                "Tank did not take the snapshot hull heading.");
            Require((-turret!.GlobalBasis.Z.Normalized()).Dot(Vector3.Forward) > 0.99f,
                "Turret did not face the permitted target independently of the hull.");
            Require(views.Views[otherTank.Id].Model.Rotation == Vector3.Zero, "Turning one tank rotated another instance.");
            Vector3 aim = turret.Rotation;
            target = target with { State = ContactState.LastKnown, Position = new NumericsVector2(30, 30) };
            ApplyWithContacts(replica, bytes, 3, 4, [tank, recon, otherTank], [target]);
            views.Sync(replica, 4);
            Require(turret.Rotation == aim, "Turret tracked a last-known contact as a live target.");
        }
        finally
        {
            views?.Clear();
            parent.QueueFree();
        }
    }

    private static void CheckContactViewLifecycle(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = HeightMap.CreatePrototype();
            ContactViewSet contactViews = new(parent, map);
            UnitViewSet unitViews = new(parent, map);
            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];

            OwnUnitObservation own = new(new EntityId(1), 0, new NumericsVector2(10, 10), 0);
            ContactObservation c1 = new(
                new ContactId(101),
                ContactState.Current,
                ContactClassification.Unknown,
                0,
                new NumericsVector2(25, 30),
                10);

            // 1. Initial snapshot with 1 contact
            ApplyWithContacts(replica, bytes, 1, 10, [own], [c1]);
            unitViews.Sync(replica, 10);
            contactViews.Sync(replica);

            Require(contactViews.Views.Count == 1 && contactViews.Views.ContainsKey(c1.Id),
                "Contact view was not created.");
            ContactView v1 = contactViews.Views[c1.Id];
            Require(v1.Observation.State == ContactState.Current, "Initial contact state should be Current.");
            Require(v1.Root.Position.X == 25 && v1.Root.Position.Z == 30, "Contact position mismatch.");

            // 2. Selection isolation: select contact and own unit separately
            contactViews.Selected.Add(c1.Id);
            unitViews.Selected.Add(own.Id);
            Require(contactViews.Selected.Contains(c1.Id) && unitViews.Selected.Contains(own.Id),
                "Selections should be trackable.");
            Require((object)c1.Id is not EntityId, "ContactId must not be EntityId.");

            // 3. Transition to LastKnown with frozen position
            ContactObservation c1Lost = new(
                new ContactId(101),
                ContactState.LastKnown,
                ContactClassification.Unknown,
                0,
                new NumericsVector2(25, 30),
                10);

            ApplyWithContacts(replica, bytes, 2, 20, [own], [c1Lost]);
            contactViews.Sync(replica);

            Require(contactViews.Views.Count == 1, "LastKnown contact should persist.");
            Require(ReferenceEquals(v1, contactViews.Views[c1.Id]), "Existing contact view should be retained.");
            Require(v1.Observation.State == ContactState.LastKnown, "Contact state should transition to LastKnown.");
            Require(v1.Root.Position.X == 25 && v1.Root.Position.Z == 30, "LastKnown position must remain frozen.");

            // 4. Removal after expiry (absent from subsequent snapshot)
            ApplyWithContacts(replica, bytes, 3, 30, [own], []);
            contactViews.Sync(replica);

            Require(contactViews.Views.Count == 0, "Expired contact view was not removed.");
            Require(!contactViews.Views.ContainsKey(c1.Id), "Expired contact view dictionary entry retained.");
            Require(!contactViews.Selected.Contains(c1.Id), "Expired contact remained selected.");
            Require(v1.Root.GetParent() is null, "Expired contact node was not detached from scene.");
        }
        finally { parent.QueueFree(); }
    }

    private static void Apply(ClientReplica replica, byte[] bytes, uint sequence, int tick, OwnUnitObservation[] units)
    {
        int size = WireProtocol.WriteSnapshot(bytes, sequence, tick, units);
        Require(replica.TryApply(bytes.AsSpan(0, size)), "Regression snapshot was rejected.");
    }

    private static void ApplyWithContacts(ClientReplica replica, byte[] bytes, uint sequence, int tick,
        OwnUnitObservation[] units, ContactObservation[] contacts)
    {
        int size = WireProtocol.WriteSnapshot(bytes, sequence, tick, units, contacts);
        Require(replica.TryApply(bytes.AsSpan(0, size)), "Regression snapshot with contacts was rejected.");
    }

    private static void CheckRemoteHudSideAssignment(Node3D scene)
    {
        string pending = Main.FormatTitle(0, "visibility");
        Require(pending.Contains("SIDE 0"), "Pending handshake title did not show SIDE 0.");

        string side1 = Main.FormatTitle(1, "visibility");
        Require(side1.Contains("SIDE 1") && side1.Contains("RECON SCENARIO"), "Assigned side 1 did not reflect in title.");

        string side2 = Main.FormatTitle(2, "visibility");
        Require(side2.Contains("SIDE 2") && side2.Contains("RECON SCENARIO"), "Assigned side 2 did not reflect in title.");

        string proto = Main.FormatTitle(1, "prototype");
        Require(proto.Contains("SIDE 1") && proto.Contains("M0 NETWORK TEST"), "Prototype title did not format correctly.");

        string combat = Main.FormatTitle(1, "combat");
        Require(combat.Contains("SIDE 1") && combat.Contains("COMBAT SCENARIO"), "Combat title did not format correctly.");

        string battle = Main.FormatTitle(1, "battle");
        Require(battle.Contains("MEETING ENGAGEMENT"), "Battle title did not format correctly.");
    }

    private static void CheckCombatEffectsAndLifecycle(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = HeightMap.CreatePrototype();
            UnitViewSet unitViews = new(parent, map);
            CombatEffects effects = new(map);
            parent.AddChild(effects);

            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];

            OwnUnitObservation tank = new(
                new EntityId(10),
                2,
                new NumericsVector2(20, 20),
                0,
                PathRequestStatus.None,
                Health: 120,
                Ammunition: 8,
                ReloadTicksRemaining: 15,
                AttackStatus: AttackExecutionStatus.Aiming,
                TargetContactId: new ContactId(202));

            OwnUnitObservation recon = new(
                new EntityId(11),
                1,
                new NumericsVector2(18, 20),
                0,
                PathRequestStatus.None,
                Health: 60,
                Ammunition: 0,
                ReloadTicksRemaining: 0,
                AttackStatus: AttackExecutionStatus.None,
                TargetContactId: default);

            CombatEventObservation shotEvent = new(
                EventId: 1,
                ServerTick: 5,
                Kind: CombatEventKind.ShotFired,
                PresentationId: WeaponPresentation.MakeId(WeaponPresentationKind.Cannon, 0),
                Origin: new System.Numerics.Vector3(20, 1.9f, 20),
                Target: new System.Numerics.Vector3(40, 1.5f, 20),
                ShooterUnitId: tank.Id);

            int size = WireProtocol.WriteSnapshot(bytes, 1, 5, [tank, recon], [], [shotEvent]);
            Require(replica.TryApply(bytes.AsSpan(0, size)), "Combat snapshot was rejected by replica.");

            unitViews.Sync(replica, 5);
            Require(unitViews.Views.ContainsKey(tank.Id), "Tank unit view was not created.");
            Require(unitViews.Views.ContainsKey(recon.Id), "Recon unit view was not created.");

            // Finding 9: Health bar normalization using actual definition maximum health
            // Full health recon (60/60) must display 1.0 (100%), not 0.60
            Require(MathF.Abs(unitViews.Views[recon.Id].HealthBarScaleX - 1.0f) < 0.01f,
                $"Full recon health bar scale was {unitViews.Views[recon.Id].HealthBarScaleX}, expected 1.0");
            // Full health tank (120/120) must display 1.0 (100%)
            Require(MathF.Abs(unitViews.Views[tank.Id].HealthBarScaleX - 1.0f) < 0.01f,
                $"Full tank health bar scale was {unitViews.Views[tank.Id].HealthBarScaleX}, expected 1.0");

            // Process shot event
            effects.ProcessEvents(replica.Events, unitViews);

            // Finding 8: Vehicle recoil applies only to shooter, not adjacent recon vehicle (2 meters away)
            Require(unitViews.Views[tank.Id].RecoilOffset != Vector3.Zero, "Shooter tank did not receive recoil.");
            Require(unitViews.Views[recon.Id].RecoilOffset == Vector3.Zero, "Adjacent recon vehicle wrongly received recoil.");

            // Tracer shell streak preserves intended streak length, shot direction, and compact transverse scale
            float streakLen = effects.Tracers[0].StreakLength;
            Vector3 expectedDir = (new Vector3(40, 1.5f, 20) - effects.Tracers[0].Origin).Normalized();
            Require(effects.Tracers[0].Direction.Dot(expectedDir) > 0.99f, "Tracer did not follow shot direction.");
            Require(effects.Tracers[0].Mesh.Scale.Z > 0f && effects.Tracers[0].Mesh.Scale.Z <= streakLen,
                $"Tracer initial scale Z was {effects.Tracers[0].Mesh.Scale.Z}, expected <= {streakLen}");

            effects.Update(0.05);
            unitViews.UpdateRecoil(0.05);

            Require(MathF.Abs(effects.Tracers[0].Mesh.Scale.Z - streakLen) < 0.05f,
                $"Tracer longitudinal scale Z collapsed to {effects.Tracers[0].Mesh.Scale.Z} after update, expected {streakLen}");
            Require(MathF.Abs(effects.Tracers[0].Mesh.Scale.X - CombatEffects.TracerThickness) < 0.01f,
                $"Tracer transverse scale was {effects.Tracers[0].Mesh.Scale.X}, expected {CombatEffects.TracerThickness}");

            // Re-processing same event should deduplicate (no duplicate recoil)
            Vector3 tankRecoilBefore = unitViews.Views[tank.Id].RecoilOffset;
            effects.ProcessEvents(replica.Events, unitViews);
            Require(unitViews.Views[tank.Id].RecoilOffset == tankRecoilBefore,
                "Duplicate event repeated recoil on shooter.");

            effects.Update(0.2);
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckRectangularGrid(int columns, int rows)
    {
        HeightMap map = new(columns, rows, 4, 1, new ushort[columns * rows]);
        MeshInstance3D grid = TerrainView.CreateGrid(map);
        try
        {
            using Godot.Collections.Array arrays = grid.Mesh.SurfaceGetArrays(0);
            Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Require(vertices.Length == 28, "Rectangular grid has missing or extra segments.");
            foreach (Vector3 vertex in vertices)
                Require(map.Contains(new NumericsVector2(vertex.X, vertex.Z)), "Grid extends outside the map.");
        }
        finally { grid.Free(); }
    }

    private static void CheckConfiguredUnitHealthBars(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = HeightMap.CreatePrototype();
            // Create a custom catalog with non-default health values and reordered definitions
            // Definition 0: recon with 40 max health
            // Definition 1: tank with 200 max health
            string customCatalogJson = """
            {
              "schema_version": 1,
              "units": [
                {
                  "id": "custom_recon",
                  "speed": 6.0,
                  "sensor_range": 60.0,
                  "eye_height": 1.8,
                  "radius": 1.0,
                  "max_health": 40,
                  "target_points": [1.0]
                },
                {
                  "id": "custom_tank",
                  "speed": 4.0,
                  "sensor_range": 60.0,
                  "eye_height": 2.0,
                  "radius": 1.5,
                  "max_health": 200,
                  "target_points": [1.0]
                }
              ]
            }
            """;
            DeadGround.Rules.Ops.UnitCatalog customCatalog = DeadGround.Rules.Ops.PrototypeScenario.LoadCatalog(customCatalogJson);

            // UnitViewSet constructed with custom catalog
            UnitViewSet views = new(parent, map, customCatalog);
            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];

            // Unit 1 is custom_recon (def 0) with full health (40/40)
            OwnUnitObservation recon = new(
                new EntityId(1),
                Definition: 0,
                Position: new NumericsVector2(10, 10),
                SupportSurface: 0,
                NavStatus: PathRequestStatus.None,
                Health: 40);

            // Unit 2 is custom_tank (def 1) with full health (200/200)
            OwnUnitObservation tank = new(
                new EntityId(2),
                Definition: 1,
                Position: new NumericsVector2(20, 20),
                SupportSurface: 0,
                NavStatus: PathRequestStatus.None,
                Health: 200);

            int size = WireProtocol.WriteSnapshot(bytes, 1, 1, [recon, tank]);
            Require(replica.TryApply(bytes.AsSpan(0, size)), "Snapshot apply failed.");

            views.Sync(replica, 1);

            Require(views.Views.ContainsKey(recon.Id), "Recon view missing.");
            Require(views.Views.ContainsKey(tank.Id), "Tank view missing.");

            // Full health (40/40) must scale to 1.0 (100%), not 40/60 = 0.6667
            float reconScale = views.Views[recon.Id].HealthBarScaleX;
            Require(MathF.Abs(reconScale - 1.0f) < 0.01f,
                $"Configured recon health bar scale was {reconScale}, expected 1.0");

            // Full health (200/200) must scale to 1.0 (100%), not 200/120 = 1.6667
            float tankScale = views.Views[tank.Id].HealthBarScaleX;
            Require(MathF.Abs(tankScale - 1.0f) < 0.01f,
                $"Configured tank health bar scale was {tankScale}, expected 1.0");

            // Also test default UnitViewSet fallback pulls from loaded catalog
            UnitViewSet defaultViews = new(parent, map);
            Require(UnitViewSet.GetDefaultMaxHealth(0) == DeadGround.Rules.Ops.PrototypeScenario.LoadCatalog().Units[0].MaxHealth,
                "Default max health provider should match loaded catalog.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    // At a wide zoom the near half of the map used to fall behind the camera and was clipped,
    // which showed as a wavy edge with half the map missing.
    private static void CheckWholeViewInFrontOfCamera(Node3D scene)
    {
        Camera3D camera = new() { Projection = Camera3D.ProjectionType.Orthogonal };
        scene.AddChild(camera);
        try
        {
            CameraRig rig = new(camera, new Vector3(1000, 20, 1000), 2500f, 2000f, 2000f);
            Basis basis = camera.GlobalTransform.Basis;
            Vector3 forward = -basis.Z;
            Vector3 up = basis.Y;
            float half = camera.Size * 0.5f;
            foreach (float v in new[] { -half, 0f, half })
            {
                Vector3 origin = camera.GlobalPosition + up * v;
                // Distance along the view ray to the ground level of the focus, plus or minus 50 m of relief.
                foreach (float ground in new[] { -30f, 20f, 70f })
                {
                    float t = (origin.Y - ground) / -forward.Y;
                    Require(t > camera.Near && t < camera.Far,
                        $"Ground at {ground} m on view row {v:F0} is outside the camera range (t={t:F1}, far={camera.Far:F0}).");
                }
            }
            Require(rig.Size == 2500f, "Wide zoom size mismatch.");
        }
        finally { camera.QueueFree(); }
    }

    private static void CheckHealthBarsFaceCamera(Node3D scene)
    {
        UnitView unit = new();
        Camera3D camera = new() { Projection = Camera3D.ProjectionType.Orthogonal, Size = 35f };
        scene.AddChild(unit.Root);
        scene.AddChild(camera);
        try
        {
            unit.UpdateHealth(50, 100);
            foreach (float yaw in new[] { 0f, MathF.PI / 2f, MathF.PI })
            {
                camera.Position = new Vector3(MathF.Sin(yaw) * 35f, 22f, MathF.Cos(yaw) * 35f);
                camera.LookAt(new Vector3(0, 2f, 0), Vector3.Up);
                unit.FaceHealthBar(camera.GlobalTransform.Basis);
                Require(unit.HealthBarRoot.GlobalBasis.IsEqualApprox(camera.GlobalTransform.Basis),
                    "Health bar does not follow camera orientation.");
                Vector2 left = camera.UnprojectPosition(unit.HealthBarRoot.GlobalTransform * new Vector3(-0.9f, 0, 0));
                Vector2 right = camera.UnprojectPosition(unit.HealthBarRoot.GlobalTransform * new Vector3(0.9f, 0, 0));
                Vector2 fillLeft = camera.UnprojectPosition(unit.HealthBarFill.GlobalTransform * new Vector3(-0.9f, 0, 0));
                Vector2 fillRight = camera.UnprojectPosition(unit.HealthBarFill.GlobalTransform * new Vector3(0.9f, 0, 0));
                Require(MathF.Abs(left.Y - right.Y) < 0.05f && right.X > left.X,
                    "Health bar is no longer horizontal on screen after orbiting.");
                Require(MathF.Abs(left.X - fillLeft.X) < 0.05f,
                    "Health bar fill lost its left anchor after orbiting.");
                Require(MathF.Abs((fillRight.X - fillLeft.X) / (right.X - left.X) - 0.5f) < 0.01f,
                    "Half health must still cover half the bar after orbiting.");
            }
        }
        finally { unit.Root.QueueFree(); camera.QueueFree(); }
    }

    private static void CheckCameraRig(Node3D scene)
    {
        Camera3D camera = new() { Projection = Camera3D.ProjectionType.Orthogonal };
        scene.AddChild(camera);
        try
        {
            CameraRig rig = new(camera, initialFocus: new Vector3(64, 0, 64), initialSize: 112, mapWidth: 128, mapDepth: 128);
            Require(rig.Focus == new Vector3(64, 0, 64), "Initial focus mismatch.");
            Require(rig.Size == 112f, "Initial size mismatch.");
            Require(rig.TargetSize == 112f, "Initial target size mismatch.");
            Require(camera.Size == 112f, "Camera projection size mismatch.");
            Require(camera.Position.Y > 64f, "Camera Y offset missing.");
            CheckWholeViewInFrontOfCamera(scene);

            // Test zoom in
            rig.ZoomIn();
            Require(rig.Model.TargetSize < 112f, "ZoomIn did not reduce target size.");
            Require(rig.TargetSize < 112f, "TargetSize property did not reduce.");
            Require(rig.Size == 112f, "Size must smoothly interpolate and not jump immediately.");
            Require(!Main.ShouldCenterOnHomeView(rig.Focus, rig.Size, rig.TargetSize, rig.ViewYaw, rig.ViewPitch, new Vector3(64, 0, 64), 112f),
                "Pending wheel zoom in TargetSize must prevent home camera snap in the same frame.");
            rig.Update(0.1, allowInput: false);
            Require(rig.Size < 112f, "Camera size did not decrease after zoom in update.");

            // The normal client and observer must share fractional wheel and pinch handling.
            rig.ResetToDefault();
            using InputEventMouseButton wheel = new() { Pressed = true, ButtonIndex = MouseButton.WheelUp, Factor = 0.05f };
            for (int i = 0; i < 20; i++) Require(rig.HandleZoomInput(wheel), "Fractional wheel not handled.");
            Require(MathF.Abs(rig.Model.TargetSize - 112f * CameraModel.DefaultZoomStepFactor) < 0.01f,
                "A smooth scroll gesture was expanded into full wheel steps.");
            using InputEventMagnifyGesture pinch = new() { Factor = 1.25f };
            float beforePinch = rig.Model.TargetSize;
            Require(rig.HandleZoomInput(pinch), "Pinch not handled.");
            Require(MathF.Abs(rig.Model.TargetSize - beforePinch / 1.25f) < 0.01f, "Pinch scale ignored.");
            rig.Orbit(0.8f, -100f);
            Require(MathF.Abs(rig.ViewPitch - OrbitCameraPose.MinPitch) < 0.001f, "Observer pitch limit ignored.");
            Require(MathF.Abs(camera.GlobalTransform.Basis.Z.X) > 0.1f, "Camera yaw did not change.");
            // Test reset to default view
            rig.ResetToDefault();
            Require(rig.Focus == new Vector3(64, 0, 64), "Reset did not restore focus.");
            Require(rig.Size == 112f, "Reset did not restore size.");

            // Test bounds clamping
            rig.Model.SetInput(100f, 100f);
            rig.Update(1.0, allowInput: true);
            Require(rig.Focus.X <= 128f && rig.Focus.Z <= 128f, "Focus exceeded map bounds.");

            // Verify default view getters and custom default view configuration
            Require(rig.DefaultFocus == new Vector3(64, 0, 64), "DefaultFocus did not match initial focus.");
            Require(rig.DefaultSize == 112f, "DefaultSize did not match initial size.");
            rig.SetDefaultView(new Vector3(100, 0, 100), 160f);
            Require(rig.DefaultFocus == new Vector3(100, 0, 100), "SetDefaultView did not update DefaultFocus.");
            Require(rig.DefaultSize == 160f, "SetDefaultView did not update DefaultSize.");
            rig.ResetToDefault();
            Require(rig.Focus == new Vector3(100, 0, 100), "ResetToDefault did not restore new default focus.");
            Require(rig.Size == 160f, "ResetToDefault did not restore new default size.");

            // Verify Perspective mode: tunable default FOV, EffectivePitch over hills, per-unit distance LOD metric, and horizon ray guard
            Require(MathF.Abs(OrbitCameraPose.MinPitch - 15f * MathF.PI / 180f) < 0.001f,
                $"OrbitCameraPose.MinPitch must be 15 deg, got {OrbitCameraPose.MinPitch * 180f / MathF.PI:F2} deg.");
            rig.SetPerspective(true);
            Require(rig.IsPerspective && MathF.Abs(camera.Fov - CameraRig.DefaultPerspectiveFov) < 0.01f,
                $"SetPerspective(true) must configure Perspective projection with FOV {CameraRig.DefaultPerspectiveFov}, got {camera.Projection} / {camera.Fov}.");

            rig.ResetToDefault();
            rig.Orbit(0f, OrbitCameraPose.MinPitch - rig.ViewPitch);
            float flatEffectivePitch = rig.EffectivePitch;
            Require(MathF.Abs(flatEffectivePitch - OrbitCameraPose.MinPitch) < 0.01f,
                $"Flat EffectivePitch should match MinPitch, got {flatEffectivePitch:F3} vs {OrbitCameraPose.MinPitch:F3}.");

            // When GroundHeight lifts the camera over a hill, EffectivePitch must exceed ViewPitch so sky/haze match actual camera sightline
            rig.GroundHeight = (_, _) => 120f;
            rig.Orbit(0f, 0f);
            Require(rig.EffectivePitch > rig.ViewPitch + 0.1f,
                $"Hill-clamped camera must raise EffectivePitch above ViewPitch (effective={rig.EffectivePitch:F3}, orbit={rig.ViewPitch:F3}).");
            rig.GroundHeight = null;
            rig.Orbit(0f, 0f);

            // Distance-based LOD metric in Perspective matches Size at focus, drops for foreground units, rises for far horizon units
            float focusLodMetric = CameraRig.ComputeEffectiveCameraSize(camera, rig.Focus);
            Require(MathF.Abs(focusLodMetric - rig.Size) < 1.0f,
                $"Perspective LOD metric at focus must match Size ({rig.Size:F1}), got {focusLodMetric:F1}.");
            Vector3 toCam = (camera.Position - rig.Focus).Normalized();
            Vector3 nearUnitPos = rig.Focus + toCam * (camera.Position.DistanceTo(rig.Focus) * 0.72f);
            Vector3 farUnitPos = rig.Focus - toCam * 250f;
            float nearMetric = CameraRig.ComputeEffectiveCameraSize(camera, nearUnitPos);
            float farMetric = CameraRig.ComputeEffectiveCameraSize(camera, farUnitPos);
            Require(nearMetric < UnitView.Lod1CameraSize && farMetric > UnitView.Lod2CameraSize,
                $"Perspective per-unit LOD metric must differentiate near ({nearMetric:F1}) vs far ({farMetric:F1}) units at low pitch.");

            // Horizon ray guard: clicking near top sky/horizon at MinPitch must fail, clicking center ground must succeed
            Vector2 vp = scene.GetViewport().GetVisibleRect().Size;
            if (vp.X > 10f && vp.Y > 10f)
            {
                bool hitSky = CameraRig.TryIntersectHorizontalPlane(camera, new Vector2(vp.X * 0.5f, 1f), 0f, 2600f, out _);
                bool hitCenter = CameraRig.TryIntersectHorizontalPlane(camera, new Vector2(vp.X * 0.5f, vp.Y * 0.5f), 0f, 2600f, out Vector3 centerHit);
                Require(!hitSky, "Horizon/sky click at MinPitch must be rejected by TryIntersectHorizontalPlane.");
                Require(hitCenter && centerHit.DistanceTo(rig.Focus) < 10f,
                    $"Center ground click at MinPitch must hit near focus, got hit={hitCenter} dist={centerHit.DistanceTo(rig.Focus):F1}.");
            }
            rig.SetPerspective(false);

            // Faction home focus mapping
            Vector3 fallback = new(64, 0, 64);
            Vector3 sovietHome = Main.GetDefaultHomeFocus("battle", 1, fallback, hasExplicitFocus: false);
            Require(sovietHome == new Vector3(BattleScenario.SovietStart.X, 0f, BattleScenario.SovietStart.Y),
                "Battle side 1 default home focus must be SovietStart.");
            Vector3 usHome = Main.GetDefaultHomeFocus("battle", 2, fallback, hasExplicitFocus: false);
            Require(usHome == new Vector3(BattleScenario.UsStart.X, 0f, BattleScenario.UsStart.Y),
                "Battle side 2 default home focus must be UsStart.");
            Vector3 explicitHome = Main.GetDefaultHomeFocus("battle", 2, fallback, hasExplicitFocus: true);
            Require(explicitHome == fallback, "Explicit camera focus must override side home focus.");
            Vector3 protoHome = Main.GetDefaultHomeFocus("prototype", 2, fallback, hasExplicitFocus: false);
            Require(protoHome == fallback, "Non-battle scenario must use fallback focus.");

            // Unmoved vs moved camera home view recentering
            Require(Main.ShouldCenterOnHomeView(fallback, 112f, 112f, 0f, OrbitCameraPose.DefaultPitch, fallback, 112f),
                "Camera at initial focus and size must trigger home recentering.");
            Require(!Main.ShouldCenterOnHomeView(fallback + new Vector3(5f, 0f, 0f), 112f, 112f, 0f, OrbitCameraPose.DefaultPitch, fallback, 112f),
                "Panned camera must preserve user view and not recenter.");
            Require(!Main.ShouldCenterOnHomeView(fallback, 130f, 130f, 0f, OrbitCameraPose.DefaultPitch, fallback, 112f),
                "Zoomed camera must preserve user view and not recenter.");
            Require(!Main.ShouldCenterOnHomeView(fallback, 112f, 130f, 0f, OrbitCameraPose.DefaultPitch, fallback, 112f),
                "Camera with unapplied wheel zoom in TargetSize must preserve user view and not recenter.");
            Require(!Main.ShouldCenterOnHomeView(fallback, 112f, 112f, 0.1f, OrbitCameraPose.DefaultPitch, fallback, 112f),
                "Yaw rotated camera must preserve user view and not recenter.");
            Require(!Main.ShouldCenterOnHomeView(fallback, 112f, 112f, 0f, OrbitCameraPose.DefaultPitch + 0.1f, fallback, 112f),
                "Pitch rotated camera must preserve user view and not recenter.");
        }
        finally
        {
            camera.QueueFree();
        }
    }

    private static void CheckDisplaySettings(Node3D scene)
    {
        Require(DisplaySettings.SanitizeMaxFps(144) == 144, "SanitizeMaxFps failed on valid value.");
        Require(DisplaySettings.SanitizeMaxFps(75) == 60, "SanitizeMaxFps failed to fall back.");
        Require(DisplaySettings.SanitizeMaxFps(0) == 0, "SanitizeMaxFps failed on unlimited (0).");

        SettingsPanel panel = new();
        scene.AddChild(panel);
        try
        {
            DisplaySettings saved = new(VSyncEnabled: true, MaxFps: 60, BenchmarkFrames: 0);
            DisplaySettings effective = new(VSyncEnabled: true, MaxFps: 144, BenchmarkFrames: 0);
            panel.Initialize(saved, effective, cliOverridesVsync: false, cliOverridesMaxFps: true);

            Require(!panel.IsOpen, "Panel should be closed initially.");
            panel.Toggle();
            Require(panel.IsOpen, "Panel should be open after toggle.");
            panel.Close();
            Require(!panel.IsOpen, "Panel should be closed after Close().");

            Require(panel.CurrentSettings.VSyncEnabled == true, "Panel VSync setting mismatch.");
            Require(panel.CurrentSettings.MaxFps == 144, "Panel effective MaxFps should reflect CLI override.");
            Require(panel.SavedConfig.MaxFps == 60, "Panel saved config must retain original 60 FPS, not CLI override.");
        }
        finally
        {
            panel.QueueFree();
        }
    }

    private static void CheckCombatEffectsFramePacing(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = HeightMap.CreatePrototype();
            CombatEffects effects = new(map);
            parent.AddChild(effects);
            UnitViewSet unitViews = new(parent, map);

            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];

            OwnUnitObservation tank = new(
                new EntityId(10),
                2,
                new NumericsVector2(20, 20),
                0,
                PathRequestStatus.None,
                Health: 120,
                Ammunition: 8,
                ReloadTicksRemaining: 15,
                AttackStatus: AttackExecutionStatus.Aiming,
                TargetContactId: new ContactId(202));

            CombatEventObservation shotEvent = new(
                EventId: 101,
                ServerTick: 5,
                Kind: CombatEventKind.ShotFired,
                PresentationId: WeaponPresentation.MakeId(WeaponPresentationKind.Cannon, 0),
                Origin: new System.Numerics.Vector3(20, 1.9f, 20),
                Target: new System.Numerics.Vector3(40, 1.5f, 20),
                ShooterUnitId: tank.Id);

            int size = WireProtocol.WriteSnapshot(bytes, 1, 5, [tank], [], [shotEvent]);
            Require(replica.TryApply(bytes.AsSpan(0, size)), "Snapshot apply failed.");
            unitViews.Sync(replica, 5);

            effects.ProcessEvents(replica.Events, unitViews);
            Require(effects.Tracers[0].Active, "Tracer was not activated.");

            float expectedStreakLength = effects.Tracers[0].StreakLength;

            // Run updates at high frame rate (144 FPS -> dt = 1/144s)
            for (int i = 0; i < 5; i++)
            {
                effects.Update(1.0 / 144.0);
                unitViews.UpdateRecoil(1.0 / 144.0);
            }

            Require(MathF.Abs(effects.Tracers[0].Mesh.Scale.Z - expectedStreakLength) < 0.05f,
                "Tracer longitudinal scale Z deviated during high-fps updates.");

            // Run update at low frame rate (30 FPS -> dt = 1/30s)
            effects.Update(1.0 / 30.0);
            unitViews.UpdateRecoil(1.0 / 30.0);

            Require(MathF.Abs(effects.Tracers[0].Mesh.Scale.Z - expectedStreakLength) < 0.05f,
                "Tracer longitudinal scale Z deviated after low-fps update.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckMissionPanelLifecycle(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = HeightMap.CreatePrototype();
            MissionPanel panel = new(parent, map);
            parent.AddChild(panel);
            panel.SetLocalMode(true);

            // 1. Initial observation: InProgress
            MissionObservation inProgress = new(
                MissionId: 1,
                Status: MissionStatus.InProgress,
                EndReason: MissionEndReason.None,
                TimeLimitTicks: 14400,
                FinishedTick: 0,
                TargetContactId: default,
                SearchAreaCenter: new System.Numerics.Vector2(420f, 420f),
                SearchAreaRadius: 70f,
                Flags: 0);

            panel.UpdateMission(inProgress, 100);
            Require(!panel.IsMissionFinished, "Mission should not be marked finished while in progress.");

            // 2. Target spotted
            MissionObservation identified = inProgress with
            {
                TargetContactId = new ContactId(501),
                Flags = MissionObservation.FlagTargetSpotted
            };
            panel.UpdateMission(identified, 200);
            Require(!panel.IsMissionFinished, "Mission should not be finished when target is only spotted.");

            // 3. Victory
            MissionObservation victory = identified with
            {
                Status = MissionStatus.Victory,
                EndReason = MissionEndReason.TargetDestroyed,
                Flags = MissionObservation.FlagTargetSpotted | MissionObservation.FlagTargetDestroyed
            };
            panel.UpdateMission(victory, 300);
            Require(panel.IsMissionFinished, "Mission should be marked finished on victory.");

            // 4. Draw
            MissionObservation draw = victory with
            {
                Status = MissionStatus.Draw,
                EndReason = MissionEndReason.AllArmedUnitsDestroyed
            };
            panel.UpdateMission(draw, 350);
            Require(panel.IsMissionFinished, "Mission should be marked finished on draw.");

            // 5. Battle scenario configuration and network mode
            panel.ResetUi();
            Require(!panel.IsMissionFinished, "ResetUi should clear finished state.");
            panel.SetScenario("battle");
            panel.SetShowBriefing(false);
            panel.SetLocalMode(false);

            MissionObservation battleVictory = new(
                MissionId: 3,
                Status: MissionStatus.Victory,
                EndReason: MissionEndReason.AllArmedUnitsDestroyed,
                TimeLimitTicks: 0,
                FinishedTick: 400,
                TargetContactId: default,
                SearchAreaCenter: System.Numerics.Vector2.Zero,
                SearchAreaRadius: 0f,
                Flags: 0);

            panel.UpdateMission(battleVictory, 400);
            Require(panel.IsMissionFinished, "Battle should be marked finished on victory.");
            Require(panel.GetBriefingRect().Size == Vector2.Zero, "Briefing card should be hidden for battle scenario.");

            // 6. Reset UI
            panel.ResetUi();
            Require(!panel.IsMissionFinished, "ResetUi should clear finished state.");

            // 7. Cleanup
            panel.Cleanup();
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckCombatReadability(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = HeightMap.CreatePrototype();
            DeadGround.Rules.Ops.UnitCatalog catalog = DeadGround.Rules.Ops.PrototypeScenario.LoadCatalog();
            ContactViewSet contactViews = new(parent, map, catalog);
            UnitViewSet unitViews = new(parent, map, catalog);
            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];

            ushort tankDef = catalog.RequireDefinitionIndex("prototype_tank");
            ushort reconDef = catalog.RequireDefinitionIndex("recon_vehicle");
            ushort cmdDef = catalog.RequireDefinitionIndex("prototype_vehicle");

            // 1. Seen means known: Enemy tank contact immediately shows 3D vehicle model
            ContactObservation tankContact = new(
                new ContactId(101),
                ContactState.Current,
                ContactClassification.Tank,
                tankDef,
                new NumericsVector2(30, 40),
                5);

            ApplyWithContacts(replica, bytes, 1, 5, [], [tankContact]);
            contactViews.Sync(replica);

            Require(contactViews.Views.TryGetValue(tankContact.Id, out ContactView? cv), "Contact view not created.");
            Require(cv!.HasEnemyModel, "Seen enemy tank contact must instantiate a vehicle model immediately.");
            Require(cv.CurrentModelClassification == ContactClassification.Tank, "Classification should be Tank.");
            Require(cv.CurrentModelType == tankDef, "Model type should match definition index.");
            Require(!cv.GhostBase.Visible, "Live contact must not display ghost base marker.");
            Require(cv.EnemyModel!.FindChild("HostileAffiliationMarker", true, false) is not null,
                "Enemy model must attach HostileAffiliationMarker.");

            // 2. Switch to Recon
            ContactObservation reconContact = tankContact with
            {
                Classification = ContactClassification.Recon,
                Type = reconDef
            };
            ApplyWithContacts(replica, bytes, 2, 6, [], [reconContact]);
            contactViews.Sync(replica);

            Require(cv.HasEnemyModel, "Recon contact must have enemy model.");
            Require(cv.CurrentModelClassification == ContactClassification.Recon, "Classification should be Recon.");
            Require(cv.CurrentModelType == reconDef, "Type should be recon.");
            Require(cv.EnemyModel!.Name == "EnemyReconModel", "Model should be enemy recon.");

            // 3. Switch to CommandVehicle (uses procedural fallback)
            ContactObservation cmdContact = tankContact with
            {
                Classification = ContactClassification.CommandVehicle,
                Type = cmdDef
            };
            ApplyWithContacts(replica, bytes, 3, 7, [], [cmdContact]);
            contactViews.Sync(replica);

            Require(cv.HasEnemyModel, "Command vehicle contact must have enemy model.");
            Require(cv.CurrentModelClassification == ContactClassification.CommandVehicle, "Classification should be CommandVehicle.");
            Require(cv.CurrentModelType == cmdDef, "Type should be command vehicle.");
            Require(cv.EnemyModel!.Name == "EnemyCommandVehicleModel", "Model should be enemy command vehicle.");

            // 4. Transition to LastKnown hides live model and displays ghost marker
            ContactObservation lastKnownContact = cmdContact with
            {
                State = ContactState.LastKnown,
                Position = new NumericsVector2(32, 42)
            };
            ApplyWithContacts(replica, bytes, 4, 8, [], [lastKnownContact]);
            contactViews.Sync(replica);

            Require(!cv.HasEnemyModel, "LastKnown contact must hide live model.");
            Require(cv.GhostBase.Visible, "LastKnown contact must display ghost base marker.");
            Require(cv.Root.Position.X == 32 && cv.Root.Position.Z == 42, "Position must match last known coordinates.");

            // 5. Re-appearance as Current restores live model under same ContactId
            ContactObservation reacquiredContact = lastKnownContact with
            {
                State = ContactState.Current,
                Position = new NumericsVector2(35, 45),
                LastSeenTick = 10
            };
            ApplyWithContacts(replica, bytes, 5, 10, [], [reacquiredContact]);
            contactViews.Sync(replica);

            Require(cv.HasEnemyModel, "Reacquired current contact must show enemy model.");
            Require(!cv.GhostBase.Visible, "Ghost base must be hidden when contact is current.");
            Require(cv.CurrentModelType == cmdDef, "Type must be preserved.");

            // Switch back to tank
            ApplyWithContacts(replica, bytes, 6, 11, [], [tankContact]);
            contactViews.Sync(replica);
            Require(cv.HasEnemyModel, "Restoring tank contact must show tank model.");
            Require(cv.CurrentModelClassification == ContactClassification.Tank, "Classification should be Tank.");
            Require(cv.CurrentModelType == tankDef, "Type should be tank.");

            // Unsupported classification fallback retains safe state without crashing
            ContactObservation unsupportedContact = tankContact with
            {
                Type = ushort.MaxValue,
                Classification = (ContactClassification)99
            };
            cv.Update(unsupportedContact, groundY: 0f, isSelected: false);
            Require(!cv.HasEnemyModel, "Unsupported classification must not have an enemy model.");
            Require(cv.EnemyModel is null, "Previous vehicle model must be cleared.");
            Require(!cv.GhostBase.Visible, "Live unsupported contact must not show ghost base.");

            // Transition from unsupported back to modeled class (Tank)
            cv.Update(tankContact, groundY: 0f, isSelected: false);
            Require(cv.HasEnemyModel, "Restoring tank after unsupported class must create tank model.");

            // 5. SelectionCard unit, multiple units, contact, empty
            SelectionCard card = new(catalog);
            parent.AddChild(card);

            card.UpdateEmpty();
            Require(card.TitleText.Contains("No Selection"), "Empty card should say No Selection.");

            // Unarmed recon
            OwnUnitObservation reconUnit = new(
                new EntityId(101),
                catalog.RequireDefinitionIndex("recon_vehicle"),
                new NumericsVector2(10, 10),
                0,
                Health: 60);
            card.UpdateSingleOwnUnit(reconUnit);
            Require(card.Line2Text.Contains("Armament: Unarmed"), "Recon must be formatted as Unarmed.");
            Require(card.Line1Text.Contains("60 / 60 HP"), "Health should be accurately formatted.");

            // Tank with 0 ammo
            OwnUnitObservation tankZeroAmmo = new(
                new EntityId(102),
                catalog.RequireDefinitionIndex("prototype_tank"),
                new NumericsVector2(12, 12),
                0,
                Health: 120,
                Ammunition: 0,
                ReloadTicksRemaining: 16,
                AttackStatus: AttackExecutionStatus.NoAmmo);
            card.UpdateSingleOwnUnit(tankZeroAmmo);
            Require(card.Line2Text.Contains("0 /"), "Tank with 0 ammo must show an empty ammunition count.");
            Require(card.ReadinessText == "NO AMMO", "An empty weapon must show NO AMMO even if its reload counter is nonzero.");
            Require(card.Line3Text.Contains("Out of Ammo"), "Status should show out of ammunition.");
            card.UpdateSingleOwnUnit(tankZeroAmmo with { Ammunition = 1 });
            Require(card.ReadinessText.Contains("0.8s"), "A loaded weapon's reload timer in ticks must convert to seconds.");

            // Moving unit with No attack order (AttackExecutionStatus.None must not say Idle)
            OwnUnitObservation movingUnitNoAttack = new(
                new EntityId(103),
                catalog.RequireDefinitionIndex("prototype_tank"),
                new NumericsVector2(14, 14),
                0,
                NavStatus: PathRequestStatus.PathFound,
                Health: 120,
                Ammunition: 10,
                ReloadTicksRemaining: 0,
                AttackStatus: AttackExecutionStatus.None);
            card.UpdateSingleOwnUnit(movingUnitNoAttack);
            Require(card.Line3Text == "Fire at will", "A unit without an attack order must show its stance without an invented activity.");
            Require(!card.Line3Text.Contains("Idle"), "Attack status must not say Idle.");

            // Multiple units
            card.UpdateMultipleOwnUnits(3, 2, 1, 0);
            Require(card.TitleText.Contains("3 Units Selected"), "Multi-unit title mismatch.");
            Require(card.Line1Text.Contains("2 Tanks, 1 Recon"), "Multi-unit breakdown mismatch.");

            // Enemy contact inspection
            card.UpdateContact(cmdContact with { LastSeenTick = 8 }, serverTick: 28);
            Require(card.TitleText.Contains("Enemy Contact #101"), "Contact card should show contact ID.");
            Require(card.Line2Text.Contains("Command Vehicle"), "Contact card should show classification.");
            Require(card.Line3Text.Contains("Seen 1.0s ago"), "Contact card should show observation age.");
            Require(!card.Line1Text.Contains("HP") && !card.Line2Text.Contains("HP"), "Contact card must not show HP.");

            // 6. OrderNotification persistence, timeout, and submission reporting
            OrderNotification notification = new();
            parent.AddChild(notification);

            notification.ShowNotification("Server queued order #42");
            Require(notification.Visible, "Notification should be visible after ShowNotification.");
            Require(notification.CurrentText == "Server queued order #42", "Notification text mismatch.");

            // Local submission reporting verification (zero, partial, full)
            int totalSelected = 2;
            string failAttack = $"Failed to submit attack order / 0 of {totalSelected} units -> Contact #101";
            notification.ShowNotification(failAttack);
            Require(notification.CurrentText == failAttack, "Zero-submission attack message mismatch.");

            string partialAttack = $"Attack order submitted for 1 of {totalSelected} units -> Contact #101";
            notification.ShowNotification(partialAttack);
            Require(notification.CurrentText == partialAttack, "Partial-submission attack message mismatch.");

            string fullAttack = $"Attack order submitted / 2 units -> Contact #101";
            notification.ShowNotification(fullAttack);
            Require(notification.CurrentText == fullAttack, "Full-submission attack message mismatch.");

            string failMove = $"Failed to submit move order / 0 of {totalSelected} units / 72, 92 m";
            notification.ShowNotification(failMove);
            Require(notification.CurrentText == failMove, "Zero-submission move message mismatch.");

            string partialMove = $"Move order submitted for 1 of {totalSelected} units / 72, 92 m";
            notification.ShowNotification(partialMove);
            Require(notification.CurrentText == partialMove, "Partial-submission move message mismatch.");

            string fullMove = $"Move order submitted / 2 units / 72, 92 m";
            notification.ShowNotification(fullMove);
            Require(notification.CurrentText == fullMove, "Full-submission move message mismatch.");

            // Authoritative server results
            string serverQueued = "Server queued order #42";
            notification.ShowNotification(serverQueued);
            Require(notification.CurrentText == serverQueued, "Server queued message mismatch.");

            string serverRejected = "Order #42 rejected by server";
            notification.ShowNotification(serverRejected);
            Require(notification.CurrentText == serverRejected, "Server rejected message mismatch.");

            // Selection card updates do NOT wipe out order notification
            card.UpdateEmpty();
            Require(notification.Visible && notification.CurrentText == serverRejected,
                "SelectionCard update must not affect persistent OrderNotification.");

            // Advance notification time
            notification.Update(2.0);
            Require(notification.Visible, "Notification should still be visible after 2.0s.");
            notification.Update(1.2);
            Require(!notification.Visible, "Notification should expire after 3.2s total.");

            // 7. RoleBadge presentation state caching
            RoleBadge cacheTestBadge = new();
            parent.AddChild(cacheTestBadge);
            cacheTestBadge.BindUnit(new EntityId(9001), "TANK");
            cacheTestBadge.BindUnit(new EntityId(9001), "TANK");

            cacheTestBadge.BindContact(new ContactId(801), ContactState.Current, "TANK", ContactClassification.Tank, 0.2f);
            cacheTestBadge.BindContact(new ContactId(801), ContactState.LastKnown, "TANK", ContactClassification.Tank, 1.2f);
            cacheTestBadge.BindContact(new ContactId(801), ContactState.LastKnown, "TANK", ContactClassification.Tank, 1.4f);
            cacheTestBadge.BindContact(new ContactId(801), ContactState.LastKnown, "TANK", ContactClassification.Tank, 2.1f);
            parent.RemoveChild(cacheTestBadge);
            cacheTestBadge.QueueFree();

            // 8. RoleBadgeOverlay and hit testing
            Camera3D camera = new()
            {
                Projection = Camera3D.ProjectionType.Orthogonal,
                Size = 100,
                Far = 1000,
                Position = new Vector3(0, 50, 50)
            };
            parent.AddChild(camera);
            camera.LookAt(Vector3.Zero, Vector3.Up);

            RoleBadgeOverlay overlay = new(catalog);
            parent.AddChild(overlay);

            ApplyWithContacts(replica, bytes, 11, 15, [reconUnit, tankZeroAmmo], [tankContact]);
            unitViews.Sync(replica, 15);
            contactViews.Sync(replica);

            Rect2[] occludingPanels = [];
            overlay.UpdateBadges(camera, camera.Size, unitViews, contactViews, replica, 15, occludingPanels);

            Require(overlay.GetChildCount() >= 3, "Badges should be created for units and contacts.");

            // 9. Overlapping badges hit testing in reverse actual draw order
            overlay.Clear();
            RoleBadge badgeTank = new();
            badgeTank.BindUnit(new EntityId(9001), "TANK");
            badgeTank.UpdateScreenPosition(new Vector2(200, 200));
            badgeTank.Visible = true;
            overlay.AddChild(badgeTank);

            RoleBadge badgeRecon = new();
            badgeRecon.BindUnit(new EntityId(9002), "RECON");
            badgeRecon.UpdateScreenPosition(new Vector2(200, 200));
            badgeRecon.Visible = true;
            overlay.AddChild(badgeRecon);

            // In Godot, badgeRecon is child 1 and draws over badgeTank (child 0).
            // Clicking (200, 200) must return the topmost child (Recon 9002), not Tank 9001.
            Require(overlay.TryHitBadge(new Vector2(200, 200), out EntityId? hitUnit, out ContactId? hitContact),
                "Overlapping badge click should hit.");
            Require(hitUnit == new EntityId(9002),
                $"Overlapping badge should hit topmost child (Recon 9002), but got {hitUnit?.Value}.");
            Require(hitContact is null, "Hit contact should be null for unit badge.");

            // Mixed unit and contact: add contact badge on top of both
            RoleBadge badgeEnemy = new();
            badgeEnemy.BindContact(new ContactId(7001), ContactState.Current, "TANK", ContactClassification.Tank, 0f);
            badgeEnemy.UpdateScreenPosition(new Vector2(200, 200));
            badgeEnemy.Visible = true;
            overlay.AddChild(badgeEnemy);

            // badgeEnemy is child 2 (drawn on top). Clicking (200, 200) must return Contact 7001.
            Require(overlay.TryHitBadge(new Vector2(200, 200), out hitUnit, out hitContact),
                "Overlapping mixed badge click should hit.");
            Require(hitContact == new ContactId(7001),
                $"Overlapping mixed badge should hit topmost child (Contact 7001), but got contact {hitContact?.Value}.");
            Require(hitUnit is null, "Hit unit should be null for contact badge.");

            // 10. Badge partially occluded by HUD panel and click rejection inside panels
            Rect2 badgeRect = new(700f, 423.1809f, 40f, 18f);
            Rect2 panel = new(316f, 382.1809f, 400f, 100f);
            Vector2 viewportSize = new(1280f, 720f);
            Require(RoleBadgeOverlay.IsOffscreenOrOccluded(badgeRect, viewportSize, [panel]),
                "Partially occluded badge rectangle must be detected as occluded.");
            Require(!RoleBadgeOverlay.IsOffscreenOrOccluded(new Rect2(750f, 423.1809f, 40f, 18f), viewportSize, [panel]),
                "Unoccluded badge must not be detected as occluded.");

            overlay.Clear();
            overlay.UpdateBadges(camera, camera.Size, unitViews, contactViews, replica, 15, [panel]);

            RoleBadge partiallyOccludedBadge = new();
            partiallyOccludedBadge.BindUnit(new EntityId(9005), "TANK");
            partiallyOccludedBadge.UpdateScreenPosition(new Vector2(720f, 432.18f));
            partiallyOccludedBadge.Visible = true;
            overlay.AddChild(partiallyOccludedBadge);

            // Click at (712, 432.18f) is inside panel rectangle (712 <= 716). Must be rejected!
            Require(!overlay.TryHitBadge(new Vector2(712f, 432.18f), out _, out _),
                "Click inside occluding panel rectangle must be rejected.");

            // Unoccluded badge outside panel is selectable
            RoleBadge unoccludedBadge = new();
            unoccludedBadge.BindUnit(new EntityId(9006), "RECON");
            unoccludedBadge.UpdateScreenPosition(new Vector2(800f, 432.18f));
            unoccludedBadge.Visible = true;
            overlay.AddChild(unoccludedBadge);

            Require(overlay.TryHitBadge(new Vector2(800f, 432.18f), out EntityId? hitUnoccluded, out _),
                "Click on unoccluded badge must succeed.");
            Require(hitUnoccluded == new EntityId(9006), "Unoccluded badge hit mismatch.");

            // Occluded badge (Visible = false) must not be selectable even on exposed portion
            partiallyOccludedBadge.Visible = false;
            Require(!overlay.TryHitBadge(new Vector2(725f, 432.18f), out _, out _),
                "Occluded badge must not be selectable.");

            // Clear overlay
            overlay.Clear();
            Require(overlay.GetChildCount() == 0, "Overlay Clear() should remove all badge nodes.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckSeenMeansKnownContactPresentation(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            DeadGround.Rules.Ops.UnitCatalog catalog = DeadGround.Rules.Ops.ScenarioContent.LoadCatalog("battle");
            HeightMap map = HeightMap.CreatePrototype();
            ContactViewSet contactViews = new(parent, map, catalog, () => "soviet");
            ClientReplica replica = new();
            byte[] bytes = new byte[WireProtocol.MaxMessageSize];

            // 1. Seen enemy contact of type t62: drawn with T62Alt/t62alt.glb at scale 1.0
            ushort t62Def = catalog.RequireDefinitionIndex("t62");
            ContactObservation t62Contact = new(
                new ContactId(201),
                ContactState.Current,
                ContactClassification.Tank,
                t62Def,
                new NumericsVector2(25, 25),
                10);

            ApplyWithContacts(replica, bytes, 1, 10, [], [t62Contact]);
            contactViews.Sync(replica);

            Require(contactViews.Views.TryGetValue(t62Contact.Id, out ContactView? t62View),
                "Contact view for t62 was not created.");
            Require(t62View!.HasEnemyModel, "Enemy t62 contact must have visual model.");
            Require(t62View.EnemyModel!.GetChild<Node3D>(0).SceneFilePath.EndsWith("T62Alt/t62alt.glb", StringComparison.Ordinal),
                "Enemy t62 must instantiate T62Alt/t62alt.glb.");
            Require(t62View.EnemyModel.Scale.IsEqualApprox(Vector3.One),
                $"Enemy t62 model scale must be 1.0, got {t62View.EnemyModel.Scale}.");

            // Role badge and SelectionCard via real update loop
            Camera3D camera = new()
            {
                Projection = Camera3D.ProjectionType.Orthogonal,
                Size = 100,
                Far = 1000,
                Position = new Vector3(25, 50, 75)
            };
            parent.AddChild(camera);
            camera.LookAt(new Vector3(25, 0, 25), Vector3.Up);

            UnitViewSet unitViews = new(parent, map, catalog);
            RoleBadgeOverlay overlay = new(catalog);
            parent.AddChild(overlay);

            SelectionCard card = new(catalog);
            parent.AddChild(card);

            overlay.UpdateBadges(camera, camera.Size, unitViews, contactViews, replica, 10, []);
            RoleBadge? badge = overlay.GetChildren().OfType<RoleBadge>().FirstOrDefault(b => b.BoundContactId == t62Contact.Id);
            Require(badge is not null, "RoleBadge for t62Contact must be created by UpdateBadges.");
            Require(badge!.LabelText == "T-62", $"Role badge label must read 'T-62', got '{badge.LabelText}'.");

            card.UpdateContact(t62Contact, 10);
            Require(card.Line2Text.Contains("T-62"), $"SelectionCard must show 'T-62', got '{card.Line2Text}'.");

            // 1b. LastKnown contact: age increases with server tick, marker coordinates remain frozen
            ContactObservation t62Lost = new(
                new ContactId(201),
                ContactState.LastKnown,
                ContactClassification.Tank,
                t62Def,
                new NumericsVector2(25, 25),
                10);

            // 20 ticks elapsed (1.0s)
            ApplyWithContacts(replica, bytes, 2, 30, [], [t62Lost]);
            contactViews.Sync(replica);
            Require(contactViews.Views.TryGetValue(t62Lost.Id, out ContactView? lostView1),
                "LastKnown contact view must exist.");
            Require(lostView1!.Observation.State == ContactState.LastKnown, "Contact state must be LastKnown.");
            Require(lostView1.Root.Position.X == 25f && lostView1.Root.Position.Z == 25f,
                "LastKnown position must remain frozen at (25, 25).");

            overlay.UpdateBadges(camera, camera.Size, unitViews, contactViews, replica, 30, []);
            badge = overlay.GetChildren().OfType<RoleBadge>().FirstOrDefault(b => b.BoundContactId == t62Lost.Id);
            Require(badge is not null, "RoleBadge for t62Lost must exist in overlay.");
            Require(badge!.LabelText == "T-62 1s", $"RoleBadge for LastKnown must show age 1s via UpdateBadges, got '{badge.LabelText}'.");

            card.UpdateContact(t62Lost, 30);
            Require(card.Line3Text.Contains("Lost 1.0s ago"), $"SelectionCard must display age 1.0s, got '{card.Line3Text}'.");

            // 40 ticks elapsed (2.0s)
            ApplyWithContacts(replica, bytes, 3, 50, [], [t62Lost]);
            contactViews.Sync(replica);
            Require(contactViews.Views.TryGetValue(t62Lost.Id, out ContactView? lostView2),
                "LastKnown contact view must persist.");
            Require(lostView2!.Root.Position.X == 25f && lostView2.Root.Position.Z == 25f,
                "LastKnown position must still remain frozen at (25, 25).");

            overlay.UpdateBadges(camera, camera.Size, unitViews, contactViews, replica, 50, []);
            badge = overlay.GetChildren().OfType<RoleBadge>().FirstOrDefault(b => b.BoundContactId == t62Lost.Id);
            Require(badge is not null, "RoleBadge for t62Lost must exist in overlay.");
            Require(badge!.LabelText == "T-62 2s", $"RoleBadge for LastKnown must show age 2s via UpdateBadges, got '{badge.LabelText}'.");

            card.UpdateContact(t62Lost, 50);
            Require(card.Line3Text.Contains("Lost 2.0s ago"), $"SelectionCard must display age 2.0s, got '{card.Line3Text}'.");

            // 1c. Removal upon empty confirmation or expiry: contact views clear, RoleBadge removed by UpdateBadges, SelectionCard resets to empty
            contactViews.Selected.Add(t62Contact.Id);
            ApplyWithContacts(replica, bytes, 4, 60, [], []);
            contactViews.Sync(replica);
            Require(!contactViews.Views.ContainsKey(t62Contact.Id), "Removed contact view must be removed from contactViews.");

            overlay.UpdateBadges(camera, camera.Size, unitViews, contactViews, replica, 60, []);
            badge = overlay.GetChildren().OfType<RoleBadge>().FirstOrDefault(b => b.BoundContactId == t62Lost.Id);
            Require(badge is null, "RoleBadge for removed contact must be removed from overlay via UpdateBadges.");

            if (!contactViews.Views.ContainsKey(t62Contact.Id))
            {
                card.UpdateEmpty();
            }
            Require(card.TitleText == "No Selection", $"SelectionCard must reset to 'No Selection', got '{card.TitleText}'.");

            // 2. Contact whose Type is outside catalog: falls back to classification model without exception
            ushort outsideType = 9999;
            ContactObservation outsideContact = new(
                new ContactId(202),
                ContactState.Current,
                ContactClassification.Tank,
                outsideType,
                new NumericsVector2(30, 30),
                62);

            ApplyWithContacts(replica, bytes, 5, 62, [], [outsideContact]);
            contactViews.Sync(replica);

            Require(contactViews.Views.TryGetValue(outsideContact.Id, out ContactView? outsideView),
                "Contact view for outside contact was not created.");
            Require(outsideView!.HasEnemyModel, "Outside catalog contact must fall back to classification model without exception.");
            Require(outsideView.EnemyModel!.GetChild<Node3D>(0).SceneFilePath.EndsWith("T62Alt/t62alt_lod1.glb", StringComparison.Ordinal) ||
                    outsideView.EnemyModel.GetChild<Node3D>(0).SceneFilePath.EndsWith("tank.glb", StringComparison.Ordinal),
                "Outside catalog contact must use classification fallback model.");

            card.UpdateContact(outsideContact, 62);
            Require(card.Line2Text.Contains("Tank"),
                $"SelectionCard for outside contact must show fallback classification name 'Tank', got '{card.Line2Text}'.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckNetworkSessionUi(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            // 1. SessionMenu component tests
            SessionMenu menu = new();
            parent.AddChild(menu);

            Require(menu.IsOpen, "SessionMenu should be open initially.");
            Require(menu.GetActiveCardRect().Size != Vector2.Zero, "Main menu card should have valid bounds.");

            menu.ShowMultiplayerView();
            Require(menu.IsOpen, "SessionMenu should remain open in multiplayer view.");
            Require(menu.AddressText == "127.0.0.1:7777", "Default address should be 127.0.0.1:7777.");

            menu.SetStatus("Connecting to server...", ClientLifecycleState.Connecting);
            Require(menu.StatusText == "Connecting to server...", "Status text should update.");

            menu.ShowConnectionLostModal("Connection timed out.");
            Require(menu.IsOpen, "Connection lost modal should keep menu open.");

            menu.HideMenu();
            Require(!menu.IsOpen, "HideMenu should close all cards.");
            menu.QueueFree();

            // 2. PauseMenu component tests
            PauseMenu pause = new();
            parent.AddChild(pause);

            Require(!pause.IsOpen, "PauseMenu should be closed initially.");
            pause.Open();
            Require(pause.IsOpen, "PauseMenu should be open after Open().");
            Require(pause.GetCardRect().Size != Vector2.Zero, "Pause card should have valid bounds.");

            pause.Close();
            Require(!pause.IsOpen, "PauseMenu should be closed after Close().");

            pause.Toggle();
            Require(pause.IsOpen, "PauseMenu Toggle should open menu.");
            pause.Toggle();
            Require(!pause.IsOpen, "PauseMenu Toggle should close menu.");
            pause.QueueFree();

            // 3. MissionPanel Leave button
            HeightMap map = HeightMap.CreatePrototype();
            MissionPanel panel = new(parent, map);
            parent.AddChild(panel);
            panel.SetScenario("battle");
            panel.SetLocalMode(false);

            MissionObservation victory = new(
                MissionId: 1,
                Status: MissionStatus.Victory,
                EndReason: MissionEndReason.AllArmedUnitsDestroyed,
                TimeLimitTicks: 0,
                FinishedTick: 100,
                TargetContactId: default,
                SearchAreaCenter: System.Numerics.Vector2.Zero,
                SearchAreaRadius: 0f,
                Flags: 0);

            panel.UpdateMission(victory, 100);
            Require(panel.IsMissionFinished, "Mission should be finished.");
            Require(panel.GetLeaveButtonRect().Size != Vector2.Zero, "Leave button should be visible on result screen.");
            panel.Cleanup();
            panel.QueueFree();

            // 4. Main session integration when running inside Main scene
            if (scene is Main main)
            {
                string initialScenario = main.Scenario;
                bool initialMenuMode = main.IsMenuMode;

                Require(main.SessionMenu is not null, "Main must instantiate SessionMenu.");
                Require(main.PauseMenu is not null, "Main must instantiate PauseMenu.");
                Require(main.LifecycleController is not null, "Main must instantiate ClientLifecycleController.");

                // Test state reset
                main.ResetGameplayState();
                Require(main.UnitViews.Views.Count == 0, "ResetGameplayState must clear unit views.");
                Require(main.ContactViews.Views.Count == 0, "ResetGameplayState must clear contact views.");
                Require(main.WreckViews.Views.Count == 0, "ResetGameplayState must clear wreck views.");

                // Regression 1: Direct launch -> Leave Battle -> Multiplayer -> Connect advances in _Process
                main.LeaveCurrentMatch();
                Require(main.IsMenuMode, "LeaveCurrentMatch must set IsMenuMode to true.");
                Require(main.SessionMenu!.IsOpen, "LeaveCurrentMatch must open SessionMenu.");
                main.StartMultiplayerConnect("127.0.0.1:7777");
                Require(main.LifecycleController!.IsConnecting, "StartMultiplayerConnect must enter Connecting state.");
                main._Process(0.05);
                Require(main.SessionMenu!.StatusText.Length > 0, "Process must update session menu status during connection.");
                main.CancelMultiplayerConnect();
                Require(!main.LifecycleController!.IsConnecting, "CancelMultiplayerConnect must exit Connecting state.");

                // Regression 2: Scenario transitions to Local Battle and Multiplayer Battle
                // Prototype -> Leave Battle -> Local Battle
                main.SetScenarioForTest("prototype");
                Require(main.Scenario == "prototype", "SetScenarioForTest failed to switch to prototype.");
                Require(main.Map.Width == 128, "Prototype map width must be 128.");
                main.LeaveCurrentMatch();
                main.StartLocalBattle();
                Require(main.Scenario == "battle", "Local Battle must switch scenario to battle.");
                Require(MathF.Abs(main.Map.Width - BattleScenario.MapSize) < 0.1f, "Local Battle must rebuild map to 2000x2000.");
                main._Process(0.05);

                // Recon-raid -> Leave Battle -> Local Battle
                main.SetScenarioForTest("recon-raid");
                Require(main.Scenario == "recon-raid", "SetScenarioForTest failed to switch to recon-raid.");
                Require(main.Map.Width == 512f, "Recon-raid map width must be 512.");
                main.LeaveCurrentMatch();
                main.StartLocalBattle();
                Require(main.Scenario == "battle", "Local Battle must switch scenario to battle.");
                Require(MathF.Abs(main.Map.Width - BattleScenario.MapSize) < 0.1f, "Local Battle must rebuild map to 2000x2000.");
                main._Process(0.05);

                // Prototype -> Leave Battle -> Multiplayer Battle
                main.SetScenarioForTest("prototype");
                main.LeaveCurrentMatch();
                main.StartMultiplayerConnect("127.0.0.1:7777");
                Require(main.Scenario == "battle", "Multiplayer connect must switch scenario to battle.");
                Require(MathF.Abs(main.Map.Width - BattleScenario.MapSize) < 0.1f, "Multiplayer connect must rebuild map to 2000x2000.");
                main.CancelMultiplayerConnect();

                // Regression 3: Modal Escape and F10 priority
                // 3a. Start Menu: F10 opens SettingsPanel, Escape closes SettingsPanel first, leaving Start Menu open
                main.LeaveCurrentMatch();
                Require(main.SessionMenu!.IsOpen, "SessionMenu must be open after LeaveCurrentMatch.");
                if (main.SettingsPanel!.IsOpen) main.SettingsPanel.Close();
                using (InputEventKey f10 = new() { Keycode = Key.F10, Pressed = true })
                {
                    main._UnhandledInput(f10);
                }
                Require(main.SettingsPanel!.IsOpen, "F10 must open SettingsPanel from Start Menu.");
                Require(main.SessionMenu!.IsOpen, "SessionMenu must remain open underneath SettingsPanel.");
                using (InputEventKey escape = new() { Keycode = Key.Escape, Pressed = true })
                {
                    main._UnhandledInput(escape);
                }
                Require(!main.SettingsPanel!.IsOpen, "Escape must close SettingsPanel when opened from Start Menu.");
                Require(main.SessionMenu!.IsOpen, "SessionMenu must remain open after SettingsPanel closes.");
                using (InputEventKey f10 = new() { Keycode = Key.F10, Pressed = true })
                {
                    main._UnhandledInput(f10);
                }
                Require(main.SettingsPanel!.IsOpen, "F10 must toggle SettingsPanel open.");
                using (InputEventKey f10 = new() { Keycode = Key.F10, Pressed = true })
                {
                    main._UnhandledInput(f10);
                }
                Require(!main.SettingsPanel!.IsOpen, "F10 must toggle SettingsPanel closed.");

                // Start Menu: Escape from multiplayer view returns to main card
                main.SessionMenu!.ShowMultiplayerView();
                Require(main.SessionMenu!.IsMultiplayerView, "SessionMenu should be in multiplayer view.");
                using (InputEventKey escape = new() { Keycode = Key.Escape, Pressed = true })
                {
                    main._UnhandledInput(escape);
                }
                Require(main.SessionMenu!.IsMainMenuView, "Escape in multiplayer view must return to main menu card.");

                // 3b. Pause Menu: Escape opens PauseMenu, F10 opens SettingsPanel, Escape closes SettingsPanel first
                main.StartLocalBattle();
                Require(!main.PauseMenu!.IsOpen, "PauseMenu should be closed initially in battle.");
                using (InputEventKey escape = new() { Keycode = Key.Escape, Pressed = true })
                {
                    main._UnhandledInput(escape);
                }
                Require(main.PauseMenu!.IsOpen, "Escape in gameplay must open PauseMenu.");
                using (InputEventKey f10 = new() { Keycode = Key.F10, Pressed = true })
                {
                    main._UnhandledInput(f10);
                }
                Require(main.SettingsPanel!.IsOpen, "F10 must open SettingsPanel over PauseMenu.");
                Require(main.PauseMenu!.IsOpen, "PauseMenu must remain open underneath SettingsPanel.");
                using (InputEventKey escape = new() { Keycode = Key.Escape, Pressed = true })
                {
                    main._UnhandledInput(escape);
                }
                Require(!main.SettingsPanel!.IsOpen, "Escape must close SettingsPanel first, leaving PauseMenu open.");
                Require(main.PauseMenu!.IsOpen, "PauseMenu must still be open after closing SettingsPanel.");
                using (InputEventKey escape = new() { Keycode = Key.Escape, Pressed = true })
                {
                    main._UnhandledInput(escape);
                }
                Require(!main.PauseMenu!.IsOpen, "Second Escape must close PauseMenu.");

                // Restore initial state so the client can continue its intended mode (e.g. smoke test)
                if (initialMenuMode)
                {
                    main.LeaveCurrentMatch();
                }
                else
                {
                    main.SetScenarioForTest(initialScenario);
                }
            }
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckForestVisibilityCleanStartup(Node3D scene)
    {
        if (scene is not Main main) return;

        if (main.Scenario == "forest-visibility")
        {
            AssertForestVisibilityUnitsClean(main.Session.Replica.OwnUnits);
            return;
        }

        string initialScenario = main.Scenario;
        bool initialMenuMode = main.IsMenuMode;

        main.SetScenarioForTest("forest-visibility");
        AssertForestVisibilityUnitsClean(main.Session.Replica.OwnUnits);

        main._Process(0.05);
        AssertForestVisibilityUnitsClean(main.Session.Replica.OwnUnits);

        if (initialMenuMode)
        {
            main.LeaveCurrentMatch();
        }
        else
        {
            main.SetScenarioForTest(initialScenario);
        }
    }

    private static void AssertForestVisibilityUnitsClean(ReadOnlySpan<OwnUnitObservation> ownUnits)
    {
        Require(ownUnits.Length == 5, $"forest-visibility should have 5 own units, got {ownUnits.Length}.");
        NumericsVector2[] expected =
        [
            ForestVisibilityScenario.ObserverGroundStart,
            ForestVisibilityScenario.ObserverRidgeStart,
            ForestVisibilityScenario.ObserverBeltsStart,
            ForestVisibilityScenario.ObserverSparseStart,
            ForestVisibilityScenario.ObserverOpenStart,
        ];
        for (int i = 0; i < ownUnits.Length; i++)
        {
            Require(ownUnits[i].NavStatus == PathRequestStatus.None,
                $"forest-visibility unit {i} (id {ownUnits[i].Id}) must be None on startup, but was {ownUnits[i].NavStatus}.");
            float distSq = (ownUnits[i].Position - expected[i]).LengthSquared();
            Require(distSq < 0.01f,
                $"forest-visibility unit {i} (id {ownUnits[i].Id}) must remain at {expected[i]}, but was {ownUnits[i].Position} (distSq={distSq}).");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
