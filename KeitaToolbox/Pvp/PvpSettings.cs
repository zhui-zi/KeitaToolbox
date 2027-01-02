using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

[Serializable]
[Newtonsoft.Json.JsonConverter(typeof(PvpSettingsConverter))]
public sealed class PvpSettings
{
    internal const int CurrentSchema = 2;
    public int Schema = CurrentSchema;
    public bool Paused, FastScan, Log, PauseWithOtherPlugins;
    public HashSet<string> IgnoredPluginIds = new(StringComparer.Ordinal);
    public PvpMarkSettings Marks = new();
    public PvpLbSettings Limit = new();
    public PvpSurvival Survival = new();
    public PvpFinishers Finish = new();
    public PvpTargetSettings Targets = new();
    public PvpRotationSettings Rotation = new();
    public PvpDisplay Display = new();
    public PvpAssist Assist = new();
    public PvpExperimentalSettings Experimental = new();

    internal bool IsPaused(bool hasConflict) => Paused || PauseWithOtherPlugins && hasConflict;

    internal bool AllowsAutomation(bool hasConflict) => !IsPaused(hasConflict) && Rotation.Mode != PvpRunMode.Teach;

    internal static float Clamp(float value, float min, float max, float fallback)
        => float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    internal void Normalize()
    {
        Schema = CurrentSchema;
        IgnoredPluginIds ??= new(StringComparer.Ordinal);
        IgnoredPluginIds.RemoveWhere(id => !PvpPluginConflicts.IsKnown(id));
        Marks ??= new();
        Limit ??= new();
        Survival ??= new();
        Finish ??= new();
        Targets ??= new();
        Rotation ??= new();
        Display ??= new();
        Assist ??= new();
        Experimental ??= new();
        Marks.Normalize();
        Limit.Normalize();
        Survival.Normalize();
        Finish.Normalize();
        Targets.Normalize();
        Rotation.Normalize();
        Display.Normalize();
        Assist.Normalize();
        Experimental.Normalize();
    }
}

[Serializable]
public sealed class PvpSurvival
{
    public bool Guard, Purify, Recuperate, Elixir, Sprint, Shields, Guardian, Counter, Defensives;
    public int ElixirHp = 33, ElixirMp = 33, MissingHp = 15000;
    public int GuardHp = 15, GuardDelay, DragoonRange = 10, HealHp = 50, HealAdvance;
    public bool GuardDragoon = true, LockGuard = true, HoldGcd = true, SprintWithoutTarget = true;
    public bool HealOnNinja = true, SkipHealGuard = true, SkipHealWalking = true;
    public bool HealByLoss, PrePurify = true, AoePurify;
    public bool FastBlota = true, FastReply = true;
    public int AoeRange = 10, AoeMinMs, AoeMaxMs;
    public int PurifyMin, PurifyMax, SpecialDelay;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> GuardActions = [29230, 29705, 29704, 29407, 41498, 29228, 29298, 29130, 29097, 41469, 29084, 29415, 29485, 41509, 29496];
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> PurifyStatuses = [1343, 1344, 1345, 1347, 1348, 3022, 3219, 3085];
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> PurifyActions = [29081, 41509, 43245];
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> AreaActions = [29094];
    public HashSet<uint> DisabledShields = [];
    public bool ListedOnly, TrackGauge = true;
    public List<string> Protected = [];
    public int SamuraiRange = 20;
    public int CounterRange = 25, Reapply = 8;
    public bool SkipGuarded = true;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> CounterJobs = [22, 41, 19];
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public HashSet<uint> CounterStatuses = [1982, 4479, 3104, 3989];
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<uint> Responses = [41510, 43254];
    public Dictionary<uint, PvpDefenseValue> Overrides = [];

    internal bool Active => Guard || Purify || Recuperate || Elixir || Sprint || Guardian || Shields || Counter || Defensives;

