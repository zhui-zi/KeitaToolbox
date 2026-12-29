using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace KeitaToolbox;

internal readonly record struct PvpPoint(short X, short Y, int Owner, int? Pending, int? Percent, int? Seconds);

internal sealed partial class PvpObjectives
{
    private const int OvooLifetimeSeconds = 30;
    private readonly Dictionary<(short, short), (uint Icon, long Seen, long? Start)> states = [];
    private long lastUpdate;
    internal readonly List<PvpPoint> Points = [];
    internal readonly int?[] Scores = new int?[3];
    internal readonly int?[] Pending = new int?[3];
    internal static readonly string[] Names = ["黑涡团", "双蛇党", "恒辉队"];

    [GeneratedRegex(@"(?<!\d)(\d{1,3})\s*[%％]")]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"(?<!\d)(?:(\d{1,2})[:：]([0-5０-５]\d)|(\d{1,3})\s*(?:秒|s))", RegexOptions.IgnoreCase)]
    private static partial Regex TimerPattern();

    [GeneratedRegex(@"(?<!\d)(?<!\d[,，])(?<![/／]\s*)(\d[,，]\d{3}|\d{1,4})(?!\d|[,，]\d{3}|\s*[%％])")]
    private static partial Regex ScorePattern();

    private static int ReadNumber(Group group)
    {
        var value = 0;
        foreach (var c in group.ValueSpan)
            if (c is not (',' or '，'))
                value = value * 10 + CharUnicodeInfo.GetDecimalDigitValue(c);
        return value;
    }

    internal static int Faction(string text)
    {
        for (var i = 0; i < Names.Length; i++)
            if (text.Contains(Names[i], StringComparison.Ordinal)) return i;
        return -1;
    }

    internal static int? Score(string text)
    {
        var match = ScorePattern().Match(TimerPattern().Replace(text, " "));
        if (!match.Success) return null;
        var score = ReadNumber(match.Groups[1]);
        return score <= 3000 ? score : null;
    }

    internal static int? NearbyScore(List<(float X, float Y, string Text)> texts, float x, float y, float scale)
    {
        var closest = 240f * scale;
        int? score = null;
        foreach (var (nx, ny, text) in texts)
        {
            var dx = nx - x;
            if (dx < 0 || dx >= closest || MathF.Abs(y - ny) > 10 * scale ||
                Faction(text) >= 0 || Score(text) is not { } n) continue;
            score = n;
            closest = dx;
        }
        return score;
    }

    internal void Advance(long now)
    {
        Array.Clear(Scores);
        var seconds = (int)((now - lastUpdate) / 1000);
        if (seconds <= 0) return;
        lastUpdate += seconds * 1000L;
        Array.Clear(Pending);
        for (var i = 0; i < Points.Count; i++)
        {
            var point = Points[i];
            if (point.Seconds is { } remaining) point = point with { Seconds = Math.Max(0, remaining - seconds) };
            if (point.Pending.HasValue && states.TryGetValue((point.X, point.Y), out var state))
            {
                if (point.Percent.HasValue)
                {
                    if (point.Seconds == 0 || now - (state.Start ?? state.Seen) >= OvooLifetimeSeconds * 1000L)
                        point = point with { Pending = null, Percent = null, Seconds = null };
                }
                else if (state.Start is { } start)
                {
                    var estimate = Estimate(state.Icon, start, now);
                    point = point with { Pending = estimate.Pending, Seconds = estimate.Seconds };
                }
            }
            Points[i] = point;
            if (point.Owner >= 0 && point.Pending.HasValue)
                Pending[point.Owner] = Pending[point.Owner].GetValueOrDefault() + point.Pending.Value;
        }
    }

    private static int Total(uint icon) => 80 + (int)((icon - 60585) / 4) * 40;

    private static (int Pending, int Seconds) Estimate(uint icon, long start, long now)
    {
        var elapsed = (int)Math.Clamp((now - start) / 1000, 0, OvooLifetimeSeconds);
        return (Total(icon) * (10 - elapsed / 3) / 10, OvooLifetimeSeconds - elapsed);
    }

    internal void Begin()
    {
        Points.Clear();
        Array.Clear(Scores);
        Array.Clear(Pending);
    }

    internal void Observe(uint zone, uint icon, short x, short y, string text, long now)
    {
        if (zone is not (888 or 431)) return;
        lastUpdate = now;
        var ovoo = zone == 888 && icon is >= 60585 and <= 60596;
        var owner = ovoo ? (int)((icon - 60585) % 4) - 1 : Faction(text);
        var percentMatch = PercentPattern().Match(text);
        var timer = TimerPattern().Match(text);
        if (!ovoo && (!text.Contains("石文") && !text.Contains("无垢") || !timer.Success && !percentMatch.Success)) return;
        int? percent = percentMatch.Success ? ReadNumber(percentMatch.Groups[1]) : null;
        if (percent > 100) percent = null;
        int? seconds = null;
        if (timer.Success)
            seconds = timer.Groups[3].Success ? ReadNumber(timer.Groups[3]) :
                ReadNumber(timer.Groups[1]) * 60 + ReadNumber(timer.Groups[2]);
        if (Points.Exists(v => v.X == x && v.Y == y)) return;
        int? pending = null;
        if (ovoo)
        {
            long? start = null;
            if (states.TryGetValue((x, y), out var state))
            {
                if (state.Icon == icon && (now - state.Seen <= 2000 || now - state.Start <= OvooLifetimeSeconds * 1000L)) start = state.Start;
                else if (now - state.Seen <= 2000 && (state.Icon - 60585) % 4 == 0 && owner >= 0) start = now;
            }
            states[(x, y)] = (icon, now, start);
            var total = Total(icon);
            if (owner >= 0)
            {
                if (percent.HasValue) pending = total * percent.Value / 100;
                else if (start.HasValue)
                {
                    var estimate = Estimate(icon, start.Value, now);
                    pending = estimate.Pending;
                    seconds ??= estimate.Seconds;
                }
            }
        }
        if (owner >= 0 && pending.HasValue)
            Pending[owner] = Pending[owner].GetValueOrDefault() + pending.Value;
        Points.Add(new(x, y, owner, pending, percent, seconds));
    }

    internal void Reset()
    {
        states.Clear();
        lastUpdate = 0;
        Begin();
    }
}
