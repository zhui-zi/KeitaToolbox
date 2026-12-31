using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PortraitSyncTests
{
    private static readonly PortraitTarget First = new(0, 25, 1);
    private static readonly PortraitTarget Second = new(34, 25, 3);
    private static readonly PortraitTarget Third = new(99, 18, 17);
    private static readonly PortraitVisibility Hidden = new(true, false);
    private readonly PortraitSettings settings = new();
    private readonly PortraitSyncPolicy sync = new();

    private void Observe(PortraitTarget target, long time, PortraitVisibility visibility = default,
        bool plate = false, bool busy = false) =>
        sync.Observe(target, visibility, plate, busy, settings, time);

    private PortraitSyncStep Next(PortraitTarget target, long time, uint equipped = 55,
        uint? portrait = 12, bool differs = true, bool linked = true) =>
        sync.Next(target, settings, time, equipped, portrait, differs, linked);

    private PortraitSyncStep Settled(PortraitTarget target, long time,
        uint? portrait = 12, bool differs = true, bool linked = true)
    {
        Assert.AreEqual(PortraitSyncStep.None, Next(target, time, portrait: portrait, differs: differs, linked: linked));
        return Next(target, time + 250, portrait: portrait, differs: differs, linked: linked);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void LegacySettingsOnlyMigrateThePortraitChoice(bool sharedGear, bool portraits)
    {
        var json = new JObject
        {
            ["SyncSharedGearsetsAfterGlamourPlate"] = sharedGear,
            ["UpdateSharedPortraitsAfterGlamourPlate"] = portraits,
            ["SyncHeadgearChanges"] = false,
        };
        var migrated = json.ToObject<PortraitSettings>()!;
        Assert.AreEqual(portraits, migrated.UpdatePortraitOnGearsetSwitch);
        Assert.IsFalse(migrated.SyncHeadgearChanges);
        var saved = JObject.FromObject(migrated);
        Assert.AreEqual(portraits, saved.Value<bool>("UpdatePortraitOnGearsetSwitch"));
        Assert.IsFalse(saved.ContainsKey("SyncSharedGearsetsAfterGlamourPlate"));
        Assert.IsFalse(saved.ContainsKey("UpdateSharedPortraitsAfterGlamourPlate"));
    }

    [TestMethod]
    public void NewSwitchPreferenceWinsOverLegacyFields()
    {
        var migrated = JsonConvert.DeserializeObject<PortraitSettings>(
            """{"UpdatePortraitOnGearsetSwitch":false,"UpdateSharedPortraitsAfterGlamourPlate":true}""");
        Assert.IsFalse(migrated!.UpdatePortraitOnGearsetSwitch);
    }

    [TestMethod]
    public void SwitchingWithinOneJobOnlySendsTheNewPortrait()
    {
        Observe(First, 0);
        Assert.IsNull(sync.Pending);
        Observe(Second, 2000);
        Observe(Second, 2150, Hidden);
        Assert.AreEqual(Second, sync.Pending);
        Assert.AreEqual(PortraitSyncStep.None, Next(Second, 2250));
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 3200));
    }

    [TestMethod]
    public void DelayedPlateAndVisibilityFromEquipCannotSaveOrReequip()
    {
        Observe(First, 0);
        Observe(Third, 2000, busy: true);
        Observe(Third, 2150, Hidden, plate: true);
        Observe(Third, 4500, Hidden, plate: true);
        Observe(Third, 4800, Hidden);
        Observe(Third, 4900);
        Assert.AreEqual(PortraitSyncStep.None, Next(Third, 5000));
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Third, 5600));
    }

    [TestMethod]
    public void CurrentOnlyIgnoresAutomaticVisibilityAndLinkedPlate()
    {
        settings.UpdatePortraitOnGearsetSwitch = false;
        Observe(First, 0);
        Observe(Second, 2000, plate: true);
        Observe(Second, 2400, Hidden);
        Observe(Second, 2500);
        Assert.IsNull(sync.Pending);
        Assert.AreEqual(PortraitSyncStep.None, Settled(Second, 4100));
    }

    [TestMethod]
    public void LatePlateAfterAJobTransitionCanOnlyRefreshThePortrait()
    {
        Observe(First, 0);
        Observe(Third, 2000, busy: true);
        Observe(Third, 6000, busy: true);
        Observe(Third, 6100, plate: true);
        Observe(Third, 6850, Hidden);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Third, 7500));
    }

    [TestMethod]
    public void LateVisibilityAfterFirstCheckRechecksWithoutSaving()
    {
        Observe(First, 0);
        Observe(Second, 2000);
        Assert.AreEqual(PortraitSyncStep.None, Settled(Second, 3000, portrait: 55));
        Observe(Second, 3400, Hidden);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 4500));
    }

    [TestMethod]
    public void ALongDutyDefersOnlyTheActivePortrait()
    {
        Observe(First, 0);
        Observe(Third, 2000, busy: true);
        Observe(Third, 60000, Hidden, busy: true);
        Assert.IsFalse(sync.IsDue(Third, 60000));
        Observe(Third, 60100, Hidden);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Third, 61100));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SavedGearSurvivesDutyOrZoningAsPortraitOnly(bool zoning)
    {
        settings.UpdatePortraitOnGearsetSwitch = false;
        Observe(First, 0);
        sync.GearsetSaved(First, 2000);
        foreach (var time in new[] { 2100, 60000 })
        {
            if (zoning)
                sync.Suspend(time);
            else
                Observe(First, time, busy: true);
            Assert.IsFalse(sync.IsDue(First, time));
        }
        Observe(First, 60100);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(First, 61100));
    }

    [TestMethod]
    public void SwitchWaitsForLinkedPortraitDataWithoutSaving()
    {
        Observe(First, 0);
        Observe(Second, 2000);
        Assert.AreEqual(PortraitSyncStep.None, Settled(Second, 3000, portrait: null));
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 4000));
        sync.Cancel();
        Observe(Third, 5000);
        Assert.AreEqual(PortraitSyncStep.None, Settled(Third, 6100, portrait: null));
        Assert.AreEqual(PortraitSyncStep.None, Next(Third, 18000));
        Assert.IsNull(sync.Pending);
    }

    [TestMethod]
    public void RapidSwitchDropsRecommendedSaveAndAbandonsIntermediatePortrait()
    {
        Observe(First, 0);
        sync.RecommendedGearEquipped(First, 2000);
        Observe(Second, 2300);
        Assert.AreEqual(PortraitSyncStep.None, Next(Second, 3300));
        Observe(Third, 3350);
        Assert.AreEqual(Third, sync.Pending);
        Assert.AreEqual(PortraitSyncStep.None, Next(Third, 3600));
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Third, 4400));
    }

    [TestMethod]
    public void DelayedSaveCannotMoveToAnotherSlotJobOrPortrait()
    {
        foreach (var target in new[] { Second, First with { ClassJob = 18 }, First with { BannerIndex = 9 } })
        {
            sync.RecommendedGearEquipped(First, 0);
            Assert.AreEqual(PortraitSyncStep.None, Next(First, 1000));
            Assert.AreEqual(PortraitSyncStep.None, Next(target, 1300));
            Assert.IsNull(sync.Pending);
        }
    }

    [TestMethod]
    public void MissingFramesCancelSavesWithoutLosingSwitchDetection()
    {
        Observe(First, 0);
        sync.RecommendedGearEquipped(First, 2000);
        sync.Suspend(2120);
        Assert.IsNull(sync.Pending);
        Observe(Second, 2200);
        sync.Suspend(2250);
        Observe(Second, 2480, Hidden);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 3500));
    }

    [TestMethod]
    public void AReboundPortraitDoesNotInheritOldWork()
    {
        Observe(First, 0);
        Observe(Third, 2000);
        Observe(Third with { BannerIndex = 19 }, 2400);
        Assert.IsNull(sync.Pending);
    }

    [TestMethod]
    public void CurrentOnlyStillProcessesManualSaves()
    {
        settings.UpdatePortraitOnGearsetSwitch = false;
        Observe(First, 0);
        sync.GearsetSaved(Second, 1000);
        Observe(Second, 1010);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 1900, linked: false));
    }

    [TestMethod]
    public void SwitchOnlyDoesNotHandleAnOrdinarySave()
    {
        settings.UpdatePortraitOnGearsetUpdate = false;
        settings.ReequipLinkedGlamourPlate = false;
        Observe(First, 0);
        sync.GearsetSaved(First, 100);
        Assert.AreEqual(PortraitSyncStep.None, Settled(First, 900));
        Observe(Second, 1500);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 2600));
    }

    [TestMethod]
    public void APlateStartedBeforeASwitchNeverSavesTheNewSet()
    {
        Observe(First, 0);
        Observe(First, 2100, plate: true);
        Observe(Second, 2300, plate: true);
        Observe(Second, 2700);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(Second, 4000));
    }

    [TestMethod]
    public void ExplicitSaveReappliesAtMostOnceAndWaitsForFinalAppearance()
    {
        Observe(First, 0);
        sync.GearsetSaved(First, 2000);
        Assert.AreEqual(PortraitSyncStep.ReapplyPlate, Settled(First, 2750));
        sync.Reapplied(3000);
        Observe(First, 3100, Hidden, plate: true);
        Observe(First, 4100, Hidden);
        Assert.AreEqual(PortraitSyncStep.None, Next(First, 4900, 56));
        Assert.AreEqual(PortraitSyncStep.None, Next(First, 5150, 57));
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Next(First, 5400, 57));
    }

    [TestMethod]
    public void ManualPlateSavesOnlyOnceEvenIfOrdinaryPortraitUpdatesAreOff()
    {
        settings.UpdatePortraitOnGearsetUpdate = false;
        Observe(First, 0);
        Observe(First, 2000, plate: true);
        Observe(First, 2700);
        Assert.AreEqual(PortraitSyncStep.SaveCurrentGearset, Settled(First, 3500));
        sync.Saved(3750);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(First, 4500));
    }

    [TestMethod]
    public void RealVisibilityChangesSaveButRestoringSavedFlagsDoesNot()
    {
        Observe(First, 0);
        Observe(First, 2000, Hidden);
        Observe(First, 2100);
        Assert.AreEqual(PortraitSyncStep.None, Settled(First, 3000, differs: false));
        Observe(First, 3500, new PortraitVisibility(false, true));
        Assert.AreEqual(PortraitSyncStep.SaveCurrentGearset, Settled(First, 4200));
        sync.Saved(4450);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(First, 5400, linked: false));
    }

    [TestMethod]
    public void UnlinkedOrMatchingPortraitDoesNothing()
    {
        foreach (var checksum in new uint?[] { null, 55 })
        {
            var target = checksum == null ? First with { BannerIndex = 0 } : First;
            sync.GearsetSaved(target, 0);
            Assert.AreEqual(PortraitSyncStep.None, Settled(target, 900, checksum));
            Assert.IsNull(sync.Pending);
        }
    }

    [TestMethod]
    public void FailedSendRetainsTheMismatchAndStopsAfterThreeAttempts()
    {
        sync.RecommendedGearEquipped(First, 0);
        Assert.AreEqual(PortraitSyncStep.SaveCurrentGearset, Settled(First, 1000));
        sync.Saved(1250);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var time = 1250 + 1000 * attempt;
            Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(First, time, linked: false));
            Assert.AreEqual(attempt < 3, sync.RetrySend(time + 250));
        }
        Assert.IsNull(sync.Pending);
    }

    [TestMethod]
    public void ExternalPortraitUpdateCancelsARetry()
    {
        sync.GearsetSaved(First, 0);
        Assert.AreEqual(PortraitSyncStep.SendPortrait, Settled(First, 800, linked: false));
        Assert.IsTrue(sync.RetrySend(1050));
        Assert.AreEqual(PortraitSyncStep.None, Settled(First, 1850, portrait: 55));
        Assert.IsNull(sync.Pending);
    }

    [TestMethod]
    public void BusyAndDisabledStatesCannotLeaveDeferredSaves()
    {
        Observe(First, 0);
        sync.RecommendedGearEquipped(First, 100);
        Observe(First, 2000, busy: true);
        Assert.AreEqual(PortraitSyncStep.None, Next(First, 2000));
        Assert.AreEqual(PortraitSyncStep.None, Settled(First, 15000));
        sync.RecommendedGearEquipped(First, 16000);
        sync.Reset();
        Observe(Second, 18000);
        Assert.IsNull(sync.Pending);
    }

    [TestMethod]
    public void ChangingPresetWhileWaitingCancelsSwitchUpdate()
    {
        Observe(First, 0);
        Observe(Second, 2000);
        settings.UpdatePortraitOnGearsetSwitch = false;
        Assert.AreEqual(PortraitSyncStep.None, Settled(Second, 3100));
        Assert.IsNull(sync.Pending);
    }
}