    internal void Normalize()
    {
        GuardHp = Math.Clamp(GuardHp, 0, 100);
        ElixirHp = Math.Clamp(ElixirHp, 0, 100);
        ElixirMp = Math.Clamp(ElixirMp, 0, 100);
        MissingHp = Math.Clamp(MissingHp, 1, 100000);
        AoeRange = Math.Clamp(AoeRange, 1, 30);
        AoeMinMs = Math.Clamp(AoeMinMs, 0, 5000);
        AoeMaxMs = Math.Clamp(AoeMaxMs, AoeMinMs, 5000);
        GuardDelay = Math.Clamp(GuardDelay, 0, 5000);
        DragoonRange = Math.Clamp(DragoonRange, 1, 30);
        HealHp = Math.Clamp(HealHp, 1, 100);
        HealAdvance = Math.Clamp(HealAdvance, 0, 10000);
        PurifyMin = Math.Clamp(PurifyMin, 0, 5000);
        PurifyMax = Math.Clamp(PurifyMax, PurifyMin, 5000);
        SpecialDelay = Math.Clamp(SpecialDelay, 0, 5000);
        GuardActions ??= [];
        PurifyStatuses ??= [];
        PurifyActions ??= [];
        AreaActions ??= [];
        DisabledShields ??= [];
        Protected ??= [];
        Protected.RemoveAll(string.IsNullOrWhiteSpace);
        SamuraiRange = Math.Clamp(SamuraiRange, 1, 40);
        CounterRange = Math.Clamp(CounterRange, 1, 30);
        Reapply = Math.Clamp(Reapply, 0, 120);
        CounterJobs ??= [];
        CounterStatuses ??= [];
        Responses = (Responses ?? []).Where(id => id != 0).Distinct().ToList();
        Overrides ??= [];
        foreach (var (key, value) in Overrides.ToArray())
            if (value == null) Overrides.Remove(key);
            else value.Percent = Math.Clamp(value.Percent, key == 29711 ? 50 : 0, 100);
    }
}

[Serializable]
public sealed class PvpDefenseValue
{
    public bool Enabled;
    public int Percent;
}

public enum PvpSamurai { Off, Single, Multi }

[Serializable]
public sealed class PvpFinishers
{
    public PvpSamurai Samurai;
    public bool UnmarkedCenter, SelectSamurai, ChainSmite;
    public int SamuraiRange = 20, Radius = 5, Minimum = 2;
    public bool Ninja, CurrentOnly, SelectNinja, Reaper;
    public int NinjaRange = 20, NinjaHp = 49, NinjaFloor, Delay = 200, ReaperHp = 25, ReaperRange = 25;
    public bool Smite, Eagle, Marksman;
    public bool PredictSmite = true, PredictEagle = true, PredictMarksman = true, Allied = true, SmitePercentage = true;
    public int SmiteHp = 10000, SmitePercent = 25, SmiteRange = 10, AlliedMs = 1500, AlliedPercent = 70;
    public int EagleHp = 12000, MarksmanHp = 15000, RangedRange = 40;
    public bool ExcludeProtected = true, PauseDuringLb = true, DrawSmite;
    internal bool Active => Samurai != PvpSamurai.Off || ChainSmite || Ninja || Reaper || Smite || Eagle || Marksman;

    internal bool UseInMachinistPlan(MchSkill skill, MachinistTriggerSettings settings, bool training) =>
        settings.Enabled && !settings.DisabledSkills.Contains(skill) &&
        (training || !(skill == MchSkill.Marksman && Marksman || skill == MchSkill.EagleEye && Eagle));

    internal void Normalize()
    {
        if (!Enum.IsDefined(Samurai)) Samurai = PvpSamurai.Off;
        SamuraiRange = Math.Clamp(SamuraiRange, 1, 20);
        Radius = Math.Clamp(Radius, 1, 10);
        Minimum = Math.Clamp(Minimum, 2, 48);
        NinjaRange = Math.Clamp(NinjaRange, 1, 20);
        NinjaHp = Math.Clamp(NinjaHp, 1, 50);
        NinjaFloor = Math.Clamp(NinjaFloor, 0, NinjaHp - 1);
        Delay = Math.Clamp(Delay, 0, 2000);
        ReaperHp = Math.Clamp(ReaperHp, 1, 25);
        ReaperRange = Math.Clamp(ReaperRange, 1, 25);
        SmiteHp = Math.Clamp(SmiteHp, 1, 100000);
        SmitePercent = Math.Clamp(SmitePercent, 1, 100);
        SmiteRange = Math.Clamp(SmiteRange, 1, 10);
        AlliedMs = Math.Clamp(AlliedMs, 100, 3000);
        AlliedPercent = Math.Clamp(AlliedPercent, 0, 100);
        EagleHp = Math.Clamp(EagleHp, 1, 100000);
        MarksmanHp = Math.Clamp(MarksmanHp, 1, 100000);
        RangedRange = Math.Clamp(RangedRange, 1, 50);
    }
}

