using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Data.Files;
using Control = FFXIVClientStructs.FFXIV.Client.Game.Control.Control;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly List<PvpFocus> focuses = new(4);
    private readonly Dictionary<GameIconLookup, Task<TexFile>> loadingGlyphs = [];
    private readonly Dictionary<GameIconLookup, IDalamudTextureWrap?> jobGlyphs = [];
    private uint lastNativeFocus;
    private long nextDrawError, nextRefocus;
    private static readonly Vector4 warning = new(1, 0.68f, 0.25f, 1);
    private static readonly Vector4 good = new(0.35f, 0.91f, 0.71f, 1);
    private static readonly Vector4 danger = new(1, 0.36f, 0.32f, 1);

    private void ResetDisplay(bool zone)
    {
        if (zone)
        {
            focuses.Clear();
            sourceId = 0;
            lastNativeFocus = 0;
            nextRefocus = 0;
        }
        ResetMaps();
    }

    private void ClearFocus()
    {
        focuses.Clear();
        lastNativeFocus = Plugin.Targets.FocusTarget?.EntityId ?? 0;
    }

    private void FocusCurrent(bool add)
    {
        if (Plugin.Targets.Target is not IPlayerCharacter { Address: not 0 } target)
        {
            Print("请先选中一名玩家。");
            return;
        }
        if (!add) { focuses.RemoveAll(x => x.LastId == target.EntityId); return; }
        if (!Config.Display.Focus || !inPvp && !Config.Display.FocusOutside)
        {
            Print("请先开启多焦点，并在允许的区域使用。");
            return;
        }
        if (focuses.Count >= Config.Display.FocusCount) { Print("焦点已满，请先移除一个。"); return; }
        AddFocus(target);
    }

    private void AddFocus(IPlayerCharacter actor)
    {
        if (actor.EntityId == character || focuses.Exists(x => x.LastId == actor.EntityId) ||
            focuses.Count >= Config.Display.FocusCount) return;
        focuses.Add(new(actor.EntityId, actor.Name.TextValue, actor.HomeWorld.RowId));
    }

    private void UpdateFocus()
    {
        var d = Config.Display;
        if (!d.Focus || !inPvp && !d.FocusOutside) return;
        if (focuses.Count > d.FocusCount) focuses.RemoveRange(d.FocusCount, focuses.Count - d.FocusCount);
        for (var i = focuses.Count - 1; i >= 0; i--)
        {
            var entry = focuses[i];
            var old = entry.LastId;
            var unit = entry.Resolve(combat.Units, character, d.Refocus);
            if (unit == null) continue;
            if (lastNativeFocus == old) lastNativeFocus = unit.Id;
            if (d.RemoveDead && !unit.Live) focuses.RemoveAt(i);
        }
        if (!d.FollowFocus) { lastNativeFocus = 0; return; }
        if (Plugin.Targets.FocusTarget is IPlayerCharacter { Address: not 0 } native)
        {
            if (native.EntityId != lastNativeFocus) AddFocus(native);
            lastNativeFocus = native.EntityId;
        }
        else if (Plugin.Targets.FocusTarget == null && d.Refocus && lastNativeFocus != 0 &&
            combat.Now >= nextRefocus && focuses.Exists(x => x.Id == lastNativeFocus) &&
            Plugin.ObjectTable.SearchById(lastNativeFocus) is IPlayerCharacter { Address: not 0, IsTargetable: true, IsDead: false } found)
        {
            nextRefocus = combat.Now + 1500;
            Plugin.Targets.FocusTarget = found;
        }
    }

    private void Draw()
    {
        try
        {
            if (Plugin.GameGui.GameUiHidden) return;
            if (!Access.Restricted && showLog) DrawRunLog();
            if (!active || InTransition || matchEnded || IsPaused || cleanupUntil != 0 ||
                Plugin.ClientState.TerritoryType != territory || Plugin.ObjectTable.LocalPlayer is not { Address: not 0 } player ||
                player.EntityId != character ||
                Environment.TickCount64 - combat.Now > 1500) return;
            var d = Config.Display;
            if (inPvp || Access.NeedsOutside(d))
            {
                DrawWorld(d, player.Position);
                DrawMaps(d);
                if (!Access.Restricted && d.Focus && d.FocusPanel && (inPvp || d.FocusOutside) && focuses.Count > 0) DrawFocus(d);
            }
            if (!Access.Restricted && (inPvp || training)) DrawPanels(d);
        }
        catch (Exception ex)
        {
            if (Environment.TickCount64 < nextDrawError) return;
            nextDrawError = Environment.TickCount64 + 10000;
            Plugin.Log.Warning(ex, "PvP overlay could not be drawn.");
        }
    }

    private static bool Project(Vector3 world, out Vector2 screen) =>
        Plugin.GameGui.WorldToScreen(world, out screen, out var visible) && visible && float.IsFinite(screen.LengthSquared());

    private static void Caption(ImDrawListPtr draw, Vector2 center, uint color, string text, float scale = 1)
    {
        if (text.Length == 0) return;
        var p = center - ImGui.CalcTextSize(text) * scale / 2;
        var size = ImGui.GetFontSize() * scale;
        draw.AddText(ImGui.GetFont(), size, p + Vector2.One, 0xe0000000, text);
        draw.AddText(ImGui.GetFont(), size, p, color, text);
    }

    private static void Icon(ImDrawListPtr draw, Vector2 center, uint icon, float size, uint tint = 0xffffffff)
    {
        if (icon == 0) return;
        if (Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(icon)).TryGetWrap(out var texture, out _) &&
            texture != null)
        {
            var half = new Vector2(size * 0.5f);
            draw.AddImage(texture.Handle, center - half, center + half, Vector2.Zero, Vector2.One, tint);
        }
    }

    private static void Circle(ImDrawListPtr draw, Vector3 center, float radius, uint color, float thickness = 2)
    {
        const int steps = 48;
        var last = Vector2.Zero;
        var had = false;
        center.Y += 0.12f;
        for (var i = 0; i <= steps; i++)
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / steps);
            var visible = Project(center + new Vector3(sin, 0, cos) * radius, out var point);
            if (visible && had) draw.AddLine(last, point, color, thickness);
            last = point;
            had = visible;
        }
    }

    private static void Bar(ImDrawListPtr draw, Vector2 center, float width, float height, float progress, uint color)
    {
        var left = center - new Vector2(width, height) / 2;
        draw.AddRectFilled(left - Vector2.One, left + new Vector2(width, height) + Vector2.One, 0xcf151516, 2);
        draw.AddRectFilled(left, left + new Vector2(width * Math.Clamp(progress, 0, 1), height), color, 2);
    }

    private IDalamudTextureWrap? JobGlyph(uint job, float size)
    {
        var icon = PvpJobGlyph.Icon(job);
        if (icon == 0) return null;
        var key = new GameIconLookup(icon, hiRes: size > 32);
        if (jobGlyphs.TryGetValue(key, out var texture)) return texture;
        try
        {
            if (!loadingGlyphs.TryGetValue(key, out var source))
            {
                if (!Plugin.TextureProvider.TryGetIconPath(key, out var path)) return jobGlyphs[key] = null;
                loadingGlyphs[key] = source = Plugin.Data.GetFileAsync<TexFile>(path, default);
            }
            if (!source.IsCompleted) return null;
            loadingGlyphs.Remove(key);
            var file = source.GetAwaiter().GetResult();
            if (file == null || file.Header.Width is 0 or > 256 || file.Header.Height is 0 or > 256 ||
                file.ImageData.Length != file.Header.Width * file.Header.Height * 4) return jobGlyphs[key] = null;
            var specs = RawImageSpecification.Rgba32(file.Header.Width * PvpJobGlyph.Tiles, file.Header.Height);
            var atlas = PvpJobGlyph.Atlas(file.ImageData, file.Header.Width);
            return jobGlyphs[key] = Plugin.TextureProvider.CreateFromRaw(specs, atlas, $"PvP radar job {job}");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not prepare PvP job icon {Job}.", job);
            return jobGlyphs[key] = null;
        }
    }

    private void DrawFrontlineJob(ImDrawListPtr draw, Vector2 p, uint job, float size, int team, uint tint)
    {
        if (JobGlyph(job, size) is not { } glyph)
        {
            draw.AddCircle(p, size * 0.28f, tint, 0, 1.5f);
            return;
        }
        var tile = team is >= 0 and < 3 ? team : 3;
        var half = new Vector2(size * 0.56f);
        const float step = 1f / PvpJobGlyph.Tiles;
        draw.AddImage(glyph.Handle, p - half, p + half, new Vector2(tile * step, 0),
            new Vector2((tile + 1) * step, 1), tile == 3 ? tint : tint | 0x00ffffffu);
    }

    private static void Edge(ImDrawListPtr draw, Vector3 position, float size, uint color)
    {
        var vp = ImGui.GetMainViewport();
        var center = vp.Pos + vp.Size / 2;
        var control = Control.Instance();
        if (control == null) return;
        var clip = Vector4.Transform(new Vector4(position, 1), control->ViewProjectionMatrix);
        var direction = PvpGeometry.EdgeDirection(clip, vp.Size);
        if (direction == Vector2.Zero) return;
        var half = vp.Size * 0.5f - new Vector2(size * 2 + 14);
        var tip = center + direction * MathF.Min(half.X / MathF.Max(MathF.Abs(direction.X), 0.0001f),
            half.Y / MathF.Max(MathF.Abs(direction.Y), 0.0001f));
        var normal = new Vector2(-direction.Y, direction.X) * size;
        var tail = tip - direction * size * 1.8f;
        draw.AddTriangleFilled(tip, tail + normal, tail - normal, color);
    }

    private static (IPlayerCharacter Actor, Vector3 Position)? ScenePlayer(PvpUnit unit)
    {
        if (Plugin.ObjectTable[unit.ObjectIndex] is not IPlayerCharacter { Address: not 0 } actor ||
            unit.ScenePosition(actor.EntityId, actor.Position) is not { } position) return null;
        return (actor, position);
    }

    private int FocusMarkerIndex(uint id)
    {
        for (var i = 0; i < focuses.Count; i++)
            if (focuses[i].Id == id && focuses[i].Marker) return i;
        return -1;
    }

    private void DrawWorld(PvpDisplay d, Vector3 selfPosition)
    {
        var draw = ImGui.GetBackgroundDrawList();
        var radar = d.Radar && (inPvp || d.Outside);
        var watch = inPvp && d.Watch;
        var full = !Access.Restricted;
        var custom = full && inPvp && d.Custom;
        var head = full && d.Focus && d.FocusHead && (inPvp || d.FocusOutside);
        if (full && inPvp && Config.Finish.DrawSmite && combat.Self.Has(4488))
            Circle(draw, selfPosition, Config.Finish.SmiteRange, ImGui.GetColorU32(warning));
        var battlefield = full && inPvp && (d.Dancer || d.DancerWarning || d.Dragoon);
        if (!radar && !watch && !custom && !head && !battlefield && !(inPvp && Config.Marks.LocalOnly)) return;
        if (radar && d.Signs) ReadMarks(combat.Now);
        if (radar && d.Fields)
        {
            var controller = MarkingController.Instance();
            if (controller != null)
            {
                var index = 0;
                foreach (var field in controller->FieldMarkers)
                {
                    if (field.Active && Project(field.Position, out var p))
                    {
                        draw.AddCircleFilled(p, 14, 0xc0433132);
                        Caption(draw, p, 0xffffffff, "ABCD1234"[index].ToString());
                    }
                    index++;
                }
            }
        }
        if (custom && d.FieldsMode == PvpFieldMode.Local)
        {
            for (var i = 0; i < fields.Desired.Length; i++)
            {
                if (fields.Desired[i] is not { } position || !Project(position, out var p)) continue;
                Circle(draw, position, 1.25f, ImGui.GetColorU32(warning), 2);
                Caption(draw, p, ImGui.GetColorU32(warning), "ABCD1234"[i].ToString(), 1.3f);
            }
        }
        var offset = Vector3.UnitY;
        var self = Vector2.Zero;
        var here = watch && (d.LinesSelf || d.LinesTarget) && Project(selfPosition + offset, out self);
        var h = ImGui.GetTextLineHeight();
        var dancerDistance = float.MaxValue;
        foreach (var u in combat.Units.Values)
        {
            if (u.Id == character || !u.Player || !u.Live) continue;
            var focus = head ? FocusMarkerIndex(u.Id) : -1;
            var marked = inPvp ? Array.IndexOf(local, u.Id) : -1;
            var show = radar && (!d.EnemyOnly || u.Enemy) && (d.Distance <= 0 || u.Distance <= d.Distance);
            if (ScenePlayer(u) is not { } player) continue;
            var position = player.Position;
            if (battlefield && u.Enemy)
            {
                if (d.Dragoon && u.Job == 22 && u.Has(3180))
                    Circle(draw, position, 10, ImGui.GetColorU32(danger), 3);
                if (u.Job == 38)
                {
                    if (d.Dancer && (u.Cast == 29432 || observedSkills.TryGetValue((u.Id, 29432), out var at) &&
                        combat.Now - at < 3000)) Circle(draw, position, d.DancerRadius, ImGui.GetColorU32(warning), 3);
                    if (d.DancerWarning && u.Distance <= d.WarningRange)
                        dancerDistance = MathF.Min(dancerDistance, u.Distance);
                }
            }
            if (!show && !watch && !custom && focus < 0 && marked < 0) continue;
            if (custom && d.Feet) Circle(draw, position, d.FeetRadius,
                ImGui.GetColorU32(d.FeetFollow ? d.MarkerTint(combat.Duty, u) : d.FootColor));
            var center = position + offset;
            if (!Project(center, out var p))
            {
                if (show && d.Edges || focus >= 0 || marked >= 0)
                    Edge(draw, center, d.DotSize, ImGui.GetColorU32(focus >= 0 ? d.FocusColor : d.RadarTint(combat.Duty, u)));
                continue;
            }
            if (watch)
            {
                if (u.Enemy && u.Target == character)
                {
                    if (d.LinesSelf && here) draw.AddLine(p, self, ImGui.GetColorU32(d.SelfColor), d.SelfWidth);
                    if (d.ThreatDots) draw.AddCircle(p, d.ThreatSize, ImGui.GetColorU32(d.SelfColor), 16, 3);
                }
                if (d.LinesTarget && here && u.Id == combat.Current)
                    draw.AddLine(self, p, ImGui.GetColorU32(d.TargetColor), d.TargetWidth);
                if (d.LinesParty && !u.Enemy && (u.Party || u.Alliance) &&
                    combat.Units.TryGetValue(u.Target, out var enemy) && enemy.Enemy && enemy.Live &&
                    (enemy.Player ? ScenePlayer(enemy)?.Position : enemy.Position) is { } target &&
                    Project(target + offset, out var dest))
                    draw.AddLine(p, dest, ImGui.GetColorU32(d.PartyColor), d.PartyWidth);
            }
            var label = p - new Vector2(0, h * 1.6f);
            if (show)
            {
                var opacity = d.Occluded < 1 && !Visible(u) ? d.Occluded : 1;
                var color = d.RadarTint(combat.Duty, u);
                color.W *= opacity;
                var primary = ImGui.GetColorU32(color);
                var white = ImGui.GetColorU32(new Vector4(1, 1, 1, opacity));
                var frontlineJob = combat.Duty == PvpDuty.Frontline && d.Job && u.Job > 0;
                if (d.DotsOnly || d.Dot && !frontlineJob) draw.AddCircleFilled(p, d.DotSize, primary);
                if (!d.DotsOnly)
                {
                    if (d.Job && u.Job > 0)
                    {
                        if (frontlineJob) DrawFrontlineJob(draw, p, u.Job, h * 1.35f, u.Team, primary);
                        else Icon(draw, p, 62100 + u.Job, h * 1.35f, white);
                    }
                    if (d.Names) { Caption(draw, label, white, u.Name); label.Y -= h; }
                    if (d.Signs && Array.IndexOf(actual, u.Id) is var i && i >= 0)
                    { Caption(draw, label, primary, PvpMarks.Names[i]); label.Y -= h; }
                    if (d.Cast && u.Cast != 0 && u.CastTotal > 0)
                    {
                        Caption(draw, label, white, Name(u.Cast));
                        Bar(draw, label + new Vector2(0, h * 0.55f), 90, 3, u.CastTime / u.CastTotal, primary);
                        label.Y -= h;
                    }
                }
            }
            if (custom)
            {
                foreach (var rule in d.Rules)
                {
                    if (!rule.Matches(u)) continue;
                    var title = (rule.Label + " " + (rule.Job ? PvpJobs.Name(u.Job) : "") + " " +
                        (rule.Player ? u.Name : "")).Trim();
                    var where = rule.Overhead ? label : p + new Vector2(0, h);
                    var tint = ImGui.GetColorU32(rule.TeamColor ? d.MarkerTint(combat.Duty, u) : rule.Color);
                    if (title.Length != 0) Caption(draw, where, tint, title, rule.Size);
                    else draw.AddCircleFilled(where, 8 * rule.Size, tint);
                    if (rule.Overhead) label.Y -= h * rule.Size;
                }
            }
            if (marked >= 0)
            {
                var title = PvpMarks.Names[marked];
                var half = ImGui.CalcTextSize(title) * 0.5f + new Vector2(6, 2);
                draw.AddRectFilled(label - half, label + half, 0xe02b2020, 5);
                Caption(draw, label, ImGui.GetColorU32(marked is 8 or 9 ? danger : warning), title);
                label.Y -= h * 1.4f;
            }
            if (focus >= 0)
            {
                DrawFocusMarker(draw, d, u, player.Actor, position, focus, label, h);
            }
        }
        if (dancerDistance < float.MaxValue)
        {
            var vp = ImGui.GetMainViewport();
            Caption(draw, vp.Pos + vp.Size * new Vector2(0.5f, 0.24f), ImGui.GetColorU32(warning),
                $"附近有敌方舞者 · {dancerDistance:F0} 米", 1.2f);
        }
    }

    private void DrawFocusMarker(ImDrawListPtr draw, PvpDisplay d, PvpUnit u, IPlayerCharacter actor,
        Vector3 position, int index, Vector2 label, float h)
    {
        var radius = d.FocusSize * (d.FocusPulse ? 1 + 0.12f * MathF.Sin(combat.Now / 185f) : 1);
        var obj = (NativeObject*)actor.Address;
        var point = position + Vector3.UnitY * obj->GetHeight();
        if (d.FocusAnchor)
        {
            FFXIVClientStructs.FFXIV.Common.Math.Vector3 anchor = point;
            if (obj->GetNamePlateWorldPosition(&anchor) != null) point = anchor;
        }
        var offset = (point - position) * d.HeadHeight + Vector3.UnitY * d.FocusHeadOffset;
        if (offset.LengthSquared() <= 64 && Project(position + offset, out var plate))
            label = new(plate.X, MathF.Min(plate.Y - 1.3f * h, label.Y));
        var pos = label - new Vector2(0, radius - d.FocusOffset);
        var tint = ImGui.GetColorU32(d.FocusColor);
        var x = new Vector2(radius, 0);
        var y = new Vector2(0, radius);
        switch (d.FocusStyle)
        {
            case 1:
                draw.AddQuadFilled(pos - y, pos + x, pos + y, pos - x, tint);
                break;
            case 2:
                draw.AddLine(pos - x - y, pos, tint, radius * 0.45f);
                draw.AddLine(pos + x - y, pos, tint, radius * 0.45f);
                if (d.FocusIndex) Caption(draw, pos - 2 * y, 0xffffffff, (index + 1).ToString());
                break;
            default: draw.AddCircleFilled(pos, radius, tint); break;
        }
        if (d.FocusIndex && d.FocusStyle != 2) Caption(draw, pos, 0xffffffff, (index + 1).ToString());
        if (!d.FocusDetails) return;
        var row = pos - new Vector2(0, (d.FocusStyle == 2 && d.FocusIndex ? 3 : 1) * radius + h / 2);
        if (d.FocusHp)
        {
            Bar(draw, row, 82, 5, u.Percent / 100, ImGui.GetColorU32(u.Enemy ? d.EnemyColor : d.AllyColor));
            row.Y -= h * 0.7f;
        }
        if (d.FocusCast && u.Cast != 0 && u.CastTotal > 0)
        {
            Bar(draw, row, 82, 3, u.CastTime / u.CastTotal, tint);
            row.Y -= h * 0.65f;
            Caption(draw, row, tint, Name(u.Cast), 0.85f);
            row.Y -= h;
        }
        var title = (d.FocusName ? u.Name : "") + (d.FocusDistance ? $" {u.SpatialDistance:F0}m" : "");
        if (d.FocusJob) Icon(draw, row - new Vector2(ImGui.CalcTextSize(title).X / 2 + h, 0), 62100 + u.Job, h);
        Caption(draw, row, 0xffffffff, title);
    }
}
