using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpAvailabilityTests
{
    private static readonly PvpAvailability Limited = new(true);

    [TestMethod]
    public void LoadedInternalIdRestrictsWithoutPausingOrChangingSavedOptions()
    {
        var plugins = new PvpPluginConflicts();
        var config = new Configuration();
        var settings = config.Pvp;
        settings.PauseWithOtherPlugins = true;
        settings.IgnoredPluginIds.Add("FFXIVPVPAuto");
        settings.Rotation.Mode = PvpRunMode.Auto;
        settings.Survival.Guard = settings.Marks.Cluster = settings.Assist.Sync = true;
        settings.Display.Custom = settings.Display.Monitor = true;
        config.MachinistTrigger.Enabled = config.Features.FrontlineRemoteInteraction = true;
        var saved = JsonConvert.SerializeObject(settings);
        plugins.Update([("Other", "FFXIVPVPAuto"), ("FFXIVPVPAutoHelper", "Helper")]);
        Assert.IsFalse(plugins.Access.Restricted);
        var count = plugins.Access.CountEnabledPages(config);
        Assert.IsTrue(count > 0);

        plugins.Update([("ffxivpvpauto", "Renamed")], settings.IgnoredPluginIds);
        Assert.AreEqual(Limited, plugins.Access);
        Assert.IsEmpty(plugins.Detected);
        Assert.IsFalse(settings.IsPaused(plugins.HasConflict));
        Assert.IsFalse(plugins.Access.AllowsAutomation(settings, plugins.HasConflict));
        Assert.AreEqual(0, plugins.Access.CountEnabledPages(config));
        Assert.IsFalse(plugins.Access.NeedsScan(settings, combatWork: true));
        plugins.IgnoreOnce = true;
        plugins.Update([("FFXIVPVPAuto", "Auto")], settings.IgnoredPluginIds);
        Assert.IsTrue(plugins.Access.Restricted);
        Assert.IsFalse(plugins.Access.AllowsAutomation(settings, plugins.HasConflict));

        plugins.Update([], settings.IgnoredPluginIds);
        Assert.IsFalse(plugins.Access.Restricted);
        Assert.IsTrue(plugins.Access.AllowsAutomation(settings, plugins.HasConflict));
        Assert.AreEqual(count, plugins.Access.CountEnabledPages(config));
        Assert.AreEqual(saved, JsonConvert.SerializeObject(settings));
        Assert.IsTrue(config.MachinistTrigger.Enabled && config.Features.FrontlineRemoteInteraction);
    }

    [TestMethod]
    public void CompatibilityIsIndependentOfManualPauseAndOtherPluginIgnores()
    {
        var plugins = new PvpPluginConflicts();
        var settings = new PvpSettings();
        plugins.Update([("FFXIVPVPAuto", "Auto"), ("PvPSolver", "Solver")]);
        Assert.IsTrue(plugins.Access.Restricted);
        Assert.AreEqual("Solver", plugins.PendingNames);
        Assert.IsFalse(settings.IsPaused(plugins.HasConflict));
        settings.PauseWithOtherPlugins = true;
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
        plugins.SetAlwaysIgnored(settings.IgnoredPluginIds, "PvPSolver", true);
        Assert.IsFalse(settings.IsPaused(plugins.HasConflict));
        Assert.IsFalse(plugins.Access.AllowsAutomation(settings, plugins.HasConflict));
        settings.Paused = true;
        Assert.IsTrue(settings.IsPaused(plugins.HasConflict));
        plugins.Update([]);
        Assert.IsFalse(plugins.Access.Restricted);
        Assert.IsFalse(plugins.Access.AllowsAutomation(settings, plugins.HasConflict));
    }

    [TestMethod]
    public void NavigationAndCommandPagesUseTheSameAllowlist()
    {
        var expected = new[] { PvpPage.Marks, PvpPage.Radar, PvpPage.Experimental };
        CollectionAssert.AreEqual(expected, Limited.Pages.ToArray());
        var normal = new PvpAvailability();
        foreach (var page in Enum.GetValues<PvpPage>())
        {
            var allowed = expected.Contains(page);
            Assert.AreEqual(allowed ? page : PvpPage.Marks, Limited.Resolve(page));
            foreach (var alias in new[] { PvpAvailability.Name(page), page.ToString().ToLowerInvariant(), ((int)page).ToString() })
            {
                Assert.AreEqual(allowed, Limited.TryGetPage(alias, out _), alias);
                Assert.IsTrue(normal.TryGetPage(alias, out var parsed), alias);
                Assert.AreEqual(page, parsed);
            }
        }
        Assert.IsFalse(Limited.TryGetPage("999", out _));
        Assert.IsFalse(normal.TryGetPage("invalid", out _));
        foreach (var verb in new[] { "page", "help", "pause", "packet", "发包" })
            Assert.IsTrue(Limited.AllowsCommand(verb), verb);
        foreach (var verb in new[] { "target", "集火", "mark", "jf", "auto", "mchqt", "mchacr", "lb", "hud", "log", "focus+", "sync", "guard", "aoe", "doactions", "unknown" })
            Assert.IsFalse(Limited.AllowsCommand(verb), verb);
    }

    [TestMethod]
    public void RadarMarksAndExperimentalWorkSurviveWithoutFocusOrCombat()
    {
        var config = new Configuration();
        var settings = config.Pvp;
        var d = settings.Display;
        d.Focus = d.FocusOutside = d.Score = d.Timer = true;
        Assert.IsTrue(new PvpAvailability().NeedsOutside(d));
        Assert.IsFalse(Limited.NeedsOutside(d));
        Assert.IsFalse(Limited.NeedsScan(settings, false));
        Assert.AreEqual(0, Limited.CountEnabledPages(config));
        d.Mini.Enabled = d.Mini.Outside = true;
        Assert.IsTrue(Limited.NeedsOutside(d));
        Assert.IsTrue(Limited.NeedsScan(settings, false));
        d.Mini.Enabled = false;
        settings.Marks.Rear.Speak = true;
        Assert.IsTrue(Limited.NeedsScan(settings, false));
        settings.Marks.Rear.Speak = false;
        settings.Experimental.Dancer.Enabled = true;
        Assert.IsTrue(Limited.NeedsScan(settings, false));
        settings.Marks.Chiten = d.MapIcons = true;
        Assert.AreEqual(3, Limited.CountEnabledPages(config));
    }

    [TestMethod]
    public void SearchAndCommandReferenceDoNotAdvertiseBlockedShortcuts()
    {
        foreach (var term in new[] { "/ktb pvp target", "/ktb pvp 集火", "/ktb bf", "机工连招", "极限技", "选敌" })
            Assert.IsFalse(SettingsNavigationPolicy.Search(term, Limited).Any(m => m.Entry.Page == SettingsPageId.Pvp), term);
        foreach (var term in new[] { "标记预警", "雷达地图", "实验模块", "/ktb pvp help" })
            Assert.AreEqual("pvp.suite", SettingsNavigationPolicy.Search(term, Limited)[0].Entry.CardId, term);
        var commands = SettingsNavigationPolicy.CommandReferences.Where(c => c.IsAvailable(Limited)).Select(c => c.Command).ToArray();
        Assert.IsTrue(commands.Contains("/ktb pvp help"));
        Assert.IsTrue(commands.Contains("/ktb repair"));
        Assert.IsFalse(commands.Contains("/ktb bf") || commands.Contains("/ktb pvp target") || commands.Contains("/ktb pvp 集火"));
        Assert.IsTrue(SettingsNavigationPolicy.Search("/ktb bf").Any(m => m.Entry.CardId == "pvp.battlefield_points"));
    }
}
