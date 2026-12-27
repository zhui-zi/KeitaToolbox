using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace KeitaToolbox;

internal sealed partial class CollectionCatalog
{
    private readonly ExcelModule excel;
    private readonly ExcelSheet<Item> items;
    private readonly Dictionary<uint, CollectionSource> emoteQuests = [];
    private readonly Dictionary<(CollectionKind, uint), uint> unlockItems = [];
    private readonly Dictionary<uint, CollectionEntry> byItem = [];
    private readonly Dictionary<uint, WeaponStage> weapons = [];

    public Dictionary<CollectionKind, List<CollectionEntry>> Entries { get; } = [];
    public Dictionary<string, List<CollectionEntry>> Boxes { get; } = [];
    public Dictionary<uint, uint> CabinetRows { get; } = [];
    public Dictionary<uint, uint[]> Sets { get; } = [];
    public Dictionary<uint, uint[]> Replicas { get; } = [];
    public Dictionary<uint, uint> Milestones { get; } = [];
    public List<WeaponMaterial> Materials { get; }
    public HashSet<uint> MaterialIds { get; }
    public HashSet<uint> GearIds { get; }
    public Dictionary<uint, string> Jobs { get; }
    public string? BeastError { get; private set; }

    public CollectionCatalog(ExcelModule excel, CancellationToken token)
    {
        this.excel = excel;
        items = Sheet<Item>();
        Jobs = Sheet<ClassJob>().Where(j => !j.Name.IsEmpty).ToDictionary(j => j.RowId, j => j.Name.ExtractText());
        foreach (var kind in Enum.GetValues<CollectionKind>())
            Entries[kind] = [];

        ReadRelations(token);
        AddClientSources(token);
        ReadWeapons();
        Materials = CollectionData.ReadMaterials(ItemName).ToList();
        MaterialIds = Materials.Select(x => x.ItemId).Concat(weapons.Values.Select(w => w.Token)).Where(x => x != 0).ToHashSet();
        ReadEquipmentSets();
        IndexItems(token);
        GearIds = Entries[CollectionKind.Equipment].Concat(Entries[CollectionKind.Weapon])
            .Select(e => e.ItemId).Concat(Replicas.Values.SelectMany(ids => ids)).ToHashSet();
        AddUnlocks();
        AddLogs(token);
        AddBoxes();

        foreach (var (kind, rows) in Entries)
            if (kind != CollectionKind.Weapon)
                rows.Sort((a, b) => b.Id.CompareTo(a.Id));

        // Retain only the source lists referenced by catalog entries.
        sources.Clear();
        sources.TrimExcess();
        byItem.Clear();
        byItem.TrimExcess();
    }

    public string ItemName(uint id) => items.GetRowOrDefault(id)?.Name.ExtractText() ?? "";

    private ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => excel.GetSheet<T>();

    private void ReadWeapons()
    {
        var seriesIndex = new Dictionary<string, int>();
        foreach (var row in CollectionData.Rows("WeaponStages"))
        {
            var stage = seriesIndex.GetValueOrDefault(row[0]);
            seriesIndex[row[0]] = stage + 1;
            foreach (var id in CollectionData.ExpandIds(row, 3))
            {
                if (items.GetRowOrDefault(id) is not { } item || item.Name.IsEmpty)
                    continue;
                var shield = item.EquipSlotCategory.RowId == 2;
                var job = shield ? 19u : item.ClassJobUse.RowId switch
                {
                    1 => 19u, 2 => 20u, 3 => 21u, 4 => 22u, 5 => 23u, 6 => 24u, 7 => 25u, 26 => 27u, 29 => 30u,
                    var other => other,
                };
                weapons.Add(id, new WeaponStage(row[0], row[1], stage, uint.Parse(row[2]), job, shield));
            }
        }
    }

    private void ReadEquipmentSets()
    {
        foreach (var row in Sheet<Cabinet>())
            if (row.Item.RowId != 0)
                CabinetRows.TryAdd(row.Item.RowId, row.RowId);

        foreach (var row in Sheet<MirageStoreSetItem>())
        {
            if (row.RowId == 0 || ItemName(row.RowId).Length == 0)
                continue;
            var parts = new[] { row.MainHand, row.OffHand, row.Head, row.Body, row.Hands, row.Legs, row.Feet,
                row.Earrings, row.Necklace, row.Bracelets, row.Ring };
            var ids = parts.Select(p => p.RowId).ToArray();
            if (ids.Any(id => id != 0))
                Sets[row.RowId] = ids;
        }
    }

