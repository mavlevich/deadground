using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;

namespace DeadGround.Client;

/// <summary>
/// Headless client regression tests for CH-47D helicopter presentation, altitude elevation,
/// rotor blur disc switching, ramp articulation, enemy helicopter contacts, and zero-allocation
/// ContextActionPanel helicopter controls.
/// </summary>
internal static class HelicopterFlightRegressionTests
{
    public static void Run(Node3D scene)
    {
        CheckCh47dUnitViewRigAndAnimation(scene);
        CheckCh47dCargoVisualsAndZoneCircle(scene);
        CheckHelicopterSoundAndZeroAllocController(scene);
        CheckCh47dWreckHidesRotorBlurDiscs(scene);
        CheckEnemyHelicopterContactView(scene);
        CheckContextActionPanelHelicopterControls(scene);
        CheckBoardThenTakeOffInPlaceViaContextPanel(scene);
        CheckMi8mtUnitViewRigWreckAndContact(scene);
        CheckMi24dAttackHelicopterRigWeaponsAndHud(scene);
        CheckAh1sCobraRigWeaponsAndHud(scene);
        GD.Print("HELICOPTER_FLIGHT_REGRESSIONS_OK 10/10 passed: ch47d_rig_animation ch47d_cargo_visuals_zone_circle helicopter_sound_zero_alloc ch47d_wreck_no_blur enemy_helicopter_contact context_panel_zero_alloc board_then_takeoff_in_place mi8mt_rig_wreck_contact mi24d_attack_rig_weapons_hud ah1s_cobra_rig_weapons_hud");
    }

    private static void RequireNoShadowCasting(Node node, string label)
    {
        if (node is GeometryInstance3D geom)
        {
            Require(geom.CastShadow == GeometryInstance3D.ShadowCastingSetting.Off,
                $"{label} mesh '{geom.Name}' must have CastShadow=Off.");
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            RequireNoShadowCasting(node.GetChild(i), label);
        }
    }

