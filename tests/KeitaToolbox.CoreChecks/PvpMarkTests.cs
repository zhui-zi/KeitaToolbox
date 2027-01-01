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
    private readonly Dictionary<uint, PvpUnit> observed = [];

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
            marks.Plan(self, units, config, actual, ledger.Owned, cameraForward: Vector2.UnitY);
            var slot = ledger.Next(actual, marks.Desired, now, observed);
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
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 12000, observed));
    }

    [TestMethod]
    public void RearAlertFollowsTheCameraEvenWhenTheCharacterTurns()
    {
        var enemies = Enumerable.Range(2, 7).Select(i => Actor((uint)i, 23, z: i == 6 ? -31 : i == 7 ? 6 : -8)).ToArray();
        foreach (var e in enemies) e.Approach = e.Id == 8 ? 4.99f : 5;
        marks.Plan(self, enemies, config, actual, owned, cameraForward: Vector2.UnitY);
        Assert.AreEqual(4, marks.Rear.Count);
        var gate = new PvpAlertGate();
        Assert.IsFalse(gate.Trigger(500, 3, 4, 8));
        Assert.IsTrue(gate.Trigger(1000, marks.Rear.Count, config.RearCount, 8));
        for (var i = 1100; i < 10000; i += 100) Assert.IsFalse(gate.Trigger(i, 5, 4, 8));
        Assert.IsFalse(gate.Trigger(11000, 2, 4, 8));
        Assert.IsTrue(gate.Trigger(11200, 4, 4, 8));
        Assert.IsFalse(gate.Trigger(12400, 4, 4, 8));
        self.Rotation = MathF.PI;
        marks.Plan(self, enemies, config, actual, owned, cameraForward: Vector2.UnitY);
        Assert.AreEqual(4, marks.Rear.Count);
        marks.Plan(self, enemies, config, actual, owned, cameraForward: -Vector2.UnitY);
        Assert.AreEqual(1, marks.Rear.Count);
        marks.Plan(self, enemies, config, actual, owned, cameraForward: Vector2.Zero);
        Assert.AreEqual(0, marks.Rear.Count);
    }

    [TestMethod]
    public void CameraHeadingUsesHorizontalDepthAndRejectsInvalidMatrices()
    {
        var eye = new Vector3(25, 15, -8);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 16f / 9, 0.1f, 500);
        foreach (var dir in new[] { Vector2.UnitX, -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY, new Vector2(-3, 4) })
        {
            var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3(dir.X, -3, dir.Y), Vector3.UnitY);
            var heading = PvpGeometry.CameraForward(view * projection);
            Assert.IsLessThan(0.0001f, Vector2.Distance(Vector2.Normalize(dir), heading));
        }
        Assert.AreEqual(Vector2.Zero, PvpGeometry.CameraForward(default));
        Assert.AreEqual(Vector2.Zero, PvpGeometry.CameraForward(new Matrix4x4 { M14 = float.NaN, M34 = 1 }));
        var dancer = Actor(2, 38);
        dancer.Approach = 8;
        marks.Plan(self, [dancer], config, actual, owned, cameraForward: Vector2.Zero);
        Assert.AreEqual(1, marks.Dancers.Count);
        Assert.AreEqual(2u, marks.Desired[5]);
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
    public void ExistingMarksAreProtectedByDefaultEvenOnMatchingTargets()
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
    public void OverwritePrefersEmptySlotsThenOwnedSlotsBeforePartySlots()
    {
        config.AllowOverwritePartyMarks = true;
        actual[5] = 91;
        actual[6] = owned[6] = 92;
        var movers = new[] { Actor(2, 38, z: 5), Actor(3, 32, z: 10), Actor(4, 38, z: 15) };
        foreach (var mover in movers) mover.Approach = 6;
        marks.Plan(self, movers, config, actual, owned);
        CollectionAssert.AreEqual(new uint[] { 4, 3, 2 }, marks.Desired[5..8]);
        config.AllowOverwritePartyMarks = false;
        marks.Plan(self, movers, config, actual, owned);
        CollectionAssert.AreEqual(new uint[] { 0, 3, 2 }, marks.Desired[5..8]);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void ClusterChecksBothTheNumberAndTheTargetBeforeSending(bool numberInUse, bool targetMarked)
    {
        var ledger = new PvpMarkLedger();
        var enemy = Actor(2);
        config.Cluster = true;
        var slot = config.ClusterSlot;
        if (numberInUse) actual[slot] = 91;
        if (targetMarked) actual[0] = enemy.Id;
        marks.Plan(self, [enemy], config, actual, ledger.Owned, enemy.Id);
        Assert.DoesNotContain(enemy.Id, marks.Desired);
        config.AllowOverwritePartyMarks = true;
        marks.Plan(self, [enemy], config, actual, ledger.Owned, enemy.Id);
        Assert.AreEqual(enemy.Id, marks.Desired[slot]);
        Assert.AreEqual(slot, ledger.Next(actual, marks.Desired, 1000, observed, allowOverwrite: true));
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1000, observed, allowOverwrite: false));
    }

    [TestMethod]
    public void OverwriteOnlyClearsConfirmedReplacementsAndNeverClaimsMatchingPartyMarks()
    {
        var ledger = new PvpMarkLedger();
        config.AllowOverwritePartyMarks = true;
        var first = Actor(2, 34).Buff(1240);
        var second = Actor(3, 34).Buff(1240);
        actual[8] = 91;
        actual[9] = first.Id;
        marks.Plan(self, [first, second], config, actual, ledger.Owned);
        Assert.AreEqual(first.Id, marks.Desired[9]);
        Assert.AreEqual(second.Id, marks.Desired[8]);
        Assert.AreEqual(8, ledger.Next(actual, marks.Desired, 1000, observed, allowOverwrite: true));
        ledger.Sent(8, second.Id, 1000, actual[8]);
        ledger.Observe(actual, times, 1100);
        Assert.AreEqual(0u, ledger.Owned[8]);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1200, observed, allowOverwrite: true));
        actual[8] = second.Id;
        ledger.Observe(actual, times, 1300);
        Assert.AreEqual(second.Id, ledger.Owned[8]);
        Assert.AreEqual(0u, ledger.Owned[9]);
        first.Dead = second.Dead = true;
        observed[first.Id] = first;
        observed[second.Id] = second;
        marks.Plan(self, [first, second], config, actual, ledger.Owned);
        Assert.AreEqual(8, ledger.Next(actual, marks.Desired, 1400, observed, allowOverwrite: true));
        actual[8] = 0;
        ledger.Observe(actual, times, 1500);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 5000, observed, allowOverwrite: true));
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
        Assert.AreEqual(9, ledger.Next(actual, marks.Desired, 1000, observed));
        ledger.Sent(9, 3, 1000);
        ledger.Observe(actual, times, 1100);
        Assert.AreEqual(0u, ledger.Owned[9]);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1200, observed));
        actual[9] = 3;
        times[9] = 1;
        ledger.Observe(actual, times, 1300);
        Assert.AreEqual(3u, ledger.Owned[9]);
        marks.Desired[9] = 0;
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1500, observed));
        observed[3] = Actor(3, hp: 0);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1510, observed));
        observed[3].Dead = true;
        Assert.AreEqual(9, ledger.Next(actual, marks.Desired, 1520, observed));
        times[9]++;
        ledger.Observe(actual, times, 1600);
        Assert.IsFalse(ledger.HasWork);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 8000, observed));
        ledger.Sent(5, 42, 8500);
        ledger.Observe(actual, times, 10500);
        Assert.IsFalse(ledger.HasWork);
        actual[5] = 42;
        ledger.Observe(actual, times, 10600);
        Assert.AreEqual(0u, ledger.Owned[5]);
    }

    [TestMethod]
    public void LedgerTransfersNumbersDirectlyWithoutClearingLivingTargets()
    {
        var ledger = new PvpMarkLedger();
        actual[4] = 2;
        actual[5] = 3;
        ledger.Sent(4, 2, 1000);
        ledger.Sent(5, 3, 1000);
        ledger.Observe(actual, times, 1300);
        marks.Desired[4] = 3;
        marks.Desired[5] = 2;
        Assert.AreEqual(5, ledger.Next(actual, marks.Desired, 1400, observed));
        ledger.Sent(5, 2, 1400);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1500, observed));
        actual[4] = 0;
        actual[5] = 2;
        ledger.Observe(actual, times, 1600);
        Assert.AreEqual(2u, ledger.Owned[5]);
        Assert.AreEqual(4, ledger.Next(actual, marks.Desired, 4700, observed));
        Assert.AreEqual(3u, marks.Desired[4]);
    }

    [TestMethod]
    public void MarkedPlayersKeepTheirSignsWhenTheyStopHealOrLeaveTheAcquisitionRange()
    {
        var ledger = new PvpMarkLedger();
        var dancer = Actor(2, 38);
        var samurai = Actor(3, 34).Buff(1240);
        var wounded = Actor(4, hp: 11000);
        dancer.Approach = 5;
        PvpUnit[] players = [dancer, samurai, wounded];
        foreach (var player in players) observed[player.Id] = player;
        marks.Plan(self, players, config, actual, owned);
        var local = marks.Desired.ToArray();
        foreach (var slot in new[] { 5, 8, 4 })
        {
            actual[slot] = marks.Desired[slot];
            ledger.Sent(slot, actual[slot], 1000);
        }
        ledger.Observe(actual, times, 1100);
        dancer.Approach = 0;
        samurai.Statuses.Clear();
        wounded.Hp = wounded.MaxHp;
        foreach (var now in new[] { 1534, 2428, 12000, 30000 })
        {
            if (now == 2428) dancer.Approach = 8;
            if (now == 12000) foreach (var player in players) player.Distance = 40;
            if (now == 30000) { observed.Clear(); players = []; }
            marks.Plan(self, players, config, actual, ledger.Owned);
            Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, now, observed));
            PvpMarks.UpdateLocal(local, marks.Desired, observed);
            CollectionAssert.AreEqual(actual, local);
        }
        dancer.Dead = true;
        observed[dancer.Id] = dancer;
        Assert.AreEqual(5, ledger.Next(actual, marks.Desired, 30100, observed));
        PvpMarks.UpdateLocal(local, marks.Desired, observed);
        Assert.AreEqual(0u, local[5]);
        Assert.AreEqual(3u, local[8]);
        Assert.AreEqual(4u, local[4]);
    }

    [TestMethod]
    public void ZantetsukenUsesTheEnemyCasterAndIgnoresDelayedDamage()
    {
        var samurai = Actor(2, 34, z: 31.5f);
        var ally = Actor(3, 34);
        ally.Enemy = false;
        var combat = PvpTestData.Battle(31, samurai, ally, Actor(4));
        var hit = new PvpEvent(2, 1, 29537, 5501, SourceSequence: 56169);
        combat.ObserveZantetsuken(hit with { Primary = false });
        combat.ObserveZantetsuken(hit with { Caster = ally.Id });
        combat.ObserveZantetsuken(hit with { Caster = 4 });
        combat.ObserveZantetsuken(hit with { Action = 29523 });
        combat.ObserveZantetsuken(hit with { SourceSequence = 0 });
        Assert.IsEmpty(combat.LastSamuraiLb);
        combat.ObserveZantetsuken(hit);
        combat.ObserveZantetsuken(hit with { Time = 6838, SourceSequence = 0 });
        Assert.AreEqual(5501L, combat.LastSamuraiLb[samurai.Id]);
        actual[8] = owned[8] = samurai.Id;
        marks.Plan(combat.Self, combat.Enemies, config, actual, owned, lastSamuraiLb: combat.LastSamuraiLb, now: 5501);
        Assert.AreEqual(samurai.Id, marks.Desired[2]);
        combat.Reset();
        Assert.IsEmpty(combat.LastSamuraiLb);
    }

    [TestMethod]
    public void ZantetsukenDirectlyChangesBothOwnedSignsBeforeNewMarks()
    {
        var ledger = new PvpMarkLedger();
        var first = Actor(2, 34, 9000).Buff(1240);
        var second = Actor(3, 34, 8000, 39);
        var third = Actor(4, 34).Buff(1240);
        var releases = new Dictionary<uint, long> { [2] = 5501, [3] = 5501 };
        actual[8] = first.Id;
        actual[9] = second.Id;
        foreach (var i in new[] { 8, 9 }) ledger.Sent(i, actual[i], 1000);
        ledger.Observe(actual, times, 1100);
        marks.Plan(self, [second, first, third], config, actual, ledger.Owned, lastSamuraiLb: releases, now: 5501);
        Assert.AreEqual(2, ledger.Next(actual, marks.Desired, 5501, observed));
        Assert.AreEqual(first.Id, marks.Desired[2]);
        Assert.AreEqual(second.Id, marks.Desired[3]);
        Assert.AreEqual(third.Id, marks.Desired[8]);
        Assert.AreEqual("attack3", PvpMarks.Commands[2]);
        Assert.AreEqual("attack4", PvpMarks.Commands[3]);
        Assert.AreEqual(3, marks.Desired.Count(id => id != 0));
        var local = actual.ToArray();
        PvpMarks.UpdateLocal(local, marks.Desired, observed);
        Assert.AreEqual(first.Id, local[2]);
        Assert.AreEqual(second.Id, local[3]);
        Assert.AreEqual(third.Id, local[8]);
        Assert.AreEqual(0u, local[9]);
        ledger.Sent(2, first.Id, 5501);
        actual[8] = 0;
        actual[2] = first.Id;
        ledger.Observe(actual, times, 5600);
        marks.Plan(self, [first, second, third], config, actual, ledger.Owned, lastSamuraiLb: releases, now: 5600);
        Assert.AreEqual(3, ledger.Next(actual, marks.Desired, 5600, observed));
        Assert.AreEqual(second.Id, marks.Desired[3]);
        Assert.DoesNotContain(first.Id, marks.Desired[4..]);
    }

    [TestMethod]
    public void InFlightSignTransferProtectsTheSourceUntilAcknowledged()
    {
        var ledger = new PvpMarkLedger();
        var samurai = Actor(2, 34);
        var releases = new Dictionary<uint, long> { [2] = 1100 };
        ledger.Sent(9, samurai.Id, 1000);
        marks.Plan(self, [samurai], config, actual, ledger.Owned, lastSamuraiLb: releases, now: 1100);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1100, observed));
        actual[9] = samurai.Id;
        actual[8] = 15;
        ledger.Observe(actual, times, 1200);
        marks.Plan(self, [samurai, Actor(3, 34).Buff(1240)], config, actual, ledger.Owned, lastSamuraiLb: releases, now: 1200);
        Assert.AreEqual(3, ledger.Next(actual, marks.Desired, 1200, observed));
        Assert.AreEqual(9, PvpMarkLedger.StopSource(3, samurai.Id, actual));
        Assert.AreEqual(3u, marks.Desired[9]);
        ledger.Sent(3, samurai.Id, 1200);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1600, observed));
        times[9]++;
        ledger.Observe(actual, times, 1800);
        Assert.AreEqual(0u, ledger.Owned[9]);
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 2900, observed));
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 6000, observed));
    }

    [TestMethod]
    public void ZantetsukenProtectsTeammateStopsAndAttackNumbersByDefault()
    {
        var samurai = Actor(2, 34).Buff(1240);
        var releases = new Dictionary<uint, long> { [2] = 2000 };
        void Plan() => marks.Plan(self, [samurai], config, actual, owned, lastSamuraiLb: releases, now: 2100);
        Plan();
        Assert.DoesNotContain(samurai.Id, marks.Desired);
        actual[8] = samurai.Id;
        Plan();
        Assert.DoesNotContain(samurai.Id, marks.Desired);
        owned[8] = samurai.Id;
        actual[2] = 19;
        Plan();
        Assert.AreEqual(samurai.Id, marks.Desired[3]);
        actual[3] = 20;
        Plan();
        Assert.DoesNotContain(samurai.Id, marks.Desired);
        owned[2] = 19;
        Plan();
        Assert.AreEqual(samurai.Id, marks.Desired[2]);
        Assert.AreEqual(0u, marks.Desired[3]);
        actual[3] = 0;
        Plan();
        Assert.AreEqual(samurai.Id, marks.Desired[3]);
        samurai.Dead = true;
        Plan();
        Assert.DoesNotContain(samurai.Id, marks.Desired);
    }

    [TestMethod]
    public void ZantetsukenCanConvertAPartyStopToAnOccupiedAttackNumberWhenAllowed()
    {
        var ledger = new PvpMarkLedger();
        config.AllowOverwritePartyMarks = true;
        var samurai = Actor(2, 34).Buff(1240);
        actual[8] = samurai.Id;
        actual[2] = 91;
        actual[3] = 92;
        marks.Plan(self, [samurai, Actor(3, 34).Buff(1240)], config, actual, ledger.Owned,
            lastSamuraiLb: new Dictionary<uint, long> { [samurai.Id] = 2000 }, now: 2100);
        Assert.AreEqual(samurai.Id, marks.Desired[2]);
        Assert.AreEqual(2, ledger.Next(actual, marks.Desired, 2100, observed, allowOverwrite: true));
        Assert.AreEqual(9, ledger.Next(actual, marks.Desired, 2100, observed, allowOverwrite: false));
    }

    [TestMethod]
    public void AttackSignSurvivesLingeringChitenAndLowHealthUntilNextChiten()
    {
        var samurai = Actor(2, 34, 10000).Buff(1240);
        var releases = new Dictionary<uint, long> { [2] = 3000 };
        actual[8] = samurai.Id;
        void Update(long now)
        {
            marks.Plan(self, [samurai], config, actual, actual, lastSamuraiLb: releases, now: now);
            PvpMarks.UpdateLocal(actual, marks.Desired, observed);
            Assert.AreEqual(1, actual.Count(id => id == samurai.Id));
        }
        Update(3000);
        Assert.AreEqual(samurai.Id, actual[2]);
        Update(4337);
        Assert.AreEqual(samurai.Id, actual[2]);
        samurai.Statuses.Clear();
        Update(12000);
        Assert.AreEqual(samurai.Id, actual[2]);
        samurai.Buff(1240);
        Update(33000);
        Assert.AreEqual(samurai.Id, actual[8]);
    }

    [TestMethod]
    public void OnlyConfirmedDistantEnemiesLosePluginSignsAndMustReenterThirtyToBeMarkedAgain()
    {
        foreach (var slot in new[] { 0, 2, 3, 4, 5, 8, 9, 16 })
        {
            Array.Clear(actual);
            var ledger = new PvpMarkLedger();
            var enemy = Actor(2, 34, 10000, 32).Buff(1240);
            observed[enemy.Id] = enemy;
            actual[slot] = enemy.Id;
            ledger.Sent(slot, enemy.Id, 1000);
            ledger.Observe(actual, times, 1100);
            var local = actual.ToArray();
            enemy.Height = 24;
            marks.Plan(self, [enemy], config, actual, ledger.Owned);
            Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1150, observed));
            PvpMarks.UpdateLocal(local, marks.Desired, observed);
            Assert.AreEqual(enemy.Id, local[slot]);
            enemy.Height = 24.01f;
            Assert.AreEqual(slot, ledger.Next(actual, marks.Desired, 1200, observed));
            Assert.AreEqual(0u, marks.Desired[slot]);
            PvpMarks.UpdateLocal(local, marks.Desired, observed);
            Assert.AreEqual(0u, local[slot]);
            times[slot]++;
            ledger.Observe(actual, times, 1400);
            Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 7500, observed));
            enemy.Height = 0;
            marks.Plan(self, [enemy], config, local, local);
            Assert.DoesNotContain(enemy.Id, marks.Desired);
            enemy.Distance = 30;
            marks.Plan(self, [enemy], config, local, local);
            Assert.AreEqual(enemy.Id, marks.Desired[8]);
        }
    }

    [TestMethod]
    public void DistanceCleanupRequiresValidEnemyEvidenceAndOverridesClusterPriority()
    {
        var target = Actor(2, 34, z: 41);
        config.Cluster = true;
        config.ClusterSlot = 2;
        config.ClusterRange = 60;
        config.Normalize();
        Assert.AreEqual(40, config.ClusterRange);
        actual[2] = owned[2] = target.Id;
        marks.Plan(self, [target], config, actual, owned, target.Id);
        Assert.AreEqual(0u, marks.Desired[2]);
        Assert.IsFalse(PvpMarks.ShouldClear(observed, target.Id));
        observed[target.Id] = target;
        Assert.IsTrue(PvpMarks.ShouldClear(observed, target.Id));
        target.Enemy = false;
        Assert.IsFalse(PvpMarks.ShouldClear(observed, target.Id));
        target.Enemy = true;
        foreach (var distance in new[] { float.NaN, float.PositiveInfinity, 40f })
        {
            target.Distance = distance;
            Assert.IsFalse(PvpMarks.ShouldClear(observed, target.Id));
        }
    }

    [TestMethod]
    public void EmptySlotsComeFirstThenTheLowestHpTargetCanTakeAnOwnedNumber()
    {
        var ledger = new PvpMarkLedger();
        actual[4] = 10;
        ledger.Sent(4, 10, 1000);
        ledger.Observe(actual, times, 1100);
        var next = Actor(11, hp: 10);
        marks.Plan(self, [next], config, actual, ledger.Owned);
        Assert.AreEqual(14, ledger.Next(actual, marks.Desired, 1200, observed));
        foreach (var slot in new[] { 14, 15, 16 })
        {
            actual[slot] = (uint)slot;
            ledger.Sent(slot, actual[slot], 1300);
        }
        ledger.Observe(actual, times, 1400);
        marks.Plan(self, [next, Actor(10, hp: 10000), Actor(14, hp: 2000), Actor(15, hp: 3000),
            Actor(16, hp: 4000)], config, actual, ledger.Owned);
        var change = ledger.Next(actual, marks.Desired, 1500, observed);
        Assert.AreEqual(4, change);
        Assert.AreEqual(next.Id, marks.Desired[change]);
        ledger.Sent(change, next.Id, 1500);
        PvpMarks.UpdateLocal(actual, marks.Desired, observed);
        ledger.Observe(actual, times, 1550);
        Assert.AreEqual(11u, actual[4]);
        Assert.AreEqual(11u, ledger.Owned[4]);
        Assert.DoesNotContain(10u, actual);
        actual[0] = 12;
        marks.Desired[4] = 12;
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 1600, observed));
        marks.Desired[4] = 10;
        Assert.AreEqual(4, ledger.Next(actual, marks.Desired, 1650, observed));
    }

    [TestMethod]
    public void ExpiredClusterPriorityAndPlayerDeathDoNotClearLivingTargets()
    {
        var target = Actor(8);
        observed[target.Id] = target;
        var ledger = new PvpMarkLedger();
        var settings = new PvpMarkSettings { Cluster = true, LocalOnly = true };
        marks.Plan(self, [target], settings, actual, ledger.Owned, target.Id);
        var slot = settings.ClusterSlot;
        ledger.Sent(slot, target.Id, 1000);
        PvpMarks.UpdateLocal(actual, marks.Desired, observed);
        ledger.Observe(actual, times, 1200);
        marks.Plan(self, [target], settings, actual, ledger.Owned);
        Assert.AreEqual(0u, marks.Desired[slot]);
        self.Dead = true;
        target.Targetable = false;
        Assert.AreEqual(-1, ledger.Next(actual, marks.Desired, 12000, observed));
        PvpMarks.UpdateLocal(actual, marks.Desired, observed);
        Assert.AreEqual(target.Id, actual[slot]);
        target.Dead = true;
        Assert.AreEqual(slot, ledger.Next(actual, marks.Desired, 13000, observed));
        PvpMarks.UpdateLocal(actual, marks.Desired, observed);
        Assert.AreEqual(0u, actual[slot]);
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
