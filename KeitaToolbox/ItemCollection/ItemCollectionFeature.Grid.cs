using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Textures;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Action = System.Action;

namespace KeitaToolbox;

internal sealed partial class ItemCollectionFeature
{
    private const int PageSize = 300;
    private int PageCount => Math.Max(1, (matches.Count + PageSize - 1) / PageSize);
    private CollectionEntry? pendingDetails;
    private CollectionEntry? pinned;

    private void DrawGrid(float scale)
    {
        var height = ImGui.GetContentRegionAvail().Y;
        if (PageCount > 1)
            height -= ImGui.GetFrameHeightWithSpacing();

        var child = ImGui.BeginChild("CollectionIcons", new Vector2(0, Math.Max(height, 82 * scale)), false);
        try
        {
            if (scrollToTop)
            {
                ImGui.SetScrollY(0);
                scrollToTop = false;
            }
            if (child)
            {
                var gap = ImGui.GetStyle().ItemSpacing;
                var width = ImGui.GetContentRegionAvail().X;
                var columns = Math.Max(1, (int)((width + gap.X) / (54 * scale + gap.X)));
                var size = MathF.Floor((width + gap.X) / columns - gap.X);
                var start = PageSize * page;
                var count = Math.Min(matches.Count - start, PageSize);
                var rows = (count + columns - 1) / columns;
                var top = ImGui.GetCursorPosY();
                var stride = size + gap.Y;
                var first = Math.Max(0, (int)(ImGui.GetScrollY() / stride) - 1);
                var end = Math.Min(rows, first + (int)Math.Ceiling(height / stride) + 3);
                for (var r = first; r < end; r++)
                {
                    ImGui.SetCursorPosY(top + r * stride);
                    for (var c = 0; c < columns && r * columns + c < count; c++)
                    {
                        if (c > 0)
                            ImGui.SameLine();
                        DrawIcon(matches[start + r * columns + c], size, scale);
                    }
                }
                if (end < rows)
                {
                    ImGui.SetCursorPosY(top + rows * stride - gap.Y - 1);
                    ImGui.Dummy(Vector2.One);
                }
            }
        }
        finally
        {
            ImGui.EndChild();
        }

        if (PageCount > 1)
            DrawPagination(scale);
    }