    private static void RequireNoYellowRotorTipMaterial(Node node, string label)
    {
        if (node is MeshInstance3D mi && mi.Mesh is Mesh mesh)
        {
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                Material? active = mi.GetActiveMaterial(s);
                if (active is BaseMaterial3D bm)
                {
                    Require(!(bm.AlbedoColor.R > 0.65f && bm.AlbedoColor.G > 0.50f && bm.AlbedoColor.B < 0.30f),
                        $"{label} surface {s} must not retain bright yellow tip material.");
                }
            }
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            RequireNoYellowRotorTipMaterial(node.GetChild(i), label);
        }
    }

    private static void CheckCh47dUnitViewRigAndAnimation(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitView view = new("ch47d", faction: "us", classification: "helicopter");
            parent.AddChild(view.Root);

            Require(view.HasVehicleModel, "CH-47D must instantiate its authored GLB visual.");
            Require(view.IsHelicopter, "CH-47D UnitView must detect helicopter capability.");
            Require(view.LodCount == 3, $"CH-47D expected 3 LODs, got {view.LodCount}.");

            Node3D? lod0 = view.GetLod(0);
            Require(lod0 is not null, "CH-47D LOD0 must be loaded.");
            Node3D? frontRotor = lod0!.FindChild("FrontRotor", recursive: true, owned: false) as Node3D;
            Node3D? rearRotor = lod0.FindChild("RearRotor", recursive: true, owned: false) as Node3D;
            Require(frontRotor is not null, "Missing FrontRotor node.");
            Require(rearRotor is not null, "Missing RearRotor node.");
            RequireNoYellowRotorTipMaterial(frontRotor!, "FrontRotor");
            RequireNoYellowRotorTipMaterial(rearRotor!, "RearRotor");
            Node3D? frontBlur = lod0.FindChild("FrontRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? rearBlur = lod0.FindChild("RearRotorBlur", recursive: true, owned: false) as Node3D;
            Require(frontBlur is not null, "Missing FrontRotorBlur node.");
            Require(rearBlur is not null, "Missing RearRotorBlur node.");
            RequireNoShadowCasting(frontBlur!, "FrontRotorBlur");
            RequireNoShadowCasting(rearBlur!, "RearRotorBlur");
            Require(lod0.FindChild("RearRamp", recursive: true, owned: false) is Node3D, "Missing RearRamp node.");

            // Landed initial state: solid rotors visible, blur discs hidden, rear ramp lowered
            Require(!view.AreRotorBlursVisible, "Landed CH-47D should hide rotor blur discs initially.");
            Require(!view.IsAltitudeTetherVisible, "Landed CH-47D should hide altitude tether.");
            Require(view.RearRampAngleDeg > 35f, $"Landed CH-47D ramp should be lowered, got {view.RearRampAngleDeg:F1} deg.");

            // Transition to airborne flight at 55m AGL with nose-down pitch and roll bank
            view.UpdatePosition(new Vector3(200f, 2f, 200f));
            view.SetHullHeading(0.5f);
            view.UpdateFlightState(55.0f, -0.15f, 0.18f, FlightPhase.Airborne);
            for (int f = 0; f < 120; f++)
            {
                view.UpdateEffects(0.016);
            }

            Require(MathF.Abs(view.Model.Position.Y - 55.0f) < 0.05f,
                $"Airborne CH-47D Model.Position.Y expected ~55.0, got {view.Model.Position.Y:F2}.");
            Require(view.IsAltitudeTetherVisible, "Airborne CH-47D must display vertical altitude tether.");
            Require(view.IsGroundFootprintVisible, "Airborne CH-47D must display ground projection footprint ring.");
            Require(view.AreRotorBlursVisible, "Airborne CH-47D at full RPM must display rotor blur discs.");
            Require(view.RearRampAngleDeg < 2.0f, $"Airborne CH-47D ramp must retract to 0 deg, got {view.RearRampAngleDeg:F1} deg.");
            Require(!view.IsDownwashEmitting, "High-altitude (55m) CH-47D should not emit terrain downwash dust.");

            // Steady-state UpdateEffects allocation check
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++)
            {
                view.UpdateEffects(0.016);
            }
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Require(allocDelta == 0, $"CH-47D steady-state UpdateEffects must allocate 0 bytes, got {allocDelta}.");
        }
        finally
        {
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckCh47dCargoVisualsAndZoneCircle(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitView heli = new("ch47d", faction: "us", classification: "helicopter");
            UnitView m113 = new("m113a1", faction: "us", classification: "apc");
            parent.AddChild(heli.Root);
            parent.AddChild(m113.Root);

            // Fast-rope hover at 18m AGL: downwash dust active, twin ropes visible, rear ramp opens
            heli.UpdatePosition(new Vector3(250f, 2f, 690f));
            heli.UpdateFlightState(18.0f, 0f, 0f, FlightPhase.Airborne, FlightStateFlags.FastRopeActive, hasSlingLoad: false);
            for (int f = 0; f < 90; f++)
                heli.UpdateEffects(0.016);

            Require(heli.AreFastRopesVisible, "Fast-rope active CH-47D must display fast ropes.");
            Require(!heli.IsAltitudeTetherVisible, "Fast-rope active helicopter must hide altitude tether so braided ropes read cleanly.");
            Require(heli.IsDownwashEmitting, "Low-altitude (18m) hover CH-47D must emit rotor downwash dust.");
            Require(heli.RearRampAngleDeg > 35f, $"Fast-rope CH-47D ramp must lower to ~42 deg, got {heli.RearRampAngleDeg:F1} deg.");

            // External sling harness active + slung M113A1 elevated cleanly
            heli.UpdateFlightState(35.0f, 0f, 0f, FlightPhase.Airborne, FlightStateFlags.None, hasSlingLoad: true);
            m113.UpdateSlungState(25.0f, isSlung: true);
            m113.UpdateEffects(0.016);

            Require(!heli.AreFastRopesVisible, "Fast ropes must hide when fast-rope flag clears.");
            Require(heli.IsAltitudeTetherVisible, "Airborne helicopter must restore subtle altitude tether once fast-roping ends.");
            Require(heli.IsSlingHarnessVisible, "CH-47D with sling load must display 4-leg sling harness.");
            Require(m113.IsSlung && MathF.Abs(m113.Model.Position.Y - 25.0f) < 0.05f,
                $"Slung M113A1 must elevate to 25.0m, got {m113.Model.Position.Y:F2}.");

            // Terrain-draped LZ / drop-zone preview circle (green valid vs red blocked)
            OrderDestinationView destView = new();
            parent.AddChild(destView);
            HeightMap map = HelicopterPlaygroundScenario.CreateHeightMap();
            destView.ShowZoneCircle(map, 110f, 690f, 10.0f, valid: true);
            Require(destView.IsZoneCircleVisible && destView.IsZoneCircleValid, "Zone preview circle must show valid green ring.");
            destView.ShowZoneCircle(map, 400f, 512f, 10.0f, valid: false);
            Require(destView.IsZoneCircleVisible && !destView.IsZoneCircleValid, "Zone preview circle must switch to red blocked ring.");
            destView.HideZoneCircle();
            Require(!destView.IsZoneCircleVisible, "HideZoneCircle must hide preview ring.");
        }
        finally
        {
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckHelicopterSoundAndZeroAllocController(Node3D scene)
    {
        float[] loop = HelicopterSound.RenderRotorLoop(47);
        Require(loop.Length > 40000, $"Expected >40k rotor loop samples, got {loop.Length}.");
        float peak = 0f;
        for (int i = 0; i < loop.Length; i++)
        {
            Require(float.IsFinite(loop[i]), "Rotor audio sample must be finite.");
            float a = MathF.Abs(loop[i]);
            if (a > peak) peak = a;
        }
        Require(peak > 0.5f && peak <= 1.0f, $"Rotor audio loop peak out of range: {peak:F3}.");

        // Disabled headless controller must allocate 0 bytes per frame
        Node3D holder = new();
        scene.AddChild(holder);
        try
        {
            HelicopterAudioController audio = new(holder, enabled: false);
            ClientReplica replica = new();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++)
            {
                audio.Update(replica, Vector3.Zero, 180f, 0.016);
            }
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            Require(delta == 0, $"HelicopterAudioController steady-state update must allocate 0 bytes, got {delta}.");
        }
        finally
        {
            scene.RemoveChild(holder);
            holder.QueueFree();
        }
    }

    private static void CheckCh47dWreckHidesRotorBlurDiscs(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            WreckView wreck = new("ch47d", faction: "us", initialCameraSize: 80f);
            parent.AddChild(wreck.Root);
            Require(wreck.HasVehicleModel, "CH-47D wreck must instantiate its authored GLB visual.");

            Node3D? frontBlur = wreck.Model.FindChild("FrontRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? rearBlur = wreck.Model.FindChild("RearRotorBlur", recursive: true, owned: false) as Node3D;
            Require(frontBlur is not null && !frontBlur.Visible, "CH-47D wreck must hide FrontRotorBlur.");
            Require(rearBlur is not null && !rearBlur.Visible, "CH-47D wreck must hide RearRotorBlur.");
        }
        finally
        {
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckEnemyHelicopterContactView(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort ch47Def = catalog.RequireDefinitionIndex("ch47d");
            ContactView contactView = new(() => "us", def => def < catalog.Units.Length ? catalog.Units[def].Id : null);
            parent.AddChild(contactView.Root);

            ContactObservation obs = new(
                new ContactId(55),
                ContactState.Current,
                ContactClassification.Helicopter,
                ch47Def,
                new NumericsVector2(420f, 510f),
                LastSeenTick: 20,
                TurretYaw: 0f,
                HullHeading: 1.0f,
                SupportSurface: 0,
                Altitude: 28.0f,
                FlightPhase: FlightPhase.Airborne);

            contactView.Update(obs, obs.Position, groundY: 2.0f, isSelected: false, obs.TurretYaw, obs.HullHeading, obs.Altitude);

            Require(contactView.HasEnemyModel, "Enemy helicopter contact must instantiate a visible model.");
            Require(contactView.CurrentModelClassification == ContactClassification.Helicopter,
                "Contact classification must match Helicopter.");
            Require(MathF.Abs(contactView.EnemyModel!.Position.Y - 28.0f) < 0.05f,
                $"Enemy helicopter model elevation expected 28.0, got {contactView.EnemyModel.Position.Y:F2}.");
        }
        finally
        {
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckContextActionPanelHelicopterControls(Node3D scene)
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort ch47Def = catalog.RequireDefinitionIndex("ch47d");
        ContextActionPanel panel = new(catalog);
        scene.AddChild(panel);
        try
        {
            ClientReplica replica = new();
            OwnUnitObservation heliLanded = new(
                new EntityId(1),
                ch47Def,
                new NumericsVector2(160f, 160f),
                0,
                Health: 160,
                Ammunition: 1200,
                PassengerCount: 2,
                PassengerCapacity: 24,
                Altitude: 0f,
                FlightPhase: FlightPhase.Ground,
                AltitudeBand: AltitudeBand.High,
                HasFlightCapability: true);

            byte[] snapBuf = new byte[WireProtocol.MaxMessageSize];
            int len = WireProtocol.WriteSnapshot(snapBuf, 1, 10, [heliLanded]);
            Require(replica.TryApply(snapBuf.AsSpan(0, len)), "Helicopter snapshot must apply.");

            HashSet<EntityId> selected = [heliLanded.Id];
            panel.UpdateContext(selected, replica);

            Require(panel.Visible, "ContextActionPanel must be visible when CH-47D is selected.");
            Require(panel.FlightToggleButton.Visible, "FlightToggleButton must be visible for helicopter.");
            Require(panel.LandAtButton.Visible, "LandAtButton must be visible for helicopter.");
            Require(panel.AltitudeBandButton.Visible, "AltitudeBandButton must be visible for helicopter.");
            Require(panel.FastRopeButton.Visible, "FastRopeButton must be visible for CH-47D with passengers.");
            Require(panel.SlingButton.Visible, "SlingButton must be visible for CH-47D with sling capacity.");
            Require(panel.FlightToggleButton.Text.Contains("TAKE OFF", StringComparison.Ordinal),
                $"Expected TAKE OFF text while landed, got '{panel.FlightToggleButton.Text}'.");
            Require(panel.AltitudeBandButton.Text.Contains("HIGH", StringComparison.Ordinal),
                $"Expected HIGH altitude text, got '{panel.AltitudeBandButton.Text}'.");
            Require(panel.FastRopeButton.Text.Contains("FAST-ROPE", StringComparison.Ordinal),
                $"Expected FAST-ROPE text, got '{panel.FastRopeButton.Text}'.");
            Require(panel.SlingButton.Text.Contains("SLING PICKUP", StringComparison.Ordinal),
                $"Expected SLING PICKUP text when unloaded, got '{panel.SlingButton.Text}'.");

            // Steady-state zero-allocation check
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 60; i++)
            {
                panel.UpdateContext(selected, replica);
            }
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Require(allocDelta == 0, $"ContextActionPanel helicopter steady-state must allocate 0 bytes, got {allocDelta}.");
        }
        finally
        {
            scene.RemoveChild(panel);
            panel.QueueFree();
        }
    }

    private static void CheckBoardThenTakeOffInPlaceViaContextPanel(Node3D scene)
    {
        StaticGeometry geometry = HelicopterPlaygroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        using Simulation sim = HelicopterPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2024UL);
        using LocalSession session = new(sim, player: 1);

        Node3D parent = new();
        scene.AddChild(parent);
        ContextActionPanel panel = new(catalog);
        scene.AddChild(panel);
        try
        {
            UnitViewSet views = new(parent, geometry.HeightMap, catalog, () => "us", geometry);
            for (int i = 0; i < 10; i++)
                session.Advance(1d / Simulation.TickRate);
            views.Sync(session.Replica, session.RenderTick);

            EntityId alphaId = default;
            EntityId escort1 = default;
            EntityId escort2 = default;
            foreach (OwnUnitObservation obs in session.Replica.OwnUnits)
            {
                if (obs.HasFlightCapability && alphaId == default)
                    alphaId = obs.Id;
                else if (!obs.HasFlightCapability && obs.ContainerId == default)
                {
                    if (escort1 == default) escort1 = obs.Id;
                    else if (escort2 == default) escort2 = obs.Id;
                }
            }

            Require(alphaId != default && escort1 != default && escort2 != default, "Expected Chinook Alpha and 2 escort riflemen.");
            Require(session.BoardTransport(escort1, alphaId), "Escort 1 boarding order must succeed.");
            Require(session.BoardTransport(escort2, alphaId), "Escort 2 boarding order must succeed.");

            for (int i = 0; i < 200; i++)
                session.Advance(1d / Simulation.TickRate);
            views.Sync(session.Replica, session.RenderTick);

            Require(session.Replica.TryGetOwnUnit(alphaId, out OwnUnitObservation boardedObs), "Chinook Alpha must be observable.");
            Require(boardedObs.PassengerCount == 4, $"Expected 4 passengers after boarding, got {boardedObs.PassengerCount}.");
            Require(boardedObs.FlightPhase == FlightPhase.Ground, "Chinook Alpha must still be on ground before takeoff.");

            views.Selected.Clear();
            views.Selected.Add(alphaId);
            panel.UpdateContext(views.Selected, session.Replica);
            Require(panel.FlightToggleButton.Visible && !panel.FlightToggleButton.Disabled, "TakeOff button must be visible and enabled.");
            Require(panel.FlightToggleButton.Text.Contains("TAKE OFF", StringComparison.Ordinal),
                $"Expected TAKE OFF button label, got '{panel.FlightToggleButton.Text}'.");

            panel.HelicopterToggleFlightRequested += () =>
            {
                if (session.Replica.TryGetOwnUnit(alphaId, out OwnUnitObservation cur) && cur.HasFlightCapability)
                {
                    HelicopterOrderKind kind = cur.FlightPhase != FlightPhase.Ground ? HelicopterOrderKind.Land : HelicopterOrderKind.TakeOff;
                    session.OrderHelicopter(alphaId, kind, cur.AltitudeBand);
                }
            };

            // Trigger TAKE OFF button with NO move command
            panel.FlightToggleButton.EmitSignal(BaseButton.SignalName.Pressed);

            for (int i = 0; i < 180; i++)
            {
                session.Advance(1d / Simulation.TickRate);
                views.Sync(session.Replica, session.RenderTick);
            }

            Require(session.Replica.TryGetOwnUnit(alphaId, out OwnUnitObservation airborneObs), "Chinook Alpha must remain alive.");
            Require(airborneObs.FlightPhase == FlightPhase.Airborne, $"Expected Airborne after pressing TAKE OFF, got {airborneObs.FlightPhase}.");
            Require(airborneObs.Altitude >= 54.0f, $"Expected altitude >= 54m, got {airborneObs.Altitude:F2}m.");
            Require(airborneObs.Health == 160, $"Northern staging takeoff must be safe from enemy fire, got HP={airborneObs.Health}.");

            UnitView alphaView = views.Views[alphaId];
            Require(alphaView.Model.Position.Y >= 53.0f, $"Expected UnitView Model.Position.Y >= 53m, got {alphaView.Model.Position.Y:F2}m.");
            Require(alphaView.IsAltitudeTetherVisible, "Airborne CH-47D UnitView must show altitude tether.");

            panel.UpdateContext(views.Selected, session.Replica);
            Require(panel.FlightToggleButton.Text.Contains("LAND HERE", StringComparison.Ordinal),
                $"Expected LAND HERE label once airborne, got '{panel.FlightToggleButton.Text}'.");
        }
        finally
        {
            scene.RemoveChild(panel);
            panel.QueueFree();
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckMi8mtUnitViewRigWreckAndContact(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitView view = new("mi8mt", faction: "soviet", classification: "helicopter");
            parent.AddChild(view.Root);

            Require(view.HasVehicleModel, "Mi-8MT must instantiate its authored GLB visual.");
            Require(view.IsHelicopter, "Mi-8MT UnitView must detect helicopter capability.");
            Require(view.LodCount == 3, $"Mi-8MT expected 3 LODs, got {view.LodCount}.");

            Node3D? lod0 = view.GetLod(0);
            Require(lod0 is not null, "Mi-8MT LOD0 must be loaded.");
            Node3D? mainRotor = lod0!.FindChild("MainRotor", recursive: true, owned: false) as Node3D;
            Node3D? tailRotor = lod0.FindChild("TailRotor", recursive: true, owned: false) as Node3D;
            Node3D? mainBlur = lod0.FindChild("MainRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? tailBlur = lod0.FindChild("TailRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? doorLeft = lod0.FindChild("RearDoorLeft", recursive: true, owned: false) as Node3D;
            Node3D? doorRight = lod0.FindChild("RearDoorRight", recursive: true, owned: false) as Node3D;
            Require(mainRotor is not null, "Missing MainRotor node on Mi-8MT.");
            Require(tailRotor is not null, "Missing TailRotor node on Mi-8MT.");
            Require(mainBlur is not null, "Missing MainRotorBlur node on Mi-8MT.");
            Require(tailBlur is not null, "Missing TailRotorBlur node on Mi-8MT.");
            Require(doorLeft is not null, "Missing RearDoorLeft node on Mi-8MT.");
            Require(doorRight is not null, "Missing RearDoorRight node on Mi-8MT.");
            RequireNoYellowRotorTipMaterial(mainRotor!, "MainRotor");
            RequireNoYellowRotorTipMaterial(tailRotor!, "TailRotor");
            RequireNoShadowCasting(mainBlur!, "MainRotorBlur");
            RequireNoShadowCasting(tailBlur!, "TailRotorBlur");

            // Landed initial state: blur hidden, split clamshell doors open
            Require(!view.AreRotorBlursVisible, "Landed Mi-8MT should hide rotor blur discs initially.");
            Require(doorLeft!.Rotation.Y < -Mathf.DegToRad(80f), "Landed Mi-8MT left clamshell door should swing open.");
            Require(doorRight!.Rotation.Y > Mathf.DegToRad(80f), "Landed Mi-8MT right clamshell door should swing open.");

            // Airborne cruise at 55 m AGL: blur discs visible, clamshell doors closed, 0-byte steady-state update
            view.UpdatePosition(new Vector3(260f, 2f, 240f));
            view.SetHullHeading(0.4f);
            view.UpdateFlightState(55.0f, -0.14f, 0.12f, FlightPhase.Airborne);
            for (int f = 0; f < 120; f++)
            {
                view.UpdateEffects(0.016);
            }

            Require(MathF.Abs(view.Model.Position.Y - 55.0f) < 0.05f,
                $"Airborne Mi-8MT Model.Position.Y expected ~55.0, got {view.Model.Position.Y:F2}.");
            Require(view.AreRotorBlursVisible, "Airborne Mi-8MT at full RPM must display rotor blur discs.");
            Require(MathF.Abs(doorLeft.Rotation.Y) < Mathf.DegToRad(5f), "Airborne Mi-8MT left clamshell door must close.");
            Require(MathF.Abs(doorRight.Rotation.Y) < Mathf.DegToRad(5f), "Airborne Mi-8MT right clamshell door must close.");

            // Rooftop Fast-Rope hover (27.75 m AGL over 13.75 m 5-story panelka roof):
            // clamshell doors open and twin ropes anchor at the Mi-8MT clamshell bay (~2.22 m aft), not CH-47D's 5.8 m ramp.
            view.UpdatePosition(new Vector3(567.9f, 2.0f, 479.6f));
            view.SetHullHeading(0f);
            view.UpdateFlightState(27.75f, 0f, 0f, FlightPhase.Airborne, FlightStateFlags.FastRopeActive);
            for (int f = 0; f < 160; f++)
            {
                view.UpdateEffects(0.016);
            }

            Require(view.AreFastRopesVisible, "Mi-8MT must display fast-ropes when FastRopeActive is set.");
            Require(doorLeft.Rotation.Y < -Mathf.DegToRad(80f), "Mi-8MT left clamshell door must open during Fast-Rope.");
            Require(doorRight.Rotation.Y > Mathf.DegToRad(80f), "Mi-8MT right clamshell door must open during Fast-Rope.");
            Require(view.TryGetFastRopeWorldEndpoints(leftRope: true, out Vector3 mi8RopeTop, out Vector3 mi8RopeBottom),
                "Mi-8MT must expose world endpoints for rooftop fast-roping troopers.");
            float aftOffset = mi8RopeTop.Z - view.Root.Position.Z;
            Require(aftOffset > 1.8f && aftOffset < 2.8f,
                $"Mi-8MT fast-rope must hang from rear clamshell doors (~2.22 m aft), got {aftOffset:F2} m.");
            float expectedRoofY = 2.0f + 13.75f;
            Require(MathF.Abs(mi8RopeBottom.Y - expectedRoofY) < 0.15f,
                $"Mi-8MT rooftop fast-rope bottom expected ~{expectedRoofY:F2} m, got {mi8RopeBottom.Y:F2} m.");

            // Return to cruise pose for steady-state allocation check
            view.UpdatePosition(new Vector3(260f, 2f, 240f));
            view.SetHullHeading(0.4f);
            view.UpdateFlightState(55.0f, -0.14f, 0.12f, FlightPhase.Airborne);
            for (int f = 0; f < 120; f++)
            {
                view.UpdateEffects(0.016);
            }

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++)
            {
                view.UpdateEffects(0.016);
            }
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Require(allocDelta == 0, $"Mi-8MT steady-state UpdateEffects must allocate 0 bytes, got {allocDelta}.");

            // Wreck hides MainRotorBlur and TailRotorBlur
            WreckView wreck = new("mi8mt", faction: "soviet", initialCameraSize: 80f);
            parent.AddChild(wreck.Root);
            Require(wreck.HasVehicleModel, "Mi-8MT wreck must instantiate its authored GLB visual.");
            Node3D? wreckMainBlur = wreck.Model.FindChild("MainRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? wreckTailBlur = wreck.Model.FindChild("TailRotorBlur", recursive: true, owned: false) as Node3D;
            Require(wreckMainBlur is not null && !wreckMainBlur.Visible, "Mi-8MT wreck must hide MainRotorBlur.");
            Require(wreckTailBlur is not null && !wreckTailBlur.Visible, "Mi-8MT wreck must hide TailRotorBlur.");

            // Hostile Soviet helicopter contact renders Mi-8MT with airborne blur discs active
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort mi8Def = catalog.RequireDefinitionIndex("mi8mt");
            ContactView contactView = new(() => "soviet", def => def < catalog.Units.Length ? catalog.Units[def].Id : null);
            parent.AddChild(contactView.Root);
            ContactObservation obs = new(
                new ContactId(56),
                ContactState.Current,
                ContactClassification.Helicopter,
                mi8Def,
                new NumericsVector2(450f, 520f),
                LastSeenTick: 20,
                TurretYaw: 0f,
                HullHeading: 1.0f,
                SupportSurface: 0,
                Altitude: 32.0f,
                FlightPhase: FlightPhase.Airborne);
            contactView.Update(obs, obs.Position, groundY: 2.0f, isSelected: false, obs.TurretYaw, obs.HullHeading, obs.Altitude);
            Require(contactView.HasEnemyModel, "Enemy Mi-8MT contact must instantiate a visible model.");
            Node3D? contactMainBlur = contactView.EnemyModel!.FindChild("MainRotorBlur", recursive: true, owned: false) as Node3D;
            Require(contactMainBlur is not null && contactMainBlur.Visible, "Airborne enemy Mi-8MT contact must show MainRotorBlur.");
        }
        finally
        {
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckMi24dAttackHelicopterRigWeaponsAndHud(Node3D scene)
    {
        Node3D parent = new();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        SelectionCard card = new(catalog);
        scene.AddChild(parent);
        scene.AddChild(card);
        try
        {
            UnitView view = new("mi24d", faction: "soviet", classification: "helicopter");
            parent.AddChild(view.Root);

            Require(view.HasVehicleModel, "Mi-24D must instantiate its 3-LOD PBR GLB visual.");
            Require(view.IsHelicopter, "Mi-24D UnitView must detect helicopter capability.");
            Require(view.LodCount == 3, $"Mi-24D expected 3 LODs, got {view.LodCount}.");

            view.UpdatePosition(new Vector3(340f, 4f, 700f));
            view.SetHullHeading(-MathF.PI * 0.5f);
            view.UpdateFlightState(55.0f, -0.08f, 0.0f, FlightPhase.Airborne);
            for (int f = 0; f < 120; f++)
            {
                view.UpdateEffects(0.016);
            }

            Require(view.AreRotorBlursVisible, "Airborne Mi-24D must display rotor blur discs at full RPM.");
            Require(view.TryGetMuzzleTransformForTarget(new Vector3(900f, 4f, 700f), out Transform3D muzzleXform),
                "Mi-24D must resolve chin YakB-12.7 Muzzle transform.");
            bool gotPodA = view.TryGetNextRocketPodTransform(out Transform3D podA);
            bool gotPodB = view.TryGetNextRocketPodTransform(out Transform3D podB);
            Require(gotPodA && gotPodB,
                "Mi-24D must resolve alternating RocketPodLeft and RocketPodRight transforms.");
            Require(podA.Origin.DistanceTo(podB.Origin) > 1.5f, "Mi-24D rocket pods must alternate across wings.");
            bool gotAtgmA = view.TryGetNextAtgmTransform(out Transform3D atgmA);
            bool gotAtgmB = view.TryGetNextAtgmTransform(out Transform3D atgmB);
            Require(gotAtgmA && gotAtgmB,
                "Mi-24D must resolve alternating AtgmLeft and AtgmRight transforms.");
            Require(atgmA.Origin.DistanceTo(atgmB.Origin) > 4.0f, "Mi-24D ATGM rails must alternate across wingtips.");

            // Steady-state UpdateEffects must be zero-allocation
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++)
            {
                view.UpdateEffects(0.016);
            }
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Require(allocDelta == 0, $"Mi-24D steady-state UpdateEffects must allocate 0 bytes, got {allocDelta}.");

            // SelectionCard must render all 3 weapon ammo counters and stay zero-alloc when unchanged
            ushort mi24Def = catalog.RequireDefinitionIndex("mi24d");
            OwnUnitObservation mi24Obs = new(
                new EntityId(77),
                mi24Def,
                new NumericsVector2(340f, 700f),
                0,
                Health: 175,
                Ammunition: 3,
                ReloadTicksRemaining: 0,
                Altitude: 55f,
                FlightPhase: FlightPhase.Airborne,
                AltitudeBand: AltitudeBand.High,
                HasFlightCapability: true,
                FlareCharges: 12,
                CountermeasureFlags: CountermeasureFlags.HasFlares | CountermeasureFlags.AutoFlares,
                SecondaryAmmo1: 58,
                SecondaryAmmo2: 295,
                ActiveWeaponSlot: 1);
            card.UpdateSingleOwnUnit(mi24Obs);
            Require(card.Line2Text.Contains("ATGM 3/4", StringComparison.Ordinal) &&
                    card.Line2Text.Contains("S-5M 58/64", StringComparison.Ordinal) &&
                    card.Line2Text.Contains("YakB 295/300", StringComparison.Ordinal),
                $"Mi-24D SelectionCard expected multi-weapon ammo summary, got '{card.Line2Text}'.");

            long cardBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 30; f++)
            {
                card.UpdateSingleOwnUnit(mi24Obs);
            }
            long cardDelta = GC.GetAllocatedBytesForCurrentThread() - cardBefore;
            Require(cardDelta == 0, $"Mi-24D SelectionCard steady-state update must allocate 0 bytes, got {cardDelta}.");

            // Regression: when primary ATGMs are expended (0/4) but S-5M rockets & YakB-12.7 remain,
            // SelectionCard, UnitCommandPanel, and ContextActionPanel must stay ready and controllable!
            OwnUnitObservation atgmsEmptyObs = mi24Obs with { Ammunition = 0, SecondaryAmmo1 = 58, SecondaryAmmo2 = 295, ActiveWeaponSlot = 1 };
            card.UpdateSingleOwnUnit(atgmsEmptyObs);
            Require(card.Readiness.State == DeadGround.Sandbox.WeaponReadinessState.Ready,
                $"Mi-24D with 0 ATGMs but 58 rockets must remain Ready, got {card.Readiness.State}.");

            UnitCommandPanel cmdPanel = new(catalog);
            ContextActionPanel ctxPanel = new(catalog);
            scene.AddChild(cmdPanel);
            scene.AddChild(ctxPanel);
            try
            {
                ClientReplica replica = new();
                byte[] snapBuf = new byte[WireProtocol.SnapshotHeaderSize + WireProtocol.UnitSize];
                OwnUnitObservation[] snapUnits = [atgmsEmptyObs];
                int snapLen = WireProtocol.WriteSnapshot(snapBuf, 1, 10, snapUnits);
                Require(replica.TryApply(snapBuf.AsSpan(0, snapLen)), "Snapshot with 0 ATGM Mi-24D must apply.");

                HashSet<EntityId> sel = [atgmsEmptyObs.Id];
                cmdPanel.UpdateSelection(sel, replica, finished: false);
                Require(!cmdPanel.AttackButton.Disabled, "ATTACK button must remain enabled when Mi-24D still has S-5M/YakB ammo.");
                ctxPanel.UpdateContext(sel, replica);
                Require(ctxPanel.AttackGroundButton.Visible && !ctxPanel.AttackGroundButton.Disabled,
                    "Attack Ground button must remain enabled when Mi-24D has 0 ATGMs but S-5M rockets remain.");
            }
            finally
            {
                scene.RemoveChild(cmdPanel);
                cmdPanel.QueueFree();
                scene.RemoveChild(ctxPanel);
                ctxPanel.QueueFree();
            }

            // Wreck hides MainRotorBlur and TailRotorBlur
            WreckView wreck = new("mi24d", faction: "soviet", initialCameraSize: 80f);
            parent.AddChild(wreck.Root);
            Require(wreck.HasVehicleModel, "Mi-24D wreck must instantiate its authored GLB visual.");
            Node3D? wreckMainBlur = wreck.Model.FindChild("MainRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? wreckTailBlur = wreck.Model.FindChild("TailRotorBlur", recursive: true, owned: false) as Node3D;
            Require(wreckMainBlur is not null && !wreckMainBlur.Visible, "Mi-24D wreck must hide MainRotorBlur.");
            Require(wreckTailBlur is not null && !wreckTailBlur.Visible, "Mi-24D wreck must hide TailRotorBlur.");
        }
        finally
        {
            scene.RemoveChild(card);
            card.QueueFree();
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void CheckAh1sCobraRigWeaponsAndHud(Node3D scene)
    {
        Node3D parent = new();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        SelectionCard card = new(catalog);
        scene.AddChild(parent);
        scene.AddChild(card);
        try
        {
            UnitView view = new("ah1s", faction: "us", classification: "helicopter");
            parent.AddChild(view.Root);

            Require(view.HasVehicleModel, "AH-1S Cobra must instantiate its 3-LOD PBR GLB visual.");
            Require(view.IsHelicopter, "AH-1S Cobra UnitView must detect helicopter capability.");
            Require(view.LodCount == 3, $"AH-1S Cobra expected 3 LODs, got {view.LodCount}.");

            view.UpdatePosition(new Vector3(1460f, 4f, 810f));
            view.SetHullHeading(MathF.PI * 0.5f);
            view.UpdateFlightState(55.0f, -0.06f, 0.0f, FlightPhase.Airborne);
            for (int f = 0; f < 120; f++)
            {
                view.UpdateEffects(0.016);
            }

            Require(view.AreRotorBlursVisible, "Airborne AH-1S Cobra must display rotor blur discs at full RPM.");
            Require(view.TryGetMuzzleTransformForTarget(new Vector3(800f, 4f, 810f), out _),
                "AH-1S Cobra must resolve chin M197 20mm Muzzle transform.");
            bool gotPodA = view.TryGetNextRocketPodTransform(out Transform3D podA);
            bool gotPodB = view.TryGetNextRocketPodTransform(out Transform3D podB);
            Require(gotPodA && gotPodB && podA.Origin.DistanceTo(podB.Origin) > 1.2f,
                "AH-1S Cobra must resolve alternating Hydra 70 RocketPodLeft and RocketPodRight transforms.");
            bool gotAtgmA = view.TryGetNextAtgmTransform(out Transform3D atgmA);
            bool gotAtgmB = view.TryGetNextAtgmTransform(out Transform3D atgmB);
            Require(gotAtgmA && gotAtgmB && atgmA.Origin.DistanceTo(atgmB.Origin) > 2.0f,
                "AH-1S Cobra must resolve alternating M65 TOW AtgmLeft and AtgmRight transforms.");

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 0; f < 60; f++)
            {
                view.UpdateEffects(0.016);
            }
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Require(allocDelta == 0, $"AH-1S Cobra steady-state UpdateEffects must allocate 0 bytes, got {allocDelta}.");

            ushort ah1sDef = catalog.RequireDefinitionIndex("ah1s");
            OwnUnitObservation cobraObs = new(
                new EntityId(88),
                ah1sDef,
                new NumericsVector2(1460f, 810f),
                0,
                Health: 135,
                Ammunition: 7,
                ReloadTicksRemaining: 0,
                Altitude: 55f,
                FlightPhase: FlightPhase.Airborne,
                AltitudeBand: AltitudeBand.High,
                HasFlightCapability: true,
                FlareCharges: 12,
                CountermeasureFlags: CountermeasureFlags.HasFlares | CountermeasureFlags.AutoFlares,
                SecondaryAmmo1: 34,
                SecondaryAmmo2: 735,
                ActiveWeaponSlot: 0);
            card.UpdateSingleOwnUnit(cobraObs);
            Require(card.Line2Text.Contains("TOW 7/8", StringComparison.Ordinal) &&
                    card.Line2Text.Contains("HYD 34/38", StringComparison.Ordinal) &&
                    card.Line2Text.Contains("20mm 735/750", StringComparison.Ordinal),
                $"AH-1S SelectionCard expected 'TOW 7/8 | HYD 34/38 | 20mm 735/750', got '{card.Line2Text}'.");

            // Expended TOWs (0/8) with remaining Hydra/20mm must remain Ready
            card.UpdateSingleOwnUnit(cobraObs with { Ammunition = 0, ActiveWeaponSlot = 1 });
            Require(card.Readiness.State == DeadGround.Sandbox.WeaponReadinessState.Ready,
                "AH-1S Cobra with 0 TOWs but remaining Hydra/20mm must stay Ready.");

            WreckView wreck = new("ah1s", faction: "us", initialCameraSize: 80f);
            parent.AddChild(wreck.Root);
            Require(wreck.HasVehicleModel, "AH-1S Cobra wreck must instantiate its authored GLB visual.");
            Node3D? wreckMainBlur = wreck.Model.FindChild("MainRotorBlur", recursive: true, owned: false) as Node3D;
            Node3D? wreckTailBlur = wreck.Model.FindChild("TailRotorBlur", recursive: true, owned: false) as Node3D;
            Require(wreckMainBlur is not null && !wreckMainBlur.Visible, "AH-1S Cobra wreck must hide MainRotorBlur.");
            Require(wreckTailBlur is not null && !wreckTailBlur.Visible, "AH-1S Cobra wreck must hide TailRotorBlur.");
        }
        finally
        {
            scene.RemoveChild(card);
            card.QueueFree();
            scene.RemoveChild(parent);
            parent.QueueFree();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
