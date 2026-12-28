using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

internal static class PvpTestData
{
    internal static PvpUnit Actor(uint id, uint job = 31, int hp = 60000, float z = 5, float x = 0, bool enemy = true) =>
        new()
        {
            Id = id, Job = job, MaxHp = 60000, Hp = hp, Enemy = enemy, Mp = 10000, MaxMp = 10000,
            Name = $"Unit {id}", Position = new Vector3(x, 0, z), Distance = MathF.Sqrt(x * x + z * z), Radius = 0.5f,
        };

    internal static PvpUnit Buff(this PvpUnit actor, uint id, uint source = 0, float duration = 5, int stacks = 1)
    {
        actor.Statuses.Add(new(id, source, duration, stacks));
        actor.Effects.Add(id, (int)(duration * 1000), stacks, source, MchArena.Crystal);
        return actor;
    }

    internal static PvpCombat Battle(uint job, params PvpUnit[] actors)
    {
        var b = new PvpCombat
        {
            Self = Actor(1, job, z: 0, enemy: false), Arena = MchArena.Crystal,
            Duty = PvpDuty.Crystal, Ready = _ => true, Now = 100000, AliveSince = 1000, InCombat = true,
            Describe = id => new(id, 1, 25, 0, 0),
        };
        b.Units.Add(b.Self.Id, b.Self);
        b.Allies.Add(b.Self);
        foreach (var a in actors)
        {
            b.Units.Add(a.Id, a);
            (a.Enemy ? b.Enemies : b.Allies).Add(a);
        }
        return b;
    }
}

[TestClass]
public sealed class PvpMarkTests
{
    private static PvpUnit Actor(uint id, uint job = 31, int hp = 60000, float z = 5) =>
        PvpTestData.Actor(id, job, hp, z);
    private readonly PvpUnit self = PvpTestData.Actor(1, 34, z: 0, enemy: false);
    private readonly PvpMarkSettings config = new() { Chiten = true, Incoming = true, Wounded = true };
    private readonly PvpMarks marks = new();
    private readonly uint[] actual = new uint[17], owned = new uint[17];
    private readonly long[] times = new long[17];

    [TestMethod]
    public void WoundedChecksStrictHpNonTankAndPlayerWithinThirty()
    {
        var ally = Actor(10, 31, 100);
        ally.Enemy = false;
        var npc = Actor(11, 0, 100);
        npc.Npc = 4822;
        var hidden = Actor(12, 31, 100);
        hidden.Targetable = false;
        var valid = Actor(2, 33, 29999, 30);
        valid.Shield = 80;
        marks.Plan(self, [valid, Actor(3, 21, 100), Actor(4, 19, 100), Actor(5, 32, 100),
            Actor(6, 37, 100), Actor(7, 31, 30000), Actor(8, 31, 100, 30.01f), Actor(9, 31, 0), ally, npc, hidden],
            config, actual, owned);
        Assert.AreEqual(2u, marks.Desired[4]);
        Assert.AreEqual(1, marks.Desired.Count(v => v != 0));
    }

    [TestMethod]
    public void AttackFiveThroughEightUseDiscontiguousGameSlots()
    {
        marks.Plan(self, [Actor(5, 31, 2000), Actor(4, 31, 1000), Actor(3, 31, 500), Actor(7, 31, 4000),
            Actor(6, 31, 3000)], config, actual, owned);
        CollectionAssert.AreEqual(new uint[] { 3, 4, 5, 6 }, new[] { 4, 14, 15, 16 }.Select(i => marks.Desired[i]).ToArray());
        CollectionAssert.AreEqual(new[] { "attack5", "attack6", "attack7", "attack8" },
            new[] { 4, 14, 15, 16 }.Select(i => PvpMarks.Commands[i]).ToArray());
    }

    [TestMethod]
    public void OnlyActiveChitenFromSamuraiWinsOverWounded()
    {
        var low = Actor(2, 34, 1000, 30).Buff(1240);
        marks.Plan(self, [low, Actor(3, 34).Buff(1240), Actor(4, 34, z: 31).Buff(1240),
            Actor(5, 31).Buff(1240), Actor(6, 34)], config, actual, owned);
        Assert.AreEqual(3u, marks.Desired[8]);
        Assert.AreEqual(2u, marks.Desired[9]);
        Assert.AreEqual(2, marks.Desired.Count(v => v != 0));
        low.Statuses.Clear();
        marks.Plan(self, [low], config, actual, owned);
        Assert.AreEqual(0u, marks.Desired[9]);
        Assert.AreEqual(2u, marks.Desired[4]);
    }

