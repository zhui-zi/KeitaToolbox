using System;
using System.Collections.Generic;
using System.Numerics;

namespace KeitaToolbox;

internal readonly record struct PvpRadarView(Vector2 Min, Vector2 Max, Vector2 Origin, float Multiplier,
    float Angle, bool Round)
{
    internal Vector2 Transform(Vector2 delta)
    {
        var (s, c) = MathF.SinCos(Angle);
        var p = Origin + Multiplier * new Vector2(delta.X * c - delta.Y * s, delta.X * s + delta.Y * c);
        if (!Round) return p;
        var center = (Min + Max) / 2;
        var radius = (Max.X - Min.X) / 2 - 7;
        return Vector2.DistanceSquared(center, p) > radius * radius ? center + Vector2.Normalize(p - center) * radius : p;
    }
}

internal readonly record struct PvpMapAnchor(Vector2 World, Vector2 Screen, bool Local);

internal readonly record struct PvpMapCalibration(Vector2 Offset, float Scale, int Axis, int Matches)
{
    private static Vector2 Rotate(Vector2 v, int axis) => axis switch
    {
        1 => new(-v.Y, v.X),
        2 => -v,
        3 => new(v.Y, -v.X),
        _ => v,
    };

    internal Vector2 Project(Vector2 world) => Offset + Scale * Rotate(world, Axis);

    internal PvpRadarView View(Vector2 min, Vector2 max, Vector2 self) =>
        new(min, max, Project(self), Scale, Axis * MathF.PI / 2, false);

    internal static PvpMapCalibration? Fit(IReadOnlyList<PvpMapAnchor> anchors, float tolerance = 8)
    {
        if (anchors.Count is < 2 or > 24 || !float.IsFinite(tolerance) || tolerance <= 0) return null;
        PvpMapCalibration? best = null;
        var bestError = float.MaxValue;
        var hasLocal = false;
        foreach (var a in anchors) hasLocal |= a.Local;
        for (var i = 0; i < anchors.Count; i++)
        for (var j = i + 1; j < anchors.Count; j++)
        {
            var a = anchors[i];
            var delta = anchors[j].World - a.World;
            var pixels = anchors[j].Screen - a.Screen;
            var squared = delta.LengthSquared();
            if (squared < 16 || pixels.LengthSquared() < 225) continue;
            for (var angle = 0; angle < 4; angle++)
            {
                var scale = Vector2.Dot(pixels, Rotate(delta, angle)) / squared;
                if (!float.IsFinite(scale) || scale is < 0.05f or > 30f) continue;
                var fit = new PvpMapCalibration(a.Screen - scale * Rotate(a.World, angle), scale, angle, 0);
                var matches = 0;
                var local = false;
                var error = 0f;
                foreach (var probe in anchors)
                {
                    var residual = Vector2.DistanceSquared(fit.Project(probe.World), probe.Screen);
                    if (!float.IsFinite(residual) || residual > tolerance * tolerance) continue;
                    local |= probe.Local;
                    matches++;
                    error += residual;
                }
                // Without a reliable local pin, require three independent job icons.
                if (hasLocal && !local || matches < (local ? 2 : 3) || matches * 2 <= anchors.Count ||
                    best is { } prev && (prev.Matches > matches || prev.Matches == matches && bestError <= error))
                    continue;
                best = fit with { Matches = matches };
                bestError = error;
            }
        }
        return best;
    }
}
