using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private static bool BeginPanel(string name, bool locked, Vector2 initial, float width = 0, bool readOnly = false)
    {
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.Pos + initial * vp.Size, ImGuiCond.FirstUseEver);
        if (width > 0) ImGui.SetNextWindowSize(new Vector2(width, 0));
        ImGui.SetNextWindowBgAlpha(0.89f);
        var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing;
        if (locked) flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoTitleBar;
        if (locked && readOnly) flags |= ImGuiWindowFlags.NoInputs;
        if (ImGui.Begin(name, flags)) return true;
        ImGui.End();
        return false;
    }

    private void DrawFocus(PvpDisplay d)
    {
        if (!BeginPanel("多焦点###KtbPvpFocus", Config.Rotation.Locked, new(0.71f, 0.5f), d.FocusWidth)) return;
        try
        {
            var remove = -1;
            for (var i = 0; i < focuses.Count; i++)
            {
                var entry = focuses[i];
                combat.Units.TryGetValue(entry.Id, out var u);
                ImGui.PushID(i);
                try
                {
                    if (i != 0) ImGui.Separator();
                    if (u != null && d.FocusJob)
                    {
                        var h = ImGui.GetFrameHeight();
                        Icon(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos() + new Vector2(h / 2), 62100 + u.Job, h);
                        ImGui.Dummy(new Vector2(h));
                        ImGui.SameLine();
                    }
                    var name = (d.FocusIndex ? $"{i + 1}  " : "") +
                        (d.FocusName ? entry.Name : u == null ? "焦点" : PvpJobs.Name(u.Job));
                    if (d.FocusDistance && u != null) name += $"  {u.Distance:F0}m";
                    if (ImGui.Selectable(name + "##focus", u != null && u.Id == combat.Current, ImGuiSelectableFlags.None,
                        new Vector2(MathF.Max(24, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - 8), ImGui.GetFrameHeight())) &&
                        u is { Available: true } && Plugin.ObjectTable.SearchById(u.Id) is { IsTargetable: true } target)
                        Plugin.Targets.Target = target;
                    ImGui.SameLine();
                    if (ImGui.SmallButton("×")) remove = i;
                    if (u == null || !u.Live) { ImGui.TextDisabled(u == null ? "超出视野" : "已倒地"); continue; }
                    if (d.FocusHp)
                    {
                        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, u.Enemy ? d.EnemyColor : d.AllyColor);
                        ImGui.ProgressBar(u.Percent / 100, new(-1, ImGui.GetTextLineHeight()), $"{u.Hp:N0}   {u.Percent:F0}%");
                        ImGui.PopStyleColor();
                    }
                    if (d.FocusCast && u.Cast != 0 && u.CastTotal > 0)
                        ImGui.ProgressBar(u.CastTime / u.CastTotal, new(-1, ImGui.GetTextLineHeight()), Name(u.Cast));
                }
                finally { ImGui.PopID(); }
            }
            if (remove >= 0) focuses.RemoveAt(remove);
        }
        finally { ImGui.End(); }
    }

    private void DrawPanels(PvpDisplay d)
    {
        var r = Config.Rotation;
        var lb = Config.Limit;
        var teach = combat.Mode == PvpRunMode.Teach;
        if (d.Monitor && combat.Duty is PvpDuty.Crystal or PvpDuty.Custom) DrawMonitor(d);
        if (lb.Hud || d.Timer)
        {
            if (BeginPanel("极限技###KtbPvpLB", lb.Locked, new(0.4f, 0.76f), 256, true))
            {
                try
                {
                    var seconds = gaugeTimer.Seconds;
                    var basis = gaugeTimer.Measured ? "预计" : "基础";
                    var label = !gaugeTimer.Available ? "未读取到极限槽" : gauge >= 1 ? "极限技就绪" :
                        d.Timer ? $"{basis} {seconds / 60}:{seconds % 60:00}  ·  {gauge:P0}" : $"{gauge:P0}";
                    ImGui.ProgressBar(gauge, new(-1, ImGui.GetFrameHeight()), label);
                    if (lb.Hud)
                    {
                        ImGui.TextUnformatted($"本次释放 {sessionFires}    预计覆盖 {sessionAffected}");
                        ImGui.TextDisabled($"目标随后倒地 {sessionDefeats}    累计释放 {lb.Uses}");
                    }
                }
                finally { ImGui.End(); }
            }
        }
        if (r.HideIdle && !combat.InCombat && !training) return;
        if (r.ShowControl && BeginPanel("PvP 控制###KtbPvpControl", r.Locked, new(0.19f, 0.57f)))
        {
            try
            {
                for (var i = 0; i < ModeNames.Length; i++)
                {
                    if (i > 0) ImGui.SameLine();
                    var selected = (int)combat.Mode == i;
                    if (selected) ImGui.PushStyleColor(ImGuiCol.Button, Plugin.GetThemeAccentColor());
                    if (ImGui.SmallButton(ModeNames[i])) SetMode((PvpRunMode)i);
                    if (selected) ImGui.PopStyleColor();
                }
                if (ImGui.SmallButton(OrderNames[(int)Config.Targets.Order])) CycleTarget();
                ImGui.SameLine();
                if (ImGui.Checkbox("爆发", ref r.Burst)) Plugin.Config.Save();
                ImGui.SameLine();
                if (ImGui.SmallButton("设置")) open();
                if (Config.Marks.Cluster && ImGui.Button("集火", new Vector2(-1, 0))) RequestCluster();
            }
            finally { ImGui.End(); }
        }
        var next = combat.Now - recommendedAt <= 1200 ? recommendation : 0;
        if ((r.ShowNext || teach && r.TeachName) &&
            BeginPanel("下一技能###KtbPvpNext", r.Locked, new(0.57f, 0.65f), 225, true))
        {
            try
            {
                if (next != 0 && Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(next, out var action))
                {
                    var size = ImGui.GetFrameHeight() * 1.65f;
                    Icon(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos() + new Vector2(size / 2), action.Icon, size);
                    ImGui.Dummy(new Vector2(size));
                    ImGui.SameLine();
                    ImGui.BeginGroup();
                    ImGui.TextColored(good, Name(next));
                    if (r.TeachTargetName && combat.Units.TryGetValue(recommendationTarget, out var target))
                        ImGui.TextColored(target.Id == character || target.Id == combat.Current ? good : warning,
                            target.Id == character ? "自己" : target.Name);
                    ImGui.EndGroup();
                }
                else ImGui.TextDisabled(state);
            }
            finally { ImGui.End(); }
        }
        if (r.ShowCooldown && PvpRotation.Jobs.TryGetValue(job, out var skills) &&
            BeginPanel("技能冷却###KtbPvpCooldown", r.Locked, new(0.26f, 0.77f), readOnly: true))
        {
            try
            {
                var count = 0;
                foreach (var id in skills.Actions)
                {
                    if (!IsAllowedAction(id) || r.Disabled.Contains(id) || r.Jobs.GetValueOrDefault(job)?.DisabledSkills.Contains(id) == true ||
                        !Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var action) ||
                        action.Recast100ms <= 25) continue;
                    if (count++ % 7 > 0) ImGui.SameLine();
                    CooldownIcon(action.Icon, Remaining(id), 1, Name(id));
                }
                if (count == 0) ImGui.TextDisabled("暂无技能");
            }
            finally { ImGui.End(); }
        }
        if (r.ShowTimeline && BeginPanel("技能记录###KtbPvpTimeline", r.Locked, new(0.75f, 0.22f), readOnly: true))
        {
            try
            {
                if (history.Count == 0) ImGui.TextDisabled("等待使用技能");
                foreach (var item in history.Reverse().Take(6))
                {
                    ImGui.TextDisabled($"{Math.Min(999, (combat.Now - item.Time) / 1000)} 秒前");
                    ImGui.SameLine();
                    ImGui.TextUnformatted(Name(item.Id) + " · " + item.Reason);
                }
            }
            finally { ImGui.End(); }
        }
        if (teach && r.Highlight && next != 0 ||
            r.TintDisabled && (r.Disabled.Count > 0 || r.Jobs.GetValueOrDefault(job)?.DisabledSkills.Count > 0))
            DrawHotbar(teach ? next : 0, r);
    }

    private static void CooldownIcon(uint icon, float remaining, float scale, string name)
    {
        var size = ImGui.GetFrameHeight() * 1.25f * scale;
        var center = ImGui.GetCursorScreenPos() + new Vector2(size / 2);
        var draw = ImGui.GetWindowDrawList();
        Icon(draw, center, icon, size, remaining > 0 ? 0xff707070 : 0xffffffff);
        if (remaining > 0) Caption(draw, center, 0xffffffff, $"{MathF.Ceiling(remaining)}", scale);
        ImGui.Dummy(new Vector2(size));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(name);
    }

    private void DrawMonitor(PvpDisplay d)
    {
        if (!BeginPanel("敌方技能观测###KtbPvpMonitor", Config.Rotation.Locked, new(0.75f, 0.34f), readOnly: true)) return;
        try
        {
            foreach (var e in combat.Enemies)
            {
                if (!e.Player) continue;
                ImGui.TextUnformatted($"{PvpJobs.Name(e.Job)} · {e.Name}");
                var count = 0;
                foreach (var (id, seconds) in d.Cooldowns)
                {
                    if (!Plugin.Data.GetExcelSheet<SheetAction>().TryGetRow(id, out var a) ||
                        a.ClassJob.RowId is not (0 or uint.MaxValue) && a.ClassJob.RowId != e.Job) continue;
                    if (count++ % 8 != 0) ImGui.SameLine();
                    var remaining = observedSkills.TryGetValue((e.Id, id), out var at)
                        ? MathF.Max(0, seconds - (combat.Now - at) / 1000f) : 0;
                    CooldownIcon(a.Icon, remaining, d.SkillScale, Name(id));
                }
            }
        }
        finally { ImGui.End(); }
    }

    private static readonly string[] Hotbars = ["_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03",
        "_ActionBar04", "_ActionBar05", "_ActionBar06", "_ActionBar07", "_ActionBar08", "_ActionBar09"];

    private void DrawHotbar(uint next, PvpRotationSettings r)
    {
        var draw = ImGui.GetForegroundDrawList();
        var offset = ImGui.GetMainViewport().Pos;
        foreach (var name in Hotbars)
        {
            var addon = Plugin.GameGui.GetAddonByName<AddonActionBarBase>(name);
            if (addon == null || !addon->IsVisible || !addon->IsReady || addon->ActionBarSlotVector.Count is <= 0 or > 16) continue;
            for (var i = 0; i < addon->ActionBarSlotVector.Count; i++)
            {
                var slot = addon->ActionBarSlotVector[i];
                if (slot.ActionId <= 0 || slot.Icon == null) continue;
                var id = (uint)slot.ActionId;
                var selected = r.Highlight && next != 0 && (next == id || PvpRotation.Button(next) == id);
                if (!selected && !(r.TintDisabled && (r.Disabled.Contains(id) ||
                    r.Jobs.GetValueOrDefault(job)?.DisabledSkills.Contains(id) == true))) continue;
                var node = (AtkResNode*)slot.Icon;
                if (!node->IsVisible() || node->Width == 0) continue;
                var start = offset + new Vector2(node->ScreenX, node->ScreenY);
                var end = start + new Vector2(node->Width, node->Height) * addon->Scale;
                if (selected) draw.AddRect(start, end, ImGui.GetColorU32(r.HighlightColor), 6, ImDrawFlags.None, 3);
                else draw.AddRectFilled(start, end, 0x882020bb, 5);
            }
        }
    }
}
