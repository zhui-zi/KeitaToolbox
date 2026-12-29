using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace KeitaToolbox;

internal sealed partial class ItemCollectionFeature
{
    private static readonly (CollectionKind Kind, string Label)[] MainTabs =
    [
        (CollectionKind.Weapon, "特殊武器"), (CollectionKind.Equipment, "装备"),
        (CollectionKind.Mount, "坐骑"), (CollectionKind.Minion, "宠物"),
        (CollectionKind.Music, "乐谱"), (CollectionKind.Hair, "发型"),
        (CollectionKind.Card, "幻卡"), (CollectionKind.Emote, "表情"),
        (CollectionKind.Barding, "陆行鸟装甲"), (CollectionKind.Portrait, "肖像教材"),
        (CollectionKind.Ornament, "时尚配饰"), (CollectionKind.Glasses, "眼镜"),
        (CollectionKind.Box, "盲盒"), (CollectionKind.Map, "其他"),
    ];

    private static readonly (CollectionKind Kind, string Label)[] OtherTabs =
    [
        (CollectionKind.Map, "详细地图"), (CollectionKind.BlueSpell, "青魔法书"),
        (CollectionKind.Beast, "魔兽图鉴"), (CollectionKind.Sightseeing, "探索笔记"),
        (CollectionKind.Crafting, "制作笔记"), (CollectionKind.Gathering, "采集笔记"),
        (CollectionKind.Fishing, "鱼类图鉴"), (CollectionKind.RecipeBook, "秘籍"),
        (CollectionKind.Folklore, "传承录"), (CollectionKind.FacePaint, "面妆"),
        (CollectionKind.Mahjong, "方城金句集"), (CollectionKind.Landmark, "无人岛地标许可"),
        (CollectionKind.FieldNote, "战果记录"), (CollectionKind.Survey, "调查记录"),
        (CollectionKind.Shard, "灵魂碎晶"),
    ];

    private readonly List<CollectionEntry> matches = [];
    private IReadOnlyList<CollectionEntry> section = [];
    private string[] sourceOptions = [];
    private string[] groups = [];
    private int[] expansions = [];
    private bool sectionChanged = true;
    private bool scrollToTop;
    private CollectionProgress progress;
    private int page;
    private int jumpTo = 1;
    private bool showMaterials;
    private string lastSeries = "";

