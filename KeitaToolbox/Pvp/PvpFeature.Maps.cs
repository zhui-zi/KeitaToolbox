using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly PvpObjectives objectives = new();
    private long nextScore;
    private readonly List<(float X, float Y, string Text)> scoreTexts = new(32);
    private readonly record struct RadarView(Vector2 Min, Vector2 Max, Vector2 Origin, float Multiplier,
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

    private void ResetMaps()
    {
        ClearCrystalMap();
        objectives.Reset();
        nextScore = 0;
    }

    private static Vector2 Screen(AtkResNode* node)
        => ImGui.GetMainViewport().Pos + new Vector2(node->ScreenX, node->ScreenY);

    private static Vector2 Center(AtkResNode* node, float scale)
        => Screen(node) + new Vector2(node->Width, node->Height) * (scale * 0.5f);

    private static RadarView? GetRadar(AgentMap* map, PvpRadarSettings opt, bool mini)
    {
        Vector2 min, max, origin;
        float scale, angle = 0;
        if (mini)
        {
            var ui = Plugin.GameGui.GetAddonByName<AddonNaviMap>("_NaviMap");
            if (ui == null || !ui->IsReady || !ui->IsVisible || ui->MapBase == null) return null;
            var nav = &ui->NaviMap;
            var node = (AtkResNode*)ui->MapBase;
            if (!node->IsVisible()) return null;
            var radius = MathF.Min(node->Width, node->Height) * 0.5f * ui->Scale;
            if (radius < 20 || radius > 600) return null;
            var middle = Center(node, ui->Scale);
            min = middle - new Vector2(radius);
            max = middle + new Vector2(radius);
            origin = middle;
            if (!nav->NorthLockedUp && nav->CompassFrame != null) angle = nav->CompassFrame->Rotation;
            var zoom = nav->MarkerPositionScaling > 0 ? nav->MarkerPositionScaling : ui->MarkerPositionScaling;
            scale = ui->Scale * zoom;
        }
        else
        {
            var ui = Plugin.GameGui.GetAddonByName<AddonAreaMap>("AreaMap");
            if (ui == null || !ui->IsReady || !ui->IsVisible || ui->ComponentMap == null ||
                map->CurrentMapId != map->SelectedMapId || ui->AreaMap.PlayerPin == null) return null;
            var area = &ui->AreaMap;
            var frame = (AtkResNode*)ui->ComponentMap->OwnerNode;
            var pin = (AtkResNode*)area->PlayerPin;
            if (frame == null || !frame->IsVisible() || frame->Width < 30 || frame->Height < 30) return null;
            min = Screen(frame);
            max = min + new Vector2(frame->Width, frame->Height) * ui->Scale;
            origin = Center(pin, ui->Scale);
            scale = ui->Scale * area->MapScale * map->CurrentMapSizeFactorFloat;
        }
        scale *= opt.Zoom;
        if (!float.IsFinite(angle) || !float.IsFinite(scale) || scale is < 0.01f or > 100 ||
            !float.IsFinite(origin.LengthSquared())) return null;
        return new(min, max, origin + new Vector2(opt.OffsetX, opt.OffsetY), scale, angle, mini);
    }

    private void DrawMaps(PvpDisplay d)
    {
        var big = d.Map.Enabled && (inPvp || d.Map.Outside);
        var small = d.Mini.Enabled && (inPvp || d.Mini.Outside);
        var icons = d.MapIcons && inPvp;
        var score = d.Score && combat.Duty == PvpDuty.Frontline;
        if (!big && !small && !icons && !score) return;
        var map = AgentMap.Instance();
        if (map == null) return;
        if (combat.Duty == PvpDuty.Frontline && combat.Now >= nextScore)
        {
            nextScore = combat.Now + 350;
            objectives.Begin();
            if (map->CurrentMapId == map->SelectedMapId)
            {
                var count = Math.Min(map->MapMarkers.Length, map->MapMarkerCount);
                for (var i = 0; i < count; i++)
                {
                    ref var marker = ref map->MapMarkers[i].MapMarker;
                    if (marker.IconId == 0) continue;
                    var text = marker.Subtext.Value == null ? "" : marker.Subtext.ToString();
                    objectives.Observe(territory, marker.IconId, marker.X, marker.Y, text, combat.Now);
                }
            }
            if (score) ReadScore();
        }
        if (score) DrawScore();
        if (icons && combat.Duty is PvpDuty.Crystal or PvpDuty.Custom) DrawCrystalMap(d.Map);
        else if (lastCrystalMap != 0) ClearCrystalMap();
        if ((big || icons) && GetRadar(map, d.Map, false) is { } area) DrawRadar(area, d.Map, !big, icons);
        if (small && GetRadar(map, d.Mini, true) is { } navi) DrawRadar(navi, d.Mini, false, false);
    }

    private static void MapText(ImDrawListPtr draw, Vector2 center, string text, float scale, PvpMapLabel label)
    {
        scale *= label.Scale;
        var p = center + new Vector2(label.X, label.Y) - ImGui.CalcTextSize(text) * scale / 2;
        var size = ImGui.GetFontSize() * scale;
        var font = ImGui.GetFont();
        if (label.Outline)
        {
            var color = ImGui.GetColorU32(label.EdgeColor);
            var x = Vector2.UnitX * label.Thickness;
            var y = Vector2.UnitY * label.Thickness;
            draw.AddText(font, size, p + x, color, text);
            draw.AddText(font, size, p - x, color, text);
            draw.AddText(font, size, p + y, color, text);
            draw.AddText(font, size, p - y, color, text);
        }
        draw.AddText(font, size, p, label.CustomColor ? ImGui.GetColorU32(label.Color) : 0xffffffff, text);
    }

    private void DrawRadar(RadarView view, PvpRadarSettings opt, bool iconsOnly, bool forceIcons)
    {
        var draw = ImGui.GetForegroundDrawList();
        draw.PushClipRect(view.Min, view.Max, true);
        try
        {
            var iconSize = opt.Scale * 16;
            if (!iconsOnly && opt.ShowRange && (!view.Round || 125 * view.Multiplier < (view.Max.X - view.Min.X) / 2))
                draw.AddCircle(view.Origin, 125 * view.Multiplier, 0x7affffff, 64, 1.3f);
            if (!iconsOnly && (opt.Points || opt.Countdown))
            {
                foreach (var point in objectives.Points)
                {
                    var label = opt.Points ? point.Pending.HasValue ? $"+{point.Pending}" :
                        point.Percent.HasValue ? $"{point.Percent}%" : "" : "";
                    if (opt.Countdown && point.Seconds.HasValue) label += $" {point.Seconds}s";
                    if (label.Length == 0) continue;
                    var where = view.Transform(new Vector2(point.X, point.Y) / 16f - combat.Self.Xz);
                    MapText(draw, where - new Vector2(0, 14), label.Trim(), 0.9f, opt.MarkerText);
                }
            }
            foreach (var u in combat.Units.Values)
            {
                if (!u.Player || !u.Live && !(u.Enemy && forceIcons && Config.Display.MapDead) ||
                    u.Id == character || u.Job == 0) continue;
                if (u.Enemy)
                {
                    if (!forceIcons && !opt.ShowEnemies) continue;
                }
                else if (iconsOnly || opt.HideAllies && inPvp ||
                         !(u.Party ? opt.Party : u.Alliance ? opt.Alliance : u.Friend ? opt.Friends : opt.Others))
                    continue;
                var p = view.Transform(u.Xz - combat.Self.Xz);
                if (p.X < view.Min.X || p.X > view.Max.X || p.Y < view.Min.Y || p.Y > view.Max.Y) continue;
                var tint = u.Live ? ImGui.GetColorU32(u.Enemy ? Config.Display.EnemyColor : Config.Display.AllyColor)
                    : 0x88888888u;
                var style = opt.Symbol(u, iconsOnly);
                var jobIcon = style.Icon || (forceIcons || opt.Highlight.Contains(u.Job)) && u.Enemy;
                if (!style.Dot && !style.Name && !jobIcon) continue;
                var height = jobIcon ? iconSize / 2 : opt.Radius;
                if (opt.Highlight.Contains(u.Job)) draw.AddCircle(p, height + 4, ImGui.GetColorU32(warning), 16, 2);
                if (jobIcon)
                {
                    draw.AddCircleFilled(p, height + 1, tint);
                    var classic = opt.SeparateGroups && u.Enemy ? opt.ClassicEnemy : opt.Classic;
                    Icon(draw, p, (classic ? 62000u : 62100u) + u.Job, iconSize, u.Live ? 0xffffffff : 0x88888888);
                    if (style.Dot && opt.SeparateGroups && !u.Enemy)
                        draw.AddCircleFilled(p + new Vector2(height, height), opt.Radius, tint);
                }
                else if (style.Dot) draw.AddCircleFilled(p, opt.Radius, tint);
                if (iconsOnly) continue;
                if (opt.Health) Bar(draw, p + new Vector2(0, height + 3), MathF.Max(12, iconSize), 2, u.Percent / 100, tint);
                if (opt.HealthText) MapText(draw, p + new Vector2(0, height + (opt.Health ? 11 : 7)),
                    $"{u.Percent:0}%", 0.75f, opt.PlayerText);
                if (style.Name) MapText(draw, p - new Vector2(0, height + 9), u.Name, 0.8f, opt.PlayerText);
            }
        }
        finally { draw.PopClipRect(); }
    }

    private void ReadScore()
    {
        foreach (var name in new[] { "PvPFrontlineHeader", "_ToDoList" })
        {
            var ui = Plugin.GameGui.GetAddonByName<AtkUnitBase>(name);
            if (ui == null || !ui->IsReady || !ui->IsVisible) continue;
            scoreTexts.Clear();
            CollectText(&ui->UldManager, 0);
            foreach (var (x, y, label) in scoreTexts)
            {
                var owner = PvpObjectives.Faction(label);
                if (owner < 0 || objectives.Scores[owner] != null) continue;
                var score = PvpObjectives.Score(label);
                if (!score.HasValue)
                {
                    var closest = 240f;
                    foreach (var (nx, ny, candidate) in scoreTexts)
                    {
                        if (PvpObjectives.Faction(candidate) >= 0 || MathF.Abs(y - ny) > 10 ||
                            !int.TryParse(candidate, out var n) || n is < 0 or > 3000) continue;
                        var dx = nx - x;
                        if (dx < 0 || dx >= closest) continue;
                        score = n;
                        closest = dx;
                    }
                }
                objectives.Scores[owner] = score;
            }
        }
    }

    private void CollectText(AtkUldManager* manager, int depth)
    {
        if (depth > 3 || manager->NodeList == null || manager->NodeListCount > 512) return;
        for (var i = 0; i < manager->NodeListCount && scoreTexts.Count < 128; i++)
        {
            var node = manager->NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            if (node->Type == NodeType.Text)
            {
                var text = ((AtkTextNode*)node)->NodeText.ToString().Trim();
                if (text.Length is > 0 and < 128) scoreTexts.Add((node->ScreenX, node->ScreenY, text));
            }
            else if ((int)node->Type >= 1000 && ((AtkComponentNode*)node)->Component != null)
                CollectText(&((AtkComponentNode*)node)->Component->UldManager, depth + 1);
        }
    }

    private void DrawScore()
    {
        if (!BeginPanel("战略值估计###KtbPvpScore", Config.Rotation.Locked, new(0.39f, 0.14f), readOnly: true)) return;
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var actualScore = objectives.Scores[i];
                var pending = objectives.Pending[i];
                var label = actualScore.HasValue ? actualScore.Value.ToString() : "未读到";
                if (pending.HasValue)
                    label += actualScore.HasValue ? $"  + {pending}  估计 {actualScore + pending}" : $"    据点剩余约 {pending}";
                ImGui.TextUnformatted($"{PvpObjectives.Names[i]}    {label}");
            }
            ImGui.TextDisabled("仅计入已观测到归属及剩余分值的据点");
        }
        finally { ImGui.End(); }
    }
}
