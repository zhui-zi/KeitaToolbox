using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class SettingsNavigationTests
{
    [TestMethod]
    public void EverySettingsPageHasValidDescriptor()
    {
        var allIds = Enum.GetValues<SettingsPageId>();
        Assert.AreEqual(allIds.Length, SettingsNavigationPolicy.Pages.Length);

        foreach (var id in allIds)
        {
            var page = SettingsNavigationPolicy.GetPage(id);
            Assert.IsFalse(string.IsNullOrWhiteSpace(page.NavLabel), $"Missing NavLabel for {id}");
            Assert.IsFalse(page.Tabs.Any(string.IsNullOrWhiteSpace), $"Missing tab label for {id}");
        }
    }

    [TestMethod]
    public void SearchCatalogEntriesHaveValidTabIndicesAndUniqueCardIds()
    {
        var uniqueIds = SettingsNavigationPolicy.SearchCatalog.Select(entry => entry.CardId).Distinct().Count();
        Assert.AreEqual(SettingsNavigationPolicy.SearchCatalog.Length, uniqueIds);

        foreach (var entry in SettingsNavigationPolicy.SearchCatalog)
        {
            var page = SettingsNavigationPolicy.GetPage(entry.Page);
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Title));
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Subtitle));
            if (page.Tabs.Length > 0)
            {
                Assert.IsTrue(
                    entry.TabIndex >= 0 && entry.TabIndex < page.Tabs.Length,
                    $"TabIndex {entry.TabIndex} out of range for {entry.CardId} on {entry.Page}");
            }
            else
            {
                Assert.AreEqual(0, entry.TabIndex);
            }
        }
    }

    [TestMethod]
    [DataRow("自动更新肖像", "char.portrait_sync")]
    [DataRow("全面同步", "char.portrait_sync")]
    [DataRow("招募 toast", "duty.announcement")]
    [DataRow("自由留言", "duty.announcement")]
    public void SearchFindsPortraitAndRecruitmentSettings(string query, string card)
    {
        var matches = SettingsNavigationPolicy.Search(query);
        Assert.IsNotEmpty(matches);
        Assert.AreEqual(card, matches[0].Entry.CardId);
    }

    [TestMethod]
    public void SearchMatchesChineseTitleEnglishAliasAndCommands()
    {
        var blurMatches = SettingsNavigationPolicy.Search("blur");
        Assert.IsTrue(blurMatches.Any(match => match.Entry.CardId == "ui.window_blur"));
        Assert.AreEqual(SettingsPageId.Appearance, blurMatches[0].Entry.Page);

        var dockMatches = SettingsNavigationPolicy.Search("/ktb dock");
        Assert.IsTrue(dockMatches.Count > 0);
        Assert.AreEqual("ui.floating_dock", dockMatches[0].Entry.CardId);

        var buffMatches = SettingsNavigationPolicy.Search("团辅");
        Assert.IsTrue(buffMatches.Count > 0);
        Assert.AreEqual("combat.party_buffs", buffMatches[0].Entry.CardId);

        var multiTokenMatches = SettingsNavigationPolicy.Search("虚空 水晶");
        Assert.IsTrue(multiTokenMatches.Any(match => match.Entry.CardId == "void.aetheryte"));
    }

    [TestMethod]
    [DataRow("/ktb bell", "void.gear_retainer")]
    [DataRow("/ktb bicolor", "void.storage_shop")]
    [DataRow("/ktb flag", "move.teleport")]
    [DataRow("/ktb blur on", "ui.window_blur")]
    [DataRow("/KTB  BLUR  SETTINGS", "ui.window_blur")]
    [DataRow("/ktb dock settings", "ui.floating_dock")]
    [DataRow("/ktb autoinvite off", "party.auto_invite")]
    [DataRow("/ktb pvp target", "pvp.suite")]
    [DataRow("/ktb pvp 集火", "pvp.suite")]
    public void SearchFindsTheRequestedCommandAndItsSettings(string query, string cardId)
    {
        var matches = SettingsNavigationPolicy.Search(query);
        Assert.IsNotEmpty(matches, query);
        Assert.AreEqual(cardId, matches[0].Entry.CardId);
        var command = string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.AreEqual(command, matches[0].Entry.Command, ignoreCase: true);
    }

    [TestMethod]
    public void EveryReferenceCommandCanBeFoundInGlobalSearch()
    {
        foreach (var item in SettingsNavigationPolicy.CommandReferences)
        {
            var matches = SettingsNavigationPolicy.Search(item.Command);
            Assert.IsTrue(matches.Any(match => match.Entry.Command == item.Command), item.Command);
        }
    }

    [TestMethod]
    public void SearchReturnsEmptyForBlankQueryAndPrioritizesExactTitleMatch()
    {
        Assert.AreEqual(0, SettingsNavigationPolicy.Search(null).Count);
        Assert.AreEqual(0, SettingsNavigationPolicy.Search("   ").Count);

        var matches = SettingsNavigationPolicy.Search("自动开箱");
        Assert.IsTrue(matches.Count > 0);
        Assert.AreEqual("duty.treasure_open", matches[0].Entry.CardId);
    }

    [TestMethod]
    public void RotationPanelsCountAsEnabledWithoutStartingCombat()
    {
        var rotation = new PvpRotationSettings();
        Assert.IsFalse(rotation.Active);
        rotation.ShowBar = true;
        Assert.IsTrue(rotation.Active);
        Assert.IsFalse(rotation.NeedsDisplayScan);
        rotation.ShowBar = false;
        rotation.ShowControl = true;
        Assert.IsTrue(rotation.Active);
        Assert.IsTrue(rotation.NeedsDisplayScan);
        Assert.AreEqual(PvpRunMode.Off, rotation.Mode);
    }

    [TestMethod]
    public void PvpPauseStatusIncludesAutomaticPausesWithoutChangingManualPause()
    {
        var settings = new PvpSettings();
        Assert.IsFalse(settings.IsPaused(hasConflict: true));
        settings.PauseWithOtherPlugins = true;
        Assert.IsTrue(settings.IsPaused(hasConflict: true));
        Assert.IsFalse(settings.IsPaused(hasConflict: false));
        Assert.IsFalse(settings.Paused);
        settings.Paused = true;
        Assert.IsTrue(settings.IsPaused(hasConflict: false));
    }

    [TestMethod]
    public void FormatFeatureToggleLabelAvoidsDuplicateEnablePrefix()
    {
        Assert.AreEqual("启用自动开箱", SettingsNavigationPolicy.FormatFeatureToggleLabel("自动开箱"));
        Assert.AreEqual("启用铭牌查看器", SettingsNavigationPolicy.FormatFeatureToggleLabel("启用铭牌查看器"));
        Assert.AreEqual("启用挖宝预测", SettingsNavigationPolicy.FormatFeatureToggleLabel("  启用挖宝预测  "));
        Assert.AreEqual("启用", SettingsNavigationPolicy.FormatFeatureToggleLabel("   "));
    }

    [TestMethod]
    public void ExtractExecutableCommandStripsChineseNotes()
    {
        Assert.AreEqual("/ktb blur", SettingsNavigationPolicy.ExtractExecutableCommand("/ktb blur（切换模糊开关）"));
        Assert.AreEqual("/ktb dock", SettingsNavigationPolicy.ExtractExecutableCommand("  /ktb dock  "));
    }

    [TestMethod]
    public void FormatBreadcrumbIncludesTabWhenPresent()
    {
        Assert.AreEqual("界面与外观 → 主题模糊", SettingsNavigationPolicy.FormatBreadcrumb(SettingsPageId.Appearance, 0));
        Assert.AreEqual("界面与外观 → 悬浮窗与入口", SettingsNavigationPolicy.FormatBreadcrumb(SettingsPageId.Appearance, 1));
        Assert.AreEqual("新月岛", SettingsNavigationPolicy.FormatBreadcrumb(SettingsPageId.OccultCrescent, 0));
    }

    [TestMethod]
    public void CommandReferencesAreWellFormed()
    {
        Assert.IsTrue(SettingsNavigationPolicy.CommandReferences.Length >= 15);
        foreach (var item in SettingsNavigationPolicy.CommandReferences)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(item.Category));
            Assert.IsTrue(item.Command.StartsWith("/ktb", StringComparison.OrdinalIgnoreCase), $"Unexpected command: {item.Command}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(item.Description));
        }
    }
}
