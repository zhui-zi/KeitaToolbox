using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KeitaToolbox;

[Serializable]
public sealed class PvpDisplay
{
    public bool Radar, Watch, LinesSelf = true, LinesTarget = true, LinesParty = true, ThreatDots = true;
    public float SelfWidth = 4, TargetWidth = 2, PartyWidth = 3, ThreatSize = 11;
    public Vector4 SelfColor = new(1, 0.15f, 0.15f, 0.8f), TargetColor = new(0.1f, 1, 0.4f, 0.8f),
        PartyColor = new(1, 0.55f, 0.1f, 0.8f);
    public bool EnemyOnly, DotsOnly, Dot = true, Job = true, Names = true, Cast = true, Signs = true;
    public bool Edges = true, Fields = true, Outside;
    public float DotSize = 8, Occluded = 0.5f;
    public int Distance;
    public bool Custom, Feet, FollowTeam = true;
    public bool FeetFollow = true;
    public Vector4 FootColor = new(0.92f, 0.68f, 0.14f, 1);
    public Vector4 TeamOne = new(1, 0.2f, 0.2f, 0.9f), TeamTwo = new(1, 0.85f, 0.2f, 0.9f),
        TeamThree = new(0.25f, 0.55f, 1, 0.9f);
    public PvpFieldMode FieldsMode;
    public int FieldInterval = 1000;
    public float FeetRadius = 4;
    public Vector4 EnemyColor = new(1, 0.15f, 0.15f, 0.9f), AllyColor = new(0.1f, 0.75f, 1, 0.9f);
    public List<PvpMarkerRule> Rules = [];
    public bool Focus, FollowFocus = true, Refocus = true, RemoveDead, FocusHead = true, FocusPanel = true;
    public bool FocusPulse = true, FocusName = true, FocusJob = true, FocusHp = true, FocusCast = true, FocusDistance;
    public bool FocusIndex = true, FocusOutside;
    public int FocusCount = 4, FocusWidth = 240, FocusStyle;
    public bool FocusAnchor = true, FocusDetails;
    public float HeadHeight = 1, FocusHeadOffset = 0.15f;
    public float FocusSize = 12, FocusOffset;
    public Vector4 FocusColor = new(1, 0.8f, 0.15f, 0.95f);
    public bool Dancer, Dragoon, DancerWarning, Timer, Score, Monitor;
    public int DancerRadius = 15, WarningRange = 30;
    public float SkillScale = 1;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public Dictionary<uint, int> Cooldowns = new() { [29054] = 30 };
    public PvpRadarSettings Map = new(), Mini = new();
    public bool MapIcons, MapDead;
    internal bool RadarActive => Radar || Watch || Map.Enabled || Mini.Enabled || MapIcons;
    internal bool RadarOutside => Radar && Outside || Map.Enabled && Map.Outside || Mini.Enabled && Mini.Outside;
    internal bool Active => RadarActive || Custom || Focus || Dancer || Dragoon || DancerWarning || Timer || Score || Monitor;

    internal Vector4 RadarTint(PvpDuty duty, PvpUnit unit)
    {
        var fallback = unit.Enemy ? EnemyColor : AllyColor;
        return duty == PvpDuty.Frontline ? FrontlineTint(unit.Team, fallback) : fallback;
    }

    internal static Vector4 FrontlineTint(int battalion, Vector4 fallback) => battalion switch
    {
        0 => new(0.96f, 0.36f, 0.40f, 1),
        1 => new(0.98f, 0.77f, 0.27f, 1),
        2 => new(0.27f, 0.65f, 0.96f, 1),
        _ => fallback,
    };

    internal Vector4 MarkerTint(PvpDuty duty, PvpUnit unit)
    {
        var fallback = unit.Enemy ? EnemyColor : AllyColor;
        if (!FollowTeam || duty != PvpDuty.Frontline) return fallback;
        return unit.Team switch { 0 => TeamOne, 1 => TeamTwo, 2 => TeamThree, _ => fallback };
    }

