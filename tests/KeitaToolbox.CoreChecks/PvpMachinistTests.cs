using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KeitaToolbox.MachinistTriggerPolicy;
using static KeitaToolbox.MchSkill;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpMachinistTests
{
    private static readonly MchTarget Target = new(10000, 60000, 0, 31, MchArena.Crystal);
    private static readonly MchRequest Shot = new(2, Drill, 1000, Target.Hp, 0, ImpactMs(Drill));

    [TestMethod]
    public void StandaloneMachinistHonorsPauseConflictsAndTeachingMode()
    {
        var settings = new PvpSettings();
        Assert.IsTrue(settings.AllowsAutomation(hasConflict: false));
        settings.Paused = true;
        Assert.IsFalse(settings.AllowsAutomation(hasConflict: false));
        settings.Paused = false;
        settings.PauseWithOtherPlugins = true;
        Assert.IsFalse(settings.AllowsAutomation(hasConflict: true));
        Assert.IsTrue(settings.AllowsAutomation(hasConflict: false));
        settings.Rotation.Mode = PvpRunMode.Teach;
        Assert.IsFalse(settings.AllowsAutomation(hasConflict: false));
        settings.Rotation.Mode = PvpRunMode.Manual;
        Assert.IsTrue(settings.AllowsAutomation(hasConflict: false));
    }

    [TestMethod]
    public void ConfirmedActionMustMatchBothSkillAndTarget()
    {
        Assert.AreEqual(Shot, Shot.Observe((uint)Drill, 3, 1200));
        Assert.AreEqual(Shot, Shot.Observe((uint)Drill, 2, 999));
        Assert.AreEqual(Shot, Shot.Observe((uint)EagleEye, 2, 1200));
        var confirmed = Shot.Observe((uint)Drill, 2, 1200);
        Assert.AreEqual(1200, confirmed.Confirmed);
        Assert.AreEqual(confirmed, confirmed.Observe((uint)Drill, 2, 1300));
    }

    [TestMethod]
    public void AnalysisWaitsForSelfBuffAndDoesNotRequireAnEnemyEffect()
    {
        var request = (Shot with { Skill = Analysis }).Observe((uint)Analysis, 1, 1250);
        Assert.AreEqual(1250, request.Confirmed);
        Assert.IsTrue(request.Waiting(Target, 1400));
        Assert.IsFalse(request.Waiting(Target with { AnalysisMs = 5000 }, 1400));
        Assert.IsFalse(request.Waiting(Target, 2600));
    }

    [TestMethod]
    public void HpChangeDoesNotEndAnUnrelatedEarlyRequest()
    {
        var hit = Target with { Hp = 8000 };
        Assert.IsTrue(Shot.Waiting(hit, 1500));
        Assert.IsFalse(Shot.Waiting(hit, 2210));
        Assert.IsTrue(Shot.Waiting(Target, 2210));
        Assert.IsFalse(Shot.Waiting(Target, 2660));
        var late = Shot.Observe((uint)Drill, 2, 2610);
        Assert.IsTrue(late.Waiting(Target, 2690));
        Assert.IsFalse(late.Waiting(Target, 3100));
    }

    [TestMethod]
    public void ImpactEstimateUsesOnlyConfirmedPlausibleSamples()
    {
        var timing = new MchImpactTiming();
        var hit = Target with { Hp = 8000 };
        var request = Shot.Observe((uint)Drill, 2, 1300);
        timing.Record(Shot, hit, 2190);
        timing.Record(request, hit, 1500);
        timing.Record(request, Target, 2300);
        timing.Record(request, hit, 2280);
        timing.Record(request, hit, 2250);
        Assert.AreEqual(ImpactMs(Drill), timing.Estimate(Drill));
        timing.Record(request, hit, 2390);
        Assert.AreEqual(1280, timing.Estimate(Drill));
        Assert.AreEqual(ImpactMs(AirAnchor), timing.Estimate(AirAnchor));
        var plan = Select(new() { Enabled = true }, Target with { Hp = 5000 }, [new(Drill, Impact: timing.Estimate(Drill))]);
        Assert.AreEqual(1280, plan!.Value.HitMs);
    }

    [TestMethod]
    public void RepeatedForecastsCannotReserveTheRotationIndefinitely()
    {
        var reservation = new MchReservation();
        Assert.IsFalse(reservation.Reserve(1000, 2100));
        Assert.IsTrue(reservation.Reserve(1250, 1200));
        Assert.IsTrue(reservation.Reserve(1850, 600));
        Assert.IsTrue(reservation.Reserve(2449, 200));
        Assert.IsFalse(reservation.Reserve(2450, 150));
        Assert.IsFalse(reservation.Reserve(3000, 130));
        Assert.IsTrue(reservation.Reserve(3700, 1000));
    }

    [TestMethod]
    public void AnalysisPreparationIsAlignedToDrillAndYieldsToFasterShots()
    {
        var settings = new MachinistTriggerSettings { Enabled = true, HorizonSeconds = 5 };
        var plan = Select(settings, Target, [new(Analysis), new(Drill, 3700)]);
        Assert.AreEqual(Analysis, plan?.Next);
        Assert.AreEqual(3700 - AnalysisDelayMs, plan?.WaitMs);
        var shortWait = Select(settings, Target, [new(Analysis), new(Drill, 1200), new(EagleEye, 50)]);
        Assert.AreEqual(EagleEye, shortWait?.Next);
        Assert.AreEqual(50, shortWait?.WaitMs);
    }

    [TestMethod]
    public void PermanentBardAurasAndLongestTimedBonusAffectBothPlanners()
    {
        var b = PvpTestData.Battle(31, PvpTestData.Actor(2, hp: 12500));
        b.Self.Buff(3139, duration: 0).Buff(3145, duration: 0);
        Assert.AreEqual(1.155m, b.Self.Effects.Bonuses.At(5000));
        Assert.IsTrue(PvpSelection.CanFinish(b.Self, b.Enemies[0], 43251, b.Settings.Finish, MchArena.Crystal));
        var effects = new MchEffects();
        effects.Add(3154, 2100, 1, 2, MchArena.Crystal);
        effects.Add(3154, 100, 1, 3, MchArena.Crystal);
        var target = Target with { Bonuses = b.Self.Effects.WithTarget(effects) };
        Assert.AreEqual(13860, Select(new() { Enabled = true }, target, [new(Drill)])?.Damage);
    }

    [TestMethod]
    [DataRow(-5000, 5000)]
    [DataRow(-10000, 10000)]
    [DataRow(4821, 4821)]
    [DataRow(0, 0)]
    [DataRow(-10, 0)]
    [DataRow(-10001, 0)]
    [DataRow(int.MinValue, 0)]
    public void OnlyPendingOverheatUsesSignedApplicationDuration(int duration, int expected)
    {
        var effects = new MchEffects();
        effects.Add(3149, duration, 1, 1, MchArena.Frontline);
        Assert.AreEqual(expected, effects.OverheatMs);
        effects.Add(3158, -5000, 1, 1, MchArena.Frontline);
        Assert.AreEqual(0, effects.AnalysisMs);
    }

    [TestMethod]
    public void ExpiredAnalysisNeitherBlocksPreparationNorConfirmsIt()
    {
        var effects = new MchEffects();
        effects.Add(3158, -10, 1, 1, MchArena.Crystal);
        Assert.AreEqual(0, effects.AnalysisMs);
        var target = Target with { AnalysisMs = -10 };
        Assert.IsTrue((Shot with { Skill = Analysis }).Waiting(target, 1100));
        Assert.AreEqual(Analysis, Select(new() { Enabled = true }, target, [new(Drill), new(Analysis)])?.Next);
    }

    [TestMethod]
    public void RoarAndDuelApplyOncePerMatchingSource()
    {
        var effects = new MchEffects();
        foreach (uint source in new uint[] { 2, 3, 3 }) effects.Add(3179, 5000, 1, source, MchArena.Crystal);
        foreach (uint source in new uint[] { 3, 4 }) effects.Add(3242, 5000, 1, source, MchArena.Crystal);
        Assert.AreEqual(0.5m, effects.Against(2));
        Assert.AreEqual(0.425m, effects.Against(3));
        Assert.AreEqual(0.85m, effects.Against(4));
        Assert.AreEqual(1m, effects.Against(5));
    }

    [TestMethod]
    public void SmallHealsCannotReplaceOrExtendALargerHeal()
    {
        var history = new MchObservation();
        history.Observe(Target, 0, false);
        var healed = Target with { Hp = 25000 };
        history.Observe(healed, 200, false);
        healed = healed with { Hp = 26110 };
        Assert.AreEqual(15000, history.Observe(healed, 400, false).RecentHeal);
        history.Observe(healed, 800, false);
        history.Observe(healed, 1200, false);
        Assert.AreEqual(1110, history.Observe(healed, 1700, false).RecentHeal);
        Assert.AreEqual(0, history.Observe(healed, 1900, false).RecentHeal);
    }

    [TestMethod]
    public void ExcessIncomingDamageDoesNotWrapToAnAvailableShot()
    {
        MchIncoming[] incoming = [new(10, int.MaxValue), new(100, 1000)];
        Assert.IsNull(Select(new() { Enabled = true }, Target, [new(EagleEye)], incoming));
    }
}
