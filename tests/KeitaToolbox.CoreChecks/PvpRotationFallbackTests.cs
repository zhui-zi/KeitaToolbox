using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KeitaToolbox.CoreChecks.PvpTestData;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpRotationFallbackTests
{
    private static PvpCombat Auto(uint job, params PvpUnit[] enemies)
    {
        var b = Battle(job, enemies);
        b.Mode = PvpRunMode.Auto;
        b.Selected = b.SelectTarget();
        return b;
    }

    [TestMethod]
    public void SameSkillTriesReachableEnemiesInConfiguredOrderWithoutChangingSelection()
    {
        var far = Actor(2, hp: 100, z: 16);
        var near = Actor(3, hp: 8000, z: 2);
        var low = Actor(4, hp: 6000, z: 3);
        var b = Auto(22, far, near, low);
        b.Describe = id => id == 29486 ? new(id, 1, 3, 0, 0, Gcd: true) : default;
        Assert.AreSame(far, b.Selected);
        Assert.AreSame(low, b.Rotate()?.Target);
        b.Settings.Targets.Orders = [PvpOrder.Near];
        Assert.AreSame(near, b.Rotate()?.Target);
        b.Ready = m => m.Target != near;
        Assert.AreSame(low, b.Rotate()?.Target);
        Assert.AreSame(far, b.Selected);
        b.Ready = _ => false;
        Assert.IsNull(b.Rotate());
    }

    [TestMethod]
    public void PrimaryWinsAndFallbackCannotEscapeTargetFiltersOrManualLock()
    {
        var first = Actor(2, hp: 100);
        var other = Actor(3, hp: 200);
        var b = Auto(31, first, other, Actor(4, hp: 45000), Actor(5, hp: 500, z: 21),
            Actor(6, 34, 300).Buff(1240), Actor(7, hp: 400).Buff(1302), Actor(8, hp: 300).Buff(3054));
        var cfg = b.Settings.Targets;
        cfg.Enabled = cfg.LineOfSight = true;
        b.Describe = id => id == 29402 ? new(id, 1, 25, 0, 0, Gcd: true) : default;
        b.Ready = m => { Assert.AreSame(first, m.Target); return true; };
        Assert.AreSame(first, b.Rotate()?.Target);
        b.Ready = m => m.Target != first;
        Assert.AreSame(other, b.Rotate()?.Target);
        b.Visible = e => e != other;
        Assert.IsNull(b.Rotate());
        b.Visible = _ => true;
        cfg.ExcludedNames.Add(other.Name);
        Assert.IsNull(b.Rotate());
        cfg.ExcludedNames.Clear();
        b.Mode = PvpRunMode.Manual;
        Assert.IsNull(b.Rotate());
        b.Mode = PvpRunMode.Teach;
        Assert.IsNull(b.Rotate());
    }

    [TestMethod]
    public void FallbackRechecksTargetConditionsAndBlockedPrimary()
    {
        var first = Actor(2, hp: 100);
        var other = Actor(3, hp: 60000);
        var b = Auto(37, first, other);
        b.Settings.Rotation.For(37).ZoneHp = 50;
        b.Describe = id => id == 29128 ? new(id, 1, 5, 0, 0) : default;
        first.Effects.Guarded = true;
        Assert.IsNull(b.Rotate());
        other.Hp = 10000;
        Assert.AreSame(other, b.Rotate()?.Target);
        b.Cooling = _ => true;
        Assert.IsNull(b.Rotate());
        b.Charges = _ => 1;
        Assert.AreSame(other, b.Rotate()?.Target);
    }

    [TestMethod]
    public void ShortConeFallsBackBeforeLongerSkillAndStillRequiresAHit()
    {
        var far = Actor(2, hp: 500, z: -19);
        var near = Actor(3, z: 9);
        var b = Auto(31, far, near);
        b.Describe = id => id switch
        {
            29404 => new(id, 3, 12, 12, 0, Gcd: true),
            29402 => new(id, 1, 25, 0, 0, Gcd: true),
            _ => default,
        };
        Assert.AreEqual(29404u, b.Rotate()?.Action);
        Assert.AreSame(near, b.Rotate()?.Target);
        near.Height = 6;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
        near.Height = 0;
        b.Visible = e => e != near;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
        b.Visible = _ => true;
        b.Settings.Rotation.AoeCounts[29404] = 2;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
        b.Settings.Rotation.AoeCounts.Clear();
        b.Settings.Rotation.Aoe = PvpAoeMode.Off;
        Assert.AreEqual(29402u, b.Rotate()?.Action);
    }

    [TestMethod]
    public void HiddenNinjaKeepsItsSingleSkillAndMovementLimitsStayPerTarget()
    {
        var far = Actor(2, hp: 100, z: 14);
        var near = Actor(3, z: 4);
        var b = Auto(30, far, near);
        b.Self.Buff(1316);
        b.Adjust = id => id == 29500 ? 29503u : id;
        b.Describe = id => new(id, 1, 5, 0, 0, Gcd: true);
        Assert.AreEqual(29503u, b.Rotate()?.Action);
        Assert.AreSame(near, b.Rotate()?.Target);
        b.Settings.Rotation.Disabled.Add(29503);
        Assert.IsNull(b.Rotate());

        b = Auto(21, far, near);
        b.Describe = id => id == 29084 ? new(id, 2, 20, 5, 0, Gcd: true) : default;
        Assert.AreSame(near, b.Rotate()?.Target);
        near.Distance = 6;
        Assert.IsNull(b.Rotate());
        b.Settings.Rotation.Movement = true;
        Assert.AreSame(far, b.Rotate()?.Target);
    }

    [TestMethod]
    public void AnalyzedToolOnlyPreemptsBlazingShotWhenImmediatelyUsable()
    {
        var far = Actor(2, hp: 500, z: 20);
        var near = Actor(3, z: -8);
        var b = Auto(31, far, near);
        b.Self.Buff(3149).Buff(3151);
        b.Adjust = id => id switch { 29402 => 41468, 29405 => 29406, _ => id };
        b.Describe = id => id switch
        {
            29406 => new(id, 3, 12, 12, 0, Gcd: true),
            41468 => new(id, 1, 25, 0, 0, Gcd: true),
            _ => default,
        };
        Assert.AreEqual(41468u, b.Rotate()?.Action);
        b.Self.Buff(3158);
        Assert.AreEqual(29406u, b.Rotate()?.Action);
        Assert.AreSame(near, b.Rotate()?.Target);
        near.Targetable = false;
        Assert.AreEqual(41468u, b.Rotate()?.Action);
        near.Targetable = true;
        b.Settings.Rotation.For(31).DisabledSkills.Add(29406);
        Assert.AreEqual(41468u, b.Rotate()?.Action);
        b.Settings.Rotation.For(31).DisabledSkills.Clear();
        b.Settings.Rotation.For(31).Priority.Add(29406);
        Assert.AreEqual(29406u, b.Rotate()?.Action);
        b.Ready = m => m.Action == 41468;
        Assert.AreEqual(41468u, b.Rotate()?.Action);
        b.Ready = _ => true;
        b.Adjust = id => id == 29402 ? 41468u : id;
        Assert.AreEqual(41468u, b.Rotate()?.Action);
        b.Self.Statuses.Clear();
        Assert.IsNull(b.Rotate());
    }

    [TestMethod]
    public void GcdReserveFollowsAutoHealEligibilityAndShieldThreshold()
    {
        var b = Auto(22, Actor(2));
        b.Self.Hp = 24000;
        b.Self.Mp = 2000;
        var s = b.Settings.Survival;
        Assert.IsFalse(b.HoldGcd);
        s.Recuperate = true;
        Assert.IsTrue(b.HoldGcd);
        s.HoldGcd = false;
        Assert.IsFalse(b.HoldGcd);
        s.HoldGcd = true;
        s.HealHp = 35;
        Assert.IsFalse(b.HoldGcd);
        s.HealHp = 50;
        b.Self.Shield = 10;
        Assert.IsFalse(b.HoldGcd);
        b.Self.Shield = 0;
        b.Self.Buff(3039);
        Assert.IsFalse(b.HoldGcd);
        b.Self.Statuses.Clear();
        b.Arena = MchArena.Training;
        Assert.IsFalse(b.HoldGcd);
    }
}