    internal void Normalize()
    {
        SelfWidth = PvpSettings.Clamp(SelfWidth, 1, 12, 4);
        TargetWidth = PvpSettings.Clamp(TargetWidth, 1, 12, 2);
        PartyWidth = PvpSettings.Clamp(PartyWidth, 1, 12, 3);
        ThreatSize = PvpSettings.Clamp(ThreatSize, 2, 32, 11);
        DotSize = PvpSettings.Clamp(DotSize, 2, 24, 8);
        Distance = Math.Clamp(Distance, 0, 150);
        Occluded = PvpSettings.Clamp(Occluded, 0.1f, 1, 0.5f);
        FeetRadius = PvpSettings.Clamp(FeetRadius, 0.5f, 20, 4);
        if (!Enum.IsDefined(FieldsMode)) FieldsMode = PvpFieldMode.Disabled;
        FieldInterval = Math.Clamp(FieldInterval, 500, 10000);
        FocusSize = PvpSettings.Clamp(FocusSize, 5, 40, 12);
        FocusStyle = Math.Clamp(FocusStyle, 0, 2);
        HeadHeight = PvpSettings.Clamp(HeadHeight, 0.5f, 2.5f, 1);
        FocusHeadOffset = PvpSettings.Clamp(FocusHeadOffset, -2, 5, 0.15f);
        FocusOffset = PvpSettings.Clamp(FocusOffset, -200, 200, 0);
        FocusWidth = Math.Clamp(FocusWidth, 180, 450);
        FocusCount = Math.Clamp(FocusCount, 1, 12);
        DancerRadius = Math.Clamp(DancerRadius, 1, 30);
        WarningRange = Math.Clamp(WarningRange, 1, 60);
        SkillScale = PvpSettings.Clamp(SkillScale, 0.5f, 2, 1);
        Cooldowns ??= [];
        foreach (var (id, cd) in Cooldowns.ToArray()) Cooldowns[id] = Math.Clamp(cd, 1, 600);
        Rules ??= [];
        Rules.RemoveAll(r => r == null);
        foreach (var rule in Rules)
        {
            rule.Name ??= "";
            rule.Label ??= "";
            rule.Jobs ??= [];
            rule.Statuses ??= [];
            rule.Size = PvpSettings.Clamp(rule.Size, 0.5f, 3, 1);
            rule.Faction = Math.Clamp(rule.Faction, 0, 2);
        }
        Map ??= new();
        Mini ??= new();
        Map.Normalize();
        Mini.Normalize();
    }
}

[Serializable]
public sealed class PvpMarkerRule
{
    public string Label = "", Name = "";
    public bool Enabled = true, Overhead = true, Job = true, Player = true, TeamColor;
    public int Faction = 1;
    public float Size = 1;
    public Vector4 Color = new(1, 0.5f, 0, 1);
    public HashSet<uint> Jobs = [], Statuses = [];
    internal bool Matches(PvpUnit unit) => Enabled && (Faction == 0 || unit.Enemy == (Faction == 1)) &&
        (Jobs.Count == 0 || Jobs.Contains(unit.Job)) &&
        (string.IsNullOrWhiteSpace(Name) || string.Equals(Name, unit.Name, StringComparison.OrdinalIgnoreCase)) &&
        (Statuses.Count == 0 || unit.HasAny(Statuses));
}

[Serializable]
public sealed class PvpMapLabel
{
    public float Scale = 1, Thickness = 1;
    public int X, Y;
    public bool Outline = true, CustomColor;
    public Vector4 Color = Vector4.One, EdgeColor = new(0, 0, 0, 1);

    internal void Normalize()
    {
        Scale = PvpSettings.Clamp(Scale, 0.5f, 3, 1);
        Thickness = PvpSettings.Clamp(Thickness, 0.5f, 5, 1);
        X = Math.Clamp(X, -150, 150);
        Y = Math.Clamp(Y, -150, 150);
    }
}

[Serializable]
public sealed class PvpMapGroup
{
    public bool Dot, Icon, Name;
}

internal readonly record struct PvpMapSymbol(bool Dot, bool Icon, bool Name);