    [TestMethod]
    public void IncomingHasThreeSlotsAndIndependentAlertsForBothJobs()
    {
        var movers = new[] { Actor(2, 38, 10, 8), Actor(3, 32, z: 7), Actor(4, 38, z: 6), Actor(5, 32, z: 30),
            Actor(6, 38, z: 31), Actor(7, 38), Actor(8, 21) };
        foreach (var actor in movers) actor.Approach = actor.Id == 7 ? 1.49f : 1.5f;
        marks.Plan(self, movers, config, actual, owned);
        CollectionAssert.AreEqual(new uint[] { 4, 3, 2 }, marks.Desired[5..8]);
        Assert.AreEqual(2, marks.Dancers.Count);
        Assert.AreEqual(2, marks.Knights.Count);
        Assert.AreEqual(3, marks.Desired.Count(v => v != 0));
        config.Incoming = false;
        marks.Plan(self, movers, config, actual, owned);
        Assert.AreEqual(2, marks.Dancers.Count);
        Assert.AreEqual(2u, marks.Desired[4]);
    }

    [TestMethod]
    public void FrontlineCrowdSeparatesThreatsAndWoundedAndKeepsAllTeamMarks()
    {
        var units = Enumerable.Range(2, 71).Select(i => PvpTestData.Actor((uint)i, 31, enemy: i < 50)).ToArray();
        foreach (var unit in units)
        {
            if (unit.Id <= 4)
            {
                unit.Job = 34;
                unit.Hp = 100;
                unit.Buff(1240);
            }
            else if (unit.Id <= 8)
            {
                unit.Job = unit.Id == 6 ? 32u : 38u;
                unit.Hp = 1500;
                unit.Position = new(0, 0, -unit.Distance);
                unit.Approach = 6;
            }
            else if (unit.Id <= 15 || !unit.Enemy)
            {
                unit.Hp = unit.Enemy ? 10000 : 1000;
                unit.Approach = 8;
            }
        }
        actual[0] = 9;
        actual[9] = 44;
        actual[16] = 46;
        var ledger = new PvpMarkLedger();
        for (var index = 0; index < 16; index++)
        {
            var now = 5000 + index * 350;
            ledger.Observe(actual, times, now);
            Array.Reverse(units);
            marks.Plan(self, units, config, actual, ledger.Owned);
            var slot = ledger.Next(actual, marks.Desired, now);
            if (slot < 0) continue;
            actual[slot] = marks.Desired[slot];
            times[slot] = now;
            ledger.Sent(slot, actual[slot], now);
        }
        Assert.AreEqual(4, marks.Rear.Count);
        Assert.AreEqual(3, marks.Dancers.Count);
        Assert.AreEqual(1, marks.Knights.Count);
        CollectionAssert.AreEqual(new uint[] { 5, 6, 7 }, actual[5..8]);
        CollectionAssert.AreEqual(new uint[] { 2, 44 }, actual[8..10]);
        Assert.AreEqual(8u, actual[4]);
        CollectionAssert.AreEqual(new uint[] { 10, 11, 46 }, actual[14..17]);
        Assert.AreEqual(9u, actual[0]);
        Assert.AreEqual(7, ledger.Owned.Count(id => id != 0));
        Assert.AreEqual(7, ledger.Owned.Where(id => id != 0).Distinct().Count());
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 12000));
    }

    [TestMethod]
    public void FourFastEnemiesBehindTriggerOnceAndRespectFacing()
    {
        var enemies = Enumerable.Range(2, 7).Select(i => Actor((uint)i, 23, z: i == 6 ? -31 : i == 7 ? 6 : -8)).ToArray();
        foreach (var e in enemies) e.Approach = e.Id == 8 ? 4.99f : 5;
        marks.Plan(self, enemies, config, actual, owned);
        Assert.AreEqual(4, marks.Rear.Count);
        var gate = new PvpAlertGate();
        Assert.IsFalse(gate.Trigger(500, 3, 4, 8));
        Assert.IsTrue(gate.Trigger(1000, marks.Rear.Count, config.RearCount, 8));
        for (var i = 1100; i < 10000; i += 100) Assert.IsFalse(gate.Trigger(i, 5, 4, 8));
        Assert.IsFalse(gate.Trigger(11000, 2, 4, 8));
        Assert.IsTrue(gate.Trigger(11200, 4, 4, 8));
        Assert.IsFalse(gate.Trigger(12400, 4, 4, 8));
        self.Rotation = MathF.PI;
        marks.Plan(self, enemies, config, actual, owned);
        Assert.AreEqual(1, marks.Rear.Count);
    }

    [TestMethod]
    public void ClosingRequiresEnemyVelocityAndDiscardsStaleSamples()
    {
        var tracker = new PvpMotion();
        var enemy = Actor(2, 38, z: 10);
        tracker.Observe(enemy, Vector2.Zero, 1000);
        tracker.Observe(enemy, new Vector2(0, 2), 1250);
        Assert.AreEqual(0f, enemy.Approach);
        enemy.Position = new Vector3(0, 0, 8);
        tracker.Observe(enemy, new Vector2(0, 2), 1500);
        Assert.AreEqual(8f, enemy.Approach, 0.01f);
        enemy.Position = new Vector3(0, 0, 6);
        tracker.Observe(enemy, Vector2.Zero, 1750);
        Assert.AreEqual(0f, enemy.Approach);
        enemy.Position = new Vector3(0, 0, 0);
        tracker.Observe(enemy, Vector2.Zero, 3000);
        Assert.AreEqual(0f, enemy.Approach);
        enemy.Position = new Vector3(0, 0, 55);
        tracker.Observe(enemy, Vector2.Zero, 3250);
        enemy.Position = new Vector3(0, 0, 4);
        tracker.Observe(enemy, Vector2.Zero, 3500);
        Assert.AreEqual(0f, enemy.Approach);
    }

    [TestMethod]
    public void ExistingMarksAreNeverStolenEvenFromMatchingTargets()
    {
        actual[8] = 99;
        actual[0] = 2;
        marks.Plan(self, [Actor(2, 34).Buff(1240), Actor(3, 34).Buff(1240)], config, actual, owned);
        Assert.AreEqual(0u, marks.Desired[8]);
        Assert.AreEqual(3u, marks.Desired[9]);
        Assert.DoesNotContain(2u, marks.Desired);
        actual[4] = owned[4] = 7;
        actual[14] = owned[14] = 8;
        marks.Plan(self, [Actor(7, 31, 1000), Actor(8, 31, 900)], config, actual, owned);
        Assert.AreEqual(7u, marks.Desired[4]);
        Assert.AreEqual(8u, marks.Desired[14]);
    }

    [TestMethod]
    public void ClusterClaimsOneSlotAndNeverDuplicatesAnExistingAssignment()
    {
        var units = new[] { Actor(2, 31, 1300, 3), Actor(3, 31, 1000, 4), Actor(4, 31, 200, 20) };
        var result = PvpGeometry.Cluster(units, 30, 5, 2, 2);
        Assert.AreEqual(3u, result.Target?.Id);
        Assert.AreEqual(2, result.Count);
        marks.Plan(self, units, config, actual, owned, 3);
        Assert.AreEqual(3u, marks.Desired[16]);
        Assert.AreEqual(1, marks.Desired.Count(x => x == 3));
        units[0].Height = 5;
        Assert.IsNull(PvpGeometry.Cluster(units, 30, 5, 2, 2).Target);
    }

    [TestMethod]
    public void LedgerOnlyReleasesObservedUnmodifiedMarks()
    {
        var ledger = new PvpMarkLedger();
        marks.Desired[9] = 3;
        Assert.AreEqual(9, ledger.Next(actual, marks.Desired, 1000));
        ledger.Sent(9, 3, 1000);
        ledger.Observe(actual, times, 1100);
        Assert.AreEqual(0u, ledger.Owned[9]);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1200));
        actual[9] = 3;
        times[9] = 1;
        ledger.Observe(actual, times, 1300);
        Assert.AreEqual(3u, ledger.Owned[9]);
        marks.Desired[9] = 0;
        Assert.AreEqual(9, ledger.Next(actual, marks.Desired, 1500));
        times[9]++;
        ledger.Observe(actual, times, 1600);
        Assert.IsFalse(ledger.HasWork);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 8000));
        ledger.Sent(5, 42, 8500);
        ledger.Observe(actual, times, 10500);
        Assert.IsFalse(ledger.HasWork);
        actual[5] = 42;
        ledger.Observe(actual, times, 10600);
        Assert.AreEqual(0u, ledger.Owned[5]);
    }

    [TestMethod]
    public void LedgerBreaksCyclesBetweenMovingAndWoundedTargets()
    {
        var ledger = new PvpMarkLedger();
        actual[4] = 2;
        actual[5] = 3;
        ledger.Sent(4, 2, 1000);
        ledger.Sent(5, 3, 1000);
        ledger.Observe(actual, times, 1300);
        marks.Desired[4] = 3;
        marks.Desired[5] = 2;
        Assert.AreEqual(4, ledger.Next(actual, marks.Desired, 1400));
        ledger.Sent(4, 0, 1400);
        actual[4] = 0;
        ledger.Observe(actual, times, 1600);
        Assert.AreEqual(5, ledger.Next(actual, marks.Desired, 1700));
    }

    [TestMethod]
    public void AlertTemplatesAreSingleLineAndBoundedByUtf8Bytes()
    {
        Assert.AreEqual("/p 4名舞者，8米", PvpAlert.Format(" /p {count}名{job}，{distance}米 ", 4, 8.1f, "舞者"));
        Assert.IsTrue(PvpAlert.ValidCommand("/echo test"));
        Assert.IsFalse(PvpAlert.ValidCommand("text"));
        Assert.IsFalse(PvpAlert.ValidCommand("/p a\r\n/p b"));
        Assert.IsFalse(PvpAlert.ValidCommand("/p " + new string('字', 170)));
    }
}