    private void IndexItems(CancellationToken token)
    {
        foreach (var i in items)
        {
            token.ThrowIfCancellationRequested();
            if (i.RowId == 0 || i.Name.IsEmpty || i.Icon == 0)
                continue;

            if (weapons.TryGetValue(i.RowId, out var weapon))
            {
                AddGear(i, weapon);
                continue;
            }

            if ((i.EquipSlotCategory.RowId is > 0 and not 17 && (i.IsGlamorous || CabinetRows.ContainsKey(i.RowId))) ||
                Sets.ContainsKey(i.RowId))
                AddGear(i, null);

            if (i.ItemAction.RowId == 0 || i.ItemAction.ValueNullable is not { } action)
                continue;
            var value = (uint)action.Data[0];
            var extra = i.AdditionalData.RowId;
            switch (action.Action.RowId)
            {
                case 853: Link(CollectionKind.Minion, value); break;
                case 1013: Link(CollectionKind.Barding, value); break;
                case 1322: Link(CollectionKind.Mount, value); break;
                case 20086: Link(CollectionKind.Ornament, value); break;
                case 3357: Link(CollectionKind.Card, extra); break;
                case 25183: Link(CollectionKind.Music, extra); break;
                case 37312:
                    if (Sheet<Glasses>().GetRowOrDefault(extra) is { } glasses)
                        Link(CollectionKind.Glasses, glasses.Style.RowId);
                    break;
                case 2633:
                    switch (action.Data[1])
                    {
                        case 4659: AddItem(CollectionKind.Hair, i); break;
                        case 1306 or 1307: AddItem(CollectionKind.Map, i); break;
                        case 9390: AddItem(CollectionKind.FacePaint, i); break;
                        case 10900: AddItem(CollectionKind.Mahjong, i); break;
                        case 9949: AddItem(CollectionKind.Landmark, i); break;
                        case 5854: AddItem(CollectionKind.Portrait, i); break;
                        default: Link(CollectionKind.Emote, value); break;
                    }
                    break;
                case 29459: AddItem(CollectionKind.Portrait, i); break;
                case 2136: AddItem(CollectionKind.RecipeBook, i); break;
                case 4107: AddItem(CollectionKind.Folklore, i); break;
                case 19743: AddItem(CollectionKind.FieldNote, i); break;
                case 43141: AddItem(CollectionKind.Survey, i); break;
                case 43142: AddItem(CollectionKind.Shard, i); break;
            }

            void Link(CollectionKind kind, uint key) => unlockItems.TryAdd((kind, key), i.RowId);
        }
    }

    private void AddGear(Item i, WeaponStage? weapon)
    {
        if (Sets.TryGetValue(i.RowId, out var members))
        {
            AddSource(sources, i.RowId, new("套装", "收集全部部件后可在投影台存为套装"));
            foreach (var part in members)
                if (sources.TryGetValue(part, out var origins))
                    foreach (var origin in origins)
                        AddSource(sources, i.RowId, origin);
        }
        if (!sources.ContainsKey(i.RowId))
        {
            if (weapon?.Series == "古武")
                AddSource(sources, i.RowId, new("任务", "复苏的上古武器及后续强化任务"));
            if (weapon?.Series == "宇宙")
                AddSource(sources, i.RowId, new("宇宙探索", "完成宇宙任务并提交研究数据，强化宇宙工具"));
        }
        var group = weapon?.Series ?? (Sets.ContainsKey(i.RowId) ? "套装" : i.ItemUICategory.Value.Name.ExtractText());
        var detail = Sets.TryGetValue(i.RowId, out var parts)
            ? string.Join("、", parts.Where(id => id != 0).Select(ItemName))
            : $"品级 {i.LevelItem.RowId}  ·  {i.ClassJobCategory.Value.Name.ExtractText()}";
        AddItem(weapon == null ? CollectionKind.Equipment : CollectionKind.Weapon, i, detail, group, weapon);
    }

    private void AddItem(CollectionKind kind, Item item, string detail = "", string group = "", WeaponStage? weapon = null)
        => Add(kind, item.RowId, item.Name.ExtractText(), item.Icon, item.RowId, detail, group, weapon);

    private CollectionEntry Add(CollectionKind kind, uint id, string name, uint icon, uint itemId = 0,
        string detail = "", string group = "", WeaponStage? weapon = null, List<CollectionSource>? origin = null)
    {
        var item = itemId == 0 ? null : items.GetRowOrDefault(itemId);
        var itemName = item?.Name.ExtractText() ?? "";
        if (kind == CollectionKind.Portrait && name.Contains("赛季"))
            AddSource(sources, itemId, new("PvP", "水晶冲突赛季排名或段位奖励"));
        var entry = new CollectionEntry(kind, id, itemId, icon > 0 ? icon : item?.Icon ?? 0, name)
        {
            ItemName = itemName == name ? "" : itemName,
            Detail = detail,
            Group = group,
            Tradable = item.HasValue ? !item.Value.IsUntradable : null,
            CanStore = item?.IsGlamorous == true || Sets.ContainsKey(itemId),
            CabinetRow = CabinetRows.TryGetValue(itemId, out var row) ? row : null,
            Patch = patches.GetValueOrDefault(itemId),
            Sources = origin ?? sources.GetValueOrDefault(itemId) ?? [],
            Weapon = weapon,
        };
        Entries[kind].Add(entry);
        if (itemId != 0 && kind is not (CollectionKind.Crafting or CollectionKind.Gathering or CollectionKind.Fishing))
            byItem.TryAdd(itemId, entry);
        return entry;
    }

