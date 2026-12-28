using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KeitaToolbox.MachinistTriggerPolicy;
using static KeitaToolbox.MchSkill;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class MachinistTriggerTests
{
    private readonly MachinistTriggerSettings settings = new() { Enabled = true };

    private static MchTarget Target(int hp) => new(hp, 80_000, 0, 31, MchArena.Crystal);

    [TestMethod]
    public void MissingConfigurationMigratesToAnIdleTrigger()
    {
        var config = new Configuration();
        config.Migrate();
        config.MachinistTrigger = null!;
        Assert.IsTrue(config.Migrate());

        var migrated = config.MachinistTrigger;
        Assert.IsFalse(migrated.Enabled);
        Assert.IsFalse(migrated.ShowPanel);
        Assert.IsNull(Select(migrated, Target(1), [new(EagleEye)]));
        migrated.DisabledSkills.Add(Drill);
        Assert.IsFalse(config.Migrate());
        Assert.IsTrue(migrated.DisabledSkills.Contains(Drill));
    }

    [TestMethod]
    public void MigrationRepairsInvalidInputsWithoutResettingOtherSwitches()
    {
        var config = new Configuration { MachinistTrigger = settings };
        config.Migrate();
        settings.DisabledSkills = null!;
        settings.MaxAttacks = 4;
        settings.Margin = -1;
        settings.CreditPercent = 200;
        settings.HorizonSeconds = float.NaN;
        settings.AlliedHorizonSeconds = float.PositiveInfinity;
        Assert.IsTrue(config.Migrate());
        Assert.IsTrue(settings.Enabled);
        Assert.IsEmpty(settings.DisabledSkills);
        Assert.AreEqual((3, 0, 100), (settings.MaxAttacks, settings.Margin, settings.CreditPercent));
        Assert.AreEqual((2.5f, 1.5f), (settings.HorizonSeconds, settings.AlliedHorizonSeconds));
        Assert.IsFalse(config.Migrate());
    }

    [TestMethod]
    public void GuardAllowsPiercingShotsButInvulnerabilityBlocksAllAttacks()
    {
        var target = Target(1) with { Guarded = true, LbStable = true };
        Assert.IsNull(Select(settings, target, [new(FullMetal), new(Marksman), new(Scattergun)]));
        Assert.AreEqual(EagleEye, Select(settings, target, [new(EagleEye)])?.Next);
        Assert.AreEqual(Drill, Select(settings, target, [new(Drill)])?.Next);
        Assert.IsNull(Select(settings, target with { Invulnerable = true }, [new(EagleEye), new(Drill)]));
    }

    [TestMethod]
    public void KillThresholdIncludesShieldUpperBoundRegenAndMargin()
    {
        settings.Margin = 400;
        var target = Target(5_135) with { ShieldPercent = 5, BattleHigh = 5 };
        var plan = Select(settings, target, [new(EagleEye)]);
        Assert.AreEqual(4_800, target.Shield);
        Assert.AreEqual(1_665, plan?.Regen);
        Assert.AreEqual(12_000, plan?.Required);
        Assert.IsNull(Select(settings, target with { Hp = 5_136 }, [new(EagleEye)]));
    }

    [TestMethod]
    public void CooldownCrossingAThreeSecondBoundaryReservesAnotherRegenTick()
    {
        settings.HorizonSeconds = 3.1f;
        var target = Target(4_890);
        Assert.AreEqual(3_000, Select(settings, target, [new(BlastCharge, 960)])?.HitMs);
        Assert.IsNull(Select(settings, target, [new(BlastCharge, 961)]));
    }

    [TestMethod]
    public void ArenaJobModifiersStackWithOtherDamageModifiers()
    {
        var target = Target(2_890) with { Arena = MchArena.Frontline, Job = 21, Multiplier = 0.8m };
        Assert.AreEqual(4_000, Select(settings, target, [new(Drill)])?.Damage);
        Assert.IsNull(Select(settings, target with { Hp = 2_891 }, [new(Drill)]));
        Assert.IsNull(Select(settings, target with { Job = 0 }, [new(Drill)]));
        Assert.AreEqual(5_600, Select(settings, target with { Job = 31 }, [new(Drill)])?.Damage);
        Assert.AreEqual(6_400, Select(settings, target with { Arena = MchArena.RivalWings }, [new(Drill)])?.Damage);
    }

    [TestMethod]
    public void TrainingSkipsArenaScalingRegenAndExternalDamage()
    {
        var target = Target(12_000) with { Arena = MchArena.Training, Job = 19, BattleHigh = 5, LossPerSecond = 30_000 };
        var plan = Select(settings, target, [new(EagleEye)], [new(100, 20_000)]);
        Assert.AreEqual(12_000, plan?.Damage);
        Assert.AreEqual(0, plan?.Regen);
        Assert.AreEqual(0, plan?.AlliedCredit);
        Assert.IsNull(Select(settings, target with { Hp = 12_001 }, [new(EagleEye)]));
    }

    [TestMethod]
    public void ReadyShotBeatsCooldownAndExpiredShotsAreExcluded()
    {
        var target = Target(8_000);
        var waiting = Select(settings, target, [new(EagleEye, 300)]);
        Assert.AreEqual(300, waiting?.WaitMs);
        Assert.AreEqual(1_060, waiting?.HitMs);
        Assert.AreEqual(Drill, Select(settings, target, [new(EagleEye, 300), new(Drill)])?.Next);
        Assert.IsNull(Select(settings, target, [new(EagleEye, 300, 300)]));
        settings.HorizonSeconds = 1f;
        Assert.IsNull(Select(settings, target, [new(EagleEye, 300)]));
    }

    [TestMethod]
    public void ComboHonorsAttackBudgetAndReservesLimitBreak()
    {
        var target = Target(20_000) with { LbStable = true };
        MchCandidate[] skills = [new(Marksman), new(Drill), new(EagleEye)];
        var plan = Select(settings, target, skills);
        Assert.AreEqual(EagleEye, plan?.First);
        Assert.AreEqual(Drill, plan?.Second);
        Assert.AreEqual(22_000, plan?.Damage);
        settings.MaxAttacks = 1;
        Assert.AreEqual(Marksman, Select(settings, target, skills)?.Next);
        settings.DisabledSkills.Add(Marksman);
        Assert.IsNull(Select(settings, target, skills));
    }

    [TestMethod]
    public void ThirdShotNeedsAnActiveOverheatWindow()
    {
        settings.MaxAttacks = 3;
        settings.HorizonSeconds = 3f;
        var target = Target(25_000);
        var plan = Select(settings, target, [new(BlazingShot, 0, 2_000), new(EagleEye)]);
        Assert.AreEqual(BlazingShot, plan?.First);
        Assert.AreEqual(EagleEye, plan?.Second);
        Assert.AreEqual(BlazingShot, plan?.Third);
        Assert.IsNull(Select(settings, target, [new(BlazingShot, 0, 1_500), new(EagleEye)]));
    }

    [TestMethod]
    public void MutuallyExclusiveToolsCannotShareAPlan()
    {
        settings.HorizonSeconds = 5f;
        var target = Target(15_500);
        Assert.IsNull(Select(settings, target, [new(Drill), new(AirAnchor)]));
    }

    [TestMethod]
    public void AnalysisPreparationDoesNotConsumeTheAttackWindow()
    {
        settings.HorizonSeconds = 1.3f;
        settings.MaxAttacks = 1;
        MchCandidate[] skills = [new(Drill), new(Analysis)];
        var target = Target(18_890);
        var plan = Select(settings, target, skills);
        Assert.AreEqual(Analysis, plan?.Next);
        Assert.AreEqual(Drill, plan?.First);
        Assert.AreEqual(1_970, plan?.HitMs);
        Assert.AreEqual(1, plan?.Count);
        settings.DisabledSkills.Add(Analysis);
        Assert.IsNull(Select(settings, target, skills));
        Assert.AreEqual(Drill, Select(settings, target with { AnalysisMs = 2_000 }, skills)?.Next);
        settings.DisabledSkills.Add(Drill);
        Assert.IsNull(Select(settings, target with { AnalysisMs = 2_000 }, skills));
    }

    [TestMethod]
    public void AnalysisCooldownStillCountsTowardTheAttackWindow()
    {
        settings.HorizonSeconds = 1.3f;
        Assert.IsNull(Select(settings, Target(18_000), [new(Drill), new(Analysis, 10_000)]));
    }

    [TestMethod]
    public void PredictionDiscountsOverlappingLossAndCastsOnceAndIgnoresLateHits()
    {
        var target = Target(14_390) with { LossPerSecond = 5_000 };
        MchIncoming[] casts = [new(700, 5_000), new(800, 10_000)];
        var plan = Select(settings, target, [new(EagleEye)], casts);
        Assert.AreEqual(3_500, plan?.AlliedCredit);
        Assert.AreEqual(12_000, plan?.Required);
        Assert.IsNull(Select(settings, target with { Hp = 14_391 }, [new(EagleEye)], casts));
        Assert.AreEqual(2_660, Select(settings, target with { Hp = 13_550 }, [new(EagleEye)])?.AlliedCredit);
        settings.AlliedHorizonSeconds = 0.5f;
        Assert.IsNull(Select(settings, target, [new(EagleEye)], casts));
        settings.AlliedHorizonSeconds = 1.5f;
        settings.PredictAllies = false;
        Assert.IsNull(Select(settings, target, [new(EagleEye)], casts));
    }

    [TestMethod]
    public void LikelyDeathBeforeImpactCancelsBothNormalAndLimitBreakShots()
    {
        var target = Target(8_000) with { LbStable = true };
        MchIncoming[] casts = [new(400, 8_000)];
        Assert.IsNull(Select(settings, target, [new(EagleEye)], casts));
        settings.PredictAllies = false;
        Assert.IsNull(Select(settings, target, [new(Marksman)], casts));
    }

    [TestMethod]
    public void LimitBreakRequiresStableHealthAndNeverBorrowsAllyDamage()
    {
        var target = Target(38_890);
        Assert.IsNull(Select(settings, target, [new(Marksman)]));
        target = target with { LbStable = true };
        MchIncoming[] casts = [new(500, 5_000)];
        Assert.AreEqual(0, Select(settings, target, [new(Marksman)], casts)?.AlliedCredit);
        Assert.IsNull(Select(settings, target with { RecentHeal = 1 }, [new(Marksman)], casts));
        Assert.IsNull(Select(settings, target with { Hp = 38_891 }, [new(Marksman)], casts));
    }

    [TestMethod]
    public void LimitBreakRequiresLowMeleeHealthAndPrefersRanged()
    {
        var melee = Target(26_666) with { Job = 22, LbStable = true };
        Assert.IsNull(Select(settings, melee with { Hp = 26_667 }, [new(Marksman)]));
        var close = Select(settings, melee, [new(Marksman)]);
        var far = Select(settings, melee with { Job = 23, Hp = 35_000 }, [new(Marksman)]);
        Assert.IsNotNull(close);
        Assert.IsNotNull(far);
        Assert.IsTrue(far.Value.BetterThan(close.Value));
    }

    [TestMethod]
    public void FrontlineStatusesResolveTheActiveToolAndSourceSpecificDamage()
    {
        var effects = new MchEffects();
        effects.Add(3151, 0, 0, 0, MchArena.Frontline);
        effects.Add(4491, 0, 0, 0, MchArena.Frontline);
        effects.Add(2133, 0, 0, 0, MchArena.Frontline);
        effects.Add(3179, 2000, 0, 42, MchArena.Frontline);
        Assert.AreEqual(Bioblaster, effects.Tool);
        Assert.IsTrue(effects.EagleEye);
        Assert.AreEqual(3, effects.BattleHigh);
        Assert.AreEqual(0.65m, effects.Against(42));
        Assert.AreEqual(1.30m, effects.Against(43));
        effects.Add(3054, 2500, 0, 0, MchArena.Frontline);
        Assert.IsTrue(effects.Guarded);
        effects.Add(3039, 2500, 0, 0, MchArena.Frontline);
        Assert.IsTrue(effects.Invulnerable);
    }

    [TestMethod]
    public void EachHitUsesOnlyBonusesStillActiveAtImpact()
    {
        var player = new MchEffects();
        var enemy = new MchEffects();
        player.Add(4479, 1600, 0, 0, MchArena.Crystal);
        enemy.Add(3154, 900, 0, 0, MchArena.Crystal);
        var target = Target(26_890) with { Bonuses = player.WithTarget(enemy) };
        var plan = Select(settings, target, [new(EagleEye), new(Drill)]);
        Assert.AreEqual(28_000, plan?.Damage);
        Assert.AreEqual(EagleEye, plan?.First);
        Assert.IsNull(Select(settings, target with { Hp = 26_891 }, [new(EagleEye), new(Drill)]));
        Assert.IsNull(Select(settings, target with { Hp = 5_000 }, [new(BlastCharge)]));
    }

    [TestMethod]
    public void AnalysisForTheSecondHitDoesNotReplaceTheFirstAttack()
    {
        var plan = Select(settings, Target(30_000), [new(EagleEye), new(Drill), new(Analysis)]);
        Assert.AreEqual(2, plan?.AnalysisBefore);
        Assert.AreEqual(EagleEye, plan?.Next);
        Assert.AreEqual(Drill, plan?.Second);
        Assert.AreEqual(32_000, plan?.Damage);
    }

    [TestMethod]
    public void SingleTargetScattergunAndExistingAnalysisUseOnlyConfirmedDamage()
    {
        var target = Target(15_000);
        Assert.IsNull(Select(settings, target, [new(Scattergun)]));
        Assert.AreEqual(20_000, Select(settings, target with { Isolated = true }, [new(Scattergun)])?.Damage);
        Assert.AreEqual(12_000, Select(settings, Target(9_000) with { AnalysisMs = 3000 }, [new(AirAnchor)])?.Damage);
        Assert.IsNull(Select(settings, Target(9_000) with { AnalysisMs = 600 }, [new(AirAnchor, 550)]));
    }

    [TestMethod]
    public void DamageTrendRequiresContinuousLossAndResetsAfterAnOwnHit()
    {
        var history = new MchObservation();
        history.Observe(Target(30_000), 0, false);
        history.Observe(Target(29_000), 100, false);
        history.Observe(Target(29_000), 500, false);
        Assert.AreEqual(0, history.Observe(Target(28_000), 800, false).LossPerSecond);
        Assert.IsGreaterThan(0, history.Observe(Target(27_000), 940, false).LossPerSecond);
        Assert.AreEqual(0, history.Observe(Target(21_000), 1040, true).LossPerSecond);
        Assert.AreEqual(0, history.Observe(Target(20_000), 1150, false).LossPerSecond);
    }

    [TestMethod]
    public void ProtectionChangesAndHealthSpikesRestartLimitBreakObservation()
    {
        var history = new MchObservation();
        Assert.IsFalse(history.Observe(Target(32_000), 0, false).LbStable);
        Assert.IsTrue(history.Observe(Target(32_000), 400, false).LbStable);
        Assert.IsFalse(history.Observe(Target(12_000), 500, false).LbStable);
        var heal = history.Observe(Target(22_000), 800, false);
        Assert.AreEqual(10_000, heal.RecentHeal);
        Assert.AreEqual(0, heal.LossPerSecond);
        var shield = history.Observe(Target(22_000) with { ShieldPercent = 5 }, 1250, false);
        Assert.IsFalse(shield.LbStable);
        Assert.IsFalse(history.Observe(Target(22_000), 1400, false).LbStable);
        Assert.IsTrue(history.Observe(Target(22_000), 1850, false).LbStable);
        Assert.AreEqual(0, history.Observe(Target(22_000), 2350, false).RecentHeal);
    }
}