public enum PvpOrder { Largest, Smallest, MostHp, LeastHp, MostPercent, LeastPercent, MostMax, LeastMax, Near, Far, Healer, Tank, Damage, Pressure }

[Serializable]
public sealed class PvpTargetSettings
{
    public bool Enabled, LineOfSight, IceA, IceB;
    public bool FilterStop, AttackMark, ScreenOnly, IgnoreOneHp, SkipGuard = true;
    public List<string> ExcludedNames = [];
    public int Cone = 360;
    public bool HardTarget = true, LowOnly = true, ExcludeProtected = true, AvoidChiten = true, Sticky = true;
    public int Range = 20, Hp = 50, Interval = 100, StickySeconds = 30;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<PvpOrder> Orders = [PvpOrder.LeastHp, PvpOrder.MostHp, PvpOrder.Smallest, PvpOrder.Largest];
    public int Index;
    internal PvpOrder Order => Orders[Index];

    internal void Normalize()
    {
        Orders = (Orders ?? []).Where(Enum.IsDefined).Distinct().ToList();
        ExcludedNames ??= [];
        ExcludedNames.RemoveAll(string.IsNullOrWhiteSpace);
        Cone = Math.Clamp(Cone, 10, 360);
        if (Orders.Count == 0) Orders.Add(PvpOrder.LeastHp);
        Index = Math.Clamp(Index, 0, Orders.Count - 1);
        Range = Math.Clamp(Range, 1, 50);
        Hp = Math.Clamp(Hp, 1, 100);
        Interval = Math.Clamp(Interval, 33, 2000);
        StickySeconds = Math.Clamp(StickySeconds, 1, 60);
    }
}

public enum PvpRunMode { Off, Auto, Manual, Teach }
public enum PvpAoeMode { Off, Cleave, Full }

[Serializable]
public sealed class PvpRotationSettings
{
    public PvpRunMode Mode;
    public bool StopOnDeath, StartOnCombat, OnlyCombat, OnlyInDuty, Movement;
    public bool Abilities = true, RoleActions = true, HealAllies = true;
    public int HealPercent = 75, DefenceInterval = 2500;
    public PvpDuty Duties = PvpDuty.All;
    public PvpAoeMode Aoe = PvpAoeMode.Full;
    public bool Burst = true, AutoStart = true, AutoEnd = true, StopOnJob = true, StopCutscene = true, StopAfter;
    public int StopSeconds = 30;
    public bool TeachTarget, TeachName = true, TeachTargetName = true, Highlight = true, TintDisabled, Tooltips = true;
    public Vector4 HighlightColor = new(0.35f, 0.91f, 0.71f, 1);
    public HashSet<uint> IgnoreImmune = [], Disabled = [];
    public Dictionary<uint, int> AoeCounts = [];
    public Dictionary<uint, PvpJobOptions> Jobs = [];
    public bool ShowControl, ShowNext, ShowCooldown, ShowTimeline, Locked, HideIdle, ShowBar, Toast;
    public int Cycle;
    internal bool NeedsDisplayScan => ShowControl || ShowNext || ShowCooldown || ShowTimeline || TintDisabled;
    internal bool Active => Mode != PvpRunMode.Off || NeedsDisplayScan || ShowBar;

    internal PvpRunMode EffectiveMode(uint job, PvpDuty duty, bool training, bool inCombat, bool stopped) =>
        stopped || OnlyCombat && !inCombat || OnlyInDuty && (training || duty == PvpDuty.Other) ||
        !training && (Duties & duty) == 0 || Jobs.GetValueOrDefault(job)?.Disabled == true ? PvpRunMode.Off : Mode;