    private void DrawCollection(float scale)
    {
        ImGui.PushID("KtbCollection");
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 6f) * scale);
        try
        {
            DrawCategories(scale);
            PrepareSection();
            DrawSearch(scale);
            if (refreshResults)
                Filter();
            DrawProgress(scale);

            if (sectionChanged)
                return;
            if (selected == CollectionKind.Weapon)
                DrawWeapons(scale);
            else if (matches.Count == 0)
                DrawEmpty();
            else
                DrawGrid(scale);
            DrawPinnedDetails(scale);
        }
        finally
        {
            ImGui.PopStyleVar();
            ImGui.PopID();
        }
    }

    private void DrawCategories(float scale)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(3 * scale, 5 * scale));
        try
        {
            var width = ImGui.GetContentRegionAvail().X;
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var active = selected >= CollectionKind.Map ? CollectionKind.Map : selected;
            for (var start = 0; start < MainTabs.Length; start += 7)
            {
                var textWidth = 0f;
                for (var i = start; i < start + 7; i++)
                    textWidth += ImGui.CalcTextSize(MainTabs[i].Label).X;
                var padding = MathF.Floor((width - 6 * gap - textWidth) / 7);
                for (var i = start; i < start + 7; i++)
                {
                    if (i != start)
                        ImGui.SameLine();
                    var (kind, label) = MainTabs[i];
                    if (TabButton(label, active == kind, ImGui.CalcTextSize(label).X + padding) && active != kind)
                    {
                        selected = kind;
                        ResetFilters();
                    }
                }
            }
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    private static bool TabButton(string label, bool selected, float width)
    {
        var accent = PluginUi.AccentColor;
        var bg = selected
            ? accent with { W = PluginUi.IsLightTheme ? 0.24f : 0.32f }
            : PluginUi.PrimaryTextColor with { W = PluginUi.IsLightTheme ? 0.06f : 0.055f };
        ImGui.PushStyleColor(ImGuiCol.Button, bg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, accent with { W = 0.28f });
        if (selected)
            ImGui.PushStyleColor(ImGuiCol.Text, PluginUi.IsLightTheme ? accent : Vector4.One);
        var pressed = ImGui.Button(label, new Vector2(width, 0));
        if (selected)
        {
            var start = ImGui.GetItemRectMin();
            var end = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddRectFilled(
                new Vector2(start.X + 6f * PluginUi.Scale, end.Y - 2f * PluginUi.Scale),
                new Vector2(end.X - 6f * PluginUi.Scale, end.Y),
                ImGui.GetColorU32(accent),
                2f);
        }
        ImGui.PopStyleColor(selected ? 3 : 2);
        return pressed;
    }

    private void PrepareSection()
    {
        if (!sectionChanged)
            return;
        var entries = catalog.Entries[selected];
        section = selected switch
        {
            CollectionKind.Weapon => entries.Where(e => e.Group == series).ToArray(),
            CollectionKind.Box => catalog.Boxes[box],
            _ => entries,
        };

        sourceOptions = section.SelectMany(r => r.Sources).Select(s => s.Kind).Distinct().Order().ToArray();
        groups = section.Select(e => e.Group).Where(g => g.Length != 0).Distinct().Order().ToArray();
        expansions = section.Select(e => e.Patch / 100).Where(p => p > 0).Distinct().OrderDescending().ToArray();
        sectionChanged = false;
        refreshResults = true;
    }

    private void ResetFilters()
    {
        query = new CollectionQuery();
        showMaterials = false;
        sectionChanged = true;
        pendingDetails = null;
        ChangePage(0);
    }

    private void ChangePage(int index)
    {
        page = index;
        jumpTo = index + 1;
        scrollToTop = true;
    }

    private void ChangeFilter()
    {
        refreshResults = true;
        ChangePage(0);
    }

    private void Filter()
    {
        matches.Clear();
        progress = CollectionProgress.Count(section);
        foreach (var entry in section)
            if (query.Matches(entry, Settings.Favorites))
                matches.Add(entry);

        if (page >= PageCount)
            ChangePage(PageCount - 1);
        refreshResults = false;
        weaponRows = null;
    }

    private void DrawSearch(float scale)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var button = MathF.Max(66 * scale, ImGui.CalcTextSize("未收录").X + 20 * scale);
        ImGui.SetNextItemWidth(MathF.Max(80 * scale, width - (button + gap) * 4));
        if (ImGui.InputTextWithHint("##Search", "搜索物品名称或 ID…", ref query.Search, 128))
            ChangeFilter();
        StateButton("全部", CollectionFilter.All);
        StateButton("已收录", CollectionFilter.Collected);
        StateButton("未收录", CollectionFilter.Missing);
        ImGui.SameLine();
        if (TabButton("筛选", query.HasFilters, button))
            ImGui.OpenPopup("Filters");
        if (ImGui.BeginPopup("Filters"))
        {
            try
            {
                DrawFilters(scale);
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        void StateButton(string label, CollectionFilter state)
        {
            ImGui.SameLine();
            if (!TabButton(label, query.State == state, button))
                return;
            query.State = state;
            ChangeFilter();
        }
    }

    private void DrawFilters(float scale)
    {
        ImGui.PushItemWidth(180 * scale);
        try
        {
            if (ImGui.Checkbox("仅收藏", ref query.FavoritesOnly))
                ChangeFilter();
            if (groups.Length > 1 && selected is not (CollectionKind.Weapon or CollectionKind.Box))
                Pick("分类", groups, ref query.Group);
            if (sourceOptions.Length > 0)
                Pick("获取途径", sourceOptions, ref query.Source);
            if (expansions.Length > 0)
            {
                var expansion = query.Expansion == 0 ? "" : $"{query.Expansion}.x";
                if (Pick("版本", expansions.Select(i => $"{i}.x"), ref expansion))
                    query.Expansion = expansion.Length == 0 ? 0 : int.Parse(expansion.Split('.')[0]);
            }
            if (section.Any(e => e.Tradable.HasValue))
            {
                var mode = query.Tradable switch { true => "可交易", false => "不可交易", _ => "" };
                if (Pick("交易", ["可交易", "不可交易"], ref mode))
                    query.Tradable = mode switch { "可交易" => true, "不可交易" => false, _ => null };
            }
            if (selected is CollectionKind.Equipment or CollectionKind.Weapon)
            {
                var mode = query.Storage switch
                {
                    StorageFilter.Cabinet => "收藏柜", StorageFilter.Dresser => "投影台", _ => "",
                };
                if (Pick("可存放", ["收藏柜", "投影台"], ref mode))
                    query.Storage = mode switch
                    {
                        "收藏柜" => StorageFilter.Cabinet, "投影台" => StorageFilter.Dresser, _ => StorageFilter.All,
                    };
            }
            if (ImGui.Button("重置筛选"))
            {
                query = new CollectionQuery();
                ChangeFilter();
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.PopItemWidth();
        }
    }

    private bool Pick(string label, IEnumerable<string> choices, ref string value)
    {
        if (!ImGui.BeginCombo(label, value.Length == 0 ? "全部" : value, ImGuiComboFlags.HeightLarge))
            return false;
        try
        {
            foreach (var option in choices.Prepend(""))
            {
                if (!ImGui.Selectable(option.Length == 0 ? "全部" : option, option == value))
                    continue;
                value = option;
                ChangeFilter();
                return true;
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
        return false;
    }

    private void DrawProgress(float scale)
    {
        var grouped = selected >= CollectionKind.Map || selected is CollectionKind.Box or CollectionKind.Weapon;
        var title = selected >= CollectionKind.Map
            ? OtherTabs.First(t => t.Kind == selected).Label
            : MainTabs.First(t => t.Kind == selected).Label;
        var status = progress.Pending > 0 ? $"待同步 {progress.Pending}" : $"还差 {progress.Missing} 项";
        var summary = $"{title}   {progress.Collected} / {progress.Total}    {status}";
        if (matches.Count != section.Count)
            summary += $"    匹配 {matches.Count} 项";

        var width = ImGui.GetContentRegionAvail().X;
        var selectorWidth = MathF.Min(width * .33f, 220 * scale);
        var barWidth = MathF.Max(100 * scale, width - (grouped ? selectorWidth : 0) - 52 * scale);
        ImGui.BeginGroup();
        ImGui.TextUnformatted(summary);
        ImGui.ProgressBar(progress.Fraction, new Vector2(barWidth, 6 * scale), "");
        ImGui.EndGroup();

        if (grouped)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(selectorWidth);
            DrawSectionPicker();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("重置"))
        {
            query = new CollectionQuery();
            ChangeFilter();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("清空搜索与筛选条件");
        if (selected is CollectionKind.Weapon or CollectionKind.Equipment or CollectionKind.Box)
        {
            var saved = storage.Saved;
            var places = $"背包与兵装库{(saved.Dresser != null ? "、投影台" : "")}{(saved.Cabinet != null ? "、收藏柜" : "")}";
            if (saved.Inventories.ContainsKey(1))
                places += "、鞍囊";
            var count = saved.Inventories.Keys.Count(k => k > 2);
            if (count != 0)
                places += $"、{count} 名雇员";
            Plugin.DrawDisabledWrapped($"库存范围　{places}（含上次读取的记录）");
        }
        else if (progress.Pending != 0)
        {
            var hint = selected switch
            {
                CollectionKind.Shard => "进入新月岛后同步灵魂碎晶。",
                CollectionKind.FieldNote => "在游戏内打开战果记录后同步。",
                CollectionKind.Beast => "在游戏内打开魔兽图鉴后同步。",
                _ => "",
            };
            if (hint.Length != 0)
                Plugin.DrawDisabledWrapped(hint);
        }
    }

    private void DrawSectionPicker()
    {
        var label = selected switch
        {
            CollectionKind.Weapon => series,
            CollectionKind.Box => box,
            _ => OtherTabs.First(t => t.Kind == selected).Label,
        };
        if (!ImGui.BeginCombo("##CollectionSection", label, ImGuiComboFlags.HeightLargest))
            return;
        try
        {
            switch (selected)
            {
                case CollectionKind.Weapon:
                    foreach (var group in catalog.Entries[CollectionKind.Weapon].GroupBy(e => e.Group))
                        if (Option(group.Key, group))
                            series = group.Key;
                    break;
                case CollectionKind.Box:
                    if (Option("全部", catalog.Boxes["全部"]))
                        box = "全部";
                    foreach (var (name, entries) in catalog.Boxes)
                        if (name != "全部" && Option(name, entries))
                            box = name;
                    break;
                default:
                    foreach (var (kind, name) in OtherTabs)
                        if (Option(name, catalog.Entries[kind]))
                            selected = kind;
                    break;
            }
        }
        finally
        {
            ImGui.EndCombo();
        }

        bool Option(string name, IEnumerable<CollectionEntry> entries)
        {
            var p = CollectionProgress.Count(entries);
            var amount = p.Pending == p.Total && p.Total > 0 ? "?" : p.Collected.ToString();
            if (!ImGui.Selectable($"{name}  ({amount}/{p.Total})", name == label))
                return false;
            ResetFilters();
            return true;
        }
    }

    private void DrawEmpty()
    {
        Plugin.DrawDisabledWrapped(selected == CollectionKind.Beast && catalog.BeastError != null
            ? "当前版本的魔兽图鉴数据不可用。"
            : "没有符合条件的物品。");
    }
}
