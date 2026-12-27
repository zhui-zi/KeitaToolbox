using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace KeitaToolbox;

internal sealed partial class CollectionCatalog
{
    private void AddLogs(CancellationToken token)
    {
        AddSpells();
        AddBeasts();
        AddSightseeing();
        // Higher row ranges are special deliveries, collectables or mission recipes without a first-time flag.
        foreach (var recipe in Sheet<Recipe>())
        {
            token.ThrowIfCancellationRequested();
            if (recipe.RowId is 0 or >= 30000 || recipe.ItemResult.RowId == 0 ||
                recipe.ItemResult.ValueNullable is not { } result || result.Name.IsEmpty)
                continue;
            var job = recipe.CraftType.Value.Name.ExtractText();
            var level = recipe.RecipeLevelTable.Value.ClassJobLevel;
            Add(CollectionKind.Crafting, recipe.RowId, result.Name.ExtractText(), result.Icon, result.RowId,
                $"{job} Lv.{level}", job);
        }

        AddGathering(token);
        AddFish();
    }

    private void AddSpells()
    {
        foreach (var row in Sheet<AozAction>())
        {
            if (row.RowId == 0 || row.Action.ValueNullable is not { } action || action.Name.IsEmpty ||
                Sheet<AozActionTransient>().GetRowOrDefault(row.RowId) is not { } info)
                continue;
            var locations = spellSources.GetValueOrDefault(action.RowId) ?? [];
            var requirement = action.RowId switch
            {
                11411 => "学会 5 种青魔法",
                11406 or 11417 => "学会 10 种青魔法",
                11409 => "学会 20 种青魔法",
                18316 => "学会 50 种青魔法",
                23280 or 23285 => "学会 100 种青魔法",
                34575 => "学会 120 种青魔法",
                11415 => "完成 10 种假面狂欢关卡",
                11416 => "完成 20 种假面狂欢关卡",
                18317 => "完成 30 种假面狂欢关卡",
                23272 => "青魔法师达到 70 级",
                34567 => "青魔法师达到 80 级",
                _ => "",
            };
            if (requirement.Length != 0)
                locations.Insert(0, new("天青图腾", $"{requirement}后找乌尔达哈来生回廊的异男子嘎希迦领取"));
            if (locations.Count == 0)
            {
                if (info.Location.TryGetValue<ContentFinderCondition>(out var duty))
                    locations.Add(new("副本", duty.Name.ExtractText()));
                else if (info.Location.TryGetValue<PlaceName>(out var place))
                    locations.Add(new("野外", place.Name.ExtractText()));
                else if (info.Number == 1)
                    locations.Add(new("职业", "青魔法师初始技能"));
            }
            Add(CollectionKind.BlueSpell, row.RowId, action.Name.ExtractText(), info.Icon,
                detail: $"No. {info.Number}  ·  ★{row.Rank}", origin: locations);
        }
    }

    private void AddBeasts()
    {
        // The CN XBMPet sheet has additional stat columns not yet represented by the generated row type.
        try
        {
            var rows = excel.GetSheet<RawRow>(name: "XBMPet");
            foreach (var row in rows)
            {
                if (row.RowId == 0)
                    continue;
                if (row.Columns.Count < 9 || row.ReadColumn(8) is not Lumina.Text.ReadOnly.ReadOnlySeString)
                    throw new InvalidOperationException("Unexpected XBMPet column layout.");

                var petId = Convert.ToUInt32(row.ReadColumn(0));
                var icon = Convert.ToUInt32(row.ReadColumn(4));
                var location = Convert.ToUInt32(row.ReadColumn(7));
                if (icon == 0 || Sheet<Pet>().GetRowOrDefault(petId) is not { } pet || pet.Name.IsEmpty)
                    continue;
                var place = Sheet<PlaceName>().GetRowOrDefault(location)?.Name.ExtractText();
                var source = string.IsNullOrEmpty(place) ? "驯兽师职业任务" : place;
                Add(CollectionKind.Beast, row.RowId, pet.Name.ExtractText(), icon,
                    detail: row.ReadStringColumn(8).ExtractText(), origin: [new("栖息地", source)]);
            }
        }
        catch (Exception ex)
        {
            Entries[CollectionKind.Beast].Clear();
            BeastError = ex.Message;
        }
    }

