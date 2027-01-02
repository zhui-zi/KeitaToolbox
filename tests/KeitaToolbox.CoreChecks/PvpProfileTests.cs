using System.IO;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using static KeitaToolbox.CoreChecks.PvpTestData;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpProfileTests
{
    [TestMethod]
    public void OnlySavedPluginIgnoresSurviveReloadAndProfileRestore()
    {
        var settings = new PvpSettings { PauseWithOtherPlugins = true };
        var plugins = new PvpPluginConflicts();
        plugins.Update([("PvPSolver", "Solver"), ("PvpAutoLb", "LB")], settings.IgnoredPluginIds);
        plugins.SetAlwaysIgnored(settings.IgnoredPluginIds, "PvPSolver", true);
        plugins.IgnoreOnce = true;

        var reloaded = JsonConvert.DeserializeObject<PvpSettings>(JsonConvert.SerializeObject(settings))!;
        var restored = PvpProfile.Parse(new PvpProfile(settings, new()).ToJson()).Pvp;
        Assert.IsFalse(reloaded.Paused);
        Assert.IsTrue(restored.Paused);
        foreach (var config in new[] { reloaded, restored })
        {
            Assert.IsTrue(config.PauseWithOtherPlugins);
            Assert.IsTrue(config.IgnoredPluginIds.SetEquals(["PvPSolver"]));
            var fresh = new PvpPluginConflicts();
            fresh.Update([("PvPSolver", "New name")], config.IgnoredPluginIds);
            Assert.IsFalse(fresh.HasConflict);
            fresh.Update([("PvPSolver", "New name"), ("PvpAutoLb", "LB")], config.IgnoredPluginIds);
            Assert.IsTrue(fresh.HasConflict);
            Assert.AreEqual("LB", fresh.PendingNames);
        }
    }

    [TestMethod]
    public void OldSettingsHaveNoSavedIgnoresAndUnknownPluginsAreDiscarded()
    {
        var old = JsonConvert.DeserializeObject<PvpSettings>("""{"Schema":2,"PauseWithOtherPlugins":true}""")!;
        Assert.IsEmpty(old.IgnoredPluginIds);
        Assert.IsTrue(old.IsPaused(hasConflict: true));
        var settings = JsonConvert.DeserializeObject<PvpSettings>("""
            {"IgnoredPluginIds":["PvPSolver","PvPSolver","Unknown","*","",null]}
            """)!;
        Assert.IsTrue(settings.IgnoredPluginIds.SetEquals(["PvPSolver"]));
    }

    [TestMethod]
    public void ProfileRetainsUserOptionsAndRequiresResume()
    {
        var p = new PvpSettings();
        p.Marks.Incoming = true;
        p.Marks.AllowOverwritePartyMarks = true;
        p.Marks.Dancer.Send = true;
        p.Marks.Dancer.Command = "/echo {count}";
        p.Rotation.Mode = PvpRunMode.Manual;
        p.Rotation.For(34).DisabledSkills.Add(29532);
        p.Rotation.HighlightColor = new(0.4f, 0.6f, 0.7f, 1);
        p.Survival.PurifyActions.Clear();
        p.Limit.Rules.Remove(19);
        p.Display.Map.SeparateGroups = true;
        p.Display.Map.OtherStyle.Name = true;
        p.Display.Mini.MarkerText.Thickness = 1.4f;
        var profile = new PvpProfile(p, new() { Enabled = true, Margin = 200 });
        var json = profile.ToJson();
        var loaded = PvpProfile.Parse(json);
        Assert.IsFalse(p.Paused);
        Assert.IsTrue(loaded.Pvp.Paused);
        Assert.IsTrue(loaded.Pvp.Marks.AllowOverwritePartyMarks);
        Assert.IsTrue(loaded.Pvp.Marks.Dancer.Send);
        Assert.AreEqual("/echo {count}", loaded.Pvp.Marks.Dancer.Command);
        Assert.AreEqual(PvpRunMode.Manual, loaded.Pvp.Rotation.Mode);
        Assert.AreEqual(p.Rotation.HighlightColor, loaded.Pvp.Rotation.HighlightColor);
        Assert.IsTrue(loaded.Pvp.Rotation.For(34).DisabledSkills.Contains(29532));
        Assert.AreEqual(0, loaded.Pvp.Survival.PurifyActions.Count);
        Assert.IsFalse(loaded.Pvp.Limit.Rules.ContainsKey(19));
        Assert.IsTrue(loaded.Machinist.Enabled);
        Assert.AreEqual(200, loaded.Machinist.Margin);
        Assert.IsTrue(loaded.Pvp.Display.Map.OtherStyle.Name);
        Assert.AreEqual(1.4f, loaded.Pvp.Display.Mini.MarkerText.Thickness);
    }

    [TestMethod]
    public void OlderMeleeThresholdsAreMovedOnce()
    {
        var o = new PvpJobOptions { Defensives = { [43246] = 68, [29483] = 53, [29482] = 39 } };
        o.Normalize();
        Assert.AreEqual(68, o.Bloodbath);
        Assert.AreEqual(53, o.Earth);
        Assert.AreEqual(39, o.Defensives[29482]);
        Assert.AreEqual(1, o.Defensives.Count);
        o.Earth = 44;
        o.Normalize();
        Assert.AreEqual(44, o.Earth);
    }

    [TestMethod]
    public void PvPHistoryIsBoundedAndInvalidatesFilteredRows()
    {
        var history = new PvpHistory();
        for (var i = 0; i < PvpHistory.Capacity; i++)
            history.Record(PvpLevel.Debug, "Test", i.ToString());
        Assert.AreEqual(PvpHistory.Capacity, history.Filter(0, "").Count);
        history.Record(PvpLevel.Warning, "Control", "aborted");
        Assert.AreEqual(PvpHistory.Capacity - 1, history.Filter(0, "TEST").Count);
        Assert.AreEqual(1, history.Filter(4, "aborted").Count);
        Assert.AreEqual(0, history.Filter(3, "Control").Count);
        history.Clear();
        Assert.AreEqual(0, history.Filter(0, "").Count);
    }

    [TestMethod]
    public void InvalidProfileDoesNotBecomeADefaultConfiguration()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => PvpProfile.Parse("{}"));
        Assert.ThrowsExactly<InvalidDataException>(() => PvpProfile.Parse("""
            {"Format":"KeitaToolbox.PvP/2","Pvp":{"Schema":3},"Machinist":{}}
            """));
        Assert.ThrowsExactly<JsonReaderException>(() => PvpProfile.Parse("""
            {"Format":"KeitaToolbox.PvP/2","Pvp":{"Schema":2},"Pvp":{},"Machinist":{}}
            """));
    }

    [TestMethod]
    public void MapCategoriesAreIndependentAndGroupedInPriorityOrder()
    {
        var opt = new PvpRadarSettings { SeparateGroups = true };
        var a = Actor(2, enemy: false);
        a.Friend = a.Alliance = a.Party = true;
        Assert.AreEqual(new PvpMapSymbol(false, true, true), opt.Symbol(a, false));
        a.Party = false;
        Assert.AreEqual(new PvpMapSymbol(true, false, false), opt.Symbol(a, false));
        a.Alliance = false;
        Assert.IsTrue(opt.Symbol(a, false).Name);
        a.Friend = false;
        Assert.IsFalse(opt.Symbol(a, false).Name);
        opt.OtherStyle.Name = true;
        Assert.IsTrue(opt.Symbol(a, false).Name);
        a.Enemy = true;
        Assert.AreEqual(new PvpMapSymbol(false, true, false), opt.Symbol(a, true));
        opt.MarkerText.Scale = float.NaN;
        opt.Normalize();
        Assert.AreEqual(1, opt.MarkerText.Scale);
    }

    [TestMethod]
    public void FocusRecoveryRejectsOtherWorldAndAmbiguousPlayers()
    {
        var ally = Actor(2, enemy: false);
        ally.World = 108;
        var b = Battle(34, ally);
        var focus = new PvpFocus(2, ally.Name, ally.World);
        Assert.AreSame(ally, focus.Resolve(b.Units, b.Self.Id, true));
        b.Units.Remove(2);
        var other = Actor(3);
        other.Name = ally.Name;
        other.World = 109;
        b.Units[3] = other;
        Assert.IsNull(focus.Resolve(b.Units, b.Self.Id, true));
        Assert.AreEqual(0u, focus.Id);
        Assert.AreEqual(2u, focus.LastId);
        var found = Actor(4, enemy: false);
        found.World = 108;
        found.Name = ally.Name;
        b.Units[4] = found;
        other.World = 108;
        Assert.IsNull(focus.Resolve(b.Units, b.Self.Id, true));
        b.Units.Remove(3);
        Assert.IsNull(focus.Resolve(b.Units, b.Self.Id, false));
        Assert.AreSame(found, focus.Resolve(b.Units, b.Self.Id, true));
        Assert.AreEqual(4u, focus.Id);
        b.Units.Clear();
        Assert.IsNull(focus.Resolve(b.Units, b.Self.Id, true));
        b.Units[4] = found;
        Assert.AreSame(found, focus.Resolve(b.Units, b.Self.Id, false));
    }

    [TestMethod]
    public void FocusOnlyUsesOriginalIdWhenWorldIsUnknown()
    {
        var b = Battle(34, Actor(3));
        var focus = new PvpFocus(2, b.Enemies[0].Name, 0);
        Assert.IsNull(focus.Resolve(b.Units, b.Self.Id, true));
        b.Units[2] = Actor(2);
        b.Units[2].Name = b.Enemies[0].Name;
        Assert.AreSame(b.Units[2], focus.Resolve(b.Units, b.Self.Id, true));
    }

    [TestMethod]
    public void NullSectionsDoNotTriggerLegacyConversionOrBlockNormalization()
    {
        var settings = JsonConvert.DeserializeObject<PvpSettings>("""
            {"Schema":null,"Finish":null,"Radar":null,"Rotation":{"Mode":1},"Survival":{"Guard":true}}
            """)!;
        Assert.AreEqual(2, settings.Schema);
        Assert.AreEqual(PvpRunMode.Auto, settings.Rotation.Mode);
        Assert.IsTrue(settings.Survival.Guard);
        Assert.AreEqual(25, settings.Finish.SmitePercent);
        var old = JsonConvert.DeserializeObject<PvpSettings>("""
            {"Schema":null,"Enabled":true,"Finish":{"SmitePercent":false,"SmiteHp":40,"SmiteAbsolute":null}}
            """)!;
        Assert.IsFalse(old.Finish.SmitePercentage);
        Assert.AreEqual(40, old.Finish.SmitePercent);
        Assert.AreEqual(10000, old.Finish.SmiteHp);
    }

    [TestMethod]
    public void LegacySparseSettingsKeepDefaultsAndNeverTurnSharingOn()
    {
        var p = JsonConvert.DeserializeObject<PvpSettings>("""
            {"Enabled":false,"Finish":{"SmitePercent":true},"Marks":{"Share":false,"Cluster":true},
             "Sync":{"Enabled":true,"Aoe":true},"Limit":{"Jobs":{"31":{"Hp":47},"19":{"UseGlobal":true}}}}
            """)!;
        Assert.IsTrue(p.Marks.LocalOnly);
        Assert.IsFalse(p.Marks.AllowOverwritePartyMarks);
        Assert.IsFalse(p.Marks.Cluster || p.Assist.Sync || p.Assist.Aoe);
        Assert.AreEqual(PvpAoeMode.Full, p.Rotation.Aoe);
        Assert.AreEqual(25, p.Finish.SmitePercent);
        Assert.AreEqual(10000, p.Finish.SmiteHp);
        Assert.AreEqual(PvpThreshold.Percent, p.Limit.Global.EnemyHpMode);
        Assert.AreEqual(PvpThreshold.Percent, p.Limit.For(31).EnemyHpMode);
        Assert.AreEqual(47, p.Limit.For(31).EnemyHpPercent);
        Assert.AreEqual(18000, p.Limit.For(32).EnemyHpAbsolute);
        Assert.AreSame(p.Limit.Global, p.Limit.For(19));
    }

    [TestMethod]
    public void InvalidHeaderTokensAreRejectedAndLocalSchemaDriftIsRepaired()
    {
        foreach (var token in new[] { "[]", "{}", "null", "true", "2.0", "\"2\"", "9223372036854775808" })
            Assert.ThrowsExactly<InvalidDataException>(() => PvpProfile.Parse(
                "{\"Format\":\"KeitaToolbox.PvP/2\",\"Pvp\":{\"Schema\":" + token + "},\"Machinist\":{}}"));
        Assert.ThrowsExactly<InvalidDataException>(() => PvpProfile.Parse("""
            {"Format":{},"Pvp":{"Schema":2},"Machinist":{}}
            """));
        var p = new PvpSettings { Schema = 9 };
        p.Normalize();
        Assert.AreEqual(2, p.Schema);
        p.Schema = 1;
        Assert.AreEqual(2, PvpProfile.Parse(new PvpProfile(p, new()).ToJson()).Pvp.Schema);
    }

    [TestMethod]
    public void DefensiveThresholdsKeepTheirToggleAndResetAllFallbacks()
    {
        var p = new PvpSettings();
        var o = p.Rotation.For(42);
        var row = PvpDefense.All.Single(r => r.Action == 39211);
        o.Tempera = 66;
        p.Survival.Overrides[39211] = new() { Enabled = true, Percent = 53 };
        row.Set(p, 42, false, 38);
        Assert.AreEqual((false, 38), row.Resolve(p.Survival, o));
        row.Set(p, 42, true, 0);
        p = PvpProfile.Parse(new PvpProfile(p, new()).ToJson()).Pvp;
        o = p.Rotation.For(42);
        Assert.AreEqual((true, 0), row.Resolve(p.Survival, o));
        Assert.IsTrue(row.Reset(p, 42));
        Assert.IsFalse(row.Reset(p, 42));
        Assert.AreEqual((false, 80), row.Resolve(p.Survival, o));
        var heal = PvpDefense.All.Single(r => r.Action == 29711);
        o.Defensives[29711] = 80;
        heal.Set(p, 42, true, 67);
        Assert.AreEqual((true, 67), heal.Resolve(p.Survival, o));
        Assert.AreEqual((true, 67), heal.Resolve(p.Survival, null));
        p.Normalize();
        Assert.IsFalse(o.Defensives.ContainsKey(29711));
    }

    [TestMethod]
    public void CommandsToggleEffectiveJobStateAndResponseOrderIsStable()
    {
        var p = new PvpSettings();
        var r = p.Rotation;
        r.For(31).DisabledSkills.Add(43251);
        r.For(23).DisabledSkills.Add(43251);
        Assert.IsTrue(r.ToggleAction(31, 43251));
        Assert.IsFalse(r.Disabled.Contains(43251) || r.For(31).DisabledSkills.Contains(43251));
        Assert.IsTrue(r.For(23).DisabledSkills.Contains(43251));
        Assert.IsFalse(r.ToggleAction(31, 43251));
        Assert.IsTrue(r.ToggleAction(23, 43251));
        Assert.IsFalse(r.Disabled.Contains(43251) || r.For(23).DisabledSkills.Contains(43251));
        p.Survival.Responses = [43254, 41510, 0, 43254];
        r.For(31).MinTargets[29412] = 48;
        p.Normalize();
        CollectionAssert.AreEqual(new uint[] { 43254, 41510 }, p.Survival.Responses);
        Assert.AreEqual(48, r.For(31).MinTargets[29412]);
    }
}
