using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace KeitaToolbox;

internal readonly record struct PvpPoint(short X, short Y, int Owner, int? Pending, int? Percent, int? Seconds);

internal sealed partial class PvpObjectives
{
    private readonly Dictionary<(short, short), (uint Icon, long Seen, long? Start)> states = [];
    internal readonly List<PvpPoint> Points = [];
    internal readonly int?[] Scores = new int?[3];
    internal readonly int?[] Pending = new int?[3];
    internal static readonly string[] Names = ["黑涡团", "双蛇党", "恒辉队"];

    [GeneratedRegex(@"(?<!\d)(\d{1,3})\s*[%％]")]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"(?<!\d)(?:(\d{1,2})[:：]([0-5]\d)|(\d{1,3})\s*(?:秒|s))", RegexOptions.IgnoreCase)]
    private static partial Regex TimerPattern();

    [GeneratedRegex(@"(?<![\d/])(\d[,，]\d{3}|\d{1,4})(?!\d|\s*[%％])")]
    private static partial Regex ScorePattern();

    internal static int Faction(string text)
    {
        for (var i = 0; i < Names.Length; i++)
            if (text.Contains(Names[i], StringComparison.Ordinal)) return i;
        return -1;
    }

    internal static int? Score(string text)
    {
        var match = ScorePattern().Match(TimerPattern().Replace(text, " "));
        return match.Success && int.TryParse(match.Groups[1].Value.Replace(",", "").Replace("，", ""),
                   CultureInfo.InvariantCulture, out var n) &&
               n <= 3000 ? n : null;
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
        var ovoo = zone == 888 && icon is >= 60585 and <= 60596;
        var owner = ovoo ? (int)((icon - 60585) % 4) - 1 : Faction(text);
        var percentMatch = PercentPattern().Match(text);
        var timer = TimerPattern().Match(text);
        if (!ovoo && (!text.Contains("石文") && !text.Contains("无垢") || !timer.Success && !percentMatch.Success)) return;
        int? percent = percentMatch.Success && int.TryParse(percentMatch.Groups[1].Value, out var p) && p <= 100 ? p : null;
        int? seconds = null;
        if (timer.Success)
            seconds = timer.Groups[3].Success ? int.Parse(timer.Groups[3].Value, CultureInfo.InvariantCulture) :
                int.Parse(timer.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
                int.Parse(timer.Groups[2].Value, CultureInfo.InvariantCulture);
        if (Points.Exists(v => v.X == x && v.Y == y)) return;
        int? pending = null;
        if (ovoo)
        {
            long? start = null;
            if (states.TryGetValue((x, y), out var state) && now - state.Seen <= 2000)
            {
                if (state.Icon == icon) start = state.Start;
                else if ((state.Icon - 60585) % 4 == 0 && owner >= 0) start = now;
            }
            states[(x, y)] = (icon, now, start);
            var total = 80 + (int)((icon - 60585) / 4) * 40;
            if (owner >= 0)
            {
                if (percent.HasValue) pending = total * percent.Value / 100;
                else if (start.HasValue)
                {
                    var ticks = Math.Clamp((int)((now - start.Value) / 3000), 0, 10);
                    pending = total * (10 - ticks) / 10;
                    seconds ??= Math.Max(0, 30 - (int)((now - start.Value) / 1000));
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
        Begin();
    }
}
