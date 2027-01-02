using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KeitaToolbox.CoreChecks.PvpTestData;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpDecisionTests
{
    private static PvpCombat Rotation(uint job, params uint[] enabled)
    {
        var b = Battle(job, Actor(2, z: 15));
        b.Mode = PvpRunMode.Auto;
        b.Selected = b.Enemies[0];
        b.Ready = move => enabled.Contains(move.Action);
        return b;
    }

    [TestMethod]
    public void DragoonKeepsLifeUntilStarcrossAndDelaysGeirskogulFollowup()
    {
        var b = Rotation(22, 29492, 41450);
        b.Adjust = id => id switch { 29491 => 29492, 29486 => 41450, _ => id };
        b.Self.Buff(3177).Buff(4302).Buff(4404, duration: 1);
        b.Selected!.Hp = 1000;
        Assert.AreEqual(41450u, b.Rotate()?.Action);
        b.Self.Statuses.RemoveAll(s => s.Id == 4302);
        Assert.AreEqual(29492u, b.Rotate()?.Action);
        b.Selected.Hp = b.Selected.MaxHp;
        Assert.AreEqual(29492u, b.Rotate()?.Action);
        b.Self.Statuses.RemoveAll(s => s.Id == 4404);
        b.Adjust = id => id == 29491 ? 29492u : id;
        Assert.IsNull(b.Rotate());
    }

    [TestMethod]
    [DataRow(3214, 30897)]
    [DataRow(3215, 29654)]
    public void StationaryIceUsesTheAdjustedIceButton(int status, int action)
    {
        var b = Rotation(25, 29649, (uint)action);
        b.Self.Buff((uint)status);
        b.Settings.Rotation.For(25).PreferIce = true;
        b.Adjust = id => id == 29653 ? (uint)action : id;
        Assert.AreEqual((uint)action, b.Rotate()?.Action);
    }

    [TestMethod]
    [DataRow(23, 29400)]
    [DataRow(24, 29227)]
    public void ANewControlHasItsOwnWindowAndJobCleansesConsumeIt(int job, int cleanse)
    {
        var b = Battle((uint)job);
        b.Mode = PvpRunMode.Auto;
        var s = b.Settings.Survival;
        s.Purify = true;
        b.Self.Buff(1344, 2);
        Assert.IsNotNull(b.Survive());
        b.Now += 1600;
        Assert.IsNull(b.Survive());
        b.Self.Buff(1343, 3);
        var action = b.Survive();
        Assert.AreEqual((uint)cleanse, action?.Action);
        b.Committed(action!.Value);
        b.Now += 150;
        Assert.IsNull(b.Survive());
        Assert.IsNull(b.Rotate());
        s.Purify = false;
        Assert.IsNull(b.Survive());
        s.Purify = true;
        Assert.IsNull(b.Survive());
        s.Purify = false;
        b.Self.Statuses.RemoveAt(1);
        Assert.IsNull(b.Survive());
        b.Self.Buff(1343, 3);
        s.Purify = true;
        Assert.IsNotNull(b.Survive());
    }

    [TestMethod]
    public void SamuraiPreventsAnIncomingControlButCleansesAnExistingOneWithPurify()
    {
        var b = Battle(34);
        b.Mode = PvpRunMode.Auto;
        var s = b.Settings.Survival;
        s.Purify = true;
        b.Threats.Observe(new(2, 1, 1, b.Now, Status: 1343), s, true, false);
        Assert.AreEqual(29536u, b.Survive()?.Action);
        b.Self.Buff(1343);
        Assert.AreEqual(29056u, b.Survive()?.Action);
        foreach (uint id in new uint[] { 1303, 1320, 4096 })
        {
            b.Self.Buff(id);
            Assert.IsNull(b.Survive());
            b.Self.Statuses.RemoveAt(1);
        }
        s.PurifyMin = s.AoeMinMs = 500;
        s.PurifyMax = s.AoeMaxMs = 50;
        s.AoePurify = true;
        b.Threats.Observe(new(2, 1, 29094, b.Now), s, false, true);
        Assert.IsNull(b.Survive());
        b.Now += 500;
        Assert.AreEqual(29056u, b.Survive()?.Action);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void SamuraiNeverSpendsMeikyoOnProximityAlone(bool prePurify, bool aoePurify)
    {
        var b = Battle(34, Actor(2, z: 3));
        b.Mode = PvpRunMode.Auto;
        b.Selected = b.Enemies[0];
        b.Settings.Rotation.For(34).Priority.Add(29536);
        b.Settings.Survival.Purify = true;
        b.Settings.Survival.PrePurify = prePurify;
        b.Settings.Survival.AoePurify = aoePurify;
        b.Ready = move => move.Action == 29536;
        b.Describe = id => new(id, 1, 0, 0, 0, Hostile: false, CanSelf: true);
        Assert.IsNull(b.Survive());
        Assert.IsNull(b.Rotate());
        Assert.IsNull(b.Requested(new(0, b.Now + 1000, 0, NextAction: true)));
        Assert.IsTrue(PvpRotation.Jobs[34].Contains(29536));
        Assert.AreEqual(29536u, b.Requested(new(29536, b.Now + 1000, 0))?.Action);
    }

    [TestMethod]
    [DataRow(41454)]
    [DataRow(41455)]
    public void MeikyoFollowupsStayInRotationAndCannotBeUsedAsPrevention(int followup)
    {
        var b = Rotation(34, 29536, (uint)followup, 29056);
        b.Adjust = id => id == 29536 ? (uint)followup : id;
        var s = b.Settings.Survival;
        s.Purify = s.PrePurify = true;
        b.Threats.Observe(new(2, 1, 1, b.Now, Status: 1343), s, true, false);
        Assert.AreEqual(29056u, b.Survive()?.Action);
        Assert.AreEqual((uint)followup, b.Rotate()?.Action);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MeikyoRequiresTheMatchingPredictionToStillBeEnabled(bool area)
    {
        var b = Battle(34);
        b.Mode = PvpRunMode.Auto;
        var s = b.Settings.Survival;
        s.Purify = s.PrePurify = s.AoePurify = true;
        s.PurifyMin = s.PurifyMax = s.AoeMinMs = s.AoeMaxMs = 200;
        var hit = area ? new PvpEvent(2, 0, 29094, b.Now) : new PvpEvent(2, 1, 1, b.Now, Status: 1343);
        b.Threats.Observe(hit, s, !area, area);
        Assert.IsNull(b.Survive());
        s.PrePurify = area;
        s.AoePurify = !area;
        b.Now += 200;
        Assert.IsNull(b.Survive());
        s.PrePurify = s.AoePurify = true;
        Assert.IsNull(b.Survive());
        b.Threats.Observe(hit with { Time = b.Now }, s, !area, area);
        b.Now += 200;
        var move = b.Survive();
        Assert.AreEqual(29536u, move?.Action);
        b.Committed(move!.Value);
        Assert.IsNull(b.Survive());
    }

    [TestMethod]
    public void FastActionAloneDoesNotQualifyAsAPredictedStatus()
    {
        var b = Battle(34);
        b.Mode = PvpRunMode.Auto;
        var s = b.Settings.Survival;
        s.Purify = s.PrePurify = s.FastBlota = true;
        b.Threats.Observe(new(2, 1, 29081, b.Now), s, true, false);
        var move = b.Survive();
        Assert.AreEqual(29056u, move?.Action);
        b.Committed(move!.Value);
        var hit = new PvpEvent(2, 1, 29081, b.Now, Sequence: 25);
        b.Threats.Observe(hit, s, true, false);
        b.Threats.Observe(hit with { Sequence = 24, Primary = false, Status = 1343 }, s, true, false);
        Assert.AreEqual(29056u, b.Survive()?.Action);
        b.Threats.Observe(hit with { Primary = false, Status = 1343 }, s, true, false);
        Assert.AreEqual(29536u, b.Survive()?.Action);
    }

    [TestMethod]
    public void DisablingPurifyDiscardsPredictionsUntilAnotherEvent()
    {
        var b = Battle(34);
        b.Mode = PvpRunMode.Auto;
        var s = b.Settings.Survival;
        s.Purify = s.PrePurify = true;
        var hit = new PvpEvent(2, 1, 1, b.Now, Status: 1343);
        b.Threats.Observe(hit, s, true, false);
        s.Purify = false;
        Assert.IsNull(b.Survive());
        b.Threats.Observe(hit, s, true, false);
        s.Purify = true;
        Assert.IsNull(b.Survive());
        b.Threats.Observe(hit, s, true, false);
        s.PurifyStatuses.Remove(1343);
        Assert.IsNull(b.Survive());
    }

    [TestMethod]
    public void DefensiveConflictsRequireTheRightJobBuffAndCaster()
    {
        var b = Battle(19);
        b.Self.Hp = 5000;
        var s = b.Settings.Survival;
        s.Defensives = true;
        s.Overrides[43244] = new() { Enabled = true, Percent = 60 };
        b.Self.Buff(4295, 2);
        Assert.AreEqual(43244u, b.Survive()?.Action);
        b.Self.Buff(1978);
        Assert.IsNull(b.Survive());
        b.Self.Statuses.Clear();
        b.Self.Buff(1302);
        s.Guard = true;
        Assert.IsNull(b.Survive());
        var gnb = Battle(37);
        gnb.Self.Hp = 10000;
        gnb.Self.Buff(3202, 3).Buff(4295, 2);
        gnb.Settings.Survival.Shields = true;
        Assert.IsNull(gnb.Survive());
        gnb.Settings.Survival.Defensives = true;
        Assert.AreEqual(41443u, gnb.Survive()?.Action);
        gnb.Self.Buff(4295, 1);
        Assert.IsNull(gnb.Survive());
    }

    [TestMethod]
    public void OverlapCornersAndDirectionalShapesUseTheRightExtent()
    {
        foreach (var shape in new[] { 3, 4, 12, 13 })
            Assert.IsTrue(PvpGeometry.Hits(Vector2.Zero, Vector2.Zero, shape, 10, 4));
        foreach (var shape in new[] { 4, 12 })
        {
            Assert.IsTrue(PvpGeometry.Hits(Vector2.UnitY, new(2, 10), shape, 10, 4));
            Assert.IsFalse(PvpGeometry.Hits(Vector2.UnitY, new(2.1f, 5), shape, 10, 4));
            Assert.IsFalse(PvpGeometry.Hits(Vector2.UnitY, new(1, 10.1f), shape, 10, 4));
        }
        Assert.IsFalse(PvpGeometry.Hits(Vector2.UnitY, -Vector2.UnitY, 13, 10));
        Assert.IsTrue(PvpGeometry.Hits(Vector2.UnitY, new(3, 5), 13, 10));
    }

    [TestMethod]
    public void GuardPiercingLimitsCanChooseGuardedEnemies()
    {
        var foe = Actor(2, hp: 5000).Buff(3054);
        foreach (var (job, action) in new[] { (21u, 29083u), (20u, 29485u), (30u, 29515u), (34u, 29537u) })
        {
            var b = Battle(job, foe);
            b.Settings.Limit.Enabled = true;
            b.Settings.Limit.For(job).Mode = PvpLbMode.Offensive;
            Assert.AreSame(foe, b.Limit([action])?.Target);
            Assert.IsNull(b.Limit([29415]));
        }
        Assert.IsTrue(PvpRotation.IgnoresGuard(41430));
    }

    [TestMethod]
    public void SkyHighAndSelfCenteredLimitsRespectBothRangeCaps()
    {
        var foe = Actor(2, hp: 5000, z: 15);
        var b = Battle(22, foe);
        b.Settings.Limit.Enabled = true;
        b.Describe = id => id == 29497 ? new(id, 1, 0, 0, 0, Hostile: false) : new(id, 2, 0, 10, 0, Hostile: false);
        Assert.IsNull(b.Limit([29497]));
        foe.Distance = 9;
        foe.Position = new(0, 0, 9);
        Assert.IsNotNull(b.Limit([29497]));
        b.Settings.Limit.Range = 8;
        Assert.IsNull(b.Limit([29497, 29498]));
    }

    [TestMethod]
    public void EventideWithoutOptimizationUsesCurrentFacingAndFiltersSecondaryHits()
    {
        var foe = Actor(2, hp: 5000, z: 0, x: 6);
        var b = Battle(32, foe, Actor(3, x: -7, z: 0), Actor(4, x: 9, z: 0));
        b.Describe = id => new(id, 4, 0, 30, 6, Hostile: false);
        var l = b.Settings.Limit;
        l.Enabled = true;
        Assert.IsNull(b.Limit([29097]));
        b.Self.Rotation = MathF.PI / 2;
        Assert.AreSame(foe, b.Limit([29097])?.Target);
        l.OptimizeKnight = true;
        b.Enemies[1].Effects.Invulnerable = true;
        b.Enemies[2].Height = 6;
        Assert.IsNull(b.Limit([29097]));
        b.Enemies[2].Height = 4;
        Assert.AreEqual(2, b.Limit([29097])?.Hits);
    }

    [TestMethod]
    public void LongDashesNeedPermissionAndSamuraiCanOptInIndividually()
    {
        foreach (var (job, action) in new[] { (21u, 29084u), (24u, 29229u), (30u, 29510u), (30u, 29707u), (27u, 29667u), (34u, 29532u) })
        {
            var b = Rotation(job, action);
            if (job == 30)
            {
                b.Self.Buff(1317);
                b.Adjust = id => id == 29500 ? action : id;
            }
            Assert.IsNull(b.Rotate(), action.ToString());
            var options = b.Settings.Rotation.For(job);
            if (job == 34) options.Dash = true;
            else options.AllowMovement = true;
            Assert.AreEqual(action, b.Rotate()?.Action);
            if (job == 27)
            {
                b.Self.Buff(4400);
                Assert.IsNull(b.Rotate());
            }
        }
    }

    [TestMethod]
    public void WhiteMageCanPolymorphWhileHoldingGcdAndDancerSkipsExistingPartner()
    {
        var b = Rotation(24, 29228);
        b.Self.Hp = 1000;
        b.Settings.Survival.Recuperate = true;
        Assert.IsTrue(b.HoldGcd);
        Assert.AreEqual(29228u, b.Rotate()?.Action);
        var friend = Actor(3, enemy: false).Buff(2027);
        friend.Party = true;
        b = Battle(38, Actor(2), friend);
        b.Mode = PvpRunMode.Auto;
        b.Selected = b.Enemies[0];
        b.Ready = m => m.Action == 29431;
        b.Describe = id => new(id, 1, 30, 0, 0, Hostile: false, Friendly: true);
        Assert.IsNull(b.Rotate());
        friend.Statuses.Clear();
        Assert.AreSame(friend, b.Rotate()?.Target);
    }

    [TestMethod]
    public void AoeChecksHeightRelativeToImpactAndRequiresVisibility()
    {
        var a = Actor(2);
        var b = Actor(3);
        var c = Battle(21, a, b);
        c.Selected = a;
        c.Ready = move => move.Action == 29084;
        c.Describe = id => new(id, 2, 20, 5, 0);
        c.Settings.Rotation.AoeCounts[29084] = 2;
        foreach (var mode in new[] { PvpRunMode.Auto, PvpRunMode.Manual })
        {
            c.Mode = mode;
            a.Height = b.Height = 8;
            c.Visible = _ => true;
            Assert.IsNotNull(c.Rotate());
            a.Height = 4.5f;
            b.Height = -4.5f;
            Assert.IsNull(c.Rotate());
            a.Height = b.Height;
            c.Visible = unit => unit.Id != b.Id;
            Assert.IsNull(c.Rotate());
        }
    }

    [TestMethod]
    public void SamuraiUsesOwnDebuffAndCountsOnlyHittableTargets()
    {
        var a = Actor(2, z: 21).Buff(3202, 3, 0.1f).Buff(3202, 1, 5);
        var b = Actor(3, z: 20).Buff(3202, 1, 1);
        var c = Battle(34, a, b, Actor(4, z: 19).Buff(3202, 1), Actor(5, z: 18).Buff(3202, 1));
        c.Enemies[2].Height = 6;
        c.Enemies[3].Effects.Invulnerable = true;
        c.Settings.Finish.Samurai = PvpSamurai.Single;
        Assert.AreSame(b, c.Finish()?.Target);
        c.Settings.Finish.Samurai = PvpSamurai.Multi;
        c.Ready = move => move.Target == a;
        Assert.AreEqual(2, c.Finish()?.Hits);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void MultiZantetsukenCannotReachItsMinimumWithProtectedEnemies(bool excludeProtected, bool unmarkedCenter)
    {
        var first = Actor(2, z: 4).Buff(3202, 1);
        var second = Actor(3, z: 5).Buff(3202, 1);
        var b = Battle(34, first, second);
        var f = b.Settings.Finish;
        f.Samurai = PvpSamurai.Multi;
        f.Minimum = 2;
        f.ExcludeProtected = excludeProtected;
        f.UnmarkedCenter = unmarkedCenter;
        second.Effects.Invulnerable = true;
        Assert.IsNull(b.Finish());
        second.Effects.Invulnerable = false;
        second.Blocked = true;
        Assert.IsNull(b.Finish());
        second.Blocked = false;
        Assert.AreEqual(2, b.Finish()?.Hits);
    }

    [TestMethod]
    public void ProtectedCenterDoesNotContributeToTheHitCount()
    {
        var center = Actor(2, z: 5).Buff(3202, 1).Buff(1302);
        var left = Actor(3, z: 5, x: -5).Buff(3202, 1);
        var right = Actor(4, z: 5, x: 5).Buff(3202, 1);
        var b = Battle(34, center, left, right);
        var f = b.Settings.Finish;
        f.Samurai = PvpSamurai.Multi;
        f.ExcludeProtected = false;
        f.UnmarkedCenter = false;
        f.Minimum = 2;
        var move = b.Finish();
        Assert.AreSame(center, move?.Target);
        Assert.AreEqual(2, move?.Hits);
        f.ExcludeProtected = true;
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    public void MultiZantetsukenRanksCentersByActualHitsEvenWhenProtectedTargetsAreAllowed()
    {
        var decoy = Actor(2, hp: 100, z: 3).Buff(3202, 1);
        var immune = Actor(3, z: 4).Buff(3202, 1).Buff(1302);
        var blocked = Actor(4, z: 5).Buff(3202, 1);
        blocked.Blocked = true;
        var best = Actor(5, hp: 30000, z: 15).Buff(3202, 1);
        var other = Actor(6, z: 16).Buff(3202, 1);
        var b = Battle(34, decoy, immune, blocked, best, other);
        var f = b.Settings.Finish;
        f.Samurai = PvpSamurai.Multi;
        f.ExcludeProtected = false;
        f.Minimum = 2;
        var move = b.Finish();
        Assert.AreSame(best, move?.Target);
        Assert.AreEqual(2, move?.Hits);
        f.Minimum = 3;
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    public void LossRatePersistsAcrossWindowBoundariesAndShieldsPreventFalseDoom()
    {
        var unit = Actor(2, hp: 13000);
        var motion = new PvpMotion();
        for (var i = 0; i <= 22; i++)
        {
            unit.Hp = 13000 - i * 500;
            motion.Observe(unit, default, i * 100);
            if (i >= 3) Assert.AreEqual(5000, unit.LossPerSecond);
        }
        Assert.IsTrue(unit.Doomed);
        unit.Shield = 10;
        Assert.IsFalse(unit.Doomed);
    }

    [TestMethod]
    public void UnavailableRequestsYieldToReplacementsAndShukuchiUsesTheTargetPoint()
    {
        var b = Rotation(30, 29501, 29513);
        b.Adjust = id => id == 29500 ? 29501u : id;
        var q = new PvpRequests();
        q.Add(new(29507, b.Now + 1000, 2));
        q.Add(new(29500, b.Now + 1000, 2));
        Assert.AreEqual(29501u, q.Next(b, out var id)?.Action);
        Assert.AreEqual(29500u, id);
        q.Complete(id!.Value);
        Assert.IsNull(q.Next(b, out _));
        Assert.IsTrue(q.Active);
        b.Describe = action => new(action, 7, 20, 1, 0, Ground: true, Hostile: false);
        Assert.AreEqual(b.Selected!.Position, b.Requested(new(29513, b.Now + 1000, 2))?.Point);
    }

    [TestMethod]
    [DataRow(4096)]
    [DataRow(3162)]
    public void ProtectedActionsDoNotCancelChannels(int status)
    {
        var b = Battle(31, Actor(2, hp: 100));
        b.Self.Buff((uint)status);
        b.Settings.Survival.Sprint = b.Settings.Limit.Enabled = b.Settings.Finish.Marksman = true;
        Assert.IsNull(b.Sprint());
        Assert.IsNull(b.Finish());
        b.Settings.Finish.Marksman = false;
        Assert.IsNull(b.Limit([29415]));
    }

    [TestMethod]
    public void AreaSearchSkipsUnreachableCentersAndCannotExtendDashPermission()
    {
        var a = Actor(2, hp: 100, z: 8);
        var b = Actor(3, z: 5);
        var c = Battle(21, a, b);
        c.Selected = b;
        c.Mode = PvpRunMode.Auto;
        c.Settings.Rotation.AoeCounts[29084] = 2;
        c.Ready = move => move.Action == 29084;
        c.Describe = id => new(id, 2, 20, 5, 0);
        Assert.AreSame(b, c.Rotate()?.Target);
        Assert.IsEmpty(c.Settings.Rotation.Jobs);
        c.Settings.Rotation.Movement = true;
        Assert.AreSame(a, c.Rotate()?.Target);
        c.Ready = move => move.Action == 29084 && move.Target != a;
        Assert.AreSame(b, c.Rotate()?.Target);
    }
}
