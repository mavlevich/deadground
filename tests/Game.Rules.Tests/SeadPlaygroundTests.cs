using System.Numerics;
using DeadGround.Engine;
using DeadGround.Engine.Net;
using DeadGround.Rules.Ops;
using Xunit;

namespace DeadGround.Rules.Tests;

public sealed class SeadPlaygroundTests
{
    [Fact]
    public void SeadPlayground_ZeroShotsOnSpawnWhileSpottingBothOpforAaLanes()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        StaticGeometry geometry = SeadPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = SeadPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2026UL);
        using LocalSession session = new(sim, player: 1);

        int initialOwn = CountUnits(sim.World, 1);
        int initialOpfor = CountUnits(sim.World, 2);
        int initialOwnHp = SumHealth(sim.World, 1);
        int initialOpforHp = SumHealth(sim.World, 2);

        // Verify all 7 OPFOR AA units are live FireAtWill (3x West VADS + 2x East VADS + 2x East Chaparral)
        ushort vadsIdx = catalog.RequireDefinitionIndex("m163_vads");
        ushort chapIdx = catalog.RequireDefinitionIndex("m48_chaparral");
        int liveAaCount = 0;
        for (int i = 0; i < sim.World.Count; i++)
        {
            UnitState u = sim.World.GetUnitAt(i);
            if (u.Owner == 2 && (u.Definition == vadsIdx || u.Definition == chapIdx))
            {
                Assert.True(sim.World.TryGetCombatState(u.Id, out WorldState.CombatState combat));
                Assert.Equal(FireStance.FireAtWill, combat.Stance);
                liveAaCount++;
            }
        }
        Assert.Equal(7, liveAaCount);

        // Run 200 ticks (10 seconds) with zero player commands: ridge masks helicopters and ground units,
        // and the center-ridge observer sits past 1600m VADS range from both lanes.
        for (int t = 0; t < 200; t++)
        {
            session.Advance(Simulation.TickSeconds);
        }

        Assert.Equal(0, sim.Combat!.TotalShotsFired);
        Assert.Equal(0, sim.GuidedMissiles!.TotalFlaresDeployed);
        Assert.Equal(0, sim.World.GuidedMissileCount);
        Assert.Equal(initialOwn, CountUnits(sim.World, 1));
        Assert.Equal(initialOpfor, CountUnits(sim.World, 2));
        Assert.Equal(initialOwnHp, SumHealth(sim.World, 1));
        Assert.Equal(initialOpforHp, SumHealth(sim.World, 2));

        // Player 1 immediately sees all 7 live OPFOR AA contacts through real Fog of War
        Assert.True(session.Replica.ContactCount >= 7,
            $"Expected >= 7 spotted OPFOR contacts on spawn via center-ridge observer, got {session.Replica.ContactCount}.");
    }

    [Fact]
    public void SeadPlayground_WestLaneTriggersPureVadsVulcanFireWithZeroSamInterference()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        StaticGeometry geometry = SeadPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = SeadPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2026UL);
        using LocalSession session = new(sim, player: 1);

        ushort mi8Idx = catalog.RequireDefinitionIndex("mi8mt");
        ushort vadsIdx = catalog.RequireDefinitionIndex("m163_vads");

        // One-click flight: order the West Wing helicopters straight north into the pure-VADS West Lane
        Vector2 westAssaultPoint = new(630f, 1280f);
        uint cmdId = 1;
        for (int i = 0; i < sim.World.Count; i++)
        {
            UnitState u = sim.World.GetUnitAt(i);
            if (u.Owner == 1 && u.Definition == mi8Idx && u.Position.X < 1000f)
            {
                Assert.True(sim.TryEnqueue(1, new MoveCommand(cmdId++, sim.Tick, u.Id, westAssaultPoint)));
            }
        }

        int vadsAmmoStart = SumAmmoByDef(sim.World, 2, vadsIdx);
        int samLaunches = 0;
        uint lastEventId = 0;

        for (int t = 0; t < 600; t++)
        {
            session.Advance(Simulation.TickSeconds);
            ReadOnlySpan<CombatEventObservation> events = session.Replica.Events;
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].EventId <= lastEventId) continue;
                lastEventId = events[e].EventId;
                if (events[e].Kind == CombatEventKind.MissileLaunched) samLaunches++;
            }
        }

        int vadsAmmoAfter = SumAmmoByDef(sim.World, 2, vadsIdx);
        Assert.True(vadsAmmoAfter < vadsAmmoStart,
            $"Expected West Lane M163 VADS to engage helicopters with 20mm Vulcan bursts (ammo {vadsAmmoStart} -> {vadsAmmoAfter}).");
        Assert.Equal(0, samLaunches);
    }

    [Fact]
    public void SeadPlayground_EastLaneTriggersMixedChaparralSamsFlaresAndVads()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        StaticGeometry geometry = SeadPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = SeadPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2026UL);
        using LocalSession session = new(sim, player: 1);

        ushort mi8Idx = catalog.RequireDefinitionIndex("mi8mt");
        ushort ch47Idx = catalog.RequireDefinitionIndex("ch47d");

        // Order the East Wing helicopters straight north into the East SAM + gun IADS lane
        Vector2 eastAssaultPoint = new(3210f, 1280f);
        uint cmdId = 1;
        for (int i = 0; i < sim.World.Count; i++)
        {
            UnitState u = sim.World.GetUnitAt(i);
            if (u.Owner == 1 && (u.Definition == mi8Idx || u.Definition == ch47Idx) && u.Position.X > 2800f)
            {
                Assert.True(sim.TryEnqueue(1, new MoveCommand(cmdId++, sim.Tick, u.Id, eastAssaultPoint)));
            }
        }

        int samLaunches = 0;
        int flaresPopped = 0;
        uint lastEventId = 0;

        for (int t = 0; t < 650; t++)
        {
            session.Advance(Simulation.TickSeconds);
            ReadOnlySpan<CombatEventObservation> events = session.Replica.Events;
            for (int e = 0; e < events.Length; e++)
            {
                if (events[e].EventId <= lastEventId) continue;
                lastEventId = events[e].EventId;
                if (events[e].Kind == CombatEventKind.MissileLaunched) samLaunches++;
                else if (events[e].Kind == CombatEventKind.FlaresDeployed) flaresPopped++;
            }
        }

        Assert.True(samLaunches > 0, $"Expected East Lane M48 Chaparrals to launch IR SAMs, got {samLaunches}.");
        Assert.True(flaresPopped > 0, $"Expected helicopters under East Lane Chaparral attack to deploy flares, got {flaresPopped}.");
    }

    [Fact]
    public void SeadPlayground_M109A2ArtillerySuppressesOpforAaOverRidge()
    {
        UnitCatalog catalog = ColdWarContent.LoadCatalog();
        StaticGeometry geometry = SeadPlaygroundScenario.CreateStaticGeometry();
        using Simulation sim = SeadPlaygroundScenario.CreateSimulation(geometry, catalog, matchSeed: 2026UL);

        ushort m109Idx = catalog.RequireDefinitionIndex("m109a2");
        ushort vadsIdx = catalog.RequireDefinitionIndex("m163_vads");

        int opforAaHpBefore = SumHealthByDef(sim.World, 2, vadsIdx);
        int impacts = 0;
        Action<WorldState, int, RocketProjectileState>? prevImpact = sim.Artillery!.OnRocketImpact;
        sim.Artillery.OnRocketImpact = (w, tick, proj) =>
        {
            impacts++;
            prevImpact?.Invoke(w, tick, proj);
        };

        uint cmdId = 1;
        for (int i = 0; i < sim.World.Count; i++)
        {
            UnitState u = sim.World.GetUnitAt(i);
            if (u.Owner == 1 && u.Definition == m109Idx)
            {
                Assert.True(sim.TryEnqueue(1, new FireMissionCommand(cmdId++, sim.Tick, u.Id, SeadPlaygroundScenario.WestVadsAlphaPos)));
            }
        }

        for (int t = 0; t < 550; t++)
        {
            sim.Step();
        }

        int opforAaHpAfter = SumHealthByDef(sim.World, 2, vadsIdx);
        Assert.True(impacts >= 8, $"Expected 2x M109A2 salvos (8 shells) to land over the ridge, got {impacts}.");
        Assert.True(opforAaHpAfter < opforAaHpBefore,
            $"Expected M109A2 shells to damage/destroy OPFOR M163 VADS (HP {opforAaHpBefore} -> {opforAaHpAfter}).");
    }

    private static int CountUnits(WorldState world, byte owner)
    {
        int count = 0;
        for (int i = 0; i < world.Count; i++)
        {
            UnitState u = world.GetUnitAt(i);
            if (u.Owner == owner && world.GetContainerId(u.Id).Value == 0 &&
                world.TryGetCombatState(u.Id, out WorldState.CombatState c) && c.CurrentHealth > 0)
            {
                count++;
            }
        }
        return count;
    }

    private static int SumHealth(WorldState world, byte owner)
    {
        int sum = 0;
        for (int i = 0; i < world.Count; i++)
        {
            UnitState u = world.GetUnitAt(i);
            if (u.Owner == owner && world.TryGetCombatState(u.Id, out WorldState.CombatState c) && c.CurrentHealth > 0)
            {
                sum += c.CurrentHealth;
            }
        }
        return sum;
    }

    private static int SumHealthByDef(WorldState world, byte owner, ushort defIdx)
    {
        int sum = 0;
        for (int i = 0; i < world.Count; i++)
        {
            UnitState u = world.GetUnitAt(i);
            if (u.Owner == owner && u.Definition == defIdx &&
                world.TryGetCombatState(u.Id, out WorldState.CombatState c) && c.CurrentHealth > 0)
            {
                sum += c.CurrentHealth;
            }
        }
        return sum;
    }

    private static int SumAmmoByDef(WorldState world, byte owner, ushort defIdx)
    {
        int sum = 0;
        for (int i = 0; i < world.Count; i++)
        {
            UnitState u = world.GetUnitAt(i);
            if (u.Owner == owner && u.Definition == defIdx &&
                world.TryGetCombatState(u.Id, out WorldState.CombatState c) && c.CurrentHealth > 0)
            {
                sum += c.Ammunition;
            }
        }
        return sum;
    }
}
