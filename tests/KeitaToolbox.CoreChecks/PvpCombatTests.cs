using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KeitaToolbox.CoreChecks.PvpTestData;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpCombatTests
{
    [TestMethod]
    public void IndependentFeaturesAreOffAfterMigration()
    {
        var c = new Configuration { Pvp = null! };
        Assert.IsTrue(c.Migrate());
        var p = c.Pvp;
        Assert.IsFalse(p.Marks.Active || p.Marks.Cluster || p.Finish.Active || p.Targets.Enabled ||
            p.Survival.Active || p.Display.Active || p.Limit.Enabled || p.Limit.AcceptPresets || p.Assist.Aoe || p.Assist.Sync);
        Assert.AreEqual(PvpRunMode.Off, p.Rotation.Mode);
        Assert.IsFalse(c.Migrate());
    }

    [TestMethod]
    public void EveryJobHasUniquePresetAndPopulatedRotation()
    {
        var l = new PvpLbSettings();
        Assert.AreEqual(21, PvpJobs.All.Length);
        CollectionAssert.AreEquivalent(PvpJobs.All, l.Rules.Keys.ToArray());
        CollectionAssert.AreEquivalent(PvpJobs.All, PvpRotation.Jobs.Keys.ToArray());
        Assert.AreEqual(20, PvpDefense.All.Length);
        Assert.AreEqual(20, PvpDefense.All.Select(x => x.Action).Distinct().Count());
        foreach (var job in PvpJobs.All)
        {
            var r = PvpRotation.Jobs[job];
            Assert.IsNotEmpty(r.Weaponskills, $"No weaponskill for {job}");
            Assert.IsTrue(r.Actions.All(a => a > 0));
            Assert.AreEqual(PvpLbSource.Preset, l.For(job).Source);
            Assert.AreNotSame(l.Global, l.For(job));
            Assert.IsTrue(PvpLimitBreak.Seconds(job) > 0);
        }
    }

    [TestMethod]
    public void OrdersPreferStickyAndValidTargetsBeforeHp()
    {
        var a = Actor(2, 24, 3000, 10);
        var b = Actor(3, 21, 12000, 2);
        var c = Actor(4, 34, 100).Buff(1240);
        var t = new PvpTargetSettings();
        PvpUnit? Best() => PvpSelection.Best([a, b, c], t, 3, t.Range, true);
        Assert.AreSame(a, Best());
        b.Sticky = true;
        Assert.AreSame(b, Best());
        b.Hp = 30000;
        Assert.AreSame(a, Best());
        a.Effects.Guarded = true;
        Assert.IsNull(Best());
        t.AvoidChiten = false;
        Assert.AreSame(c, Best());
        t.LowOnly = false;
        t.Sticky = false;
        t.Orders = [PvpOrder.Tank];
        Assert.AreSame(b, Best());
        t.Orders = [PvpOrder.Pressure];
        c.Pressure = 2;
        Assert.AreSame(c, Best());
        b.Npc = 4822;
        t.IceA = true;
        Assert.AreSame(b, Best());
        Assert.AreSame(c, PvpSelection.Best([a, b, c], t, 0, 20, false, filter: e => e.Id != 3));
    }

    [TestMethod]
    public void PvpSettingsPreserveDeletedPresetsAndOrderedListsAcrossReload()
    {
        var p = new PvpSettings();
        p.Survival.GuardActions.Clear();
        p.Survival.Responses = [43254, 41510];
        p.Targets.Orders = [PvpOrder.Pressure, PvpOrder.Healer];
        p.Assist.Actions = [29405];
        p.Limit.Rules.Remove(31);
        p.Display.Cooldowns.Clear();
        p.Limit.For(22).Source = PvpLbSource.User;
        p.Marks.Dancer.Text = "近处{count}人";
        p.Marks.Incoming = true;
        p.Targets.Index = 40;
        var settings = new Newtonsoft.Json.JsonSerializerSettings
        {
            TypeNameHandling = Newtonsoft.Json.TypeNameHandling.Objects,
        };
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(p, settings);
        var read = Newtonsoft.Json.JsonConvert.DeserializeObject<PvpSettings>(json, settings)!;
        Assert.AreEqual(1, read.Targets.Index);
        Assert.IsEmpty(read.Survival.GuardActions);
        Assert.IsEmpty(read.Display.Cooldowns);
        CollectionAssert.AreEqual(p.Targets.Orders, read.Targets.Orders);
        CollectionAssert.AreEqual(p.Survival.Responses, read.Survival.Responses);
        CollectionAssert.AreEqual(new uint[] { 29405 }, read.Assist.Actions.ToArray());
        Assert.IsTrue(read.Marks.Incoming);
        Assert.AreEqual(p.Marks.Dancer.Text, read.Marks.Dancer.Text);
        Assert.AreSame(read.Limit.Global, read.Limit.For(31));
        Assert.AreEqual(PvpLbSource.User, read.Limit.For(22).Source);
        Assert.AreEqual(read.Display.FocusColor, p.Display.FocusColor);
    }

    [TestMethod]
    public void InvalidPartialSettingsAreCorrectedBeforeUse()
    {
        var p = new PvpSettings();
        p.Targets.Index = 9;
        p.Targets.Orders = [(PvpOrder)99, PvpOrder.Tank, PvpOrder.Tank];
        p.Marks.Rear = null!;
        p.Marks.ApproachSpeed = float.NaN;
        p.Marks.RearCount = 200;
        p.Finish.NinjaFloor = 51;
        p.Finish.NinjaHp = 11;
        p.Survival.PurifyMin = 5010;
        p.Survival.PurifyMax = 50;
        p.Rotation.Mode = (PvpRunMode)55;
        p.Limit.Duties = (PvpDuty)255;
        p.Display.Mini.Zoom = float.PositiveInfinity;
        p.Normalize();
        Assert.AreEqual(PvpOrder.Tank, p.Targets.Order);
        Assert.AreEqual(1, p.Targets.Orders.Count);
        Assert.AreEqual(10, p.Finish.NinjaFloor);
        Assert.AreEqual(5000, p.Survival.PurifyMax);
        Assert.IsNotNull(p.Marks.Rear);
        Assert.AreEqual(48, p.Marks.RearCount);
        Assert.AreEqual(1.5f, p.Marks.ApproachSpeed);
        Assert.AreEqual(1f, p.Display.Mini.Zoom);
        Assert.AreEqual(PvpRunMode.Off, p.Rotation.Mode);
        Assert.AreEqual(PvpDuty.All, p.Limit.Duties);
    }

    [TestMethod]
    public void SamuraiRespectsStatusSourceShieldAndRange()
    {
        var other = Actor(2, hp: 100).Buff(3202, 99);
        var unkillable = Actor(3).Buff(3202, 1);
        unkillable.Shield = 1;
        var distant = Actor(4, z: 23).Buff(3202, 1);
        var guarded = Actor(5, hp: 20000).Buff(3202, 1).Buff(3054);
        var b = Battle(34, other, unkillable, distant, guarded);
        b.Settings.Finish.Samurai = PvpSamurai.Single;
        Assert.AreSame(guarded, b.Finish()?.Target);
        guarded.Effects.Invulnerable = true;
        Assert.IsNull(b.Finish());
        unkillable.Hp = 59400;
        Assert.AreSame(unkillable, b.Finish()?.Target);
        b.Settings.Finish.ChainSmite = true;
        b.Committed(b.Finish()!.Value);
        Assert.AreEqual(43248u, b.Finish()?.Action);
        b.Now += 501;
        Assert.AreEqual(29537u, b.Finish()?.Action);
    }

    [TestMethod]
    public void SmiteFollowupUsesEffectTimeAndCannotRepeatAfterItsOwnHit()
    {
        var enemy = Actor(2, hp: 20000, z: 4).Buff(3202, 1);
        var b = Battle(34, enemy);
        b.Settings.Finish.ChainSmite = true;
        b.Committed(new(29537, enemy, "test"));
        b.Now += 800;
        Assert.IsNull(b.Finish());
        b.ObserveOwn(new(1, 2, 29537, b.Now));
        Assert.AreEqual(43248u, b.Finish()?.Action);
        b.Committed(b.Finish()!.Value);
        b.Now += 80;
        b.ObserveOwn(new(1, 2, 29537, b.Now));
        Assert.IsNull(b.Finish());
        b.Now += 90000;
        b.ObserveOwn(new(1, 2, 29537, b.Now));
        Assert.AreEqual(43248u, b.Finish()?.Action);
        b.Now += 500;
        Assert.IsNull(b.Finish());
        b.Committed(new(29537, enemy, "test"));
        b.Committed(new(43248, enemy, "test"));
        b.Now += 2100;
        b.ObserveOwn(new(1, 2, 29537, b.Now));
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    [DataRow(0, 600)]
    [DataRow(50, 600)]
    [DataRow(80, 600)]
    [DataRow(100, 600)]
    [DataRow(150, 600)]
    [DataRow(600, 600)]
    [DataRow(800, 800)]
    [DataRow(1430, 1430)]
    public void ConfirmedZantetsukenLeavesAFullSmiteWindowAfterTheLock(int delay, int readyAfter)
    {
        var enemy = Actor(2, hp: 20000, z: 4).Buff(3202, 1);
        var b = Battle(34, enemy);
        b.Settings.Finish.ChainSmite = true;
        var start = b.Now = 0;
        var gate = new PvpPacketSubmitGate();
        var move = new PvpIntent(29537, enemy, "test", Limit: true);
        Assert.IsTrue(gate.TrackAttempt(new(PvpPacketState.Unconfirmed, 42), move.Snapshot(start)));
        Assert.IsNull(b.Finish());

        b.Now = start + delay;
        var hit = new PvpEvent(1, 2, 29537, b.Now, Sequence: 9000, SourceSequence: 42);
        Assert.IsTrue(gate.TryConfirm(hit, out var confirmed));
        b.Committed(confirmed, gate.AnimationLockUntil);
        b.ObserveOwn(hit);
        if (delay < readyAfter)
        {
            b.Now = start + readyAfter - 1;
            Assert.IsTrue(gate.IsAnimationLocked(b.Now));
            Assert.IsNull(b.Finish());
        }
        b.Now = start + readyAfter;
        Assert.IsFalse(gate.IsAnimationLocked(b.Now));
        Assert.AreEqual(43248u, b.Finish()?.Action);
        b.Now += 499;
        Assert.AreSame(enemy, b.Finish()?.Target);
        b.Now++;
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    public void DelayedZantetsukenConfirmationCannotRepeatAManualSmite()
    {
        var enemy = Actor(2, hp: 20000, z: 4).Buff(3202, 1);
        var b = Battle(34, enemy);
        b.Settings.Finish.ChainSmite = true;
        var move = new PvpIntent(29537, enemy, "test", Limit: true).Snapshot(b.Now);
        b.Now += 300;
        b.ObserveOwn(new(1, 2, 43248, b.Now));
        b.Now += 500;
        b.Committed(move, move.Time + PvpPacketSubmitGate.AnimationLockMs);
        b.ObserveOwn(new(1, 2, 29537, b.Now));
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    public void MultiZantetsukenCanUseAnUnmarkedCenterOnlyWhenRequested()
    {
        var left = Actor(2, z: 12, x: -4).Buff(3202, 1);
        var center = Actor(3, z: 12);
        var right = Actor(4, z: 12, x: 4).Buff(3202, 1);
        var b = Battle(34, left, center, right);
        b.Settings.Finish.Samurai = PvpSamurai.Multi;
        Assert.IsNull(b.Finish());
        b.Settings.Finish.UnmarkedCenter = true;
        var hit = b.Finish();
        Assert.AreSame(center, hit?.Target);
        Assert.AreEqual(2, hit?.Hits);
        right.Effects.Invulnerable = true;
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    public void NinjaDelayRestartsWhenTargetChangesOrHeals()
    {
        var a = Actor(2, hp: 16000);
        var b = Actor(3, hp: 22000);
        var battle = Battle(30, a, b);
        var f = battle.Settings.Finish;
        f.Ninja = true;
        f.NinjaHp = 50;
        f.Delay = 200;
        Assert.IsNull(battle.Finish());
        battle.Now += 150;
        a.Hp = 30000;
        Assert.IsNull(battle.Finish());
        battle.Now += 100;
        Assert.IsNull(battle.Finish());
        battle.Now += 100;
        Assert.AreSame(b, battle.Finish()?.Target);
        battle.Self.Buff(3192);
        Assert.AreEqual(29516u, battle.Finish()?.Action);
        f.CurrentOnly = true;
        battle.Current = 2;
        Assert.IsNull(battle.Finish());
        f.NinjaFloor = 15;
        a.Hp = 2000;
        Assert.IsNull(battle.Finish());
        a.Hp = 29999;
        Assert.IsNull(battle.Finish());
        battle.Now += 201;
        Assert.AreSame(a, battle.Finish()?.Target);
    }

    [TestMethod]
    public void PerfectioNeedsItsReadyStatusAndStrictQuarterHp()
    {
        var e = Actor(2, hp: 14999);
        var b = Battle(39, e);
        b.Settings.Finish.Reaper = true;
        Assert.IsNull(b.Finish());
        b.Self.Buff(4309);
        Assert.AreEqual(41458u, b.Finish()?.Action);
        e.Hp++;
        Assert.IsNull(b.Finish());
    }

    [TestMethod]
    public void SmiteChecksRoleActionAndPredictionDoesNotWasteOnDoomedTarget()
    {
        var e = Actor(2, hp: 9000);
        var b = Battle(34, e);
        b.Settings.Finish.Smite = true;
        Assert.IsNull(b.Finish());
        b.Self.Buff(4488);
        Assert.AreEqual(43248u, b.Finish()?.Action);
        b.Incoming[e.Id] = e.Hp;
        Assert.IsNull(b.Finish());
        b.Incoming.Clear();
        e.Shield = 50;
        Assert.IsNull(b.Finish());
        b.Settings.Finish.PredictSmite = false;
        Assert.AreEqual(43248u, b.Finish()?.Action);
        b.InLimitBreak = true;
        Assert.IsNull(b.Finish());
        Assert.AreEqual(6000, PvpSelection.SmitePower(100));
        Assert.AreEqual(18000, PvpSelection.SmitePower(20));
    }

    [TestMethod]
    public void MachinistPlanDoesNotSpendSkillsReservedForSingleFinishes()
    {
        var f = new PvpFinishers { Eagle = true, Marksman = true };
        var s = new MachinistTriggerSettings { Enabled = true };
        Assert.IsFalse(f.UseInMachinistPlan(MchSkill.Marksman, s, false));
        Assert.IsFalse(f.UseInMachinistPlan(MchSkill.EagleEye, s, false));
        Assert.IsTrue(f.UseInMachinistPlan(MchSkill.Drill, s, false));
        Assert.IsTrue(f.UseInMachinistPlan(MchSkill.Marksman, s, true));
        f.Marksman = false;
        Assert.IsTrue(f.UseInMachinistPlan(MchSkill.Marksman, s, false));
        s.DisabledSkills.Add(MchSkill.Marksman);
        Assert.IsFalse(f.UseInMachinistPlan(MchSkill.Marksman, s, false));
        Assert.IsFalse(f.UseInMachinistPlan(MchSkill.Marksman, s, true));
        s.Enabled = false;
        Assert.IsFalse(f.UseInMachinistPlan(MchSkill.Drill, s, true));
    }

    [TestMethod]
    public void MachinistFinisherWinsOnceOverGeneralLimitAndRequiresCorrectRole()
    {
        var e = Actor(2, hp: 9000);
        var b = Battle(31, e);
        b.Settings.Limit.Enabled = true;
        b.Settings.Finish.Eagle = b.Settings.Finish.Marksman = true;
        Assert.AreEqual(29415u, b.Finish()?.Action);
        Assert.IsNull(b.Limit([29415]));
        b.Self.Buff(4491);
        Assert.AreEqual(43251u, b.Finish()?.Action);
        b.Settings.Finish.Eagle = b.Settings.Finish.Marksman = false;
        b.MchOwnsLb = true;
        Assert.IsNull(b.Limit([29415]));
        b.MchOwnsLb = false;
        Assert.AreEqual(29415u, b.Limit([29415])?.Action);
        e.Effects.Guarded = true;
        Assert.IsNull(b.Limit([29415]));
    }

    [TestMethod]
    public void GuardObservesTargetDelayAndFlightEvenWhenDragoonCannotBeSelected()
    {
        var b = Battle(19, Actor(2, 22, z: 9));
        var s = b.Settings.Survival;
        s.Guard = true;
        s.GuardDelay = 100;
        b.Threats.Observe(new(2, 3, 29415, b.Now), s, false, false);
        b.Now += 100;
        Assert.IsNull(b.Survive());
        b.Threats.Observe(new(2, 1, 29415, b.Now), s, true, false);
        Assert.IsNull(b.Survive());
        b.Now += 100;
        Assert.AreEqual(29054u, b.Survive()?.Action);
        b.Now += 2000;
        var dragoon = b.Enemies[0].Buff(3180);
        dragoon.Targetable = false;
        Assert.IsNull(b.Survive());
        b.Now += 100;
        Assert.AreEqual(29054u, b.Survive()?.Action);
        b.Self.Buff(3054);
        Assert.IsNull(b.Survive());
    }

    [TestMethod]
    public void PurifyRespondsToIncomingAndObservedStatusesOnce()
    {
        var b = Battle(24);
        var s = b.Settings.Survival;
        s.Purify = true;
        s.PurifyMin = s.PurifyMax = 100;
        b.Threats.Observe(new(2, 1, 999, b.Now, Status: 1343), s, true, false);
        Assert.IsNull(b.Survive());
        b.Now += 100;
        var move = b.Survive();
        Assert.AreEqual(29056u, move?.Action);
        b.Committed(move!.Value);
        Assert.IsNull(b.Survive());
        b.Mode = PvpRunMode.Auto;
        b.Self.Buff(1343);
        Assert.IsNull(b.Survive());
        b.Now += 100;
        Assert.AreEqual(29227u, b.Survive()?.Action);
        b.Self.Buff(3248);
        Assert.IsNull(b.Survive());
    }

    [TestMethod]
    public void RecuperateHonorsManaInvulnerabilityAndNinjaThreat()
    {
        var b = Battle(32);
        var s = b.Settings.Survival;
        s.Recuperate = true;
        b.Self.Hp = 35000;
        Assert.IsNull(b.Survive());
        b.Threats.Observe(new(2, 1, 29515, b.Now), s, true, false);
        Assert.AreEqual(29711u, b.Survive()?.Action);
        b.Self.Mp = 1999;
        Assert.IsNull(b.Survive());
        b.Self.Mp = 2000;
        b.Self.Buff(3039, 1, 2f);
        Assert.IsNull(b.Survive());
        s.HealAdvance = 2000;
        Assert.AreEqual(29711u, b.Survive()?.Action);
    }

    [TestMethod]
    public void GuardianUsesSamuraiSourceAllowlistRangeAndGaugeHistory()
    {
        var ally = Actor(2, 24, enemy: false).Buff(3202, 3);
        ally.Party = true;
        var sam = Actor(3, 34, z: 22);
        var b = Battle(19, ally, sam);
        b.Settings.Survival.Guardian = b.Settings.Survival.ListedOnly = true;
        Assert.IsNull(b.Survive());
        b.Settings.Survival.Protected.Add(ally.Name);
        Assert.AreEqual(29066u, b.Survive()?.Action);
        b.LastSamuraiLb[sam.Id] = b.Now;
        Assert.IsNull(b.Survive());
        b.Settings.Survival.TrackGauge = false;
        Assert.AreSame(ally, b.Survive()?.Target);
        ally.Shield = 10;
        Assert.IsNull(b.Survive());
    }

    [TestMethod]
    public void KuzushiShieldDoesNotRepeatAndCanBeDisabled()
    {
        var b = Battle(32);
        b.Self.Buff(3202, 8);
        var cfg = b.Settings.Survival;
        cfg.Shields = true;
        cfg.DisabledShields.Add(29093);
        Assert.IsNull(b.Survive());
        cfg.DisabledShields.Clear();
        var shield = b.Survive();
        Assert.AreEqual(29093u, shield?.Action);
        b.Committed(shield!.Value);
        Assert.IsNull(b.Survive());
        b.Self.Statuses.Clear();
        Assert.IsNull(b.Survive());
        b.Self.Buff(3202, 8);
        Assert.AreEqual(29093u, b.Survive()?.Action);
    }

    [TestMethod]
    public void CounterIsScopedToAnEligibleTargetAndCooldown()
    {
        var foe = Actor(2, 22);
        var b = Battle(25, foe);
        b.Settings.Survival.Counter = true;
        var intent = b.Survive();
        Assert.AreEqual(41510u, intent?.Action);
        b.Committed(intent!.Value);
        Assert.IsNull(b.Survive());
        b.Now += 8000;
        Assert.AreSame(foe, b.Survive()?.Target);
        foe.Effects.Guarded = true;
        Assert.IsNull(b.Survive());
    }

    [TestMethod]
    public void SprintDoesNotToggleOffAndElixirRequiresSafety()
    {
        var b = Battle(20, Actor(2));
        b.Settings.Survival.Sprint = b.Settings.Survival.Elixir = true;
        b.Current = 2;
        Assert.IsNull(b.Sprint());
        b.Current = 0;
        Assert.AreEqual(29057u, b.Sprint()?.Action);
        b.Self.Buff(1342);
        Assert.IsNull(b.Sprint());
        b.Self.Mp = 3000;
        Assert.IsNull(b.Survive());
        b.Enemies.Clear();
        b.Moving = true;
        Assert.IsNull(b.Survive());
        b.Moving = false;
        Assert.AreEqual(29055u, b.Survive()?.Action);
    }
}
