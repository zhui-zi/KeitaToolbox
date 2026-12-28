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
    public void ProfileRetainsUserOptionsAndRequiresResume()
    {
        var p = new PvpSettings();
        p.Marks.Incoming = true;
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
}