    internal bool ToggleAction(uint job, uint id)
    {
        var global = Disabled.Remove(id);
        var local = Jobs.GetValueOrDefault(job)?.DisabledSkills.Remove(id) == true;
        if (global || local) return true;
        Disabled.Add(id);
        return false;
    }

    internal PvpJobOptions For(uint job)
    {
        if (!Jobs.TryGetValue(job, out var options)) Jobs[job] = options = new();
        return options;
    }

    internal void Normalize()
    {
        if (!Enum.IsDefined(Mode)) Mode = PvpRunMode.Off;
        if (!Enum.IsDefined(Aoe)) Aoe = PvpAoeMode.Full;
        StopSeconds = Math.Clamp(StopSeconds, 0, 600);
        DefenceInterval = Math.Clamp(DefenceInterval, 0, 10000);
        HealPercent = Math.Clamp(HealPercent, 1, 100);
        Duties &= PvpDuty.All;
        Cycle = Math.Clamp(Cycle, 0, 4);
        Disabled ??= [];
        IgnoreImmune ??= [];
        AoeCounts ??= [];
        foreach (var (id, count) in AoeCounts.ToArray()) AoeCounts[id] = Math.Clamp(count, 1, 48);
        Jobs ??= [];
        foreach (var (id, value) in Jobs.ToArray())
            if (value == null) Jobs.Remove(id);
            else value.Normalize();
    }
}

[Serializable]
public sealed class PvpJobOptions
{
    public bool Disabled, AllowMovement, PreferIce;
    public bool HealAllies = true, RoleActions = true;
    public List<uint> Priority = [];
    public HashSet<uint> DisabledSkills = [];
    public Dictionary<uint, int> MinTargets = [];
    public Dictionary<uint, int> Defensives = [];
    public Dictionary<uint, bool> DefenseEnabled = [];
    public int Bloodbath = 75, Smite = 25, Perfectio = 25, Earth = 50, HighHp = 80, LowHp = 50;
    public int Tempera = 80, BurstHp = 55, GuardianHp = 70, HallowedHp = 70, ZoneHp = 50, ShadowHp = 50;
    public bool Jump = true, Dash, MineuchiAny, ImmediateCommunio, FreeBurst = true;
    public bool Esuna, EarthAttack = true, EarthExpiry = true, Guardian, HallowedGuardian = true;
    internal void Normalize()
    {
        Priority = (Priority ?? []).Where(id => id != 0).Distinct().ToList();
        DisabledSkills ??= [];
        MinTargets ??= [];
        Defensives ??= [];
        DefenseEnabled ??= [];
        Defensives.Remove(29711);
        DefenseEnabled.Remove(29711);
        if (Defensives.Remove(43246, out var bloodbath) && Bloodbath == 75) Bloodbath = bloodbath;
        if (Defensives.Remove(29483, out var earth) && Earth == 50) Earth = earth;
        Bloodbath = Math.Clamp(Bloodbath, 0, 100);
        foreach (var (id, count) in MinTargets.ToArray()) MinTargets[id] = Math.Clamp(count, 1, 48);
        foreach (var (id, percent) in Defensives.ToArray()) Defensives[id] = Math.Clamp(percent, 0, 100);
        Smite = Math.Clamp(Smite, 0, 100);
        Perfectio = Math.Clamp(Perfectio, 0, 25);
        Earth = Math.Clamp(Earth, 0, 100);
        HighHp = Math.Clamp(HighHp, 0, 100);
        LowHp = Math.Clamp(LowHp, 0, 100);
        Tempera = Math.Clamp(Tempera, 0, 100);
        BurstHp = Math.Clamp(BurstHp, 0, 100);
        GuardianHp = Math.Clamp(GuardianHp, 0, 100);
        HallowedHp = Math.Clamp(HallowedHp, 0, 100);
        ZoneHp = Math.Clamp(ZoneHp, 0, 100);
        ShadowHp = Math.Clamp(ShadowHp, 0, 100);
    }
}