    private void DrawPagination(float scale)
    {
        var start = Math.Clamp(page - 2, 0, Math.Max(0, PageCount - 5));
        var width = 38 * scale;
        if (ImGui.Button("<", new Vector2(width, 0)))
            ChangePage(Math.Max(0, page - 1));
        for (var i = start; i < Math.Min(PageCount, start + 5); i++)
        {
            ImGui.SameLine();
            if (TabButton((i + 1).ToString(), i == page, width))
                ChangePage(i);
        }
        ImGui.SameLine();
        if (ImGui.Button(">", new Vector2(width, 0)))
            ChangePage(Math.Min(page + 1, PageCount - 1));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(60 * scale);
        var enter = ImGui.InputInt("##JumpTo", ref jumpTo, 0, 0, "%d", ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        ImGui.TextUnformatted($"/ {PageCount}");
        ImGui.SameLine();
        if (ImGui.Button("跳转") || enter)
            ChangePage(Math.Clamp(jumpTo, 1, PageCount) - 1);
    }

    private void DrawIcon(CollectionEntry entry, float size, float scale)
    {
        var pos = ImGui.GetCursorScreenPos();
        var end = pos + new Vector2(size);
        var draw = ImGui.GetWindowDrawList();
        var click = ImGui.InvisibleButton($"##Item{entry.Key}", new Vector2(size));
        if (!ImGui.IsItemVisible())
            return;

        var hovered = ImGui.IsItemHovered();
        var tint = entry.Status == CollectionStatus.Collected || hovered ? 0xffffffff : 0xff777777;
        draw.AddRectFilled(pos, end, ImGui.GetColorU32(ImGuiCol.FrameBg), 5 * scale);
        if (entry.Icon > 0 && Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(entry.Icon))
                .TryGetWrap(out var texture, out _) && texture != null)
        {
            draw.AddImage(texture.Handle, pos, end, Vector2.Zero, Vector2.One, tint);
        }
        else
        {
            var shortName = entry.Name[..Math.Min(entry.Name.Length, 2)];
            draw.AddText(pos + (new Vector2(size) - ImGui.CalcTextSize(shortName)) / 2,
                ImGui.GetColorU32(ImGuiCol.Text), shortName);
        }

        if (hovered)
            draw.AddRect(pos, end, ImGui.GetColorU32(Plugin.GetThemeAccentColor()), 5 * scale, ImDrawFlags.None, 2 * scale);
        if (Settings.Favorites.Contains(entry.Key))
            draw.AddText(pos + new Vector2(2 * scale), 0xff62dcff, "★");
        if (entry.Status == CollectionStatus.Pending)
            draw.AddText(end - new Vector2(13, 21) * scale, 0xffeeeeee, "?");
        if (!hovered)
            return;

        var right = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        if (ImGui.GetIO().KeyCtrl && entry.ItemId != 0)
        {
            if (right && CanTryOn(entry))
                TryOn(entry);
            else if (click)
                Plugin.Chat.Print(SeString.CreateItemLink(entry.ItemId, false));
        }
        else if (right || click && !UseUnlocked(entry))
            pendingDetails = entry;

        ImGui.BeginTooltip();
        try
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 390 * scale);
            try
            {
                DrawDetails(entry, scale, false);
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
        }
        finally
        {
            ImGui.EndTooltip();
        }
    }

    private static bool CanTryOn(CollectionEntry entry) =>
        entry.Kind is CollectionKind.Equipment or CollectionKind.Weapon && entry.Group != "套装";

    private static unsafe void TryOn(CollectionEntry entry) => AgentTryon.TryOn(0, entry.ItemId);

    private static unsafe bool UseUnlocked(CollectionEntry entry)
    {
        if (entry.Status != CollectionStatus.Collected)
            return false;
        if (entry.Kind is CollectionKind.Mount or CollectionKind.Minion)
        {
            var actions = ActionManager.Instance();
            return actions != null && actions->UseAction(
                entry.Kind == CollectionKind.Mount ? ActionType.Mount : ActionType.Companion, entry.Id);
        }
        if (entry.Kind != CollectionKind.Emote)
            return false;
        var agent = AgentEmote.Instance();
        if (agent == null || !agent->CanUseEmote((ushort)entry.Id))
            return false;
        agent->ExecuteEmote((ushort)entry.Id);
        return true;
    }

    private void DrawPinnedDetails(float scale)
    {
        if (pendingDetails != null)
        {
            pinned = pendingDetails;
            pendingDetails = null;
            ImGui.OpenPopup("CollectionInfo");
        }
        if (pinned == null)
            return;
        ImGui.SetNextWindowSizeConstraints(new Vector2(375 * scale, 0), new Vector2(480, 500) * scale);
        if (!ImGui.BeginPopup("CollectionInfo"))
        {
            pinned = null;
            return;
        }
        try
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 420 * scale);
            try
            {
                DrawDetails(pinned, scale, true);
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void DrawDetails(CollectionEntry entry, float scale, bool interactive)
    {
        var status = entry.Status switch
        {
            CollectionStatus.Collected => "已收录",
            CollectionStatus.Missing => "未收录",
            _ => "待同步",
        };
        var version = entry.Patch == 0 ? "" : $"  ·  {entry.Patch / 100m:0.0#} 版";
        if (entry.Icon != 0 && Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(entry.Icon))
                .TryGetWrap(out var icon, out _) && icon != null)
        {
            ImGui.Image(icon.Handle, new Vector2(46 * scale));
            ImGui.SameLine();
        }
        ImGui.BeginGroup();
        ImGui.TextColored(Plugin.GetThemeAccentColor(), entry.Name);
        ImGui.TextDisabled($"#{(entry.ItemId == 0 ? entry.Id : entry.ItemId)}  ·  {status}{version}");
        ImGui.EndGroup();

        if (entry.ItemName.Length != 0)
            ImGui.TextUnformatted(entry.ItemName);
        if (entry.Weapon is { } stage)
            ImGui.TextUnformatted($"{stage.Series}  ·  {stage.Stage}  ·  {catalog.Jobs.GetValueOrDefault(stage.Job)}");
        if (entry.Detail.Length != 0)
            ImGui.TextUnformatted(entry.Detail);
        if (entry.Kind is CollectionKind.Weapon or CollectionKind.Equipment or CollectionKind.Box)
            DescribeStorage(entry);
        if (interactive)
            DrawActions(entry);

        ImGui.Separator();
        ImGui.TextDisabled("获取途径");
        if (entry.Sources.Count == 0)
            ImGui.TextUnformatted("暂无获取途径记录。");
        var count = interactive ? entry.Sources.Count : Math.Min(entry.Sources.Count, 4);
        for (var i = 0; i < count; i++)
        {
            var source = entry.Sources[i];
            ImGui.TextUnformatted($"{source.Kind}　{source.Name}");
            if (interactive && source.Map != 0 && ImGui.SmallButton($"查看地图##Map{i}"))
            {
                var map = Plugin.Data.GetExcelSheet<Map>().GetRowOrDefault(source.Map);
                if (map is { } m && m.TerritoryType.RowId > 0)
                    Plugin.GameGui.OpenMapWithMapLink(new MapLinkPayload(m.TerritoryType.RowId, m.RowId, source.X, source.Y));
            }
        }
        if (!interactive)
        {
            if (count < entry.Sources.Count)
                ImGui.TextDisabled($"右键查看全部 {entry.Sources.Count} 条途径");
            if (entry.Status == CollectionStatus.Collected &&
                entry.Kind is CollectionKind.Mount or CollectionKind.Minion or CollectionKind.Emote)
                ImGui.TextDisabled("左键使用　右键固定详情");
        }
    }

    private void DescribeStorage(CollectionEntry entry)
    {
        var id = entry.ItemId;
        if (catalog.Sets.TryGetValue(id, out var pieces))
            ImGui.TextDisabled($"套装部件　{pieces.Count(i => i != 0 && storage.HasGear(i))} / {pieces.Count(i => i != 0)}");
        else if (storage.HasGear(id))
        {
            var place = storage.Saved.Dresser?.Contains(id) == true ? "投影台" :
                storage.Saved.Cabinet?.Contains(id) == true ? "收藏柜" : $"库存 ×{storage.Count(id)}";
            ImGui.TextDisabled(place);
        }
        else if (entry.Kind == CollectionKind.Weapon && entry.Status == CollectionStatus.Collected)
            ImGui.TextDisabled("根据成就、复制品或后续阶段确认");
    }

    private unsafe void DrawActions(CollectionEntry entry)
    {
        ImGui.Separator();
        var favorite = Settings.Favorites.Contains(entry.Key);
        if (ImGui.SmallButton(favorite ? "取消收藏" : "收藏"))
        {
            if (favorite)
                Settings.Favorites.Remove(entry.Key);
            else
                Settings.Favorites.Add(entry.Key);
            Plugin.Config.Save();
            refreshResults = true;
        }

        Button("复制名称", () => ImGui.SetClipboardText(entry.Name));
        Button("复制 ID", () => ImGui.SetClipboardText((entry.ItemId == 0 ? entry.Id : entry.ItemId).ToString()));
        if (entry.ItemId != 0)
        {
            if (CanTryOn(entry))
                Button("试穿", () => TryOn(entry));
            Button("搜索物品", () => ItemFinderModule.Instance()->SearchForItem(entry.ItemId, true));
            if (ImGui.SmallButton("查看 Garland 物品资料"))
                Util.OpenLink("https://garlandtools.cn/db/#item/" + entry.ItemId);
        }

        static void Button(string text, Action action)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(text))
                action();
        }
    }
}