    private void AddSightseeing()
    {
        foreach (var row in Sheet<Adventure>())
        {
            if (row.Name.IsEmpty || row.RowId < 0x210000)
                continue;
            var place = row.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            var origin = new CollectionSource("探索地点", place);
            if (row.Level.ValueNullable is { } level && level.Map.ValueNullable is { SizeFactor: > 0 } map)
            {
                var x = MapCoordinate(level.X, map.OffsetX, map.SizeFactor);
                var y = MapCoordinate(level.Z, map.OffsetY, map.SizeFactor);
                origin = new("探索地点", $"{place} ({x:0.0}, {y:0.0})", map.RowId, x, y);
            }

            var time = row.MinTime == 0 && row.MaxTime == 2359 ? "" :
                $"  ET {row.MinTime / 100:00}:{row.MinTime % 100:00}–{row.MaxTime / 100:00}:{row.MaxTime % 100:00}";
            var emote = row.Emote.ValueNullable?.Name.ExtractText();
            Add(CollectionKind.Sightseeing, row.RowId, row.Name.ExtractText(), (uint)row.IconList,
                detail: $"{emote}{time}\n{row.Impression.ExtractText()}".Trim(), origin: [origin]);
        }

        static float MapCoordinate(float world, short offset, ushort scale)
            => 1 + 41f * ((world + offset) / 2048 + 50f / scale);
    }

    private void AddGathering(CancellationToken token)
    {
        var locations = new Dictionary<uint, List<CollectionSource>>();
        var hidden = new Dictionary<uint, List<CollectionSource>>();
        var variants = Sheet<GatheringItem>().Where(x => x.SublimeVariant.RowId != 0)
            .ToDictionary(x => x.SublimeVariant.RowId, x => x);
        foreach (var point in Sheet<GatheringPoint>())
        {
            token.ThrowIfCancellationRequested();
            if (point.TerritoryType.RowId <= 1 || point.GatheringPointBase.ValueNullable is not { } node ||
                node.GatheringType.RowId > 3)
                continue;
            var zone = point.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText();
            var place = point.PlaceName.ValueNullable?.Name.ExtractText();
            if (string.IsNullOrEmpty(zone))
                continue;
            var kind = node.GatheringType.Value.Name.ExtractText();
            var source = new CollectionSource(kind, zone == place ? zone : $"{zone}  {place}".Trim());
            foreach (var item in node.Item)
                if (item.RowId is > 0 and < 10000)
                    AddSource(locations, item.RowId, source);
            if (gatheringItems.TryGetValue(node.RowId, out var extras))
                foreach (var item in extras)
                    AddSource(hidden, item, source);
        }

        foreach (var row in Sheet<GatheringItem>())
        {
            if (row.RowId is 0 or >= 10000 || row.Item.RowId == 0 ||
                items.GetRowOrDefault(row.Item.RowId) is not { } item || item.Name.IsEmpty)
                continue;
            var points = locations.GetValueOrDefault(row.RowId) ?? hidden.GetValueOrDefault(item.RowId) ?? [];
            if (points.Count == 0 && variants.TryGetValue(row.RowId, out var original))
            {
                points = [.. locations.GetValueOrDefault(original.RowId) ?? []];
                points.Add(new("升华", $"以最高收藏价值采集{ItemName(original.Item.RowId)}时有机会获得"));
            }
            if (points.Count == 0)
                points = sources.GetValueOrDefault(item.RowId) ?? [];
            var level = row.GatheringItemLevel.ValueNullable?.GatheringItemLevel;
            var group = points.Count > 0 ? points[0].Kind : "其他";
            Add(CollectionKind.Gathering, row.RowId, item.Name.ExtractText(), item.Icon, item.RowId,
                $"采集等级 {level}", group, origin: points);
        }
    }

    private void AddFish()
    {
        foreach (var spot in Sheet<FishingSpot>())
        {
            if (spot.PlaceName.RowId == 0)
                continue;
            var location = FishingSource(spot.RowId);
            foreach (var fish in spot.Item)
                AddSource(sources, fish.RowId, location);
        }

        foreach (var spot in Sheet<SpearfishingNotebook>())
        {
            if (spot.GatheringPointBase.ValueNullable is not { } node)
                continue;
            var zone = spot.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText();
            var place = spot.PlaceName.ValueNullable?.Name.ExtractText();
            foreach (var value in node.Item)
                if (value.TryGetValue<SpearfishingItem>(out var fish))
                    AddSource(sources, fish.Item.RowId, new("刺鱼场", $"{zone}  {place}".Trim()));
        }

        foreach (var fish in Sheet<FishParameter>())
            if (fish.IsInLog && fish.Item.RowId != 0 && items.GetRowOrDefault(fish.Item.RowId) is { } item && !item.Name.IsEmpty)
                Add(CollectionKind.Fishing, fish.RowId, item.Name.ExtractText(), item.Icon, item.RowId,
                    $"钓鱼 Lv.{fish.GatheringItemLevel.ValueNullable?.GatheringItemLevel}", "钓鱼");
        foreach (var fish in Sheet<SpearfishingItem>())
            if (fish.RowId >= 20000 && fish.IsVisible && fish.Item.RowId != 0 &&
                fish.Item.ValueNullable is { } item && !item.Name.IsEmpty)
                Add(CollectionKind.Fishing, fish.RowId, item.Name.ExtractText(), item.Icon, item.RowId,
                    $"刺鱼 Lv.{fish.GatheringItemLevel.ValueNullable?.GatheringItemLevel}", "刺鱼");
    }
}
