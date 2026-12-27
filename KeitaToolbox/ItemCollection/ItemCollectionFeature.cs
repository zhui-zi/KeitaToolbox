using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using PlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace KeitaToolbox;

internal sealed partial class ItemCollectionFeature : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly Queue<CollectionKind> remaining = new();
    private Task<CollectionCatalog>? loading;
    private CollectionCatalog catalog = null!;
    private ItemCollectionStorage storage = null!;
    private static ItemCollectionSettings Settings => Plugin.Config.ItemCollection;

    private long lastDraw;
    private long nextScan;
    private long nextStorage;
    private int cursor;
    private bool failed;
    private bool refreshResults = true;
    private CollectionKind selected = CollectionKind.Weapon;
    private string series = "";
    private string box = "";
    private CollectionQuery query = new();

    public void Dispose()
    {
        Plugin.Framework.Update -= Update;
        cancellation.Cancel();
        cancellation.Dispose();
    }

    public void Draw(float scale)
    {
        if (loading == null)
        {
            var excel = Plugin.Data.Excel;
            var token = cancellation.Token;
            loading = Task.Run(() => new CollectionCatalog(excel, token), token);
        }
        if (!loading.IsCompleted)
        {
            Plugin.DrawDisabledWrapped("正在读取物品与收录资料……");
            return;
        }
        if (!loading.IsCompletedSuccessfully)
        {
            if (!failed)
                Plugin.Log.Error(loading.Exception!, "Failed to build the item collection catalog.");
            failed = true;
            Plugin.DrawDisabledWrapped("无法读取物品资料，请检查 Dalamud 日志。");
            if (ImGui.Button("重新读取"))
            {
                loading = null;
                failed = false;
            }
            return;
        }
        if (catalog == null)
        {
            catalog = loading.Result;
            storage = new ItemCollectionStorage(catalog);
            series = catalog.Entries[CollectionKind.Weapon].FirstOrDefault()?.Weapon?.Series ?? "";
            box = "全部";
            if (catalog.BeastError != null)
                Plugin.Log.Warning("Cannot load XBMPet: {Error}", catalog.BeastError);
            Plugin.Framework.Update += Update;
        }

        var now = Environment.TickCount64;
        if (now - lastDraw > 500)
            RestartScan();
        lastDraw = now;
        if (failed)
        {
            Plugin.DrawDisabledWrapped("无法同步收录状态，请检查 Dalamud 日志。");
            if (ImGui.Button("重新同步"))
            {
                failed = false;
                RestartScan();
            }
            return;
        }
        if (storage.Character == 0 || !Plugin.ClientState.IsLoggedIn)
        {
            Plugin.DrawDisabledWrapped("等待角色数据……");
            return;
        }
        DrawCollection(scale);
    }

    private void RestartScan()
    {
        remaining.Clear();
        cursor = 0;
        nextScan = 0;
        nextStorage = 0;
        refreshResults = true;
    }

    private unsafe void Update(IFramework _)
    {
        if (failed)
            return;
        try
        {
            var player = Plugin.ClientState.IsLoggedIn ? PlayerState.Instance() : null;
            var id = player != null && player->IsLoaded ? player->ContentId : 0;
            if (id != storage.Character)
            {
                storage.SwitchCharacter(id);
                RestartScan();
                ResetFilters();
            }
            if (id == 0 || Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51])
                return;

            var now = Environment.TickCount64;
            var visible = now - lastDraw < 500;
            if (now >= nextStorage)
            {
                storage.Refresh(visible && selected == CollectionKind.Weapon);
                nextStorage = now + (visible ? 4000 : 10000);
            }
            if (!visible)
                return;

            if (remaining.Count == 0)
            {
                if (now < nextScan)
                    return;
                remaining.Enqueue(selected);
                foreach (var kind in catalog.Entries.Keys)
                    if (kind != selected)
                        remaining.Enqueue(kind);
            }

            // Only the framework thread reads character data. Keep a bounded slice per frame.
            var start = Stopwatch.GetTimestamp();
            while (remaining.TryPeek(out var kind))
            {
                var rows = catalog.Entries[kind];
                while (cursor < rows.Count)
                {
                    var row = rows[cursor++];
                    var state = ReadStatus(row, player);
                    if (state != row.Status)
                    {
                        row.Status = state;
                        if (kind == selected || selected == CollectionKind.Box)
                            refreshResults = true;
                    }
                    if ((cursor & 63) == 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 1)
                        return;
                }
                if (kind == CollectionKind.Weapon && Settings.IncludeEarlierStages)
                {
                    CollectionPolicy.ApplyEarlierStages(rows);
                    if (selected is CollectionKind.Weapon or CollectionKind.Box)
                        refreshResults = true;
                }
                cursor = 0;
                remaining.Dequeue();
            }
            nextScan = now + 3000;
        }
        catch (Exception ex)
        {
            failed = true;
            Plugin.Log.Error(ex, "Failed to read character collections.");
        }
    }

    private unsafe CollectionStatus ReadStatus(CollectionEntry entry, PlayerState* player)
    {
        var id = entry.Id;
        var unlock = Plugin.UnlockState;
        var data = Plugin.Data;
        bool? acquired = entry.Kind switch
        {
            CollectionKind.Weapon => storage.BagsLoaded ? storage.HasWeapon(id) : null,
            CollectionKind.Equipment when !storage.BagsLoaded => null,
            CollectionKind.Equipment when catalog.Sets.TryGetValue(id, out var parts)
                => CollectionPolicy.HasCompleteSet(parts, storage.HasGear),
            CollectionKind.Equipment => storage.HasGear(id),
            CollectionKind.Mount => unlock.IsMountUnlocked(data.GetExcelSheet<Mount>().GetRow(id)),
            CollectionKind.Minion => unlock.IsCompanionUnlocked(data.GetExcelSheet<Companion>().GetRow(id)),
            CollectionKind.Music => unlock.IsOrchestrionUnlocked(data.GetExcelSheet<Orchestrion>().GetRow(id)),
            CollectionKind.Card => unlock.IsTripleTriadCardUnlocked(data.GetExcelSheet<TripleTriadCard>().GetRow(id)),
            CollectionKind.Emote => unlock.IsEmoteUnlocked(data.GetExcelSheet<Emote>().GetRow(id)),
            CollectionKind.Barding => unlock.IsBuddyEquipUnlocked(data.GetExcelSheet<BuddyEquip>().GetRow(id)),
            CollectionKind.Ornament => unlock.IsOrnamentUnlocked(data.GetExcelSheet<Ornament>().GetRow(id)),
            CollectionKind.Glasses => unlock.IsGlassesStyleUnlocked(data.GetExcelSheet<GlassesStyle>().GetRow(id)),
            CollectionKind.BlueSpell => unlock.IsAozActionUnlocked(data.GetExcelSheet<AozAction>().GetRow(id)),
            CollectionKind.Sightseeing => unlock.IsAdventureComplete(data.GetExcelSheet<Adventure>().GetRow(id)),
            CollectionKind.Crafting => QuestManager.IsRecipeComplete(id),
            CollectionKind.Gathering => QuestManager.IsGatheringItemGathered((ushort)id),
            CollectionKind.Fishing => id >= 20000 ? player->IsSpearfishCaught(id) : player->IsFishCaught(id),
            CollectionKind.Beast => storage.Saved.Beasts?.Contains(id),
            CollectionKind.Shard => storage.Saved.Shards?.Contains(id),
            CollectionKind.FieldNote => storage.Saved.FieldNotes?.Contains(id),
            CollectionKind.Box => storage.BagsLoaded ? storage.Count(id) > 0 : null,
            _ => unlock.IsItemUnlocked(data.GetExcelSheet<Item>().GetRow(entry.ItemId)),
        };
        return acquired switch
        {
            true => CollectionStatus.Collected,
            false => CollectionStatus.Missing,
            null => CollectionStatus.Pending,
        };
    }
}
