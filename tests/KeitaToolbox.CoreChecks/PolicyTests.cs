using System.ComponentModel;
using System.Numerics;
using Dalamud.Plugin;
using KeitaToolbox;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PolicyTests
{
    [TestMethod]
    public void AutoTreasureOpenRequiresSafeDutyContext()
    {
        // A multiplayer duty entered alone is a valid solo session.
        Assert.IsTrue(AutoTreasureOpenPolicy.IsReady(
            true, true, true, true, true, false, false, 1500, 1500));
        // Public multi-party instances such as Occult Crescent are not solo sessions.
        Assert.IsFalse(AutoTreasureOpenPolicy.IsReady(
            true, true, true, false, true, false, false, 1500, 1500));
        Assert.IsFalse(AutoTreasureOpenPolicy.IsReady(
            true, true, false, false, true, true, false, 1500, 1500));
        Assert.IsFalse(AutoTreasureOpenPolicy.IsReady(
            true, true, false, false, true, false, false, 1499, 1500));
    }

    [TestMethod]
    public void AutoTreasureOpenAllowsSoloEntryIntoMultiplayerDuty()
    {
        Assert.IsTrue(AutoTreasureOpenPolicy.IsSoloDutySession(1, 1));
        Assert.IsFalse(AutoTreasureOpenPolicy.IsSoloDutySession(1, 2));
        Assert.IsFalse(AutoTreasureOpenPolicy.IsSoloDutySession(72, 1));
    }

    [TestMethod]
    public void OutOnALimbSearchMatchesFeedbackRanges()
    {
        var policy = new OutOnALimbSearchPolicy();

        Assert.AreEqual((byte)69, policy.SelectNext(20, 1));

        policy.Reset();
        Assert.AreEqual((byte)35, policy.SelectNext(20, 2));

        policy.Reset();
        Assert.AreEqual((byte)16, policy.SelectNext(20, 3));
    }

    [TestMethod]
    public void IslandTransferPolicyReentersOnlyWhenIslandTimeIsLow()
    {
        Assert.IsTrue(IslandTransferPolicy.ShouldForceReenter(5_399));
        Assert.IsFalse(IslandTransferPolicy.ShouldForceReenter(5_400));
        Assert.IsFalse(IslandTransferPolicy.ShouldForceReenter(0));
        Assert.IsFalse(IslandTransferPolicy.ShouldForceReenter(null));
    }

    [TestMethod]
    public void AutoDigRunModeSelectsOnlyItsConfiguredIslandTransfer()
    {
        Assert.AreEqual(
            AutoDigRunModePolicy.SouthTerritory,
            AutoDigRunModePolicy.SelectIslandDestination(
                AutoDigRunMode.ReenterCurrentIslandWhenTimeLow,
                AutoDigRunModePolicy.SouthTerritory,
                5_399));
        Assert.IsNull(AutoDigRunModePolicy.SelectIslandDestination(
            AutoDigRunMode.ReenterCurrentIslandWhenTimeLow,
            AutoDigRunModePolicy.SouthTerritory,
            5_400));
        Assert.AreEqual(
            AutoDigRunModePolicy.NorthTerritory,
            AutoDigRunModePolicy.SelectIslandDestination(
                AutoDigRunMode.AlternateIslands,
                AutoDigRunModePolicy.SouthTerritory,
                null));
        Assert.AreEqual(
            AutoDigRunModePolicy.SouthTerritory,
            AutoDigRunModePolicy.SelectIslandDestination(
                AutoDigRunMode.AlternateIslands,
                AutoDigRunModePolicy.NorthTerritory,
                null));
        Assert.AreEqual(
            AutoDigRunModePolicy.SouthTerritory,
            AutoDigRunModePolicy.SelectIslandDestination(
                AutoDigRunMode.CrossDataCenter,
                AutoDigRunModePolicy.SouthTerritory,
                5_399));
        Assert.IsNull(AutoDigRunModePolicy.SelectIslandDestination(
            AutoDigRunMode.ReturnToBase,
            AutoDigRunModePolicy.NorthTerritory,
            5_399));
        Assert.IsNull(AutoDigRunModePolicy.SelectIslandDestination(
            AutoDigRunMode.AlternateIslands,
            129,
            5_399));
    }

    [TestMethod]
    public void AutoDigRunModeMigratesLegacyCrossDataCenterToLowTimeReenter()
    {
        Assert.AreEqual(
            AutoDigRunMode.ReenterCurrentIslandWhenTimeLow,
            AutoDigRunModePolicy.ResolveLegacyMode(AutoDigRunMode.ReturnToBase, true, false));
        Assert.AreEqual(
            AutoDigRunMode.ReenterCurrentIslandWhenTimeLow,
            AutoDigRunModePolicy.ResolveLegacyMode(AutoDigRunMode.CrossDataCenter, null, null));
        Assert.AreEqual(
            AutoDigRunMode.ReenterCurrentIslandWhenTimeLow,
            AutoDigRunModePolicy.ResolveLegacyMode(AutoDigRunMode.ReturnToBase, false, true));
        Assert.AreEqual(
            AutoDigRunMode.AlternateIslands,
            AutoDigRunModePolicy.ResolveLegacyMode(AutoDigRunMode.AlternateIslands, null, null));
    }

    [TestMethod]
    public void OccultTrackerDatacenterPolicyBridgesMergedChinaClientWithUnupdatedUpstream()
    {
        Assert.AreEqual((ushort)101, OccultTrackerDatacenterPolicy.NormalizeUploadDataCenter(101, 5));
        Assert.AreEqual((ushort)101, OccultTrackerDatacenterPolicy.NormalizeUploadDataCenter(103, 5));
        Assert.AreEqual((ushort)101, OccultTrackerDatacenterPolicy.NormalizeUploadDataCenter(105, 5));
        Assert.AreEqual((ushort)4, OccultTrackerDatacenterPolicy.NormalizeUploadDataCenter(4, 2));

        CollectionAssert.AreEqual(
            new ushort[] { 101, 102, 103, 104 },
            OccultTrackerDatacenterPolicy.GetQueryDataCenters(101, 5));
        CollectionAssert.AreEqual(
            new ushort[] { 101, 102, 103, 104, 105 },
            OccultTrackerDatacenterPolicy.GetQueryDataCenters(105, 5));
        CollectionAssert.AreEqual(
            new ushort[] { 4 },
            OccultTrackerDatacenterPolicy.GetQueryDataCenters(4, 2));

        Assert.AreEqual((ushort)103, OccultTrackerDatacenterPolicy.ResolvePatchDataCenter(103, 101));
        Assert.AreEqual((ushort)101, OccultTrackerDatacenterPolicy.ResolvePatchDataCenter(0, 101));

        Assert.AreEqual(
            "https://ce-crowdsource.atmoomen.top/region/5/instance/3080192",
            OccultTrackerDatacenterPolicy.BuildCrowdsourceUrl(
                "https://ce-crowdsource.atmoomen.top",
                101,
                5,
                3_080_192));
        Assert.AreEqual(
            "https://ce-crowdsource.atmoomen.top/region/5/instance/3080192",
            OccultTrackerDatacenterPolicy.BuildCrowdsourceUrl(
                "https://ce-crowdsource.atmoomen.top/",
                103,
                0,
                3_080_192));
        Assert.AreEqual(
            "https://ce-crowdsource.atmoomen.top/dc/4/instance/3080192",
            OccultTrackerDatacenterPolicy.BuildCrowdsourceUrl(
                "https://ce-crowdsource.atmoomen.top",
                4,
                0,
                3_080_192));
        Assert.IsNull(OccultTrackerDatacenterPolicy.BuildCrowdsourceUrl(
            "https://ce-crowdsource.atmoomen.top",
            101,
            5,
            0));
    }

    [TestMethod]
    public void OccultTrackerSelectionPrefersBoundRowThenServerThenCanonicalDatacenter()
    {
        OccultTrackerCandidate[] candidates =
        [
            new(10, 103, 55, 200),
            new(11, 101, 56, 300),
            new(12, 101, 47, 150),
        ];

        Assert.AreEqual(0, OccultTrackerDatacenterPolicy.SelectBestIndex(candidates, 10, 47, 101));
        Assert.AreEqual(2, OccultTrackerDatacenterPolicy.SelectBestIndex(candidates, 0, 47, 101));
        Assert.AreEqual(1, OccultTrackerDatacenterPolicy.SelectBestIndex(candidates, 0, 0, 101));
    }

    [TestMethod]
    public void AggroAvoidanceBuildsProjectedDetourAroundCircle()
    {
        var source = new[] { new Vector3(0, 0, 0), new Vector3(20, 0, 0) };
        var zones = new[] { new AggroAvoidanceZone(new Vector3(10, 0, 0), 4) };

        Assert.IsTrue(AggroAvoidancePolicy.TryBuild(source, zones, 6, point => point, out var safePath));
        Assert.IsGreaterThan(2, safePath.Count);
        Assert.IsTrue(AggroAvoidancePolicy.IsPathClear(safePath, zones, 6));
        Assert.AreEqual(source[0], safePath[0]);
        Assert.AreEqual(source[^1], safePath[^1]);
    }

    [TestMethod]
    public void AggroAvoidanceIgnoresDifferentHeightAndDestinationZone()
    {
        var source = new[] { new Vector3(0, 0, 0), new Vector3(20, 0, 0) };
        var highZone = new[] { new AggroAvoidanceZone(new Vector3(10, 20, 0), 4) };
        var destinationZone = new[] { new AggroAvoidanceZone(new Vector3(20, 0, 0), 4) };

        Assert.IsTrue(AggroAvoidancePolicy.TryBuild(source, highZone, 6, point => point, out var highPath));
        CollectionAssert.AreEqual(source, highPath);
        Assert.IsTrue(AggroAvoidancePolicy.TryBuild(
            source,
            destinationZone,
            6,
            point => point,
            out var destinationPath));
        CollectionAssert.AreEqual(source, destinationPath);
    }

    [TestMethod]
    public void AggroAvoidanceFailsClosedWhenDetourCannotProject()
    {
        var source = new[] { new Vector3(0, 0, 0), new Vector3(20, 0, 0) };
        var zones = new[] { new AggroAvoidanceZone(new Vector3(10, 0, 0), 4) };

        Assert.IsFalse(AggroAvoidancePolicy.TryBuild(source, zones, 6, _ => null, out _));
    }

    [TestMethod]
    public void NorthHornAethernetMenuUsesZeroBasedIndices()
    {
        var expected = new Dictionary<uint, byte>
        {
            [5571] = 0,
            [5576] = 1,
            [5572] = 2,
            [5573] = 3,
            [5574] = 4,
            [5575] = 5,
        };

        foreach (var pair in expected)
        {
            Assert.IsTrue(AethernetMenuPolicy.TryGetCrescentMenuIndex(1346, pair.Key, 99, out var index));
            Assert.AreEqual(pair.Value, index);
        }

        Assert.IsTrue(AethernetMenuPolicy.TryGetCrescentMenuIndex(1252, 4930, 3, out var southIndex));
        Assert.AreEqual((byte)3, southIndex);
        Assert.IsFalse(AethernetMenuPolicy.TryGetCrescentMenuIndex(1346, 9999, 3, out _));
    }

    [TestMethod]
    public void PluginTargetsDisableConflictsAndRestoreOriginalState()
    {
        var targets = PluginSwitchingPolicy.BuildDesiredStates(
        [
            new PluginSwitchRule("AlwaysOff, Shared", "AlwaysOn"),
            new PluginSwitchRule(string.Empty, "Shared, SecondOn"),
        ]);

        Assert.HasCount(4, targets);
        Assert.IsFalse(targets["AlwaysOff"]);
        Assert.IsTrue(targets["AlwaysOn"]);
        Assert.IsFalse(targets["Shared"]);
        Assert.HasCount(2, PluginSwitchingPolicy.ParseList("One, one, Two"));

        var simulatedStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["InitiallyOff"] = false,
        };
        var originalStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var enablePlan = PluginSwitchingPolicy.PlanChanges(
            originalStates,
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["InitiallyOff"] = true },
            name => simulatedStates.TryGetValue(name, out var state) ? state : null);

        Assert.HasCount(1, enablePlan);
        Assert.AreEqual(new PluginStateChange("InitiallyOff", true), enablePlan[0]);
        Assert.IsFalse(originalStates["InitiallyOff"]);

        simulatedStates["InitiallyOff"] = true;
        var restorePlan = PluginSwitchingPolicy.PlanChanges(
            originalStates,
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            name => simulatedStates.TryGetValue(name, out var state) ? state : null);

        Assert.HasCount(1, restorePlan);
        Assert.AreEqual(new PluginStateChange("InitiallyOff", false), restorePlan[0]);
        Assert.IsFalse(originalStates["InitiallyOff"]);

        var retryPlan = PluginSwitchingPolicy.PlanChanges(
            originalStates,
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            name => simulatedStates.TryGetValue(name, out var state) ? state : null);
        Assert.HasCount(1, retryPlan);

        simulatedStates["InitiallyOff"] = false;
        var confirmedPlan = PluginSwitchingPolicy.PlanChanges(
            originalStates,
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            name => simulatedStates.TryGetValue(name, out var state) ? state : null);
        Assert.IsEmpty(confirmedPlan);
        Assert.IsEmpty(originalStates);
    }

    [TestMethod]
    public void BocchiOwnedBmrAiIsCleanedAfterLeavingCrescent()
    {
        var policy = new BocchiBmrCleanupPolicy();

        Assert.IsFalse(policy.Update(true, true, false, true, true, "Idle"));
        Assert.IsFalse(policy.Update(true, true, true, true, true, "Participating"));
        Assert.IsTrue(policy.Update(true, false, true, false, true, null));
        Assert.IsTrue(policy.Update(true, false, true, false, true, null));
        Assert.IsFalse(policy.Update(true, false, false, false, true, null));
    }

    [TestMethod]
    public void PreexistingOrManualBmrAiIsPreservedAfterLeavingCrescent()
    {
        var preexisting = new BocchiBmrCleanupPolicy();
        Assert.IsFalse(preexisting.Update(true, true, true, false, true, "Idle"));
        Assert.IsFalse(preexisting.Update(true, true, true, true, true, "Participating"));
        Assert.IsFalse(preexisting.Update(true, false, true, false, true, null));

        var manual = new BocchiBmrCleanupPolicy();
        Assert.IsFalse(manual.Update(true, true, false, false, true, "Idle"));
        Assert.IsFalse(manual.Update(true, true, true, false, true, "Idle"));
        Assert.IsFalse(manual.Update(true, false, true, false, true, null));
    }

    [TestMethod]
    public void DisabledBocchiCleanupClearsPendingOwnership()
    {
        var policy = new BocchiBmrCleanupPolicy();

        Assert.IsFalse(policy.Update(true, true, false, true, true, "Idle"));
        Assert.IsFalse(policy.Update(true, true, true, true, true, "InCriticalEncounter"));
        Assert.IsFalse(policy.Update(false, false, true, false, true, null));
        Assert.IsFalse(policy.Update(true, false, true, false, true, null));
    }

    [TestMethod]
    public void AutoInviteOnlyTogglesForAnExplicitToggleOrEmptyArgument()
    {
        Assert.IsTrue(AutoInvitePolicy.ResolveRuntimeCommand(" ON ", false));
        Assert.IsFalse(AutoInvitePolicy.ResolveRuntimeCommand("off", true));
        Assert.IsTrue(AutoInvitePolicy.ResolveRuntimeCommand("toggle", false));
        Assert.IsFalse(AutoInvitePolicy.ResolveRuntimeCommand("", true));
        Assert.IsNull(AutoInvitePolicy.ResolveRuntimeCommand("on|off|toggle", false));
        Assert.IsNull(AutoInvitePolicy.ResolveRuntimeCommand("of", true));
    }

    [TestMethod]
    public void AutoInviteRequiresFreshAuthorityAndPartyState()
    {
        Assert.IsTrue(AutoInvitePolicy.CanInvite(true, true, false, true, true, 0, false, false, false));
        Assert.IsFalse(AutoInvitePolicy.CanInvite(true, true, false, true, true, 2, false, false, false));
        Assert.IsFalse(AutoInvitePolicy.CanInvite(true, true, true, true, true, 0, false, false, false));
        Assert.IsFalse(AutoInvitePolicy.CanInvite(true, true, false, true, true, 0, false, true, false));
        Assert.IsFalse(AutoInvitePolicy.CanInvite(true, true, false, true, true, 0, false, false, true));
    }

    [TestMethod]
    public void AutoAcceptRaiseRequiresAnActivePlayerRaiseInsideOccultCrescent()
    {
        const string raisePrompt = "要接受Player Name的救助吗？";

        Assert.IsTrue(AutoAcceptRaisePolicy.MatchesPrompt(raisePrompt));
        Assert.IsFalse(AutoAcceptRaisePolicy.MatchesPrompt("要返回起始点吗？"));
        Assert.IsTrue(AutoAcceptRaisePolicy.CanAccept(true, true, true, false, raisePrompt));
        Assert.IsFalse(AutoAcceptRaisePolicy.CanAccept(false, true, true, false, raisePrompt));
        Assert.IsFalse(AutoAcceptRaisePolicy.CanAccept(true, false, true, false, raisePrompt));
        Assert.IsFalse(AutoAcceptRaisePolicy.CanAccept(true, true, false, false, raisePrompt));
        Assert.IsFalse(AutoAcceptRaisePolicy.CanAccept(true, true, true, true, raisePrompt));
        Assert.IsFalse(AutoAcceptRaisePolicy.CanAccept(true, true, true, false, "要返回起始点吗？"));
    }

    [TestMethod]
    public void OccultAutoDiscardBuildsCommandOnlyForConfiguredCrescentEntry()
    {
        Assert.AreEqual("/pdrdiscard 垃圾", OccultAutoDiscardPolicy.BuildCommand(true, 1252, " 垃圾 "));
        Assert.AreEqual("/pdrdiscard G18辣鸡", OccultAutoDiscardPolicy.BuildCommand(true, 1346, "G18辣鸡"));
        Assert.IsNull(OccultAutoDiscardPolicy.BuildCommand(false, 1252, "垃圾"));
        Assert.IsNull(OccultAutoDiscardPolicy.BuildCommand(true, 129, "垃圾"));
        Assert.IsNull(OccultAutoDiscardPolicy.BuildCommand(true, 1252, "  "));
        Assert.IsNull(OccultAutoDiscardPolicy.BuildCommand(true, 1252, "垃圾\n/echo unexpected"));
    }

    [TestMethod]
    public void OccultAutoDiscardWaitsForAStableReadyWindow()
    {
        const string observedFailure = "当前状态下无法进行该操作。";

        Assert.IsFalse(
            OccultAutoDiscardPolicy.HasStableReadyState(true, true, true, 1_999),
            observedFailure);
        Assert.IsTrue(OccultAutoDiscardPolicy.HasStableReadyState(true, true, true, 2_000));
        Assert.IsFalse(OccultAutoDiscardPolicy.HasStableReadyState(true, true, false, 2_000));
    }

    [TestMethod]
    public void OccultAutoBocchiDispatchesOnlyAfterConfiguredCrescentEntryIsReady()
    {
        Assert.IsTrue(OccultAutoBocchiPolicy.ShouldSchedule(true, 1252));
        Assert.IsTrue(OccultAutoBocchiPolicy.ShouldSchedule(true, 1346));
        Assert.IsFalse(OccultAutoBocchiPolicy.ShouldSchedule(false, 1252));
        Assert.IsFalse(OccultAutoBocchiPolicy.ShouldSchedule(true, 129));

        Assert.AreEqual("/bocchiillegal on", OccultAutoBocchiPolicy.BuildCommand(true, 1252, true, true, false));
        Assert.IsNull(OccultAutoBocchiPolicy.BuildCommand(true, 1252, false, true, false));
        Assert.IsNull(OccultAutoBocchiPolicy.BuildCommand(true, 1252, true, false, false));
        Assert.IsNull(OccultAutoBocchiPolicy.BuildCommand(true, 1252, true, true, true));
    }

    [TestMethod]
    public void BocchiBaseRouteMatchesBothCrystalCentersAtTheirObjectHeights()
    {
        var north = new Vector3(880f, 258.5f, 880.1f);
        var south = new Vector3(830.7f, 73f, -696f);

        Assert.IsTrue(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(
            north, [new(885.2489f, 258.5f, 885.3303f), new(880.0015f, 259.7396f, 880.0587f)]));
        Assert.IsTrue(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(south, [new(830.75f, 72.98f, -695.98f)]));
    }

    [TestMethod]
    public void BocchiBaseRouteIgnoresMissingPathsAndOtherDestinations()
    {
        var crystal = new Vector3(880f, 258.5f, 880.1f);
        var landing = new Vector3(881.1f, 258.5f, 882.2f);

        Assert.IsFalse(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(crystal, null));
        Assert.IsFalse(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(crystal, []));
        Assert.IsFalse(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(crystal, [crystal, landing]));
        Assert.IsFalse(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(crystal, [crystal + Vector3.UnitY * 5f]));
        Assert.IsFalse(OccultAutoBocchiPolicy.IsBaseAetheryteRoute(crystal, [new(151.855f, 70f, 716.015f)]));
    }

    [TestMethod]
    public void CurrencyExchangeCatalogMapsCrescentRewardsAndCurrencies()
    {
        var northFixative = CurrencyExchangeCatalog.Get(1346, CurrencyExchangeReward.UltimateFixative);
        var northCoffer = CurrencyExchangeCatalog.Get(1346, CurrencyExchangeReward.OldCoffer);
        var southCoffer = CurrencyExchangeCatalog.Get(1252, CurrencyExchangeReward.OldCoffer);

        Assert.HasCount(2, northFixative);
        Assert.AreEqual(new CurrencyExchangeSpec("十二城邦白银币", 51975, 0x1B0614, 1200, "终极固定剂", 51978), northFixative[0]);
        Assert.AreEqual(new CurrencyExchangeSpec("十二城邦白金币", 51976, 0x1B0615, 1920, "终极固定剂", 51978), northFixative[1]);
        Assert.AreEqual(new CurrencyExchangeSpec("十二城邦白银币", 51975, 0x1B0614, 40, "辅助道具：古旧的钱箱", 47740), northCoffer[0]);
        Assert.AreEqual(new CurrencyExchangeSpec("十二城邦白金币", 51976, 0x1B0615, 50, "辅助道具：古旧的钱箱", 47740), northCoffer[1]);
        Assert.AreEqual(new CurrencyExchangeSpec("十二城邦银币", 45043, 0x1B05B0, 40, "辅助道具：古旧的钱箱", 47740), southCoffer[0]);
        Assert.AreEqual(new CurrencyExchangeSpec("十二城邦金币", 45044, 0x1B05B2, 50, "辅助道具：古旧的钱箱", 47740), southCoffer[1]);
        Assert.IsEmpty(CurrencyExchangeCatalog.Get(1252, CurrencyExchangeReward.UltimateFixative));
    }

    [TestMethod]
    public void CurrencyExchangeConfirmationRequiresCurrencyAndRewardNames()
    {
        const string prompt = "要使用十二城邦白银币兑换古旧的钱箱吗？";

        Assert.IsTrue(CurrencyExchangeConfirmationPolicy.MatchesPrompt(prompt, "十二城邦白银币", "古旧的钱箱"));
        Assert.IsFalse(CurrencyExchangeConfirmationPolicy.MatchesPrompt(prompt, "十二城邦白金币", "古旧的钱箱"));
        Assert.IsFalse(CurrencyExchangeConfirmationPolicy.MatchesPrompt(prompt, "十二城邦白银币", "终极固定剂"));
    }

    [TestMethod]
    public void CurrencyExchangeLocationRequiresInitialAetheryteProximity()
    {
        var aetheryte = new Vector3(100f, 20f, 200f);

        Assert.IsTrue(CurrencyExchangeLocationPolicy.IsNearInitialAetheryte(
            new Vector3(106f, -50f, 208f),
            aetheryte));
        Assert.IsFalse(CurrencyExchangeLocationPolicy.IsNearInitialAetheryte(
            new Vector3(106.1f, 20f, 208f),
            aetheryte));
    }

    [TestMethod]
    public void AutomaticCurrencyExchangeRetriesAtCapAfterCooldown()
    {
        Assert.IsFalse(CurrencyExchangeRetryPolicy.ShouldQueueAutomatic(9_998, 9_999, 1_000, 0));
        Assert.IsFalse(CurrencyExchangeRetryPolicy.ShouldQueueAutomatic(9_999, 9_999, 999, 1_000));
        Assert.IsTrue(CurrencyExchangeRetryPolicy.ShouldQueueAutomatic(9_999, 9_999, 1_000, 1_000));
    }

    [TestMethod]
    public void MagicPotStandbyRadiusExpandsWithoutCrossingTheFateBoundary()
    {
        var target = new Vector3(204.66835f, 111.81729f, -204.96242f);
        var center = new Vector3(200f, 111.7266f, -215f);

        var radius = MagicPotStandbyPolicy.GetOffsetRadius(target, center, 40f);

        Assert.AreEqual(15f, radius);
        var centerOffset = Vector2.Distance(
            new Vector2(target.X, target.Z),
            new Vector2(center.X, center.Z));
        Assert.IsLessThanOrEqualTo(
            40f,
            centerOffset + radius + MagicPotStandbyPolicy.ArrivalTolerance);
    }

    [TestMethod]
    public void MagicPotStandbyRadiusShrinksForATighterFateBoundary()
    {
        var radius = MagicPotStandbyPolicy.GetOffsetRadius(
            new Vector3(4f, 0f, 0f),
            Vector3.Zero,
            20f);

        Assert.AreEqual(12f, radius);
    }

    [TestMethod]
    public void CurrencyExchangeRestoresOnlyItsOwnBocchiState()
    {
        Assert.IsTrue(CurrencyExchangeBocchiPolicy.ShouldResume(true, true, false, false));
        Assert.IsFalse(CurrencyExchangeBocchiPolicy.ShouldResume(false, true, false, false));
        Assert.IsFalse(CurrencyExchangeBocchiPolicy.ShouldResume(true, false, false, false));
        Assert.IsFalse(CurrencyExchangeBocchiPolicy.ShouldResume(true, true, true, false));
        Assert.IsFalse(CurrencyExchangeBocchiPolicy.ShouldResume(true, true, false, true));
    }

    [TestMethod]
    public void CofferHuntHandoffCanInterruptOrFinishTheCurrentHunt()
    {
        const long spawnTime = 1_000;

        Assert.IsFalse(CofferHuntHandoffPolicy.IsMagicPotDue(700, spawnTime));
        Assert.IsTrue(CofferHuntHandoffPolicy.IsMagicPotDue(701, spawnTime));
        Assert.IsFalse(CofferHuntHandoffPolicy.ShouldInterrupt(
            CofferHuntHandoffMode.InterruptForMagicPot,
            700,
            spawnTime));
        Assert.IsTrue(CofferHuntHandoffPolicy.ShouldInterrupt(
            CofferHuntHandoffMode.InterruptForMagicPot,
            701,
            spawnTime));
        Assert.IsFalse(CofferHuntHandoffPolicy.ShouldInterrupt(
            CofferHuntHandoffMode.FinishCurrentHunt,
            701,
            spawnTime));
        Assert.IsFalse(CofferHuntHandoffPolicy.ShouldInterrupt(
            CofferHuntHandoffMode.InterruptForMagicPot,
            701,
            -1));
    }

    [TestMethod]
    public void PotFateSupportJobSwitchesBeforeStartAndRequiresParticipationDuringFate()
    {
        const long spawnTime = 1_000;

        Assert.IsFalse(PotFateSupportJobPolicy.ShouldUseSupportJob(998, spawnTime, false, false));
        Assert.IsTrue(PotFateSupportJobPolicy.ShouldUseSupportJob(999, spawnTime, false, false));
        Assert.IsTrue(PotFateSupportJobPolicy.ShouldUseSupportJob(1_000, spawnTime, false, false));
        Assert.IsTrue(PotFateSupportJobPolicy.ShouldUseSupportJob(1_001, spawnTime, false, true));
        Assert.IsFalse(PotFateSupportJobPolicy.ShouldUseSupportJob(1_031, spawnTime, false, true));
        Assert.IsFalse(PotFateSupportJobPolicy.ShouldUseSupportJob(2_000, spawnTime, false, false));
        Assert.IsTrue(PotFateSupportJobPolicy.ShouldUseSupportJob(2_000, spawnTime, true, false));
    }

    [TestMethod]
    public void DrHuntRequiresPathEvidenceAndSustainedDistance()
    {
        var confirmedRoute = new DrHuntStartConfirmation(Vector2.Zero, 10, 750);
        Assert.IsFalse(confirmedRoute.Update(0, new Vector2(12, 0), false, false, false));
        Assert.IsFalse(confirmedRoute.Update(100, new Vector2(12, 0), false, true, false));
        Assert.IsFalse(confirmedRoute.Update(800, new Vector2(13, 0), false, false, false));
        Assert.IsTrue(confirmedRoute.Update(850, new Vector2(13, 0), false, false, false));

        var fallbackRoute = new DrHuntStartConfirmation(Vector2.Zero, 10, 750);
        Assert.IsFalse(fallbackRoute.Update(100, new Vector2(12, 0), false, null, false));
        Assert.IsTrue(fallbackRoute.Update(850, new Vector2(12, 0), false, null, false));

        var drMovementRoute = new DrHuntStartConfirmation(Vector2.Zero, 10, 750);
        Assert.IsFalse(drMovementRoute.Update(100, Vector2.Zero, false, false, true));
        Assert.IsTrue(drMovementRoute.Update(850, Vector2.Zero, false, false, true));
    }

    [TestMethod]
    public void RetryGateHonorsIntervalLimitAndClear()
    {
        var retry = new BoundedRetryGate(2, 100, 1_000);
        retry.Start(0);
        Assert.IsTrue(retry.TryTake(0));
        Assert.IsFalse(retry.TryTake(50));
        Assert.IsTrue(retry.TryTake(100));
        Assert.IsTrue(retry.IsExpired(101));
        retry.Clear();
        Assert.IsFalse(retry.Active);
    }

    [TestMethod]
    public void SchedulerContinuesAfterAnActionFails()
    {
        var errors = new List<Exception>();
        var scheduler = new DeferredScheduler(errors.Add);
        var laterActionExecuted = false;
        scheduler.Schedule("later", 0, () => laterActionExecuted = true);
        scheduler.Schedule("failure", 0, () => throw new InvalidOperationException("expected"));

        scheduler.Update();

        Assert.HasCount(1, errors);
        Assert.IsTrue(laterActionExecuted);

        var cancelledActionExecuted = false;
        scheduler.Schedule("cancelled", 0, () => cancelledActionExecuted = true);
        scheduler.Cancel("cancelled");
        scheduler.Update();
        Assert.IsFalse(cancelledActionExecuted);

        var reentrantCancelledActionExecuted = false;
        scheduler.Schedule("reentrant-cancelled", 0, () => reentrantCancelledActionExecuted = true);
        scheduler.Schedule("canceller", 0, () => scheduler.Cancel("reentrant-cancelled"));
        scheduler.Update();
        Assert.IsFalse(reentrantCancelledActionExecuted);

        var clearedActionExecuted = false;
        scheduler.Schedule("cleared", 0, () => clearedActionExecuted = true);
        scheduler.Schedule("clearer", 0, scheduler.Clear);
        scheduler.Update();
        Assert.IsFalse(clearedActionExecuted);
    }

    [TestMethod]
    public void AsyncOperationGateRejectsInvalidatedAndReplacedLeases()
    {
        var gate = new AsyncOperationGate();
        var initial = gate.Capture();
        var applied = 0;

        Assert.IsTrue(gate.TryApply(initial, () => applied++));
        gate.Invalidate();
        Assert.IsTrue(initial.Token.IsCancellationRequested);
        Assert.IsFalse(gate.TryApply(initial, () => applied++));

        var replacement = gate.Capture();
        Assert.IsTrue(gate.TryApply(replacement, () => applied++));
        var next = gate.Begin();
        Assert.IsTrue(replacement.Token.IsCancellationRequested);
        Assert.IsFalse(gate.TryApply(replacement, () => applied++));
        Assert.IsTrue(gate.TryApply(next, () => applied++));

        gate.Dispose();
        Assert.IsTrue(next.Token.IsCancellationRequested);
        Assert.IsFalse(gate.TryApply(next, () => applied++));
        Assert.AreEqual(3, applied);
    }

    [TestMethod]
    public void ConfigurationMigrationRepairsNullLegacyValues()
    {
        var configuration = new Configuration
        {
            Features = null!,
            Interface = null!,
            Bmrai = null!,
            AutoInvite = null!,
            Trade = null!,
            PartyFinder = null!,
            Portrait = null!,
            Advanced = null!,
            CombatUtilities = null!,
            OccultPot = null!,
            AeAssistStartup = null!,
            AnonymousInstallId = null!,
            OccultPotAssistantConfig = null!,
            Duty = new DutySettings
            {
                CommenceWhitelist = null!,
                LeaveWhitelist = null!,
                ImmediateLeaveWhitelist = null!,
            },
            PluginSwitcher = new PluginSwitcherSettings
            {
                DisableInPvp = null!,
                EnableInPvp = null!,
                MapRules =
                [
                    null!,
                    new MapRule { Territories = null!, Disable = null!, Enable = null! },
                ],
            },
            MapGearset = new MapGearsetSettings
            {
                Rules =
                [
                    null!,
                    new MapGearsetRule { TerritoryIds = null!, TerritoryId = 1252 },
                ],
            },
            VerificationMonitor = new VerificationMonitorSettings
            {
                LastNotifiedExpiryUnixSeconds = null!,
                LastKnownExpiryUnixSeconds = null!,
            },
        };

        Assert.IsTrue(configuration.Migrate());
        Assert.IsNotNull(configuration.Features);
        Assert.IsNotNull(configuration.Interface);
        Assert.IsNotNull(configuration.Duty.CommenceWhitelist);
        Assert.IsNotNull(configuration.AutoInvite.ListenChannels);
        Assert.HasCount(1, configuration.PluginSwitcher.MapRules);
        Assert.AreEqual(string.Empty, configuration.PluginSwitcher.MapRules[0].Territories);
        Assert.HasCount(1, configuration.MapGearset.Rules);
        Assert.IsTrue(configuration.MapGearset.Rules[0].TerritoryIds.Contains(1252));
        Assert.AreEqual(0u, configuration.MapGearset.Rules[0].TerritoryId);
        Assert.IsNotNull(configuration.VerificationMonitor.LastKnownExpiryUnixSeconds);
        Assert.IsTrue(Guid.TryParseExact(configuration.AnonymousInstallId, "N", out _));
    }

    [TestMethod]
    public void FrontlineRangeMatchesSetFortyPolicy()
    {
        Assert.AreEqual(0f, CombatUtilityPolicy.GetFrontlineRangeBonus(123, false, false, 40f));
        Assert.AreEqual(0f, CombatUtilityPolicy.GetFrontlineRangeBonus(34675, true, true, 40f));
        Assert.AreEqual(0f, CombatUtilityPolicy.GetFrontlineRangeBonus(3573, true, true, 40f));
        Assert.AreEqual(0f, CombatUtilityPolicy.GetFrontlineRangeBonus(2262, true, true, 40f));
        Assert.AreEqual(0f, CombatUtilityPolicy.GetFrontlineRangeBonus(29513, true, true, 40f));
        Assert.AreEqual(40f, CombatUtilityPolicy.GetFrontlineRangeBonus(29066, true, false, 40f));
        Assert.AreEqual(40f, CombatUtilityPolicy.GetFrontlineRangeBonus(123, true, true, 40f));
        Assert.AreEqual(3f, CombatUtilityPolicy.GetFrontlineRangeBonus(123, true, false, 40f));
        Assert.AreEqual(1.5f, CombatUtilityPolicy.GetFrontlineRangeBonus(123, true, false, 1.5f));
    }

    [TestMethod]
    public void KnockbackModesApplyExpectedMovementAndLockTime()
    {
        var blocked = AdvancedUtilityPolicy.AdjustKnockback(
            KnockbackHandlingMode.Block,
            1.25f,
            20f,
            1f);
        Assert.IsTrue(blocked.Suppress);

        var reversed = AdvancedUtilityPolicy.AdjustKnockback(
            KnockbackHandlingMode.Reverse,
            1.25f,
            20f,
            1f);
        Assert.AreEqual(-1.25f, reversed.Rotation);
        Assert.AreEqual(21f, reversed.Distance);

        var scaled = AdvancedUtilityPolicy.AdjustKnockback(
            KnockbackHandlingMode.DistanceScale,
            1.25f,
            20f,
            0.25f);
        Assert.AreEqual(5f, scaled.Distance);
        Assert.AreEqual(0f, AdvancedUtilityPolicy.AdjustKnockbackLockTime(
            KnockbackHandlingMode.Instant,
            3f));
        Assert.AreEqual(0.5f, AdvancedUtilityPolicy.AdjustKnockbackLockTime(
            KnockbackHandlingMode.Fast,
            3f));
        Assert.AreEqual(0.8f, AdvancedUtilityPolicy.AdjustKnockbackLockTime(
            KnockbackHandlingMode.Normal,
            3f));
    }

    [TestMethod]
    public void SprintInterceptionMatchesBothActionRepresentations()
    {
        Assert.IsTrue(AdvancedUtilityPolicy.IsSprintRequest(5, 4));
        Assert.IsTrue(AdvancedUtilityPolicy.IsSprintRequest(1, 3));
        Assert.IsFalse(AdvancedUtilityPolicy.IsSprintRequest(1, 4));
    }

    [TestMethod]
    public void HeartbeatRefreshUsesShortDutyRecoveryInterval()
    {
        Assert.AreEqual(10_000, AdvancedUtilityPolicy.GetHeartbeatIntervalMs(true, true));
        Assert.AreEqual(140_000, AdvancedUtilityPolicy.GetHeartbeatIntervalMs(true, false));
        Assert.AreEqual(140_000, AdvancedUtilityPolicy.GetHeartbeatIntervalMs(false, true));
    }

    [TestMethod]
    public void FloatingDockMatchesExactNameAndStableId()
    {
        Assert.IsTrue(FloatingDockPolicy.MatchesWindow("AEAssistShortcut", "AEAssistShortcut"));
        Assert.IsTrue(FloatingDockPolicy.MatchesWindow(
            "ACT Launcher###DalamudActCompatLauncher",
            "不同标题###DalamudActCompatLauncher"));
        Assert.IsTrue(FloatingDockPolicy.MatchesWindow(
            "###KeitaToolboxFloatingButton",
            "Keita 工具箱悬浮按钮###KeitaToolboxFloatingButton"));
        Assert.IsFalse(FloatingDockPolicy.MatchesWindow("AEAssistShortcut", "KodakkuAssistShortcut"));
        Assert.IsFalse(FloatingDockPolicy.MatchesWindow("###", "Title###Other"));
    }

    [TestMethod]
    public void FloatingDockMatchesOnlyAeAssistIconNames()
    {
        const string current = "AEAssist4###MainWindowDock";
        const string legacy = "AEAssistShortcut";
        var preset = FloatingDockPolicy.BuiltInPresets.Single(item => item.DisplayName == "AEAssist");
        Assert.AreEqual(current, preset.WindowName);
        foreach (var pattern in new[] { current, legacy })
        {
            Assert.IsTrue(FloatingDockPolicy.MatchesWindow(pattern, current));
            Assert.IsTrue(FloatingDockPolicy.MatchesWindow(pattern, legacy));
            Assert.IsFalse(FloatingDockPolicy.MatchesWindow(pattern, "Other###MainWindowDock"));
            Assert.IsFalse(FloatingDockPolicy.MatchesWindow(pattern, "AEAssist4##MainWindow"));
            Assert.AreEqual("AEAssist", FloatingDockPolicy.SuggestDisplayName(pattern));
        }
    }

    [TestMethod]
    public void FloatingDockAssignsIndependentSlotsToBothAeAssistVersions()
    {
        var current = new FloatingDockEntry { WindowName = "AEAssist4###MainWindowDock" };
        var legacy = new FloatingDockEntry { WindowName = "AEAssistShortcut" };
        foreach (var entry in new[] { current, legacy })
        {
            var rules = FloatingDockPolicy.GetWindowRules([entry]).ToArray();
            Assert.HasCount(2, rules);
            Assert.IsTrue(rules.All(rule => rule.Entry == entry && rule.StableId.Length == 0));
            Assert.IsTrue(rules.Any(rule => rule.Key == current.WindowName));
            Assert.IsTrue(rules.Any(rule => rule.Key == legacy.WindowName));
        }

        var separate = FloatingDockPolicy.GetWindowRules([current, legacy]).ToArray();
        Assert.HasCount(2, separate);
        Assert.IsTrue(separate.All(rule => rule.Key == rule.Entry.WindowName));

        current.Enabled = false;
        var remaining = FloatingDockPolicy.GetWindowRules([current, legacy]).Single();
        Assert.AreEqual(legacy.WindowName, remaining.Key);
    }

    [TestMethod]
    public void FloatingDockKeepsExistingAeAssistEntryWhenSeedingPresets()
    {
        var config = new Configuration();
        config.FloatingDock.Entries.Add(new FloatingDockEntry
        {
            WindowName = "AEAssistShortcut",
            DisplayName = "Custom",
            Enabled = false,
        });

        config.Migrate();

        var entry = config.FloatingDock.Entries.Single(item =>
            FloatingDockPolicy.MatchesWindow(item.WindowName, "AEAssist4###MainWindowDock"));
        Assert.AreEqual("Custom", entry.DisplayName);
        Assert.IsFalse(entry.Enabled);
    }

    [TestMethod]
    public void FloatingDockFiltersLikelyFloatingButtons()
    {
        var viewport = new Vector2(1920f, 1080f);
        Assert.IsTrue(FloatingDockPolicy.IsLikelyFloatingButton(
            "AEAssistShortcut",
            new Vector2(60f, 60f),
            viewport,
            hasParent: false,
            isNoInputs: false,
            isPopupOrTooltip: false));
        Assert.IsFalse(FloatingDockPolicy.IsLikelyFloatingButton(
            "PctWindow#BOCCHI",
            new Vector2(1920f, 1080f),
            viewport,
            hasParent: false,
            isNoInputs: false,
            isPopupOrTooltip: false));
        Assert.IsFalse(FloatingDockPolicy.IsLikelyFloatingButton(
            FloatingDockPolicy.TrayWindowName,
            new Vector2(100f, 100f),
            viewport,
            hasParent: false,
            isNoInputs: false,
            isPopupOrTooltip: false));
        Assert.IsFalse(FloatingDockPolicy.IsLikelyFloatingButton(
            "ChildBtn",
            new Vector2(60f, 60f),
            viewport,
            hasParent: true,
            isNoInputs: false,
            isPopupOrTooltip: false));
        Assert.IsFalse(FloatingDockPolicy.IsLikelyFloatingButton(
            "ClickThroughOverlay",
            new Vector2(60f, 60f),
            viewport,
            hasParent: false,
            isNoInputs: true,
            isPopupOrTooltip: false));
    }

    [TestMethod]
    public void FloatingDockComputesBoundedUniformTrayLayout()
    {
        var items = new[]
        {
            new FloatingDockSlotInput("a", "Keita", new Vector2(69f, 69f)),
            new FloatingDockSlotInput("b", "ACT", new Vector2(96f, 96f)),
            new FloatingDockSlotInput("c", "Kodakku", new Vector2(60f, 60f)),
            new FloatingDockSlotInput("d", "AEAssist", new Vector2(60f, 60f)),
        };

        var topLayout = FloatingDockPolicy.ComputeTrayLayout(
            new Vector2(1750f, 8f),
            new Vector2(1890f, 36f),
            Vector2.Zero,
            new Vector2(1920f, 1080f),
            items,
            maxColumns: 6,
            showLabels: true,
            uiScale: 1f);

        Assert.AreEqual(4, topLayout.Slots.Count);
        Assert.IsTrue(topLayout.TrayPos.Y >= 36f);
        Assert.IsTrue(topLayout.TrayPos.X + topLayout.TraySize.X <= 1920f);
        Assert.AreEqual(
            topLayout.Slots[0].TileMax.X - topLayout.Slots[0].TileMin.X,
            topLayout.Slots[1].TileMax.X - topLayout.Slots[1].TileMin.X);
        Assert.IsTrue(topLayout.Slots[0].WindowPos.X >= topLayout.Slots[0].TileMin.X);
        Assert.IsTrue(topLayout.Slots[0].WindowPos.X + 69f <= topLayout.Slots[0].TileMax.X);

        var bottomLayout = FloatingDockPolicy.ComputeTrayLayout(
            new Vector2(1600f, 1040f),
            new Vector2(1720f, 1070f),
            Vector2.Zero,
            new Vector2(1920f, 1080f),
            items,
            maxColumns: 2,
            showLabels: true,
            uiScale: 1f);

        Assert.IsTrue(bottomLayout.TrayPos.Y + bottomLayout.TraySize.Y <= 1040f);
        Assert.IsTrue(bottomLayout.Slots[2].TileMin.Y > bottomLayout.Slots[0].TileMax.Y);
    }

    [TestMethod]
    public void ConfigurationMigrateSeedsFloatingDockPresetsOnce()
    {
        var config = new Configuration();
        Assert.IsTrue(config.Migrate());
        Assert.IsTrue(config.FloatingDock.PresetsInitialized);
        Assert.IsTrue(config.FloatingDock.Entries.Count >= FloatingDockPolicy.BuiltInPresets.Length);

        config.FloatingDock.Entries.Clear();
        Assert.IsFalse(config.Migrate());
        Assert.AreEqual(0, config.FloatingDock.Entries.Count);
    }

    [TestMethod]
    public void ConfigurationSaveCoalescesRapidEditsAndRetriesTransientErrors()
    {
        var now = 1_000L;
        var errors = new List<Exception>();
        var stubInterface = new StubPluginInterface();
        var config = new Configuration();
        config.Initialize(stubInterface, errors.Add, () => now);
        config.EnableDeferredSave();

        // Rapid edits within the debounce window coalesce into a single save.
        config.Save();
        now += 50;
        config.Save();
        now += 50;
        config.Save();
        Assert.AreEqual(0, stubInterface.SaveAttempts);
        Assert.IsFalse(config.FlushPendingSave());
        Assert.AreEqual(0, stubInterface.SaveAttempts);

        // Simulate transient Win32 access denied on first flush.
        stubInterface.RemainingFailures = 1;
        now += 250;
        Assert.IsFalse(config.FlushPendingSave());
        Assert.AreEqual(1, stubInterface.SaveAttempts);
        Assert.HasCount(1, errors);

        // Before backoff elapses, no retry is attempted.
        now += 200;
        Assert.IsFalse(config.FlushPendingSave());
        Assert.AreEqual(1, stubInterface.SaveAttempts);

        // Once backoff elapses, retry succeeds cleanly.
        now += 350;
        Assert.IsTrue(config.FlushPendingSave());
        Assert.AreEqual(2, stubInterface.SaveAttempts);
        Assert.IsFalse(config.FlushPendingSave());

        // Forced flush writes immediately before debounce expires.
        config.Save();
        Assert.IsTrue(config.FlushPendingSave(force: true));
        Assert.AreEqual(3, stubInterface.SaveAttempts);
    }

    [TestMethod]
    public void TreasureForecastParsesGatePacketsAcrossBodyOffsets()
    {
        foreach (var offset in new[] { 0x00, 0x10, 0x20 })
        {
            var openPacket = new byte[80];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
                openPacket.AsSpan(offset + 16, 4),
                TreasureForecastPolicy.GateEventFlag);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
                openPacket.AsSpan(offset + 32, 4),
                2u);
            openPacket[offset + 40] = 1;

            Assert.IsTrue(TreasureForecastPolicy.TryParseRawPacket(
                openPacket,
                1209,
                enableGate: true,
                enableWheel: true,
                out var openResult));
            Assert.AreEqual(TreasureForecastEventKind.GateOpen, openResult.Kind);
            Assert.AreEqual(3, openResult.Round);
            Assert.IsTrue(openResult.IsSuccess);
            Assert.AreEqual("G17 加加财富天坑", openResult.DungeonName);

            openPacket[offset + 40] = 0;
            Assert.IsTrue(TreasureForecastPolicy.TryParseRawPacket(
                openPacket,
                1000,
                enableGate: true,
                enableWheel: true,
                out var failResult));
            Assert.AreEqual(TreasureForecastEventKind.GateFail, failResult.Kind);
            Assert.AreEqual(3, failResult.Round);
            Assert.IsFalse(failResult.IsSuccess);
            Assert.AreEqual("G14 惊奇百宝城", failResult.DungeonName);
        }

        Assert.IsFalse(TreasureForecastPolicy.TryParseRawPacket(
            new byte[16],
            1209,
            enableGate: true,
            enableWheel: true,
            out _));
    }

    [TestMethod]
    public void TreasureForecastParsesWheelPacketsForG10G12G15()
    {
        var packet = new byte[80];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            packet.AsSpan(0x10 + 24, 4),
            TreasureForecastPolicy.WheelG15LevelId);
        packet[0x10 + 40] = 195;

        Assert.IsTrue(TreasureForecastPolicy.TryParseRawPacket(
            packet,
            1123,
            enableGate: true,
            enableWheel: true,
            out var special));
        Assert.AreEqual(TreasureForecastEventKind.WheelSpecial, special.Kind);
        Assert.IsTrue(special.IsSuccess);
        Assert.AreEqual("G15 厄尔庇斯育体宝殿", special.DungeonName);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            packet.AsSpan(0x10 + 24, 4),
            TreasureForecastPolicy.WheelG10LevelId);
        packet[0x10 + 40] = 196;

        Assert.IsTrue(TreasureForecastPolicy.TryParseRawPacket(
            packet,
            794,
            enableGate: true,
            enableWheel: true,
            out var end));
        Assert.AreEqual(TreasureForecastEventKind.WheelEnd, end.Kind);
        Assert.IsFalse(end.IsSuccess);
        Assert.AreEqual("G10 运河宝物库神殿", end.DungeonName);

        Assert.IsFalse(TreasureForecastPolicy.TryParseRawPacket(
            packet,
            794,
            enableGate: true,
            enableWheel: false,
            out _));
    }

    [TestMethod]
    public void TreasureForecastParsesHypnoslotMapEffects()
    {
        var tracker = new HypnoslotMapEffectTracker();

        // Pre-interaction preview (00020001) BEFORE clicking machine, followed by post-interaction reveal (00200010)
        Assert.IsFalse(tracker.TryProcess(0x02, 0x00020001, 500, out _));
        Assert.IsFalse(tracker.TryProcess(0x0B, 0x00020001, 500, out _));
        Assert.IsTrue(tracker.TryProcess(0x10, 0x00020001, 500, out var preview));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotPreview, preview.Kind);
        Assert.IsTrue(preview.IsSuccess);
        Assert.AreEqual("预告：三钻 / 宝箱 / 三钻", preview.Summary);
        Assert.AreEqual("下轮预告，三钻，宝箱，三钻", preview.TtsText);

        // Mixed spin from real G18 log: 02 (三钻), 0B (宝箱), 10 (三钻)
        Assert.IsFalse(tracker.TryProcess(0x02, 0x00200010, 1000, out _));
        Assert.IsFalse(tracker.TryProcess(0x0B, 0x00200010, 1400, out _));
        Assert.IsTrue(tracker.TryProcess(0x10, 0x00200010, 1800, out var mixed));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotRoll, mixed.Kind);
        Assert.IsTrue(mixed.IsSuccess);
        Assert.AreEqual("三钻 / 宝箱 / 三钻", mixed.Summary);
        Assert.AreEqual("三钻，宝箱，三钻", mixed.TtsText);
        Assert.IsTrue(TreasureForecastPolicy.ShouldEmit(mixed, preview, 1800, 500));

        // Triple SmallDiamond using 0x1C variant with 00400010 reveal flag
        Assert.IsFalse(tracker.TryProcess(0x01, 0x00200010, 5000, out _));
        Assert.IsFalse(tracker.TryProcess(0x08, 0x00200010, 5400, out _));
        Assert.IsTrue(tracker.TryProcess(0x1C, 0x00400010, 5800, out var smallTriple));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotRoll, smallTriple.Kind);
        Assert.IsTrue(smallTriple.IsSuccess);
        Assert.AreEqual("小钻 / 小钻 / 小钻（中梦悦性）", smallTriple.Summary);

        // Triple Heartbreak -> possible ejection, followed by 40000010 reversal to FinalDiamond x3 (from real 22:28 log)
        Assert.IsFalse(tracker.TryProcess(0x00, 0x00200010, 10000, out _));
        Assert.IsFalse(tracker.TryProcess(0x07, 0x00200010, 10400, out _));
        Assert.IsTrue(tracker.TryProcess(0x0E, 0x00200010, 10800, out var heartbreak));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotEnd, heartbreak.Kind);
        Assert.IsFalse(heartbreak.IsSuccess);
        Assert.AreEqual("心碎 / 心碎 / 心碎（可能退场）", heartbreak.Summary);

        // Index 0x16 (in 0x15..0x1A) must NOT trigger shift or reversal
        Assert.IsFalse(tracker.TryProcess(0x16, 0x01000080, 12000, out _));
        Assert.IsFalse(tracker.TryProcess(0x16, 0x08000010, 12100, out _));
        Assert.IsFalse(tracker.TryProcess(0x15, 0x00200010, 12200, out _));

        // Real reversal (40000010) on 03, 0A, 11 -> 终钻 x3 (终梦修身)
        Assert.IsFalse(tracker.TryProcess(0x03, 0x40000010, 12500, out _));
        Assert.IsFalse(tracker.TryProcess(0x0A, 0x40000010, 12500, out _));
        Assert.IsTrue(tracker.TryProcess(0x11, 0x40000010, 12500, out var reversal));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotReversal, reversal.Kind);
        Assert.IsTrue(reversal.IsSuccess);
        Assert.AreEqual("逆转变动：终钻 / 终钻 / 终钻（终梦修身）", reversal.Summary);
        Assert.AreEqual("逆转变动，三个终钻，终梦修身", reversal.TtsText);

        // Special animation reveal flags (02000010 / 10000010 from real 22:22 log)
        Assert.IsFalse(tracker.TryProcess(0x02, 0x02000010, 15000, out _));
        Assert.IsFalse(tracker.TryProcess(0x09, 0x10000010, 15400, out _));
        Assert.IsTrue(tracker.TryProcess(0x1D, 0x10000010, 15800, out var specialSpin));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotRoll, specialSpin.Kind);
        Assert.IsTrue(specialSpin.IsSuccess);
        Assert.AreEqual("三钻 / 三钻 / 三钻（大梦安神）", specialSpin.Summary);

        // Real shift flag outside 0x15..0x1A -> 变动
        Assert.IsTrue(tracker.TryProcess(0x02, 0x00800040, 18000, out var shift));
        Assert.AreEqual(TreasureForecastEventKind.HypnoslotShift, shift.Kind);
        Assert.IsTrue(shift.IsSuccess);
        Assert.AreEqual("变动", shift.Summary);

        // CombineMapEffectFlags is invariant to (state, timelineIndex) argument order
        Assert.AreEqual(0x00200010u, TreasureForecastPolicy.CombineMapEffectFlags(0x0010, 0x0020));
        Assert.AreEqual(0x00200010u, TreasureForecastPolicy.CombineMapEffectFlags(0x0020, 0x0010));
        Assert.AreEqual(0x00400010u, TreasureForecastPolicy.CombineMapEffectFlags(0x0010, 0x0040));
        Assert.AreEqual(0x00400010u, TreasureForecastPolicy.CombineMapEffectFlags(0x0040, 0x0010));
        Assert.AreEqual(0x00800040u, TreasureForecastPolicy.CombineMapEffectFlags(0x0040, 0x0080));
        Assert.AreEqual(0x00800040u, TreasureForecastPolicy.CombineMapEffectFlags(0x0080, 0x0040));
    }

    [TestMethod]
    public void TreasureForecastDeduplicatesAndFormatsPartyAndTtsMessages()
    {
        var gateOpen = TreasureForecastPolicy.CreateGateResult("G17 加加财富天坑", 2, true);
        var gateNext = TreasureForecastPolicy.CreateGateResult("G17 加加财富天坑", 3, true);

        Assert.IsTrue(TreasureForecastPolicy.ShouldEmit(gateOpen, null, 1000, 0));
        Assert.IsFalse(TreasureForecastPolicy.ShouldEmit(gateOpen, gateOpen, 1500, 1000));
        Assert.IsTrue(TreasureForecastPolicy.ShouldEmit(gateOpen, gateOpen, 2500, 1000));
        Assert.IsTrue(TreasureForecastPolicy.ShouldEmit(gateNext, gateOpen, 1500, 1000));

        Assert.AreEqual(
            "[挖宝预测] 第 2 轮开门成功",
            TreasureForecastPolicy.FormatPartyMessage(gateOpen, "[挖宝预测]", 0));
        Assert.AreEqual(
            "[挖宝预测] 第 2 轮开门成功 <se.7>",
            TreasureForecastPolicy.FormatPartyMessage(gateOpen, "[挖宝预测]", 7));
        Assert.AreEqual(
            "第 2 轮开门成功",
            TreasureForecastPolicy.FormatPartyMessage(gateOpen, "  ", 99));

        Assert.AreEqual(
            "/tts 第2轮开门成功",
            TreasureForecastPolicy.FormatCustomTtsCommand("/tts {text}", "第2轮开门成功\r\n"));
        Assert.AreEqual(
            "/edgetts speak 第2轮开门成功",
            TreasureForecastPolicy.FormatCustomTtsCommand("/edgetts speak", "第2轮开门成功"));

        var config = new Configuration
        {
            TreasureForecast = new TreasureForecastSettings
            {
                PartyChatSoundEffect = 99,
                SapiVolume = 200,
                SapiRate = -50,
                CustomTtsCommand = "   ",
            },
        };
        Assert.IsTrue(config.Migrate());
        Assert.AreEqual(16, config.TreasureForecast.PartyChatSoundEffect);
        Assert.AreEqual(100, config.TreasureForecast.SapiVolume);
        Assert.AreEqual(-10, config.TreasureForecast.SapiRate);
        Assert.AreEqual("/edgetts speak {text}", config.TreasureForecast.CustomTtsCommand);
    }

    [TestMethod]
    public void WindowBlurPolicyEvaluatesWindowsPopupsAndExclusions()
    {
        var settings = new WindowBlurSettings
        {
            Enabled = true,
            ExcludedWindows = ["CustomOverlay*", "###MyIgnoredId"],
        };

        var normalWindow = new WindowBlurCandidate(
            WindowName: "Keita 工具箱###KeitaToolboxMain",
            IsActive: true,
            IsHidden: false,
            IsMainViewport: true,
            IsChildWindow: false,
            IsNoBackground: false,
            IsPopupOrMenu: false,
            IsTooltip: false,
            IsDockNodeHost: false,
            IsDockTabChild: false,
            HasVisibleBackground: true,
            Pos: new Vector2(120f, 80f),
            Size: new Vector2(800f, 600f),
            ViewportPos: Vector2.Zero,
            ViewportSize: new Vector2(1920f, 1080f));

        Assert.IsTrue(WindowBlurPolicy.EvaluateWindow(normalWindow, settings).ShouldBlur);

        // Built-in glass plugins (AE4 / MissFisher) are skipped when SkipBuiltInGlassPlugins is enabled.
        var ae4Window = normalWindow with { WindowName = "AEAssist4 Main###AEAssistMain" };
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(ae4Window, settings).ShouldBlur);
        var missFisherWindow = normalWindow with { WindowName = "MissFisher 主界面###MissFisherMain" };
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(missFisherWindow, settings).ShouldBlur);

        // User exclusions support prefix wildcard and ###StableId matching.
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(
            normalWindow with { WindowName = "CustomOverlayPanel" },
            settings).ShouldBlur);
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(
            normalWindow with { WindowName = "Dynamic Title###MyIgnoredId" },
            settings).ShouldBlur);

        // Transparent overlays, fullscreen canvases, secondary viewports, and docked child tabs are skipped.
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(
            normalWindow with { HasVisibleBackground = false },
            settings).ShouldBlur);
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(
            normalWindow with { Size = new Vector2(1900f, 1060f) },
            settings).ShouldBlur);
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(
            normalWindow with { IsMainViewport = false },
            settings).ShouldBlur);
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(
            normalWindow with { IsDockTabChild = true },
            settings).ShouldBlur);

        // Popups and tooltips obey their individual toggles.
        var tooltip = normalWindow with { WindowName = "##Tooltip_00", IsTooltip = true, Size = new Vector2(180f, 36f) };
        Assert.IsTrue(WindowBlurPolicy.EvaluateWindow(tooltip, settings).ShouldBlur);
        settings.BlurTooltips = false;
        Assert.IsFalse(WindowBlurPolicy.EvaluateWindow(tooltip, settings).ShouldBlur);
    }

    [TestMethod]
    public void WindowBlurPolicyClampsBackdropRectAndSanitizesSettings()
    {
        // Window partially dragged off the left and top edges of the viewport.
        var clamped = WindowBlurPolicy.ComputeBackdropRect(
            windowPos: new Vector2(-40f, -20f),
            windowSize: new Vector2(240f, 120f),
            viewportPos: Vector2.Zero,
            viewportSize: new Vector2(1000f, 500f));

        Assert.IsTrue(clamped.IsValid);
        Assert.AreEqual(new Vector2(0f, 0f), clamped.Min);
        Assert.AreEqual(new Vector2(200f, 100f), clamped.Max);
        Assert.AreEqual(0f, clamped.UvMin.X, 0.0001f);
        Assert.AreEqual(0f, clamped.UvMin.Y, 0.0001f);
        Assert.AreEqual(0.2f, clamped.UvMax.X, 0.0001f);
        Assert.AreEqual(0.2f, clamped.UvMax.Y, 0.0001f);
        Assert.IsFalse(clamped.RoundTopLeft);
        Assert.IsFalse(clamped.RoundTopRight);
        Assert.IsFalse(clamped.RoundBottomLeft);
        Assert.IsTrue(clamped.RoundBottomRight);

        // Fully offscreen windows (e.g., parked by FloatingDock) yield invalid rects.
        var offscreen = WindowBlurPolicy.ComputeBackdropRect(
            new Vector2(-32000f, -32000f),
            new Vector2(64f, 64f),
            Vector2.Zero,
            new Vector2(1920f, 1080f));
        Assert.IsFalse(offscreen.IsValid);

        // Theme alpha scaling never turns transparent backgrounds opaque.
        Assert.AreEqual(0f, WindowBlurPolicy.ComputeEffectiveThemeAlpha(0f, 0.62f), 0.0001f);
        Assert.AreEqual(0.62f, WindowBlurPolicy.ComputeEffectiveThemeAlpha(0.93f, 0.62f), 0.0001f);
        Assert.AreEqual(0.40f, WindowBlurPolicy.ComputeEffectiveThemeAlpha(0.40f, 0.62f), 0.0001f);

        // Adaptive downsample keeps blur radius visually consistent across 1080p and 4K.
        Assert.AreEqual((960u, 540u, 2u), WindowBlurPolicy.ComputeBlurTargetSize(1920u, 1080u, true));
        Assert.AreEqual((960u, 540u, 4u), WindowBlurPolicy.ComputeBlurTargetSize(3840u, 2160u, true));
        Assert.AreEqual((1920u, 1080u, 1u), WindowBlurPolicy.ComputeBlurTargetSize(1920u, 1080u, false));

        var config = new Configuration
        {
            WindowBlur = new WindowBlurSettings
            {
                BlurIterations = 99,
                BlurRadius = float.NaN,
                Desaturation = -5f,
                Brightness = 10f,
                FrostedOverlayAlpha = 3f,
                WindowBgMaxAlpha = 0.01f,
                ExcludedWindows = ["  Foo  ", "foo", "   ", "Bar*"],
            },
        };
        Assert.IsTrue(config.Migrate());
        Assert.AreEqual(WindowBlurPolicy.MaxIterations, config.WindowBlur.BlurIterations);
        Assert.AreEqual(1.55f, config.WindowBlur.BlurRadius, 0.0001f);
        Assert.AreEqual(0f, config.WindowBlur.Desaturation, 0.0001f);
        Assert.AreEqual(WindowBlurPolicy.MaxBrightness, config.WindowBlur.Brightness, 0.0001f);
        Assert.AreEqual(WindowBlurPolicy.MaxOverlayAlpha, config.WindowBlur.FrostedOverlayAlpha, 0.0001f);
        Assert.AreEqual(WindowBlurPolicy.MinThemeAlpha, config.WindowBlur.WindowBgMaxAlpha, 0.0001f);
        CollectionAssert.AreEqual(new[] { "Foo", "Bar*" }, config.WindowBlur.ExcludedWindows);
    }

    [TestMethod]
    public void WindowBlurPolicyAnalyzesBackgroundGeometryAndSoftensOnlyBackgroundVertices()
    {
        var whiteUv = new Vector2(0.001f, 0.001f);
        var glyphUv = new Vector2(0.42f, 0.73f);
        var winPos = new Vector2(100f, 50f);
        var winSize = new Vector2(400f, 300f);
        const float titleH = 26f;

        // 1) Normal window with opaque body + title bar + inner widget + text glyph.
        var vtx = new List<BlurGeometryVertex>();
        var idx = new List<ushort>();
        const uint bodyCol = 0xF0101216u; // alpha 240 (~0.94)
        const uint titleCol = 0xE6201830u; // alpha 230 (~0.90)
        const uint widgetCol = 0xFF3366AAu; // alpha 255
        const uint textCol = 0xFFFFFFFFu; // alpha 255

        AddQuad(vtx, idx, new Vector2(100f, 76f), new Vector2(500f, 350f), whiteUv, bodyCol);
        // Add an AA fringe triangle with alpha 0 and identical RGB to simulate rounded-corner AA.
        var fringeStart = (ushort)vtx.Count;
        vtx.Add(new BlurGeometryVertex { Pos = new Vector2(100f, 76f), Uv = whiteUv, Col = bodyCol });
        vtx.Add(new BlurGeometryVertex { Pos = new Vector2(99.5f, 76f), Uv = whiteUv, Col = bodyCol & 0x00FFFFFFu });
        vtx.Add(new BlurGeometryVertex { Pos = new Vector2(99.5f, 350f), Uv = whiteUv, Col = bodyCol & 0x00FFFFFFu });
        idx.Add(fringeStart);
        idx.Add((ushort)(fringeStart + 1));
        idx.Add((ushort)(fringeStart + 2));

        var titleVtxStart = vtx.Count;
        AddQuad(vtx, idx, new Vector2(100f, 50f), new Vector2(500f, 76f), whiteUv, titleCol);
        var widgetVtxStart = vtx.Count;
        AddQuad(vtx, idx, new Vector2(120f, 100f), new Vector2(220f, 130f), whiteUv, widgetCol);
        var textVtxStart = vtx.Count;
        AddQuad(vtx, idx, new Vector2(130f, 105f), new Vector2(200f, 125f), glyphUv, textCol);

        var vtxArray = vtx.ToArray();
        var idxArray = idx.ToArray();
        var analysis = WindowBlurPolicy.AnalyzeWindowBackground(
            vtxArray,
            idxArray,
            whiteUv,
            winPos,
            winSize,
            titleH,
            hasTitleBar: true,
            isCollapsed: false);

        Assert.IsTrue(analysis.HasVisibleBackground);
        Assert.IsFalse(analysis.BodyIndices.IsEmpty);
        Assert.IsFalse(analysis.TitleBarIndices.IsEmpty);

        WindowBlurPolicy.SoftenBackgroundVertices(vtxArray, idxArray, analysis, bodyMaxAlpha: 0.62f, titleMaxAlpha: 0.74f);
        // Body vertex alpha capped to ~0.62 (158), AA fringe remains 0, title bar capped to ~0.74 (189).
        Assert.AreEqual(158u, vtxArray[0].Col >> 24);
        Assert.AreEqual(bodyCol & 0x00FFFFFFu, vtxArray[0].Col & 0x00FFFFFFu);
        Assert.AreEqual(0u, vtxArray[fringeStart + 1].Col >> 24);
        Assert.AreEqual(189u, vtxArray[titleVtxStart].Col >> 24);
        // Inner widgets and text glyphs are completely untouched.
        Assert.AreEqual(widgetCol, vtxArray[widgetVtxStart].Col);
        Assert.AreEqual(textCol, vtxArray[textVtxStart].Col);

        // 2) SetNextWindowBgAlpha(0) with title bar + 1px border must be rejected (no false positive).
        var transparentWithTitle = new List<BlurGeometryVertex>();
        var transparentWithTitleIdx = new List<ushort>();
        AddQuad(transparentWithTitle, transparentWithTitleIdx, new Vector2(100f, 50f), new Vector2(500f, 76f), whiteUv, titleCol);
        AddThinBorder(transparentWithTitle, transparentWithTitleIdx, winPos, winPos + winSize, whiteUv, 0x80FFFFFFu);

        var titleOnlyAnalysis = WindowBlurPolicy.AnalyzeWindowBackground(
            transparentWithTitle.ToArray(),
            transparentWithTitleIdx.ToArray(),
            whiteUv,
            winPos,
            winSize,
            titleH,
            hasTitleBar: true,
            isCollapsed: false);
        Assert.IsFalse(titleOnlyAnalysis.HasVisibleBackground);

        // 3) SetNextWindowBgAlpha(0) without title bar, only 1px border, must also be rejected.
        var borderOnly = new List<BlurGeometryVertex>();
        var borderOnlyIdx = new List<ushort>();
        AddThinBorder(borderOnly, borderOnlyIdx, winPos, winPos + winSize, whiteUv, 0x80FFFFFFu);

        var borderOnlyAnalysis = WindowBlurPolicy.AnalyzeWindowBackground(
            borderOnly.ToArray(),
            borderOnlyIdx.ToArray(),
            whiteUv,
            winPos,
            winSize,
            0f,
            hasTitleBar: false,
            isCollapsed: false);
        Assert.IsFalse(borderOnlyAnalysis.HasVisibleBackground);

        // 4) Collapsed window with opaque title bar is accepted and softens only title bar vertices.
        var collapsedVtx = new List<BlurGeometryVertex>();
        var collapsedIdx = new List<ushort>();
        AddQuad(collapsedVtx, collapsedIdx, winPos, new Vector2(500f, 76f), whiteUv, titleCol);
        var collapsedAnalysis = WindowBlurPolicy.AnalyzeWindowBackground(
            collapsedVtx.ToArray(),
            collapsedIdx.ToArray(),
            whiteUv,
            winPos,
            new Vector2(400f, titleH),
            titleH,
            hasTitleBar: true,
            isCollapsed: true);
        Assert.IsTrue(collapsedAnalysis.HasVisibleBackground);
        Assert.IsTrue(collapsedAnalysis.BodyIndices.IsEmpty);
        Assert.IsFalse(collapsedAnalysis.TitleBarIndices.IsEmpty);
    }

    [TestMethod]
    public void WindowBlurPolicyHandlesNestedSubmenusAndPreservesSharedWildcardExclusions()
    {
        // Nested ImGui submenus carry both ChildWindow and ChildMenu flags; they must not be treated as inline children.
        Assert.IsFalse(WindowBlurPolicy.IsInlineChildWindow(
            hasChildWindowFlag: true,
            isPopupOrMenu: true,
            isTooltip: false));
        Assert.IsTrue(WindowBlurPolicy.IsInlineChildWindow(
            hasChildWindowFlag: true,
            isPopupOrMenu: false,
            isTooltip: false));

        var settings = new WindowBlurSettings { Enabled = true };
        var submenu = new WindowBlurCandidate(
            WindowName: "##Menu_01",
            IsActive: true,
            IsHidden: false,
            IsMainViewport: true,
            IsChildWindow: WindowBlurPolicy.IsInlineChildWindow(true, isPopupOrMenu: true, isTooltip: false),
            IsNoBackground: false,
            IsPopupOrMenu: true,
            IsTooltip: false,
            IsDockNodeHost: false,
            IsDockTabChild: false,
            HasVisibleBackground: true,
            Pos: new Vector2(300f, 200f),
            Size: new Vector2(180f, 120f),
            ViewportPos: Vector2.Zero,
            ViewportSize: new Vector2(1920f, 1080f));
        var decision = WindowBlurPolicy.EvaluateWindow(submenu, settings);
        Assert.IsTrue(decision.ShouldBlur);
        Assert.AreEqual(WindowBlurCategory.PopupOrMenu, decision.Category);

        // Removing single-window exclusions must never delete a shared wildcard rule like "Foo*".
        var rules = new List<string> { "Foo*", "ExactWin###ExactId" };
        Assert.AreEqual(ExclusionMatchKind.Wildcard, WindowBlurPolicy.FindExclusionMatch("FooA", rules).Kind);
        Assert.AreEqual("Foo*", WindowBlurPolicy.FindExclusionMatch("FooA", rules).MatchedPattern);
        Assert.AreEqual(0, WindowBlurPolicy.RemoveSingleWindowExclusions("FooA", rules));
        CollectionAssert.AreEqual(new[] { "Foo*", "ExactWin###ExactId" }, rules);
        Assert.IsTrue(WindowBlurPolicy.IsUserExcluded("FooB", rules));

        Assert.AreEqual(ExclusionMatchKind.ExactOrStableId, WindowBlurPolicy.FindExclusionMatch("Dynamic###ExactId", rules).Kind);
        Assert.AreEqual(1, WindowBlurPolicy.RemoveSingleWindowExclusions("Dynamic###ExactId", rules));
        CollectionAssert.AreEqual(new[] { "Foo*" }, rules);
    }

    private static void AddQuad(
        List<BlurGeometryVertex> vertices,
        List<ushort> indices,
        Vector2 min,
        Vector2 max,
        Vector2 uv,
        uint col)
    {
        var start = (ushort)vertices.Count;
        vertices.Add(new BlurGeometryVertex { Pos = new Vector2(min.X, min.Y), Uv = uv, Col = col });
        vertices.Add(new BlurGeometryVertex { Pos = new Vector2(max.X, min.Y), Uv = uv, Col = col });
        vertices.Add(new BlurGeometryVertex { Pos = new Vector2(max.X, max.Y), Uv = uv, Col = col });
        vertices.Add(new BlurGeometryVertex { Pos = new Vector2(min.X, max.Y), Uv = uv, Col = col });
        indices.Add(start);
        indices.Add((ushort)(start + 1));
        indices.Add((ushort)(start + 2));
        indices.Add(start);
        indices.Add((ushort)(start + 2));
        indices.Add((ushort)(start + 3));
    }

    private static void AddThinBorder(
        List<BlurGeometryVertex> vertices,
        List<ushort> indices,
        Vector2 min,
        Vector2 max,
        Vector2 uv,
        uint col)
    {
        AddQuad(vertices, indices, new Vector2(min.X, min.Y), new Vector2(max.X, min.Y + 1f), uv, col);
        AddQuad(vertices, indices, new Vector2(min.X, max.Y - 1f), new Vector2(max.X, max.Y), uv, col);
        AddQuad(vertices, indices, new Vector2(min.X, min.Y), new Vector2(min.X + 1f, max.Y), uv, col);
        AddQuad(vertices, indices, new Vector2(max.X - 1f, min.Y), new Vector2(max.X, max.Y), uv, col);
    }

    private sealed class StubPluginInterface : IDalamudPluginInterface
    {
        public int SaveAttempts { get; private set; }
        public int RemainingFailures { get; set; }

        public void SavePluginConfig(object configuration)
        {
            SaveAttempts++;
            if (RemainingFailures > 0)
            {
                RemainingFailures--;
                throw new Win32Exception(5, "Access is denied.");
            }
        }
    }
}
