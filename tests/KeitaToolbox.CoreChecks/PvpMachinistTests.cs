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
}
