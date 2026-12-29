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
            Assert.IsFalse(string.IsNullOrWhiteSpace(page.Title), $"Missing Title for {id}");
            Assert.IsFalse(string.IsNullOrWhiteSpace(page.Description), $"Missing Description for {id}");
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
    public void SearchReturnsEmptyForBlankQueryAndPrioritizesExactTitleMatch()
    {
        Assert.AreEqual(0, SettingsNavigationPolicy.Search(null).Count);
        Assert.AreEqual(0, SettingsNavigationPolicy.Search("   ").Count);

        var matches = SettingsNavigationPolicy.Search("自动开箱");
        Assert.IsTrue(matches.Count > 0);
        Assert.AreEqual("duty.treasure_open", matches[0].Entry.CardId);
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
