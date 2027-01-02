using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KeitaToolbox.CoreChecks.PvpTestData;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpRotationTests
{
    [TestMethod]
    public void EachJobCanUseItsBasicSkillAndRespectsBothDisabledLists()
    {
        (uint Job, uint Id)[] basic =
        [
            (19, 29058), (21, 29074), (32, 29085), (37, 29098),
            (24, 29223), (28, 29231), (33, 29242), (40, 29256),
            (20, 29475), (22, 29486), (30, 29500), (34, 29523), (39, 29538),
            (41, 39157), (23, 29391), (31, 29402), (38, 29416),
            (25, 29649), (27, 29664), (35, 41486), (42, 39191),
        ];
        Assert.AreEqual(PvpJobs.All.Length, basic.Length);
        foreach (var (job, action) in basic)
        {
            var enemy = Actor(2, z: 2);
            var b = Battle(job, enemy);
            b.Mode = PvpRunMode.Auto;
            b.Selected = b.SelectTarget();
            b.Ready = move => move.Action == action;
            b.Describe = id => new(id, 1, 25, 0, 0, Gcd: true);
            Assert.AreEqual(action, b.Rotate()?.Action, PvpJobs.Name(job));
            b.Settings.Rotation.Disabled.Add(action);
            Assert.IsNull(b.Rotate(), PvpJobs.Name(job));
            b.Settings.Rotation.Disabled.Clear();
            b.Settings.Rotation.For(job).DisabledSkills.Add(action);
            Assert.IsNull(b.Rotate(), PvpJobs.Name(job));
            b.Settings.Rotation.For(job).DisabledSkills.Clear();
            b.Mode = PvpRunMode.Off;
            Assert.IsNull(b.Rotate(), PvpJobs.Name(job));
        }
    }

    [TestMethod]
    public void GuardianUsesItsOwnThresholdAndRequiresAPartyMemberWithinTenYalms()
    {
        var ally = Actor(2, 24, hp: 48000, z: 8, enemy: false);
        var other = Actor(3, 22, hp: 1000, z: 4, enemy: false);
        ally.Party = true;
        var b = Battle(19, ally, other);
        b.Self.Hp = 15000;
        b.Mode = PvpRunMode.Manual;
        b.Settings.Rotation.HealPercent = 50;
        var job = b.Settings.Rotation.For(19);
        job.Guardian = true;
        job.GuardianHp = 80;
        b.Ready = m => m.Action == 29066;
        Assert.AreSame(ally, b.Rotate()?.Target);
        ally.Height = 6;
        Assert.IsNull(b.Rotate());
        ally.Height = 5.9f;
        Assert.AreEqual(29066u, b.Rotate()?.Action);
        job.Guardian = false;
        Assert.IsNull(b.Rotate());
        job.HallowedHp = 80;
        b.Self.Buff(1302);
        Assert.AreSame(ally, b.Rotate()?.Target);
    }

    [TestMethod]
    public void FriendlyCleansesDoNotNeedAnEnemyOrMissingHp()
    {
        foreach (var (job, action) in new[] { (24u, 29227u), (23u, 29400u) })
        {
            var ally = Actor(2, 22, enemy: false).Buff(1343);
            ally.Party = true;
            var b = Battle(job, ally);
            b.Mode = PvpRunMode.Auto;
            b.Settings.Rotation.For(job).Esuna = true;
            b.Describe = id => new(id, 1, 30, 0, 0, Friendly: true, Hostile: false);
            Assert.AreEqual(action, b.Rotate()?.Action);
            Assert.AreSame(ally, b.Rotate()?.Target);
            b.Settings.Rotation.For(job).Esuna = false;
            Assert.IsNull(b.Rotate());
            b.Self.Buff(1343);
            Assert.AreSame(b.Self, b.Rotate()?.Target);
        }
    }

    [TestMethod]
    public void ManualTargetDoesNotFallBackToAnotherEnemy()
    {
        var b = Battle(22, Actor(2, z: 2), Actor(3, hp: 2400, z: 2));
        b.Mode = PvpRunMode.Manual;
        Assert.IsNull(b.SelectTarget());
        b.Current = 2;
        b.Selected = b.SelectTarget();
        b.Ready = move => move.Action == 29486;
        Assert.AreEqual(2u, b.Rotate()?.Target.Id);
        b.Selected!.Hp = 0;
        Assert.IsNull(b.SelectTarget());
        Assert.IsNull(b.Rotate());
    }

    [TestMethod]
    public void AdjustedAndTransformedActionsUseTheCurrentButton()
    {
        var b = Battle(22, Actor(2));
        b.Selected = b.Enemies[0];
        b.Mode = PvpRunMode.Auto;
        b.Ready = m => m.Action is 29495 or 29486;
        Assert.AreEqual(29486u, b.Rotate()?.Action);
        b.Adjust = id => id == 29494 ? 29495u : id;
        Assert.AreEqual(29495u, b.Rotate()?.Action);
        b.Settings.Rotation.For(22).Priority.Add(29486);
        Assert.AreEqual(29486u, b.Rotate()?.Action);
        b.Settings.Rotation.For(22).Priority.Clear();
        Assert.AreEqual(29495u, b.Rotate()?.Action);
    }

    [TestMethod]
    public void MobileCastsRemainAvailableAndUnavailableGroundActionsAreSkipped()
    {
        var b = Battle(31, Actor(2));
        b.Selected = b.Enemies[0];
        b.Mode = PvpRunMode.Auto;
        b.Ready = m => m.Action is 29402 or 29412;
        b.Describe = id => id == 29412 ? new(id, 7, 25, 5, 0, Ground: true, Hostile: false) :
            new(id, 1, 25, 0, 0, Gcd: true, Cast: true);
        b.GroundReady = _ => false;
        b.Moving = true;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
        Assert.IsFalse(b.Describe(29391).RequiresStillness);
        Assert.IsTrue(b.Describe(29649).RequiresStillness);
        b.Moving = false;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
        b.GroundReady = _ => true;
        Assert.AreEqual(29412u, b.Rotate()?.Action);
        b.Settings.Rotation.Abilities = false;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
    }

    [TestMethod]
    public void ManualInsertionParsesNamesWithSpacesAndRejectsUnboundedTimes()
    {
        Assert.IsTrue(PvpRequests.Parse("High Jump-1.5", out var name, out var duration));
        Assert.AreEqual("High Jump", name);
        Assert.AreEqual(1500, duration);
        Assert.IsTrue(PvpRequests.Parse("29493-0.1", out _, out duration));
        Assert.AreEqual(100, duration);
        foreach (var invalid in new[] { "高跳", "-1", "高跳-", "高跳-0", "高跳-31", "高跳-NaN", "高跳-Infinity", "高跳-4e12" })
            Assert.IsFalse(PvpRequests.Parse(invalid, out _, out _), invalid);
        Assert.AreEqual(29493u, PvpRequests.Movement(22, false));
        Assert.AreEqual(29494u, PvpRequests.Movement(22, true));
        Assert.AreEqual(29532u, PvpRequests.Movement(34, false));
        Assert.AreEqual(29667u, PvpRequests.Movement(27, false));
        Assert.AreEqual(0u, PvpRequests.Movement(27, true));
    }

    [TestMethod]
    public void ReorderedPrioritiesPreserveTheReservedPass()
    {
        var b = Battle(41, Actor(2));
        b.Mode = PvpRunMode.Auto;
        b.Selected = b.Enemies[0];
        b.Ready = m => m.Action is 39168 or 39157;
        b.Settings.Rotation.For(41).Priority.Add(39168);
        b.Charges = _ => 1;
        Assert.AreEqual(39157u, b.Rotate()?.Action);
        b.Charges = _ => 2;
        Assert.AreEqual(39168u, b.Rotate()?.Action);
        b.Charges = _ => 1;
        b.Ready = m => m.Action == 39168;
        Assert.AreEqual(39168u, b.Rotate()?.Action);

        b = Battle(23, Actor(2));
        b.Mode = PvpRunMode.Auto;
        b.Selected = b.Enemies[0];
        b.Self.Buff(3138).Buff(3137);
        b.Ready = m => m.Action is 29393 or 29392;
        b.Settings.Rotation.For(23).Priority.AddRange([41464, 29393]);
        Assert.AreEqual(29392u, b.Rotate()?.Action);
        b.Ready = m => m.Action == 29393;
        Assert.AreEqual(29393u, b.Rotate()?.Action);
    }

    [TestMethod]
    public void NextActionRechecksTargetAndAutoHealingReserve()
    {
        var b = Battle(22, Actor(2), Actor(3));
        b.Mode = PvpRunMode.Manual;
        b.Describe = id => new(id, 1, 25, 0, 0, Gcd: true);
        b.Ready = m => m.Action == 29486;
        var q = new PvpRequests();
        Assert.IsFalse(q.Add(new(0, b.Now + 600, 0)));
        Assert.IsTrue(q.Add(new(0, b.Now + 600, 0, NextAction: true)));
        var request = q.First(b.Now, b.Mode)!.Value;
        b.Selected = b.Enemies[0];
        Assert.AreEqual(2u, b.Requested(request)?.Target.Id);
        b.Selected = b.Enemies[1];
        b.Self.Hp = 29999;
        b.Self.Mp = 2000;
        Assert.IsFalse(b.Settings.Survival.Recuperate);
        Assert.AreEqual(3u, b.Requested(request)?.Target.Id);
        b.Settings.Survival.Recuperate = true;
        Assert.IsNull(b.Requested(request));
        b.Self.Mp = 1999;
        Assert.AreEqual(3u, b.Requested(request)?.Target.Id);
        b.Self.Mp = 2000;
        b.Self.Hp = 30000;
        Assert.AreEqual(3u, b.Requested(request)?.Target.Id);
        b.Mode = PvpRunMode.Teach;
        Assert.IsNull(b.Requested(request));
        q.Complete(0);
        Assert.IsFalse(q.Active);
    }

    [TestMethod]
    public void PictomancerShieldRespectsImportedThresholdAndExplicitDisable()
    {
        var b = Battle(42, Actor(2));
        var s = b.Settings.Survival;
        s.Defensives = true;
        var o = b.Settings.Rotation.For(42);
        o.Tempera = 65;
        b.Self.Hp = 39000;
        Assert.IsNull(b.Survive());
        s.Overrides[39211] = new() { Enabled = true, Percent = 65 };
        Assert.AreEqual(39211u, b.Survive()?.Action);
        o.Defensives[39211] = 0;
        Assert.IsNull(b.Survive());
        o.Defensives[39211] = 75;
        b.Self.Buff(4114);
        Assert.IsNull(b.Survive());
        s.Overrides.Clear();
        Assert.AreEqual(65, PvpDefense.All.Single(row => row.Action == 39211).Percent(s, o));
    }

    [TestMethod]
    public void InsertionCancelsOnTimeoutModeChangeOrQueueClear()
    {
        var q = new PvpRequests();
        q.Add(new(29493, 1800, 1));
        q.Add(new(29493, 1900, 2));
        q.Add(new(29494, 1800, 2));
        Assert.AreEqual(2u, q.First(1000, PvpRunMode.Manual)?.Target);
        q.Complete(29493);
        Assert.AreEqual(29494u, q.First(1001, PvpRunMode.Auto)?.Id);
        Assert.IsNull(q.First(1800, PvpRunMode.Auto));
        q.Add(new(29493, 1900, 2));
        Assert.IsNull(q.First(1800, PvpRunMode.Off));
        q.Add(new(29097, 2000, 0, true));
        Assert.IsNotNull(q.First(1800, PvpRunMode.Off));
        Assert.IsNull(q.First(1800, PvpRunMode.Teach));
        q.Add(new(29494, 2000, 2));
        q.Clear();
        Assert.IsFalse(q.Active);
    }

    [TestMethod]
    public void InsertedActionsCannotFollowAnInvalidOrProtectedEnemy()
    {
        var b = Battle(22, Actor(2, 34), Actor(3));
        b.Mode = PvpRunMode.Manual;
        b.Selected = b.Enemies[1];
        var request = new PvpRequest(29493, b.Now + 500, 2);
        Assert.AreEqual(2u, b.Requested(request)?.Target.Id);
        b.Settings.Rotation.For(22).DisabledSkills.Add(29493);
        Assert.IsNull(b.Requested(request));
        b.Settings.Rotation.For(22).DisabledSkills.Clear();
        b.Settings.Targets.AvoidChiten = true;
        b.Enemies[0].Buff(1240);
        Assert.IsNull(b.Requested(request));
        b.Units.Remove(2);
        Assert.IsNull(b.Requested(request));
        b.Mode = PvpRunMode.Teach;
        Assert.IsNull(b.Requested(request with { Target = 3 }));
    }

    [TestMethod]
    public void ExplicitEventideRequiresDirectionSettingAndCountsBothSides()
    {
        var b = Battle(32, Actor(2, z: 8), Actor(3, z: -8), Actor(4, x: 6, z: 1));
        b.Describe = id => new(id, 4, 0, 30, 6, Hostile: false);
        var l = b.Settings.Limit;
        var q = new PvpRequest(29097, b.Now + 3000, 0, true);
        Assert.IsNull(b.Requested(q));
        l.OptimizeKnight = true;
        Assert.IsNull(b.Limit([29097]));
        Assert.AreEqual(2, b.Requested(q)?.Hits);
        l.Minimum = 3;
        Assert.IsNull(b.Requested(q));
        l.Minimum = 2;
        l.KnightMode = 0;
        b.Current = 4;
        Assert.IsNull(b.Requested(q));
        b.Current = 3;
        Assert.AreEqual(3u, b.Requested(q)?.Target.Id);
        b.Mode = PvpRunMode.Teach;
        Assert.IsNull(b.Requested(q));
    }

    [TestMethod]
    public void GroundHealingAndDashesAreExcludedFromHostileAreaSearch()
    {
        var ally = Actor(2, 23, hp: 15000, enemy: false);
        var b = Battle(28, ally, Actor(3));
        b.Mode = PvpRunMode.Manual;
        b.Describe = id => new(id, 7, 30, 5, 0, Hostile: false, Ground: true);
        Assert.IsFalse(b.Describe(29237).EnemyArea);
        Assert.IsFalse(b.Describe(29513).EnemyArea);
        Assert.IsFalse(b.Describe(29266).EnemyArea);
        Assert.IsTrue(b.Describe(29412).EnemyArea);
        Assert.IsTrue(new PvpShape(29097, 4, 0, 30, 6, Hostile: false).EnemyArea);
        Assert.IsFalse(new PvpShape(29236, 2, 0, 15, 0, Hostile: false).EnemyArea);
        Assert.AreEqual(ally.Position, b.Requested(new(29237, b.Now + 500, ally.Id))?.Point);
        Assert.AreEqual(b.Self.Position, b.Requested(new(29237, b.Now + 500, 3))?.Point);
    }

    [TestMethod]
    public void SelfGroundActionsNeverUseEnemyAltitudeOrCoordinates()
    {
        var enemy = Actor(2, hp: 1000, z: 7);
        enemy.Height = 1.8f;
        enemy.Position += Vector3.UnitY * 1.8f;
        var b = Battle(42, enemy);
        var shape = new PvpShape(39215, 2, 0, 8, 0, Ground: true, Hostile: false);
        b.Settings.Limit.Enabled = true;
        b.Settings.Limit.For(42).Mode = PvpLbMode.Offensive;
        b.Describe = _ => shape;
        Assert.AreEqual(b.Self.Position, b.Limit([39215])?.Point);
        Assert.AreEqual(b.Self.Position, PvpAoe.Solve(b.Self, b.Enemies, shape, 1, 3)?.Point);
    }

    [TestMethod]
    public void SouthernCrossCanBeCastOnSelfAndUsesCrossGeometry()
    {
        var b = Battle(35, Actor(2, z: 10), Actor(3, z: 11), Actor(4, hp: 1000, enemy: false));
        b.Self.Hp = 5000;
        b.Settings.Limit.Enabled = true;
        b.Describe = id => new(id, 11, 30, 15, 6, Friendly: true, CanSelf: true);
        Assert.AreSame(b.Self, b.Limit([41498])?.Target);
        Assert.IsTrue(PvpGeometry.Hits(Vector2.UnitX, new(1, 14), 11, 15, 6));
        Assert.IsFalse(PvpGeometry.Hits(Vector2.UnitX, new(4, 4), 11, 15, 6));
        Assert.IsFalse(PvpGeometry.Hits(Vector2.UnitX, new(16, 1), 11, 15, 6));
    }

    [TestMethod]
    public void GroundSelectionValidatesEachNearbyUnitOnlyOnce()
    {
        var b = Battle(31, Actor(2, z: 24), Actor(3, z: 28), Actor(4, z: 26), Actor(5, z: 70));
        var calls = 0;
        var aim = PvpAoe.Solve(b.Self, b.Enemies, new(29412, 7, 25, 5, 0, Ground: true, Hostile: false),
            3, 3, _ => { calls++; return true; });
        Assert.AreEqual(3, calls);
        Assert.AreEqual(3, aim?.Hits);
    }

    [TestMethod]
    public void ThirtyYalmMarkersAccountForElevation()
    {
        var enemy = Actor(2, 34, hp: 1000, z: 24).Buff(1240);
        var b = Battle(22, enemy);
        var marks = new PvpMarks();
        b.Settings.Marks.Chiten = true;
        b.Settings.Marks.Wounded = true;
        enemy.Height = 18.01f;
        marks.Plan(b.Self, b.Enemies, b.Settings.Marks, new uint[17], new uint[17]);
        CollectionAssert.DoesNotContain(marks.Desired, 2u);
        enemy.Height = 18f;
        marks.Plan(b.Self, b.Enemies, b.Settings.Marks, new uint[17], new uint[17]);
        Assert.AreEqual(2u, marks.Desired[8]);
    }
}
