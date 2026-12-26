using Dalamud.Plugin;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class AeAssistTests
{
    private sealed record Installed(string InternalName, bool IsLoaded, bool IsDev = false) : IExposedPlugin;

    [TestMethod]
    public void StartupPrefersALoadedPluginThenCurrentRelease()
    {
        var legacy = new Installed("AEAssistV3", false);
        var current = new Installed("AEAssist4", false);
        var dev = current with { IsDev = true };
        var loadedLegacy = legacy with { IsLoaded = true };
        var loadedDev = dev with { IsLoaded = true };
        Assert.IsNull(AeAssistPolicy.SelectPlugin([new Installed("AEAssist4.Loader", true)]));
        Assert.AreSame(legacy, AeAssistPolicy.SelectPlugin([legacy]));
        Assert.AreSame(current, AeAssistPolicy.SelectPlugin([legacy, dev, current]));
        Assert.AreSame(loadedLegacy, AeAssistPolicy.SelectPlugin([current, loadedLegacy]));
        Assert.AreSame(loadedDev, AeAssistPolicy.SelectPlugin([loadedLegacy, current, loadedDev]));
        Assert.AreSame(loadedLegacy, AeAssistPolicy.SelectPlugin([loadedDev, loadedLegacy], "aeassistv3"));
    }

    [TestMethod]
    public void ExistingPvpRuleFollowsTheLoadedVersionWithoutChangingSavedNames()
    {
        var rule = new PluginSwitchRule("Other, aeassistv3, AEAssistV3Extra", "Third");
        var legacy = new Installed("AEAssistV3", false, true);
        var current = new Installed("AEAssist4", true);
        var original = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var resolved = AeAssistPolicy.ResolvePvpRule(rule, [legacy, current], original);
        Assert.AreEqual("Other, AEAssist4, AEAssistV3Extra", resolved.DisableList);
        Assert.AreEqual("Third", resolved.EnableList);
        Assert.AreEqual(rule, AeAssistPolicy.ResolvePvpRule(rule, [legacy], original));

        var legacyLoaded = legacy with { IsLoaded = true };
        var currentOff = current with { IsLoaded = false };
        Assert.AreEqual(rule, AeAssistPolicy.ResolvePvpRule(rule, [currentOff, legacyLoaded], original));
        original["AEAssistV3"] = true;
        Assert.AreEqual(rule, AeAssistPolicy.ResolvePvpRule(rule, [legacy, currentOff], original));
    }

    [TestMethod]
    public void PvpRestoresBothActiveVersionsWithoutStartingAnInactiveVersion()
    {
        foreach (var v3Active in new[] { true, false })
        {
            var rule = new PluginSwitchRule("AEAssistV3", "");
            var original = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var state = new Dictionary<string, bool> { ["AEAssistV3"] = v3Active, ["AEAssist4"] = true };
            Dictionary<string, bool> Desired() => PluginSwitchingPolicy.BuildDesiredStates(
                [AeAssistPolicy.ResolvePvpRule(rule, state.Select(p => new Installed(p.Key, p.Value)), original)]);

            var enter = PluginSwitchingPolicy.PlanChanges(original, Desired(), name => state[name]);
            Assert.HasCount(v3Active ? 2 : 1, enter);
            foreach (var change in enter)
            {
                Assert.IsFalse(change.Enabled);
                state[change.InternalName] = change.Enabled;
            }
            Assert.IsEmpty(PluginSwitchingPolicy.PlanChanges(original, Desired(), name => state[name]));
            var exit = PluginSwitchingPolicy.PlanChanges(original, new Dictionary<string, bool>(), name => state[name]);
            foreach (var change in exit)
                state[change.InternalName] = change.Enabled;
            Assert.AreEqual(v3Active, state["AEAssistV3"]);
            Assert.IsTrue(state["AEAssist4"]);
        }
    }

    [TestMethod]
    public void PvpHonorsExplicitVersionChoicesAndDisableConflicts()
    {
        IExposedPlugin[] plugins = [new Installed("AEAssistV3", false), new Installed("AEAssist4", false)];
        var original = new Dictionary<string, bool>();
        var explicitRule = new PluginSwitchRule("AEAssistV3", "AEAssist4");
        Assert.AreEqual(explicitRule, AeAssistPolicy.ResolvePvpRule(explicitRule, plugins, original));
        var enable = AeAssistPolicy.ResolvePvpRule(new PluginSwitchRule("", "AEAssistV3"), plugins, original);
        Assert.AreEqual("AEAssist4", enable.EnableList);
        var result = PluginSwitchingPolicy.BuildDesiredStates([enable, new PluginSwitchRule("AEAssist4", "")]);
        Assert.IsFalse(result["AEAssist4"]);
    }
}
