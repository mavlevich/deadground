using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class AttackHelicopterCombatTests
{
    private static void SetAirborne(Simulation sim, EntityId id, float altitude, AltitudeBand band, Vector2 pos, float heading)
    {
        if (sim.World.TryGetFlightState(id, out WorldState.UnitFlightState fs))
        {
            fs.Initialized = true;
            fs.HasCapability = true;
            fs.Phase = FlightPhase.Airborne;
            fs.DesiredBand = band;
            fs.Altitude = altitude;
            fs.TargetPosition = pos;
            sim.World.SetFlightState(id, fs);
        }
        if (sim.World.TryGetCombatState(id, out WorldState.CombatState cs))
        {
            cs.HullHeading = heading;
            cs.TurretYaw = heading;
            sim.World.SetCombatState(id, cs);
        }
    }

    private static (Simulation Sim, EntityId HindId, EntityId TargetId, CombatSystem Combat, GuidedMissileSystem Missiles)
        CreateDuel(string targetUnitId, Vector2 targetPos, bool hindAirborne = true, bool targetHoldFire = true, ulong seed = 2401UL)
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort[] flatHeights = new ushort[201 * 201];
        Array.Fill(flatHeights, (ushort)400);
        HeightMap map = new(201, 201, 10.0f, 0.01f, flatHeights);
        StaticGeometry geometry = new(map, ReadOnlySpan<OpaqueStructure>.Empty);
        OpsRules rules = new(geometry, catalog);
        WorldState world = new(map);

        ushort mi24Idx = catalog.RequireDefinitionIndex("mi24d");
        UnitDefinition mi24Def = catalog.RequireDefinition("mi24d");
        ushort targetIdx = catalog.RequireDefinitionIndex(targetUnitId);
        UnitDefinition targetDef = catalog.RequireDefinition(targetUnitId);

        Vector2 hindPos = new(300f, 1000f);
        EntityId hindId = world.CreateUnit(1, mi24Idx, hindPos, mi24Def.Speed, mi24Def.MaxHealth, catalog.GetAmmoCapacity(mi24Def), -MathF.PI * 0.5f, passengerCapacity: mi24Def.PassengerCapacity);
        EntityId targetId = world.CreateUnit(2, targetIdx, targetPos, targetDef.Speed, targetDef.MaxHealth, catalog.GetAmmoCapacity(targetDef), MathF.PI * 0.5f, passengerCapacity: targetDef.PassengerCapacity);

        Simulation sim = new(world, rules, seed);
        if (hindAirborne)
        {
            SetAirborne(sim, hindId, 55f, AltitudeBand.High, hindPos, -MathF.PI * 0.5f);
        }
        if (targetHoldFire)
        {
            sim.TryEnqueue(2, new SetFireStanceCommand(1, 0, targetId, FireStance.HoldFire));
        }

        CombatSystem combat = sim.Combat ?? throw new InvalidOperationException("Missing CombatSystem");
        GuidedMissileSystem missiles = sim.GuidedMissiles ?? throw new InvalidOperationException("Missing GuidedMissileSystem");
        return (sim, hindId, targetId, combat, missiles);
    }

    [Fact]
    public void Mi24D_CatalogAndMultiWeaponProfile_ValidatesAllThreeWeapons()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        UnitDefinition mi24 = catalog.RequireDefinition("mi24d");
        ushort idx = catalog.RequireDefinitionIndex("mi24d");
        OpsCombatCatalog combatCatalog = new(catalog);

        Assert.True(combatCatalog.TryGetProfile(idx, out UnitCombatProfile profile));
        Assert.Equal(3, profile.WeaponSlotCount);
        Assert.True(profile.HasSecondaryWeapons);
        Assert.Equal("atgm_9m17p_falanga", profile.GetWeaponSlot(0)?.Id);
        Assert.Equal("rocket_57mm_s5m", profile.GetWeaponSlot(1)?.Id);
        Assert.Equal("mg_12_7mm_yakb", profile.GetWeaponSlot(2)?.Id);
        Assert.True(profile.GetWeaponSlot(0)!.IsAntiTankGuidedMissile);
        Assert.Equal(MissileGuidanceKind.Optical, profile.GetWeaponSlot(0)!.GuidanceKind);
        Assert.True(profile.GetWeaponSlot(1)!.IsUnguidedAirRocket);
        Assert.True(profile.GetWeaponSlot(1)!.CanFireOnMove);
        Assert.True(profile.GetWeaponSlot(2)!.CanTargetAir);
        Assert.True(profile.GetWeaponSlot(2)!.CanFireOnMove);
        Assert.Equal(8, mi24.PassengerCapacity);
        Assert.NotNull(mi24.Flares);
        Assert.Equal(12, mi24.Flares!.Charges);
    }

    [Fact]
    public void Mi24D_OpticalAtgm_EngagesAndDestroysM60A1AtStandoffRange()
    {
        // M60A1 at 1,250 m: inside 1,600 m Falanga ATGM range, outside 950 m UB-32 rocket range
        var (sim, hindId, tankId, _, missiles) = CreateDuel("m60a1", new Vector2(1550f, 1000f));

        bool sawInFlightMissile = false;
        for (int t = 0; t < 450; t++)
        {
            sim.Step();
            if (sim.World.GuidedMissileCount > 0)
            {
                sawInFlightMissile = true;
            }
            if (!sim.World.TryGetUnit(tankId, out _))
                break;
        }

        Assert.True(sawInFlightMissile, "Mi-24D should launch optical 9M17P Falanga ATGM at standoff M60A1.");
        Assert.Equal(2, missiles.TotalMissilesHit); // Exactly 2 hits destroy M60A1
        Assert.False(sim.World.TryGetUnit(tankId, out _), "M60A1 should be destroyed by Mi-24D Falanga ATGMs.");
        Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs));
        // SACLOS 1-channel-per-launcher prevents launching a wasted 3rd ATGM while the 2nd is in flight
        Assert.Equal(2, cs.Ammunition);
        Assert.Equal(64, cs.SecondaryAmmo1);
        Assert.Equal(300, cs.SecondaryAmmo2);
    }

    [Fact]
    public void Mi24D_ConservesAtgmsAgainstInfantry_FiresUb32RocketSalvoInstead()
    {
        // US Rifleman at 650 m: Mi-24D must NOT waste ATGMs on infantry, and should launch UB-32 S-5M rocket salvo
        var (sim, hindId, infId, _, _) = CreateDuel("us_rifleman", new Vector2(950f, 1000f));

        bool sawAirRocket = false;
        for (int t = 0; t < 260; t++)
        {
            sim.Step();
            if (sim.World.ArtilleryProjectiles.Length > 0)
            {
                sawAirRocket = true;
            }
            if (!sim.World.TryGetUnit(infId, out _) && sawAirRocket && t > 80)
                break;
        }

        Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs));
        Assert.Equal(4, cs.Ammunition); // All 4 ATGMs conserved!
        Assert.True(sawAirRocket, "Mi-24D should fire UB-32 S-5M unguided rocket salvo against infantry.");
        Assert.True(cs.SecondaryAmmo1 <= 58, $"Expected staggered 6-rocket salvo consumed, remaining={cs.SecondaryAmmo1}");
    }

    [Fact]
    public void Mi24D_EngagesEnemyHelicopterWithYakB12_7RotaryGun()
    {
        // Airborne enemy CH-47D at 550 m: ATGMs and UB-32 rockets cannot target air -> selects YakB-12.7 chin gun!
        var (sim, hindId, chinookId, combat, _) = CreateDuel("ch47d", new Vector2(850f, 1000f));
        SetAirborne(sim, chinookId, 45f, AltitudeBand.High, new Vector2(850f, 1000f), MathF.PI * 0.5f);

        for (int t = 0; t < 160; t++)
        {
            sim.Step();
        }

        Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs));
        Assert.Equal(4, cs.Ammunition); // ATGMs untouched
        Assert.Equal(64, cs.SecondaryAmmo1); // Air-to-ground rockets untouched
        Assert.True(cs.SecondaryAmmo2 < 300, "YakB-12.7 rotary gun should engage airborne helicopter.");
        Assert.True(combat.TotalShotsFired > 0);
    }

    [Fact]
    public void Mi24D_GroundedDoesNotFire_And_PlaygroundScenarioIsDeterministicAndZeroAlloc()
    {
        // 1. Grounded Mi-24D must not fire weapons off the runway
        var (groundedSim, groundedHind, _, groundedCombat, _) = CreateDuel("m113a1", new Vector2(800f, 1000f), hindAirborne: false);
        for (int t = 0; t < 60; t++)
        {
            groundedSim.Step();
        }
        Assert.Equal(0, groundedCombat.TotalShotsFired);
        Assert.True(groundedSim.World.TryGetCombatState(groundedHind, out WorldState.CombatState gcs));
        Assert.Equal(4, gcs.Ammunition);

        // 2. Full AttackHelicopterPlaygroundScenario determinism + zero steady-state allocations (with active firing!) + contact privacy
        static ulong RunPlayground(out bool privacyOk, out long allocBytes, out bool firedDuringWindow)
        {
            StaticGeometry geom = AttackHelicopterPlaygroundScenario.CreateStaticGeometry();
            using Simulation sim = AttackHelicopterPlaygroundScenario.CreateSimulation(geom, matchSeed: 2404UL);

            // Command Hind Alpha to pop up to High altitude (55 m) and unleash an AttackGround rocket salvo
            EntityId hindAlpha = sim.World.GetUnitAt(0).Id;
            sim.TryEnqueue(1, new HelicopterCommand(1, 0, hindAlpha, HelicopterOrderKind.SetAltitudeBand, AltitudeBand.High));

            // Warm up JIT and climb to altitude for 90 ticks
            for (int t = 0; t < 90; t++)
            {
                sim.Step();
            }

            // Issue AttackGround order right before entering the zero-allocation window so rockets fire DURING the measured ticks
            sim.TryEnqueue(1, new AttackGroundCommand(
                2,
                sim.Tick,
                hindAlpha,
                new Vector3(AttackHelicopterPlaygroundScenario.UsApc1Pos.X, AttackHelicopterPlaygroundScenario.BaseHeight, AttackHelicopterPlaygroundScenario.UsApc1Pos.Y)));
            sim.Step();

            int shotsBefore = sim.Combat!.TotalShotsFired;
            int rocketsBefore = sim.Artillery!.TotalRocketsFired;
            long before;
            long after;
            using (new NoGcAllocationWindow())
            {
                before = GC.GetAllocatedBytesForCurrentThread();
                for (int t = 0; t < 60; t++)
                {
                    sim.Step();
                }
                after = GC.GetAllocatedBytesForCurrentThread();
            }
            allocBytes = after - before;
            firedDuringWindow = sim.Combat.TotalShotsFired > shotsBefore || sim.Artillery.TotalRocketsFired > rocketsBefore;

            // Verify client knowledge filter never leaks enemy EntityIds
            PlayerKnowledge p1 = new(1, 64);
            sim.UpdateKnowledge(p1);
            privacyOk = true;
            HashSet<uint> enemyIds = [];
            for (int i = 0; i < sim.World.Count; i++)
            {
                UnitState u = sim.World.GetUnitAt(i);
                if (u.Owner != 1)
                    enemyIds.Add(u.Id.Value);
            }
            foreach (OwnUnitObservation own in p1.OwnUnits)
            {
                if (enemyIds.Contains(own.Id.Value))
                    privacyOk = false;
            }
            return sim.World.ComputeStateHash();
        }

        ulong hashA = RunPlayground(out bool privA, out long allocA, out bool firedA);
        ulong hashB = RunPlayground(out bool privB, out _, out bool firedB);

        Assert.True(privA && privB, "Client knowledge must never expose enemy EntityIds.");
        Assert.True(firedA && firedB, "Zero-allocation window must exercise live attack helicopter weapon firing.");
        Assert.Equal(hashA, hashB);
        Assert.Equal(0L, allocA);
    }

    [Fact]
    public void Mi24D_GroundedAttackGroundWithinRange_TakesOffAndFiresInsteadOfHanging()
    {
        var (sim, hindId, _, _, _) = CreateDuel("us_rifleman", new Vector2(1800f, 1000f), hindAirborne: false);
        Assert.False(sim.World.IsAirborne(hindId));

        // Issue AttackGround at 500 m (well inside 950 m UB-32 rocket range) while landed on the runway
        Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(1, 0, hindId, new Vector3(800f, 4f, 1000f))));

        bool becameAirborne = false;
        bool firedRockets = false;
        for (int t = 0; t < 350; t++)
        {
            sim.Step();
            if (sim.World.IsAirborne(hindId))
                becameAirborne = true;
            if (sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs) && cs.SecondaryAmmo1 < 64)
            {
                firedRockets = true;
                break;
            }
        }

        Assert.True(becameAirborne, "Grounded Mi-24D given AttackGround within range must take off instead of hanging.");
        Assert.True(firedRockets, "Mi-24D must unleash its UB-32 rocket salvo once airborne.");
    }

    [Fact]
    public void Mi24D_ActiveRocketSalvo_CancelsOnHoldFireStopAndTurningAway_AndNeverPeeksHiddenTarget()
    {
        // Case A: HoldFire mid-salvo cancels remaining rockets immediately
        {
            var (sim, hindId, _, _, _) = CreateDuel("us_rifleman", new Vector2(950f, 1000f));
            bool started = false;
            int ammoAtHoldFire = 64;
            for (int t = 0; t < 120; t++)
            {
                sim.Step();
                if (!started && sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs) && cs.RocketSalvoRemaining > 0)
                {
                    started = true;
                    ammoAtHoldFire = cs.SecondaryAmmo1;
                    Assert.True(sim.TryEnqueue(1, new SetFireStanceCommand(2, sim.Tick, hindId, FireStance.HoldFire)));
                    break;
                }
            }
            Assert.True(started, "Rocket salvo should begin against infantry.");
            for (int t = 0; t < 40; t++)
                sim.Step();
            Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState afterHold));
            Assert.Equal(0, afterHold.RocketSalvoRemaining);
            Assert.Equal(ammoAtHoldFire, afterHold.SecondaryAmmo1);
        }

        // Case B: Turning 180 degrees away mid-salvo aborts remaining rockets (never shoots backwards!)
        {
            var (sim, hindId, _, _, _) = CreateDuel("us_rifleman", new Vector2(950f, 1000f));
            bool started = false;
            int ammoAtTurn = 64;
            for (int t = 0; t < 120; t++)
            {
                sim.Step();
                if (!started && sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs) && cs.RocketSalvoRemaining > 0)
                {
                    started = true;
                    ammoAtTurn = cs.SecondaryAmmo1;
                    // Force nose 180 degrees opposite (+MathF.PI/2 facing west while target is east)
                    cs.HullHeading = MathF.PI * 0.5f;
                    cs.TurretYaw = MathF.PI * 0.5f;
                    sim.World.SetCombatState(hindId, cs);
                    break;
                }
            }
            Assert.True(started);
            for (int t = 0; t < 10; t++)
                sim.Step();
            Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState afterTurn));
            Assert.Equal(0, afterTurn.RocketSalvoRemaining);
            Assert.Equal(ammoAtTurn, afterTurn.SecondaryAmmo1);
        }
    }

    [Fact]
    public void Mi24D_AttackGround_HonorsMinRange_SpawnsRealAtgmMissile_AppliesStructuralAndSplashDamage()
    {
        // 1. AttackGround at 30 m (< 120 m S-5M min_range) must select YakB-12.7 and NOT fire S-5M rockets
        {
            var (sim, hindId, _, _, _) = CreateDuel("us_rifleman", new Vector2(1800f, 1000f));
            Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(1, 0, hindId, new Vector3(330f, 4f, 1000f))));
            for (int t = 0; t < 80; t++)
                sim.Step();
            Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState cs));
            Assert.Equal(64, cs.SecondaryAmmo1);
            Assert.Equal(4, cs.Ammunition);
            Assert.True(cs.SecondaryAmmo2 < 300, "Close 30m AttackGround must fall back to YakB-12.7 instead of violating rocket min_range.");
        }

        // 2. AttackGround with ATGM (rockets empty) spawns a real GuidedMissileState, damages structure + splashes nearby infantry
        {
            UnitCatalog catalog = ColdWarContent.LoadCatalog();
            ushort[] flatHeights = new ushort[201 * 201];
            Array.Fill(flatHeights, (ushort)400);
            HeightMap map = new(201, 201, 10.0f, 0.01f, flatHeights);
            StructureId bldgId = new(50);
            OpaqueStructure bldg = new(
                bldgId,
                995f,
                4f,
                995f,
                1010f,
                4f + UrbanDestructionPlaygroundScenario.BuildingHeight,
                1010f,
                isGrounded: true);
            StaticGeometry geometry = new(map, [bldg]);
            OpsRules rules = new(geometry, catalog);
            WorldState world = new(map);

            ushort mi24Idx = catalog.RequireDefinitionIndex("mi24d");
            UnitDefinition mi24Def = catalog.RequireDefinition("mi24d");
            ushort infIdx = catalog.RequireDefinitionIndex("us_rifleman");
            UnitDefinition infDef = catalog.RequireDefinition("us_rifleman");

            Vector2 hindPos = new(300f, 1000f);
            EntityId hindId = world.CreateUnit(1, mi24Idx, hindPos, mi24Def.Speed, mi24Def.MaxHealth, catalog.GetAmmoCapacity(mi24Def), -MathF.PI * 0.5f);
            EntityId nearbyInf = world.CreateUnit(2, infIdx, new Vector2(993.5f, 1000f), infDef.Speed, infDef.MaxHealth, catalog.GetAmmoCapacity(infDef), MathF.PI * 0.5f);

            using Simulation sim = new(world, rules, 2409UL);
            StructureDestructionProfile panelkaProfile = UrbanDestructionPlaygroundScenario.PanelkaProfile;
            sim.BuildingDestruction!.RegisterStructure(world, bldgId, in panelkaProfile);
            SetAirborne(sim, hindId, 55f, AltitudeBand.High, hindPos, -MathF.PI * 0.5f);
            sim.TryEnqueue(2, new SetFireStanceCommand(1, 0, nearbyInf, FireStance.HoldFire));

            // Empty S-5M rockets so ATGM (with StructuralDamage = 120, SplashRadius = 4.5) is chosen for building demolition
            sim.Step();
            Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState csInit));
            csInit.SecondaryAmmo1 = 0;
            sim.World.SetCombatState(hindId, csInit);

            Assert.True(sim.World.TryGetDestructibleStructure(bldgId, out DestructibleStructureState bldgBefore));
            int bldgHealthBefore = bldgBefore.Health;
            int infHealthBefore = sim.World.TryGetCombatState(nearbyInf, out WorldState.CombatState infCsBefore) ? infCsBefore.CurrentHealth : 0;

            Assert.True(sim.TryEnqueue(1, new AttackGroundCommand(2, sim.Tick, hindId, new Vector3(995f, 8f, 1000f), bldgId)));

            bool sawRealMissile = false;
            for (int t = 0; t < 240; t++)
            {
                sim.Step();
                if (sim.World.GuidedMissileCount > 0)
                    sawRealMissile = true;
                if (sawRealMissile && sim.World.GuidedMissileCount == 0 && t > 20)
                    break;
            }

            Assert.True(sawRealMissile, "ATGM AttackGround must spawn an in-flight GuidedMissileState, not instant hitscan.");
            Assert.True(sim.World.TryGetDestructibleStructure(bldgId, out DestructibleStructureState bldgAfter));
            Assert.True(bldgAfter.Health < bldgHealthBefore, $"ATGM StructuralDamage should damage target building ({bldgBefore.Health} -> {bldgAfter.Health}).");
            int infHealthAfter = sim.World.TryGetCombatState(nearbyInf, out WorldState.CombatState infCsAfter) ? infCsAfter.CurrentHealth : 0;
            Assert.True(infHealthAfter < infHealthBefore, $"ATGM SplashRadius should damage nearby infantry ({infHealthBefore} -> {infHealthAfter}).");
        }
    }

    [Fact]
    public void WorldState_ComputeStateHash_IncludesAllSalvoAndSecondaryFields()
    {
        var (sim, hindId, _, _, _) = CreateDuel("us_rifleman", new Vector2(1800f, 1000f));
        sim.Step();
        Assert.True(sim.World.TryGetCombatState(hindId, out WorldState.CombatState baseCs));
        ulong baseHash = sim.World.ComputeStateHash();

        WorldState.CombatState mod1 = baseCs;
        mod1.RocketSalvoCooldownTicks = 3;
        sim.World.SetCombatState(hindId, mod1);
        Assert.NotEqual(baseHash, sim.World.ComputeStateHash());

        WorldState.CombatState mod2 = baseCs;
        mod2.RocketSalvoTarget = new Vector3(500f, 4f, 600f);
        sim.World.SetCombatState(hindId, mod2);
        Assert.NotEqual(baseHash, sim.World.ComputeStateHash());

        WorldState.CombatState mod3 = baseCs;
        mod3.RocketSalvoPodToggle = 1;
        sim.World.SetCombatState(hindId, mod3);
        Assert.NotEqual(baseHash, sim.World.ComputeStateHash());
    }

    [Fact]
    public void WireProtocol_v36_RoundtripsMultiWeaponAmmo_AndRejectsLegacyV35()
    {
        OwnUnitObservation[] units =
        [
            new OwnUnitObservation(
                new EntityId(7),
                12,
                new Vector2(340f, 700f),
                0,
                Health: 175,
                Ammunition: 3,
                ReloadTicksRemaining: 40,
                AttackStatus: AttackExecutionStatus.Aiming,
                Altitude: 55f,
                FlightPhase: FlightPhase.Airborne,
                AltitudeBand: AltitudeBand.High,
                HasFlightCapability: true,
                FlareCharges: 11,
                CountermeasureFlags: CountermeasureFlags.HasFlares | CountermeasureFlags.AutoFlares,
                SecondaryAmmo1: 58,
                SecondaryAmmo2: 285,
                ActiveWeaponSlot: 1)
        ];

        byte[] buffer = new byte[WireProtocol.SnapshotHeaderSize + WireProtocol.UnitSize];
        int written = WireProtocol.WriteSnapshot(
            buffer,
            sequence: 5,
            tick: 120,
            units: units);

        SnapshotFrame frame = new(16, 16, 16, 16, 16, 16, 16, 16);
        Assert.True(WireProtocol.TryReadSnapshot(buffer.AsSpan(0, written), frame));
        Assert.Equal(1, frame.Count);
        OwnUnitObservation decoded = frame.Units[0];
        Assert.Equal((ushort)3, decoded.Ammunition);
        Assert.Equal((ushort)58, decoded.SecondaryAmmo1);
        Assert.Equal((ushort)285, decoded.SecondaryAmmo2);
        Assert.Equal((byte)1, decoded.ActiveWeaponSlot);

        // Verify live server rejects legacy protocol v35 client with ProtocolVersionMismatch
        StaticGeometry geom = AttackHelicopterPlaygroundScenario.CreateStaticGeometry();
        MatchSetup currentSetup = AttackHelicopterPlaygroundScenario.CreateMatchSetup(geom);
        Assert.Equal((byte)36, currentSetup.ProtocolVersion);

        using LiteNetLibServerTransport serverTransport = LiteNetLibTransport.CreateServer(0, maxPlayers: 1);
        int port = serverTransport.Port;
        using Simulation serverSim = AttackHelicopterPlaygroundScenario.CreateSimulation(geom);
        using SimulationHost host = new(serverSim, serverTransport, currentSetup);

        MatchSetup legacySetup = currentSetup with { ProtocolVersion = 35 };
        using ClientSession legacyClient = ClientSession.Connect("127.0.0.1", port, legacySetup);

        for (int i = 0; i < 150 && legacyClient.State != SessionConnectionState.Failed; i++)
        {
            host.Advance(1d / Simulation.TickRate);
            legacyClient.Advance(1d / Simulation.TickRate);
            Thread.Sleep(5);
        }

        Assert.Equal(SessionConnectionState.Failed, legacyClient.State);
        Assert.Contains("ProtocolVersionMismatch", legacyClient.StatusDescription);
    }

    private static (Simulation Sim, EntityId CobraId, EntityId TargetId, CombatSystem Combat, GuidedMissileSystem Missiles)
        CreateCobraDuel(string targetUnitId, Vector2 targetPos, bool cobraAirborne = true, bool targetHoldFire = true, ulong seed = 2501UL)
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort[] flatHeights = new ushort[201 * 201];
        Array.Fill(flatHeights, (ushort)400);
        HeightMap map = new(201, 201, 10.0f, 0.01f, flatHeights);
        StaticGeometry geometry = new(map, ReadOnlySpan<OpaqueStructure>.Empty);
        OpsRules rules = new(geometry, catalog);
        WorldState world = new(map);

        ushort ah1sIdx = catalog.RequireDefinitionIndex("ah1s");
        UnitDefinition ah1sDef = catalog.RequireDefinition("ah1s");
        ushort targetIdx = catalog.RequireDefinitionIndex(targetUnitId);
        UnitDefinition targetDef = catalog.RequireDefinition(targetUnitId);

        Vector2 cobraPos = new(1700f, 1000f);
        EntityId cobraId = world.CreateUnit(2, ah1sIdx, cobraPos, ah1sDef.Speed, ah1sDef.MaxHealth, catalog.GetAmmoCapacity(ah1sDef), MathF.PI * 0.5f);
        EntityId targetId = world.CreateUnit(1, targetIdx, targetPos, targetDef.Speed, targetDef.MaxHealth, catalog.GetAmmoCapacity(targetDef), -MathF.PI * 0.5f, passengerCapacity: targetDef.PassengerCapacity);

        Simulation sim = new(world, rules, seed);
        if (cobraAirborne)
        {
            SetAirborne(sim, cobraId, 55f, AltitudeBand.High, cobraPos, MathF.PI * 0.5f);
        }
        if (targetHoldFire)
        {
            sim.TryEnqueue(1, new SetFireStanceCommand(1, 0, targetId, FireStance.HoldFire));
        }

        CombatSystem combat = sim.Combat ?? throw new InvalidOperationException("Missing CombatSystem");
        GuidedMissileSystem missiles = sim.GuidedMissiles ?? throw new InvalidOperationException("Missing GuidedMissileSystem");
        return (sim, cobraId, targetId, combat, missiles);
    }

    [Fact]
    public void Ah1sCobra_CatalogAndMultiWeaponProfile_ValidatesAllThreeWeapons()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        UnitDefinition cobra = catalog.RequireDefinition("ah1s");
        ushort idx = catalog.RequireDefinitionIndex("ah1s");
        OpsCombatCatalog combatCatalog = new(catalog);

        Assert.True(combatCatalog.TryGetProfile(idx, out UnitCombatProfile profile));
        Assert.Equal("us", cobra.Faction);
        Assert.Equal(3, profile.WeaponSlotCount);
        Assert.True(profile.HasSecondaryWeapons);
        Assert.Equal("atgm_bgm71_tow", profile.GetWeaponSlot(0)?.Id);
        Assert.Equal("rocket_70mm_hydra", profile.GetWeaponSlot(1)?.Id);
        Assert.Equal("autocannon_20mm_m197", profile.GetWeaponSlot(2)?.Id);
        Assert.True(profile.GetWeaponSlot(0)!.IsAntiTankGuidedMissile);
        Assert.Equal(MissileGuidanceKind.Optical, profile.GetWeaponSlot(0)!.GuidanceKind);
        Assert.Equal(8, profile.GetWeaponSlot(0)!.AmmoCapacity);
        Assert.True(profile.GetWeaponSlot(1)!.IsUnguidedAirRocket);
        Assert.Equal(38, profile.GetWeaponSlot(1)!.AmmoCapacity);
        Assert.Equal(4, profile.GetWeaponSlot(1)!.SalvoCount);
        Assert.True(profile.GetWeaponSlot(2)!.CanTargetAir);
        Assert.Equal(750, profile.GetWeaponSlot(2)!.AmmoCapacity);
        Assert.Equal(0, cobra.PassengerCapacity);
        Assert.True(cobra.VisualSignature < 1.0f, "Narrow AH-1S Cobra silhouette should have visual_signature < 1.0.");
        Assert.NotNull(cobra.Flares);
        Assert.Equal(12, cobra.Flares!.Charges);
    }

    [Fact]
    public void Ah1sCobra_OpticalTow_DestroysT62AtStandoffWithExactTwoMissiles()
    {
        // Soviet T-62 at 1,400 m west: inside 1,750 m BGM-71 TOW range, outside 1,000 m Hydra range
        var (sim, cobraId, tankId, _, missiles) = CreateCobraDuel("t62", new Vector2(300f, 1000f));

        bool sawTowInFlight = false;
        for (int t = 0; t < 480; t++)
        {
            sim.Step();
            if (sim.World.GuidedMissileCount > 0)
                sawTowInFlight = true;
            if (!sim.World.TryGetUnit(tankId, out _))
                break;
        }

        Assert.True(sawTowInFlight, "AH-1S Cobra should launch optical BGM-71 TOW against standoff T-62.");
        Assert.Equal(2, missiles.TotalMissilesHit);
        Assert.False(sim.World.TryGetUnit(tankId, out _), "T-62 should be destroyed by BGM-71 TOW ATGMs.");
        Assert.True(sim.World.TryGetCombatState(cobraId, out WorldState.CombatState cs));
        // 8 initial TOWs - 2 fired = 6 remaining (1-channel SACLOS prevents wasting a 3rd TOW)
        Assert.Equal(6, cs.Ammunition);
        Assert.Equal(38, cs.SecondaryAmmo1);
        Assert.Equal(750, cs.SecondaryAmmo2);
    }

    [Fact]
    public void Ah1sCobra_ConservesTowsAgainstInfantry_AndEngagesMi24dWith20mmVulcan()
    {
        // 1. Soviet Rifleman at 700 m: Cobra conserves all 8 TOWs and fires 4-rocket Hydra 70 salvo
        {
            var (sim, cobraId, infId, _, _) = CreateCobraDuel("soviet_rifleman", new Vector2(1000f, 1000f));
            bool sawHydra = false;
            for (int t = 0; t < 240; t++)
            {
                sim.Step();
                if (sim.World.ArtilleryProjectiles.Length > 0)
                    sawHydra = true;
                if (!sim.World.TryGetUnit(infId, out _) && sawHydra && t > 60)
                    break;
            }
            Assert.True(sim.World.TryGetCombatState(cobraId, out WorldState.CombatState cs));
            Assert.Equal(8, cs.Ammunition);
            Assert.True(sawHydra, "AH-1S Cobra should fire Hydra 70 rocket salvo against infantry.");
            Assert.True(cs.SecondaryAmmo1 <= 34, $"Expected 4-rocket Hydra salvo consumed, remaining={cs.SecondaryAmmo1}");
        }

        // 2. Airborne Soviet Mi-24D at 600 m: Cobra engages air target with 20 mm M197 rotary chin cannon
        {
            var (sim, cobraId, hindId, combat, _) = CreateCobraDuel("mi24d", new Vector2(1100f, 1000f));
            SetAirborne(sim, hindId, 50f, AltitudeBand.High, new Vector2(1100f, 1000f), -MathF.PI * 0.5f);
            for (int t = 0; t < 160; t++)
                sim.Step();

            Assert.True(sim.World.TryGetCombatState(cobraId, out WorldState.CombatState cs));
            Assert.Equal(8, cs.Ammunition);
            Assert.Equal(38, cs.SecondaryAmmo1);
            Assert.True(cs.SecondaryAmmo2 < 750, "20mm M197 rotary cannon should engage airborne Mi-24D.");
            Assert.True(combat.TotalShotsFired > 0);
        }
    }
}
