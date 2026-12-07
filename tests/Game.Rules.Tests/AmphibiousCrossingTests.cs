using System.Numerics;
using DeadGround.Engine;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class AmphibiousCrossingTests
{
    [Fact]
    public void ColdWarCatalog_GrantsWaterCapabilityAutomaticallyFromWaterSpeed()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        OpsMovementCatalog movement = new(catalog);

        string[] expectedAmphibious = ["btr70", "brdm2", "m113a1", "m577", "strela10", "m48_chaparral", "m163_vads"];
        foreach (string id in expectedAmphibious)
        {
            ushort idx = catalog.RequireDefinitionIndex(id);
            Assert.True(movement.TryGetProfile(idx, out UnitMovementProfile profile));
            Assert.True(profile.IsAmphibious, $"Unit '{id}' must be amphibious (water_speed > 0).");
            Assert.True((profile.Capabilities & TraversabilityCapabilities.Water) != 0,
                $"Unit '{id}' must include TraversabilityCapabilities.Water.");
            Assert.True(profile.WaterSpeed > 0f && profile.WaterSpeed < profile.Speed,
                $"Unit '{id}' water speed ({profile.WaterSpeed}) must be > 0 and slower than land speed ({profile.Speed}).");
        }

        string[] expectedNonAmphibious = ["t62", "m60a1", "bm21", "m109a2", "us_rifleman", "soviet_rifleman"];
        foreach (string id in expectedNonAmphibious)
        {
            ushort idx = catalog.RequireDefinitionIndex(id);
            Assert.True(movement.TryGetProfile(idx, out UnitMovementProfile profile));
            Assert.False(profile.IsAmphibious, $"Unit '{id}' must NOT be amphibious.");
            Assert.Equal(TraversabilityCapabilities.None, profile.Capabilities & TraversabilityCapabilities.Water);
        }
    }

    [Fact]
    public void UstyeRiver_AmphibiousBtr70SwimsAcrossAtWaterSpeedAndBuoyantElevation()
    {
        StaticGeometry geometry = UstyeGroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        OpsMovementCatalog movement = new(catalog);

        Assert.True(geometry.HasWaterSurface);
        Assert.Equal(2.0f, geometry.WaterSurfaceLevel);

        ushort btrIdx = catalog.RequireDefinitionIndex("btr70");
        Assert.True(movement.TryGetProfile(btrIdx, out UnitMovementProfile btrProfile));

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, UstyeGroundScenario.CreateNavigationTuning(), buildLimits: UstyeGroundScenario.CreateNavigationBuildLimits());
        using Simulation sim = new(world, rules);

        // Straight crossing well north of CROSS-C (Z = 2150) where river center is around X = 2500 (no bridge nearby)
        Vector2 westBank = new(2420f, 2150f);
        Vector2 eastBank = new(2660f, 2150f);
        EntityId btr = world.CreateUnit(1, btrIdx, westBank, btrProfile.Speed);
        world.SetFireStance(btr, FireStance.HoldFire);

        Assert.True(sim.TryEnqueue(1, new MoveCommand(1u, sim.Tick, btr, eastBank)));

        bool enteredWater = false;
        bool floatedBuoyantly = false;
        float maxObservedWaterSpeed = 0f;
        float minObservedWaterSpeed = float.MaxValue;
        int waterTicks = 0;
        Vector2 prevPos = westBank;

        for (int t = 0; t < 4500; t++)
        {
            sim.Step();
            Assert.True(world.TryGetUnit(btr, out UnitState u));

            if (geometry.IsPointInWater(u.Position, u.SupportSurface))
            {
                enteredWater = true;
                waterTicks++;
                float surfaceY = geometry.GetSurfaceHeight(u.Position, u.SupportSurface);
                float bedY = geometry.HeightMap.GetHeight(u.Position.X, u.Position.Y);
                if (bedY < geometry.WaterSurfaceLevel - StaticGeometry.DefaultAmphibiousDraft - 0.1f)
                {
                    Assert.InRange(surfaceY, geometry.WaterSurfaceLevel - StaticGeometry.DefaultAmphibiousDraft - 0.02f,
                        geometry.WaterSurfaceLevel - StaticGeometry.DefaultAmphibiousDraft + 0.02f);
                    floatedBuoyantly = true;
                }

                // Allow ~45 ticks (2.25s) of water drag deceleration after splashing in before asserting cruise speed cap
                if (waterTicks > 45)
                {
                    float instSpeed = Vector2.Distance(u.Position, prevPos) / Simulation.TickSeconds;
                    if (instSpeed > maxObservedWaterSpeed) maxObservedWaterSpeed = instSpeed;
                    if (instSpeed > 0.5f && instSpeed < minObservedWaterSpeed) minObservedWaterSpeed = instSpeed;
                }
            }

            prevPos = u.Position;
            if (!u.Moving && Vector2.Distance(u.Position, eastBank) < 0.5f)
                break;
        }

        Assert.True(world.TryGetUnit(btr, out UnitState finalUnit));
        Assert.True(enteredWater, "BTR-70 should enter the river channel to swim across.");
        Assert.True(floatedBuoyantly, "BTR-70 should float buoyantly above the deep riverbed.");
        Assert.True(Vector2.Distance(finalUnit.Position, eastBank) < 0.5f,
            $"BTR-70 failed to cross river to east bank. Final pos={finalUnit.Position}");
        Assert.True(maxObservedWaterSpeed <= btrProfile.WaterSpeed + 0.35f,
            $"BTR-70 exceeded water speed cap while swimming: observed {maxObservedWaterSpeed:F2} m/s vs cap {btrProfile.WaterSpeed:F2} m/s.");
        Assert.True(minObservedWaterSpeed >= btrProfile.WaterSpeed * 0.65f,
            $"BTR-70 swam too slowly ({minObservedWaterSpeed:F2} m/s vs {btrProfile.WaterSpeed:F2} m/s).");
    }

    [Fact]
    public void NonAmphibiousTank_NeverEntersWaterWhenCrossingRiver()
    {
        StaticGeometry geometry = UstyeGroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();

        ushort t62Idx = catalog.RequireDefinitionIndex("t62");
        UnitDefinition t62Def = catalog.RequireDefinition("t62");

        WorldState world = new(geometry.HeightMap, 16);
        OpsRules rules = new(geometry, catalog, UstyeGroundScenario.CreateNavigationTuning(), buildLimits: UstyeGroundScenario.CreateNavigationBuildLimits());
        using Simulation sim = new(world, rules);

        Vector2 westBank = new(2420f, 2350f);
        Vector2 eastBank = new(2740f, 2350f);
        EntityId tank = world.CreateUnit(1, t62Idx, westBank, t62Def.Speed);
        world.SetFireStance(tank, FireStance.HoldFire);

        Assert.True(sim.TryEnqueue(1, new MoveCommand(1u, sim.Tick, tank, eastBank)));

        bool usedBridge = false;
        for (int t = 0; t < 4500; t++)
        {
            sim.Step();
            Assert.True(world.TryGetUnit(tank, out UnitState u));
            Assert.False(geometry.IsPointInWater(u.Position, u.SupportSurface),
                $"Non-amphibious T-62 entered water at {u.Position} (surface={u.SupportSurface}).");
            if (u.SupportSurface > 0) usedBridge = true;
            if (!u.Moving && Vector2.Distance(u.Position, eastBank) < 0.5f)
                break;
        }

        Assert.True(usedBridge, "Non-amphibious T-62 must route across an intact bridge.");
    }

    [Fact]
    public void SwimmingAmphibiousCrossing_IsDeterministicAndZeroAllocPerTick()
    {
        StaticGeometry geometry = UstyeGroundScenario.CreateStaticGeometry();
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        ushort brdmIdx = catalog.RequireDefinitionIndex("brdm2");
        UnitDefinition brdmDef = catalog.RequireDefinition("brdm2");

        ulong RunOnce(bool measureAllocs, out long allocatedBytes)
        {
            WorldState world = new(geometry.HeightMap, 16);
            OpsRules rules = new(geometry, catalog, UstyeGroundScenario.CreateNavigationTuning(), buildLimits: UstyeGroundScenario.CreateNavigationBuildLimits());
            using Simulation sim = new(world, rules);

            EntityId brdm = world.CreateUnit(1, brdmIdx, new Vector2(2460f, 2150f), brdmDef.Speed);
            world.SetFireStance(brdm, FireStance.HoldFire);
            sim.TryEnqueue(1, new MoveCommand(1u, sim.Tick, brdm, new Vector2(2620f, 2150f)));

            // Warm up pathfinding and enter river channel
            for (int t = 0; t < 350; t++) sim.Step();

            allocatedBytes = 0;
            if (measureAllocs)
            {
                using NoGcAllocationWindow allocWindow = new();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int t = 0; t < 120; t++) sim.Step();
                allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            else
            {
                for (int t = 0; t < 120; t++) sim.Step();
            }

            return world.ComputeStateHash();
        }

        ulong hashA = RunOnce(measureAllocs: true, out long allocBytes);
        ulong hashB = RunOnce(measureAllocs: false, out _);

        Assert.Equal(hashA, hashB);
        Assert.Equal(0L, allocBytes);
    }
}