    private void AddUnlocks()
    {
        foreach (var row in Sheet<Mount>())
            if (row.Icon != 0 && !row.Singular.IsEmpty)
                Unlock(CollectionKind.Mount, row.RowId, row.Singular.ExtractText(), row.Icon);
        foreach (var row in Sheet<Companion>())
            if (row.Icon != 0 && !row.Singular.IsEmpty)
                Unlock(CollectionKind.Minion, row.RowId, row.Singular.ExtractText(), row.Icon);
        foreach (var row in Sheet<BuddyEquip>())
            if (row.Order != 0 && !row.Name.IsEmpty)
                Unlock(CollectionKind.Barding, row.RowId, row.Name.ExtractText(), row.IconBody != 0 ? row.IconBody : row.IconHead);
        foreach (var row in Sheet<Ornament>())
            if (row.Icon != 0 && !row.Singular.IsEmpty)
                Unlock(CollectionKind.Ornament, row.RowId, row.Singular.ExtractText(), row.Icon);
        foreach (var row in Sheet<GlassesStyle>())
            if (row.Icon > 0 && !row.Name.IsEmpty && !row.Name.ExtractText().StartsWith('●'))
                Unlock(CollectionKind.Glasses, row.RowId, row.Name.ExtractText(), (uint)row.Icon);
        foreach (var row in Sheet<TripleTriadCard>())
            if (row.RowId != 0 && !row.Name.IsEmpty)
            {
                var stats = Sheet<TripleTriadCardResident>().GetRowOrDefault(row.RowId);
                var detail = stats is { } card ? $"★{card.TripleTriadCardRarity.RowId}  ↑{card.Top}  →{card.Right}  ↓{card.Bottom}  ←{card.Left}" : "";
                Unlock(CollectionKind.Card, row.RowId, row.Name.ExtractText(), 87000 + row.RowId, detail);
            }
        foreach (var row in Sheet<Orchestrion>())
            if (!row.Name.IsEmpty)
            {
                var group = Sheet<OrchestrionUiparam>().GetRowOrDefault(row.RowId)?.OrchestrionCategory.ValueNullable?.Name.ExtractText();
                var entry = Unlock(CollectionKind.Music, row.RowId, row.Name.ExtractText(), 0, group: group ?? "");
                if (!row.Description.IsEmpty)
                    entry.Sources.Insert(0, new("乐谱信息", row.Description.ExtractText()));
            }
        foreach (var row in Sheet<Emote>())
            if (row.UnlockLink > 0 && row.Icon > 0 && !row.Name.IsEmpty)
            {
                var item = unlockItems.GetValueOrDefault((CollectionKind.Emote, row.UnlockLink));
                var entry = Add(CollectionKind.Emote, row.RowId, row.Name.ExtractText(), row.Icon, item,
                    row.TextCommand.ValueNullable?.Command.ExtractText() ?? "");
                if (emoteQuests.TryGetValue(row.RowId, out var quest) && !entry.Sources.Contains(quest))
                    entry.Sources.Add(quest);
            }

        CollectionEntry Unlock(CollectionKind kind, uint id, string name, uint icon, string detail = "", string group = "")
            => Add(kind, id, name, icon, unlockItems.GetValueOrDefault((kind, id)), detail, group);
    }

    private void AddBoxes()
    {
        var all = new Dictionary<uint, CollectionEntry>();
        foreach (var (boxId, rewards) in boxItems)
        {
            var name = ItemName(boxId);
            if (name.Length == 0)
                continue;
            var contents = new List<CollectionEntry>();
            foreach (var id in rewards)
            {
                if (byItem.TryGetValue(id, out var entry))
                    contents.Add(entry);
                else if (items.GetRowOrDefault(id) is { } item && !item.Name.IsEmpty)
                {
                    contents.Add(Add(CollectionKind.Box, id, item.Name.ExtractText(), item.Icon, id));
                }
            }

            if (contents.Count > 0)
                Boxes[name] = contents.OrderByDescending(e => e.ItemId).ToList();
            foreach (var reward in contents)
                all.TryAdd(reward.ItemId, reward);
        }
        Boxes["全部"] = all.Values.OrderByDescending(e => e.ItemId).ToList();
        MaterialIds.UnionWith(Entries[CollectionKind.Box].Select(e => e.ItemId));
    }
}