internal static class PvpJobGlyph
{
    // Journal icons number classes and jobs separately.
    internal static uint Icon(uint job) => job switch
    {
        >= 1 and <= 7 => 62300 + job,
        26 => 62308,
        29 => 62309,
        >= 8 and <= 18 => 62300 + job + 2,
        >= 19 and <= 25 => 62400 + job - 18,
        27 or 28 => 62400 + job - 19,
        >= 30 and <= 42 => 62400 + job - 20,
        _ => 0,
    };

    internal const int Tiles = 4;

    internal static byte[] Atlas(byte[] bgra, int width)
    {
        // Keep the white strokes and the original alpha falloff. The fourth tile accepts a custom tint.
        var pixels = new byte[bgra.Length * Tiles];
        var stride = width * 4;
        for (var tile = 0; tile < Tiles; tile++)
        {
            var tint = PvpDisplay.FrontlineTint(tile, Vector4.One);
            for (var i = 0; i < bgra.Length; i += 4)
            {
                var offset = (i / stride * Tiles + tile) * stride + i % stride;
                // Gold has almost no blue. A white stroke raises this channel to 255.
                var white = MathF.Max(0, (bgra[i] - 32) / 223f);
                // A darker outer glow keeps the edge visible on parchment maps.
                var brightness = tile == 3 ? 255 : (255 + bgra[i + 3]) * 0.5f;
                var color = Vector4.Lerp(tint, Vector4.One, white) * brightness;
                pixels[offset] = (byte)MathF.Round(color.X);
                pixels[offset + 1] = (byte)MathF.Round(color.Y);
                pixels[offset + 2] = (byte)MathF.Round(color.Z);
                pixels[offset + 3] = bgra[i + 3];
            }
        }
        return pixels;
    }
}

[Serializable]
public sealed class PvpRadarSettings
{
    public bool Enabled, Outside, HideAllies = true, ShowEnemies = true, Health = true, Names, ShowRange = true;
    public bool JobIcons = true, Points = true, Countdown = true, Classic;
    public bool Party = true, Alliance = true, Friends = true, Others = true;
    public bool SeparateGroups, HealthText, ClassicEnemy;
    public PvpMapGroup PartyStyle = new() { Icon = true, Name = true };
    public PvpMapGroup AllianceStyle = new() { Dot = true };
    public PvpMapGroup FriendStyle = new() { Icon = true, Name = true };
    public PvpMapGroup OtherStyle = new() { Dot = true };
    public PvpMapLabel PlayerText = new(), MarkerText = new();
    public float Radius = 3, Scale = 1.2f, Zoom = 1, OffsetX, OffsetY;
    public HashSet<uint> Highlight = [];

    internal PvpMapSymbol Symbol(PvpUnit unit, bool iconsOnly)
    {
        if (unit.Enemy && iconsOnly) return new(false, true, false);
        if (unit.Enemy || !SeparateGroups) return new(!JobIcons, JobIcons, Names);
        var style = unit.Party ? PartyStyle : unit.Alliance ? AllianceStyle : unit.Friend ? FriendStyle : OtherStyle;
        return new(style.Dot, style.Icon, style.Name);
    }

    internal void Normalize()
    {
        PartyStyle ??= new() { Icon = true, Name = true };
        AllianceStyle ??= new() { Dot = true };
        FriendStyle ??= new() { Icon = true, Name = true };
        OtherStyle ??= new() { Dot = true };
        (PlayerText ??= new()).Normalize();
        (MarkerText ??= new()).Normalize();
        Radius = PvpSettings.Clamp(Radius, 1, 10, 3);
        Scale = PvpSettings.Clamp(Scale, 0.4f, 3, 1.2f);
        Zoom = PvpSettings.Clamp(Zoom, 0.1f, 6, 1);
        OffsetX = PvpSettings.Clamp(OffsetX, -300, 300, 0);
        OffsetY = PvpSettings.Clamp(OffsetY, -300, 300, 0);
        Highlight ??= [];
    }
}
