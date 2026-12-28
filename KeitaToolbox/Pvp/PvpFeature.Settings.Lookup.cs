using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using SheetAction = Lumina.Excel.Sheets.Action;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly record struct LookupEntry(uint Id, string Label, bool Area, bool Ground);
    private readonly List<LookupEntry> skillEntries = [], statusEntries = [];
    private string lookupText = "";

    private void ActionPicker(string title, ref int value, bool groundOnly = false)
    {
        ImGui.SetNextItemWidth(145 * scale);
        ImGui.InputInt(title, ref value, 0, 0);
        ImGui.SameLine();
        if (Lookup(title, false, out var selected, groundOnly: groundOnly)) value = (int)selected;
        if (value <= 0) return;
        ImGui.SameLine();
        ImGui.TextDisabled(Shape((uint)value).Id == 0 ? "编号无效" : Name((uint)value));
    }

    private List<LookupEntry> LookupEntries(bool status)
    {
        if (status)
        {
            if (statusEntries.Count == 0)
                foreach (var s in Plugin.Data.GetExcelSheet<Status>())
                {
                    var name = s.Name.ToString();
                    if (s.RowId != 0 && name.Length > 0) statusEntries.Add(new(s.RowId, $"{name}   ·   {s.RowId}", false, false));
                }
            return statusEntries;
        }

        if (skillEntries.Count == 0)
            foreach (var a in Plugin.Data.GetExcelSheet<SheetAction>())
            {
                if (!a.IsPvP || Shape(a.RowId) is not { Id: > 0 } skill) continue;
                var jobId = a.ClassJob.RowId;
                var role = jobId is 0 or uint.MaxValue ? "通用" : PvpJobs.Name(jobId);
                var name = a.Name.ToString();
                if (name.Length > 0 && (PvpJobs.All.Contains(jobId) || PvpRotation.Role(a.RowId) ||
                    a.RowId is 29054 or 29055 or 29056 or 29057 or 29711))
                    skillEntries.Add(new(a.RowId, $"{name}   ·   {role}   ·   {a.RowId}", skill.EnemyArea, skill.Ground));
            }
        return skillEntries;
    }

    private bool Lookup(string key, bool status, out uint selected, bool areaOnly = false, bool groundOnly = false)
    {
        selected = 0;
        ImGui.PushID(key);
        try
        {
            if (ImGui.SmallButton("按名称查找"))
            {
                lookupText = "";
                ImGui.OpenPopup("Lookup");
            }
            if (!ImGui.BeginPopup("Lookup")) return false;
            try
            {
                var width = 370 * scale;
                ImGui.SetNextItemWidth(width);
                if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
                var changed = ImGui.InputTextWithHint("##search", status ? "状态名或编号" : "技能名、职业或编号", ref lookupText, 96);
                var query = lookupText.Trim();
                var visible = ImGui.BeginChild("Matches", new Vector2(width, 245 * scale), false);
                try
                {
                    if (!visible) return false;
                    if (changed) ImGui.SetScrollY(0);
                    var count = 0;
                    foreach (var row in LookupEntries(status))
                    {
                        if (areaOnly && !row.Area || groundOnly && !row.Ground ||
                            !row.Label.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                        if (count++ >= 60) { ImGui.TextDisabled("请缩小搜索范围以查看更多结果。"); break; }
                        if (!ImGui.Selectable(row.Label)) continue;
                        selected = row.Id;
                        break;
                    }
                    if (count == 0) ImGui.TextDisabled("没有匹配项。");
                }
                finally { ImGui.EndChild(); }
                if (selected != 0) ImGui.CloseCurrentPopup();
            }
            finally { ImGui.EndPopup(); }
        }
        finally { ImGui.PopID(); }
        return selected != 0;
    }
}
