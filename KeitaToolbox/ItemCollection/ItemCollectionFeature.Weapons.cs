using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

internal sealed partial class ItemCollectionFeature
{
    private const ImGuiTableFlags CollectionTableFlags = ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY |
        ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.NoSavedSettings;

    private static readonly uint[] JobOrder =
    [
        19, 21, 32, 37, 24, 28, 33, 40, 20, 22, 39, 34, 30, 41, 23, 31, 38, 25, 27, 35, 36, 42, 43,
        8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18,
    ];

    private Dictionary<(uint Job, bool Shield), Dictionary<int, CollectionEntry>>? weaponRows;
    private WeaponStage[] stages = [];
    private WeaponMaterial[] materials = [];

    private void DrawWeapons(float scale)
    {
        if (lastSeries != series)
        {
            lastSeries = series;
            stages = section.Select(e => e.Weapon!).DistinctBy(w => w.Index).OrderBy(w => w.Index).ToArray();
            materials = catalog.Materials.Where(m => m.Series == series).ToArray();
        }
        if (materials.Length > 0)
        {
            if (TabButton("阶段进度", !showMaterials, 90 * scale))
                showMaterials = false;
            ImGui.SameLine();
            if (TabButton("材料统计", showMaterials, 90 * scale))
                showMaterials = true;
            ImGui.SameLine();
        }

        var linear = Settings.IncludeEarlierStages;
        if (ImGui.Checkbox("显示前置阶段", ref linear))
        {
            Settings.IncludeEarlierStages = linear;
            Plugin.Config.Save();
            RestartScan();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("按同职业后续阶段和复制品补全已完成的武器。");
        ImGui.SameLine();
        var achievements = Settings.UseAchievements;
        if (ImGui.Checkbox("读取成就", ref achievements))
        {
            Settings.UseAchievements = achievements;
            Plugin.Config.Save();
            RestartScan();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(storage.Saved.Achievements == null ? "在副本外脱战后同步成就。" : "按已完成的职业武器成就补全进度。");

        if (matches.Count == 0)
            DrawEmpty();
        else if (showMaterials && materials.Length > 0)
            DrawMaterials(scale);
        else
            DrawStages(scale);
    }

    private void DrawStages(float scale)
    {
        weaponRows ??= matches.GroupBy(e => (e.Weapon!.Job, e.Weapon.Shield))
            .OrderBy(g => Array.IndexOf(JobOrder, g.Key.Job)).ThenBy(g => g.Key.Shield)
            .ToDictionary(g => g.Key, g => g.ToDictionary(e => e.Weapon!.Index));
        if (!ImGui.BeginTable("Stages" + series, stages.Length + 1, CollectionTableFlags,
                new Vector2(0, MathF.Max(145 * scale, ImGui.GetContentRegionAvail().Y))))
            return;
        try
        {
            ImGui.TableSetupScrollFreeze(1, 1);
            ImGui.TableSetupColumn("职业", ImGuiTableColumnFlags.WidthFixed, 102 * scale);
            foreach (var stage in stages)
            {
                var label = stage.Token == 0 ? stage.Stage : $"{stage.Stage} ({storage.Count(stage.Token)})";
                var width = MathF.Max(58 * scale, ImGui.CalcTextSize(label).X + 6 * scale);
                ImGui.TableSetupColumn(label, ImGuiTableColumnFlags.WidthFixed, width);
            }
            ImGui.TableHeadersRow();
            foreach (var (job, slots) in weaponRows)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(catalog.Jobs.GetValueOrDefault(job.Job) + (job.Shield ? " · 盾" : ""));
                for (var column = 0; column < stages.Length; column++)
                {
                    if (!ImGui.TableSetColumnIndex(column + 1))
                        continue;
                    if (slots.TryGetValue(stages[column].Index, out var entry))
                    {
                        var size = 46 * scale;
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (ImGui.GetContentRegionAvail().X - size) / 2));
                        DrawIcon(entry, size, scale);
                    }
                    else
                        ImGui.TextDisabled("—");
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawMaterials(float scale)
    {
        var hide = Settings.HideCompletedMaterials;
        if (ImGui.Checkbox("隐藏已完成流程", ref hide))
        {
            Settings.HideCompletedMaterials = hide;
            Plugin.Config.Save();
        }
        if (!ImGui.BeginTable("Materials" + series, 6, CollectionTableFlags,
                new Vector2(0, MathF.Max(140 * scale, ImGui.GetContentRegionAvail().Y))))
            return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("阶段", ImGuiTableColumnFlags.WidthFixed, 140 * scale);
            ImGui.TableSetupColumn("材料", ImGuiTableColumnFlags.WidthFixed, 180 * scale);
            ImGui.TableSetupColumn("单把需求", ImGuiTableColumnFlags.WidthFixed, 90 * scale);
            ImGui.TableSetupColumn("总需求", ImGuiTableColumnFlags.WidthFixed, 74 * scale);
            ImGui.TableSetupColumn("持有", ImGuiTableColumnFlags.WidthFixed, 60 * scale);
            ImGui.TableSetupColumn("仍需", ImGuiTableColumnFlags.WidthFixed, 65 * scale);
            ImGui.TableHeadersRow();

            var rows = 0;
            foreach (var material in materials)
            {
                var stage = stages.FirstOrDefault(s => s.Index == material.Stage);
                if (stage == null || !matches.Any(e => e.Weapon!.Index == material.Stage &&
                                                     (material.Job == 0 || material.Job == e.Weapon.Job)))
                    continue;
                var remainingWeapons = CollectionPolicy.RemainingWeapons(section, material);
                if (hide && remainingWeapons == 0)
                    continue;
                var count = material.ItemId == 0 ? 0 : storage.Count(material.ItemId);
                var fixedAmount = int.TryParse(material.Amount, out var amount);
                var required = amount * remainingWeapons;
                if (material.Target != 0)
                {
                    var target = materials.FirstOrDefault(m => m.ItemId == material.Target && m.Stage == material.Stage);
                    if (target != null && int.TryParse(target.Amount, out var unit) && unit > 0)
                    {
                        var needed = unit * CollectionPolicy.RemainingWeapons(section, target);
                        required = Math.Max(0, needed - storage.Count(material.Target)) * amount / unit;
                    }
                }

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                var label = stage.Stage;
                if (material.Once)
                    label += "（一次性）";
                if (material.Job != 0)
                    label += $" · {catalog.Jobs.GetValueOrDefault(material.Job)}";
                Plugin.DrawWrapped(label);
                ImGui.TableSetColumnIndex(1);
                var name = material.Name;
                if (material.Target != 0)
                    name += $"（兑换{catalog.ItemName(material.Target)}）";
                Plugin.DrawWrapped(name);
                ImGui.TableSetColumnIndex(2);
                Plugin.DrawWrapped(material.Amount);
                ImGui.TableSetColumnIndex(3);
                ImGui.TextUnformatted(fixedAmount ? required.ToString() : remainingWeapons == 0 ? "0" : "—");
                ImGui.TableSetColumnIndex(4);
                ImGui.TextUnformatted(material.ItemId == 0 ? "—" : count.ToString());
                ImGui.TableSetColumnIndex(5);
                ImGui.TextUnformatted(fixedAmount && material.ItemId != 0 ? Math.Max(0, required - count).ToString() : "—");
                rows++;
            }
            if (rows == 0)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextDisabled("暂无材料需求");
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }
}
