using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Godot;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace DeadGround.Client;

internal static class AirDefenseRegressionTests
{
    private static readonly ushort SamPresentationId =
        WeaponPresentation.MakeId(WeaponPresentationKind.SurfaceToAirMissile, 1);

    internal static void Run(Node3D scene)
    {
        CheckStrela10VisualAndRig(scene);
        CheckChaparralVisualRigAndEnemyContact(scene);
        CheckChaparralRailMissileDepletion(scene);
        CheckM163VadsVisualRigBarrelSpinAndTracerBurst(scene);
        CheckGuidedMissileFlareAndAirburstEffects(scene);
        CheckFlareContextPanelAndSelectionCard(scene);
        CheckStrela10EnemyContactPresentation(scene);
    }

    private static void CheckM163VadsVisualRigBarrelSpinAndTracerBurst(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            VehicleVisual? visual = VehicleVisualCatalog.InstantiateVisual("m163_vads", "us", initialCameraSize: 30f);
            Require(visual is not null, "visuals.json failed to instantiate m163_vads.");
            parent.AddChild(visual!.Root);
            Require(visual.LodCount == 3, $"Expected 3 LODs for m163_vads, got {visual.LodCount}.");

            Node3D lod0 = visual.GetOrCreateLod(0);
            Require(lod0.FindChild("TurretYaw", recursive: true, owned: false) is Node3D, "M163 VADS LOD0 missing TurretYaw.");
            Require(lod0.FindChild("GunPitch", recursive: true, owned: false) is Node3D, "M163 VADS LOD0 missing GunPitch.");
            Require(lod0.FindChild("BarrelSpin", recursive: true, owned: false) is Node3D, "M163 VADS LOD0 missing BarrelSpin.");
            Require(lod0.FindChild("Muzzle", recursive: true, owned: false) is Node3D, "M163 VADS LOD0 missing Muzzle.");

            bool foundPaint = false;
            bool foundMarkings = false;
            bool foundMotion = false;
            foreach (Node node in lod0.FindChildren("*", "MeshInstance3D", recursive: true, owned: false))
            {
                Mesh mesh = ((MeshInstance3D)node).Mesh;
                foundMotion |= node.Name.ToString().Contains("_Motion_", StringComparison.Ordinal);
                for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                {
                    Material mat = mesh.SurfaceGetMaterial(s);
                    if (mat.ResourceName.EndsWith("_Paint", StringComparison.Ordinal))
                    {
                        ShaderMaterial? shader = mat as ShaderMaterial;
                        Require(shader is not null, "M163 VADS paint must use weathering shader.");
                        float paintMetallic = shader!.GetShaderParameter("metallic_value").AsSingle();
                        Require(Mathf.IsEqualApprox(paintMetallic, 0f, 0.001f),
                            $"M163 VADS paint must be dielectric, got metallic_value={paintMetallic:F3}.");
                        foundPaint = true;
                    }
                    else if (mat.ResourceName.EndsWith("_Markings", StringComparison.Ordinal))
                    {
                        Require(mat is StandardMaterial3D { AlbedoTexture: not null }, "M163 VADS markings lost texture.");
                        foundMarkings = true;
                    }
                }
            }
            Require(foundPaint && foundMarkings && foundMotion, "M163 VADS LOD0 missing paint, markings, or running-gear motion.");

            // Verify UnitView GunPitch elevation, BarrelSpin rotation, and 8-round 20 mm Vulcan tracer burst
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            HeightMap map = AirDefensePlaygroundScenario.CreateHeightMap();
            UnitViewSet unitViews = new(parent, map, catalog);
            CombatEffects fx = new(map);
            parent.AddChild(fx);

            UnitView vadsView = new("m163_vads", "us", "anti_air");
            parent.AddChild(vadsView.Root);
            vadsView.UpdatePosition(new Vector3(100f, 4f, 100f));
            vadsView.SetGunPitch(0.55f);
            Require(vadsView.GunPitchNode is not null && MathF.Abs(vadsView.GunPitchNode!.Rotation.X - 0.55f) < 0.001f,
                "M163 VADS GunPitch node must elevate to +0.55 rad.");
            Require(vadsView.BarrelSpinNode is not null, "M163 VADS UnitView must expose BarrelSpinNode.");
            unitViews.Views[new EntityId(77)] = vadsView;

            ushort rotaryPresId = WeaponPresentation.MakeId(WeaponPresentationKind.RotaryAutocannon, 1);
            CombatEventObservation burst = new(
                EventId: 7701,
                ServerTick: 10,
                Kind: CombatEventKind.ShotFired,
                PresentationId: rotaryPresId,
                Origin: new NumericsVector3(100f, 6.5f, 100f),
                Target: new NumericsVector3(100f, 46.5f, 360f),
                ShooterUnitId: new EntityId(77),
                Result: HitResult.Penetrated);
            fx.ProcessEvents([burst], unitViews);
            vadsView.UpdateRecoil(0.05);
            Require(MathF.Abs(vadsView.BarrelSpinAngle) > 0.5f && MathF.Abs(vadsView.BarrelSpinNode!.Rotation.Z - vadsView.BarrelSpinAngle) < 0.001f,
                $"M163 VADS 6-barrel cluster must spin on RotaryAutocannon fire, got angle={vadsView.BarrelSpinAngle:F3}.");

            int activeTracers = 0;
            for (int i = 0; i < fx.Tracers.Length; i++)
            {
                if (fx.Tracers[i].Active) activeTracers++;
            }
            Require(activeTracers == 24, $"M163 VADS Vulcan burst must emit 24 rapid-fire 20 mm tracers, got {activeTracers}.");
            unitViews.Views.Remove(new EntityId(77));
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckChaparralVisualRigAndEnemyContact(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            VehicleVisual? visual = VehicleVisualCatalog.InstantiateVisual("m48_chaparral", "us", initialCameraSize: 30f);
            Require(visual is not null, "visuals.json failed to instantiate m48_chaparral.");
            parent.AddChild(visual!.Root);

            Require(visual.LodCount == 3, $"Expected 3 LODs for m48_chaparral, got {visual.LodCount}.");

            Node3D lod0 = visual.GetOrCreateLod(0);
            Require(lod0.FindChild("TurretYaw", recursive: true, owned: false) is Node3D, "M48 Chaparral LOD0 missing TurretYaw.");
            Require(lod0.FindChild("GunPitch", recursive: true, owned: false) is Node3D, "M48 Chaparral LOD0 missing GunPitch.");
            for (int t = 1; t <= 4; t++)
            {
                string name = $"Launch_0{t}";
                Require(lod0.FindChild(name, recursive: true, owned: false) is Node3D, $"M48 Chaparral LOD0 missing {name}.");
            }

            bool foundPaint = false;
            bool foundMarkings = false;
            bool foundMotion = false;
            foreach (Node node in lod0.FindChildren("*", "MeshInstance3D", recursive: true, owned: false))
            {
                Mesh mesh = ((MeshInstance3D)node).Mesh;
                bool motion = node.Name.ToString().Contains("_Motion_", StringComparison.Ordinal);
                foundMotion |= motion;
                for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                {
                    Material mat = mesh.SurfaceGetMaterial(s);
                    if (mat.ResourceName.EndsWith("_Paint", StringComparison.Ordinal))
                    {
                        ShaderMaterial? shader = mat as ShaderMaterial;
                        Require(shader is not null, "M48 Chaparral paint must use weathering shader.");
                        float paintMetallic = shader!.GetShaderParameter("metallic_value").AsSingle();
                        Require(Mathf.IsEqualApprox(paintMetallic, 0f, 0.001f),
                            $"M48 Chaparral paint must be dielectric (metallic_value=0), got {paintMetallic:F3}.");
                        foundPaint = true;
                    }
                    else if (mat.ResourceName.EndsWith("_TrackSteel", StringComparison.Ordinal) ||
                             mat.ResourceName.EndsWith("_DarkSteel", StringComparison.Ordinal))
                    {
                        ShaderMaterial? shader = mat as ShaderMaterial;
                        Require(shader is not null, $"M48 Chaparral {mat.ResourceName} must use weathering shader.");
                        float mVal = shader!.GetShaderParameter("metallic_value").AsSingle();
                        float rVal = shader.GetShaderParameter("roughness_value").AsSingle();
                        Require(mVal >= 0.70f && rVal <= 0.50f,
                            $"M48 Chaparral {mat.ResourceName} PBR mismatch: m={mVal:F2}, r={rVal:F2}.");
                    }
                    else if (mat.ResourceName.EndsWith("_Markings", StringComparison.Ordinal))
                    {
                        Require(mat is StandardMaterial3D { AlbedoTexture: not null }, "M48 Chaparral markings lost texture.");
                        foundMarkings = true;
                    }
                }
            }
            Require(foundPaint && foundMarkings && foundMotion, "M48 Chaparral LOD0 missing paint, markings, or running-gear motion.");

            // Verify US hostile anti-air contact resolves to Chaparral and exposes launch rail transforms
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort chapDef = catalog.RequireDefinitionIndex("m48_chaparral");
            ContactView contactView = new(() => "us", type => type < catalog.Units.Length ? catalog.Units[type].Id : null);
            parent.AddChild(contactView.Root);

            ContactObservation obs = new(
                new ContactId(56),
                ContactState.Current,
                ContactClassification.AntiAir,
                chapDef,
                new NumericsVector2(980f, 1410f),
                LastSeenTick: 20,
                TurretYaw: -0.35f,
                HullHeading: 0f,
                GunPitchRad: 0.55f);

            contactView.Update(obs, groundY: 4f, isSelected: false);
            Require(contactView.HasEnemyModel, "M48 Chaparral enemy contact must render a 3D model.");
            Require(contactView.CurrentModelClassification == ContactClassification.AntiAir,
                $"Expected AntiAir classification, got {contactView.CurrentModelClassification}.");
            Require(contactView.TryGetNextLaunchTubeTransform(out _), "M48 Chaparral enemy contact must expose missile launch rail anchors.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckStrela10VisualAndRig(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            VehicleVisual? visual = VehicleVisualCatalog.InstantiateVisual("strela10", "soviet", initialCameraSize: 30f);
            Require(visual is not null, "visuals.json failed to instantiate strela10.");
            parent.AddChild(visual!.Root);

            Require(visual.LodCount == 3, $"Expected 3 LODs for strela10, got {visual.LodCount}.");

            Node3D lod0 = visual.GetOrCreateLod(0);
            Require(lod0.FindChild("TurretYaw", recursive: true, owned: false) is Node3D, "Strela-10 LOD0 missing TurretYaw.");
            Require(lod0.FindChild("GunPitch", recursive: true, owned: false) is Node3D, "Strela-10 LOD0 missing GunPitch.");
            for (int t = 1; t <= 4; t++)
            {
                string name = $"Launch_0{t}";
                Require(lod0.FindChild(name, recursive: true, owned: false) is Node3D, $"Strela-10 LOD0 missing {name}.");
            }
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckGuidedMissileFlareAndAirburstEffects(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            HeightMap map = new(65, 65, 16f, 0.01f, new ushort[65 * 65]);
            CombatEffects effects = new(map);
            parent.AddChild(effects);

            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            UnitViewSet views = new(parent, map, catalog, () => "us");

            // 1. Verify procedural audio streams for SAM, flares, and airburst
            Require(effects.SamLaunchVariants.Length == CombatEffects.SamLaunchVariantCount, "Missing SAM launch audio variants.");
            Require(effects.FlarePopVariants.Length == CombatEffects.FlarePopVariantCount, "Missing flare pop audio variants.");
            Require(effects.AirburstVariants.Length == CombatEffects.AirburstVariantCount, "Missing airburst audio variants.");
            for (int i = 0; i < CombatEffects.SamLaunchVariantCount; i++)
                Require(effects.SamLaunchVariants[i].Data.Length > 0, "Empty SAM launch audio data.");
            for (int i = 0; i < CombatEffects.FlarePopVariantCount; i++)
                Require(effects.FlarePopVariants[i].Data.Length > 0, "Empty flare pop audio data.");
            for (int i = 0; i < CombatEffects.AirburstVariantCount; i++)
                Require(effects.AirburstVariants[i].Data.Length > 0, "Empty airburst audio data.");

            // 2. Sync active replicated guided missiles from ClientReplica
            ClientReplica replica = new();
            byte[] buf = new byte[WireProtocol.MaxMessageSize];
            GuidedMissileObservation m1 = new(11, SamPresentationId, new NumericsVector3(400f, 35f, 800f), new NumericsVector3(0f, 15f, -140f), GuidedMissileFlags.MotorBurning);
            int written = WireProtocol.WriteSnapshot(buf, 1, 10, default, default, default, default, default, default, [m1]);
            Require(replica.TryApply(buf.AsSpan(0, written)), "Failed to apply guided missile snapshot.");

            effects.SyncGuidedMissiles(replica, 10.0, 0.05f);
            Require(effects.ActiveGuidedMissilesCount == 1, $"Expected 1 active guided missile, got {effects.ActiveGuidedMissilesCount}.");

            // 3. Process launch, flare burst, and airburst events
            CombatEventObservation launchEv = new(1001, 10, CombatEventKind.MissileLaunched, SamPresentationId, new NumericsVector3(400f, 5f, 950f), new NumericsVector3(400f, 55f, 500f));
            CombatEventObservation flareEv = new(1002, 11, CombatEventKind.FlaresDeployed, catalog.RequireDefinitionIndex("ch47d"), new NumericsVector3(400f, 55f, 500f), new NumericsVector3(35f, 0f, 0f));
            CombatEventObservation detEv = new(1003, 12, CombatEventKind.MissileDetonated, SamPresentationId, new NumericsVector3(400f, 55f, 510f), new NumericsVector3(400f, 55f, 500f), default, HitResult.Miss);

            effects.ProcessEvents([launchEv, flareEv, detEv], views, currentTick: 12);
            Require(effects.ActiveFlaresCount == FlareBallistics.FlaresPerBurst, $"Expected {FlareBallistics.FlaresPerBurst} active/queued flare decoys after salvo, got {effects.ActiveFlaresCount}.");

            effects.Update(0.25);
            effects.Clear();
            Require(effects.ActiveGuidedMissilesCount == 0, "Clear() must reset guided missiles.");
            Require(effects.ActiveFlaresCount == 0, "Clear() must reset flares.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckFlareContextPanelAndSelectionCard(Node3D scene)
    {
        Control parent = new();
        scene.AddChild(parent);
        try
        {
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort ch47Def = catalog.RequireDefinitionIndex("ch47d");

            ContextActionPanel panel = new(catalog);
            SelectionCard card = new(catalog);
            parent.AddChild(panel);
            parent.AddChild(card);

            ClientReplica replica = new();
            byte[] buf = new byte[WireProtocol.MaxMessageSize];
            EntityId heliId = new(1);
            OwnUnitObservation heliObs = new(
                heliId,
                ch47Def,
                new NumericsVector2(500f, 500f),
                0,
                Health: 160,
                Ammunition: 1200,
                Altitude: 55f,
                FlightPhase: FlightPhase.Airborne,
                AltitudeBand: AltitudeBand.High,
                HasFlightCapability: true,
                FlareCharges: 8,
                FlareCooldownTicks: 0,
                CountermeasureFlags: CountermeasureFlags.HasFlares | CountermeasureFlags.AutoFlares | CountermeasureFlags.MissileWarning);

            int written = WireProtocol.WriteSnapshot(buf, 1, 20, [heliObs]);
            Require(replica.TryApply(buf.AsSpan(0, written)), "Failed to apply helicopter flare snapshot.");

            HashSet<EntityId> sel = [heliId];
            panel.UpdateContext(sel, replica);
            Require(panel.FlareButton.Visible, "FLARES button must be visible for CH-47D.");
            Require(!panel.FlareButton.Disabled, "FLARES button must be enabled when airborne with charges.");
            Require(panel.FlareButton.Text.Contains("FLARES [G]", StringComparison.Ordinal),
                $"Unexpected flare button text: '{panel.FlareButton.Text}'.");
            Require(panel.AutoFlareButton.Visible && panel.AutoFlareButton.Text == "AUTO: ON",
                $"Unexpected auto-flare button state: visible={panel.AutoFlareButton.Visible}, text='{panel.AutoFlareButton.Text}'.");

            card.UpdateSingleOwnUnit(heliObs);
            Require(card.Line1Text.Contains("MISSILE WARNING", StringComparison.Ordinal),
                $"SelectionCard should show MISSILE WARNING when flagged, got '{card.Line1Text}'.");

            ushort mi8Def = catalog.RequireDefinitionIndex("mi8mt");
            OwnUnitObservation mi8Obs = new(
                new EntityId(2),
                mi8Def,
                new NumericsVector2(520f, 520f),
                0,
                Health: 150,
                Ammunition: 1000,
                Altitude: 45f,
                FlightPhase: FlightPhase.Airborne,
                AltitudeBand: AltitudeBand.Low,
                HasFlightCapability: true,
                FlareCharges: 8);
            card.UpdateSingleOwnUnit(mi8Obs);
            Require(!card.Line2Text.Contains("mg_7_62mm_pkt", StringComparison.Ordinal),
                $"SelectionCard must format Mi-8MT weapon id cleanly, got '{card.Line2Text}'.");
            Require(card.Line2Text.Contains("PKT", StringComparison.Ordinal),
                $"SelectionCard should show PKT Door Gun for Mi-8MT, got '{card.Line2Text}'.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckChaparralRailMissileDepletion(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitView view = new(
                unitId: "m48_chaparral",
                faction: "us",
                classification: "anti_air",
                initialCameraSize: 30f);
            parent.AddChild(view.Root);

            Require(view.RailMissileCount == 4, $"M48 Chaparral LOD0 must expose 4 rail missiles, got {view.RailMissileCount}.");
            Require(view.VisibleRailMissileCount == 4, $"M48 Chaparral should start with 4 visible missiles, got {view.VisibleRailMissileCount}.");

            view.UpdateAmmunition(12);
            Require(view.VisibleRailMissileCount == 4, $"Ammo 12 (full 4-rail rack) should show 4 missiles, got {view.VisibleRailMissileCount}.");

            view.UpdateAmmunition(11);
            Require(view.VisibleRailMissileCount == 3, $"Ammo 11 (1 fired) should show 3 missiles, got {view.VisibleRailMissileCount}.");

            view.UpdateAmmunition(10);
            Require(view.VisibleRailMissileCount == 2, $"Ammo 10 (2 fired) should show 2 missiles, got {view.VisibleRailMissileCount}.");

            view.UpdateAmmunition(9);
            Require(view.VisibleRailMissileCount == 1, $"Ammo 9 (3 fired) should show 1 missile, got {view.VisibleRailMissileCount}.");

            view.UpdateAmmunition(8);
            Require(view.VisibleRailMissileCount == 4, $"Ammo 8 (reloaded ready rack) should show 4 missiles, got {view.VisibleRailMissileCount}.");

            view.UpdateAmmunition(0);
            Require(view.VisibleRailMissileCount == 0, $"Ammo 0 (empty) should show 0 missiles, got {view.VisibleRailMissileCount}.");

            // Switching to LOD1 must preserve expended rail count
            view.UpdateAmmunition(10);
            view.UpdateLod(120f);
            Require(view.RailMissileCount == 4, $"M48 Chaparral LOD1 must also expose 4 rail missiles, got {view.RailMissileCount}.");
            Require(view.VisibleRailMissileCount == 2, $"M48 Chaparral LOD1 must preserve 2 visible missiles at ammo=10, got {view.VisibleRailMissileCount}.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void CheckStrela10EnemyContactPresentation(Node3D scene)
    {
        Node3D parent = new();
        scene.AddChild(parent);
        try
        {
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort strelaDef = catalog.RequireDefinitionIndex("strela10");
            ContactView contactView = new(() => "soviet", type => type < catalog.Units.Length ? catalog.Units[type].Id : null);
            parent.AddChild(contactView.Root);

            ContactObservation obs = new(
                new ContactId(55),
                ContactState.Current,
                ContactClassification.AntiAir,
                strelaDef,
                new NumericsVector2(960f, 1410f),
                LastSeenTick: 20,
                TurretYaw: 0.4f,
                HullHeading: 0f,
                GunPitchRad: 0.65f);

            contactView.Update(obs, groundY: 4f, isSelected: false);
            Require(contactView.HasEnemyModel, "Strela-10 enemy contact must render a 3D model.");
            Require(contactView.CurrentModelClassification == ContactClassification.AntiAir,
                $"Expected AntiAir classification, got {contactView.CurrentModelClassification}.");
            Require(contactView.TryGetNextLaunchTubeTransform(out _), "Strela-10 enemy contact must expose canister launch tubes.");
        }
        finally
        {
            parent.QueueFree();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"AirDefenseRegressionTests failed: {message}");
    }
}
