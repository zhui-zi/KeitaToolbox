using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lumina.Excel.Sheets;

namespace KeitaToolbox;

internal sealed partial class CollectionCatalog
{
    private readonly Dictionary<uint, int> patches = [];
    private readonly Dictionary<uint, List<CollectionSource>> sources = [];
    private readonly Dictionary<uint, List<CollectionSource>> spellSources = [];
    private readonly Dictionary<uint, uint[]> boxItems = [];
    private readonly Dictionary<uint, uint[]> gatheringItems = [];

    private void ReadRelations(CancellationToken token)
    {
        foreach (var row in CollectionData.Rows("ItemRelations"))
        {
            token.ThrowIfCancellationRequested();
            var kind = row[0];
            var key = row[1].Split('/');
            var id = uint.Parse(key[0]);
            var targets = CollectionData.ExpandIds(row, 2);
            switch (kind)
            {
                case "Box":
                    boxItems[id] = targets.ToArray();
                    break;
                case "Gathering":
                    gatheringItems[id] = targets.ToArray();
                    break;
                case "Patch":
                    foreach (var item in targets)
                        patches[item] = (int)id;
                    break;
                case "Replica":
                    Replicas[id] = targets.ToArray();
                    break;
                case "Milestone":
                    foreach (var item in targets)
                        Milestones[item] = id;
                    break;
                default:
                    var source = ResolveSource(kind, id, key);
                    if (source.Name.Length == 0)
                        break;
                    var index = kind is "BlueDuty" or "BlueZone" ? spellSources : sources;
                    foreach (var item in targets)
                        AddSource(index, item, source);
                    break;
            }
        }
    }

    private CollectionSource ResolveSource(string kind, uint id, string[] key)
    {
        switch (kind)
        {
            case "Achievement":
                return new("成就", Sheet<Achievement>().GetRowOrDefault(id)?.Name.ExtractText() ?? "");
            case "Container":
                return new("物品箱", ItemName(id));
            case "Duty":
            case "BlueDuty":
                return new("副本", Sheet<ContentFinderCondition>().GetRowOrDefault(id)?.Name.ExtractText() ?? "");
            case "Instance":
                return new("副本", Sheet<InstanceContent>().GetRowOrDefault(id)?.ContentFinderCondition.ValueNullable?.Name.ExtractText() ?? "");
            case "Quest":
                return new("任务", Sheet<Quest>().GetRowOrDefault(id)?.Name.ExtractText() ?? "");
            case "Fate":
                return new("危命任务", Sheet<Fate>().GetRowOrDefault(id)?.Name.ExtractText() ?? "");
            case "Voyage":
                return new("潜水艇", Sheet<SubmarineExploration>().GetRowOrDefault(id)?.Location.ExtractText() ?? "");
            case "Treasure":
                return new("寻宝", ItemName(id));
            case "Store":
                return new("商城", "道具商城或积分兑换");
            case "Event":
                return new("活动", "活动奖励");
            case "Pvp":
                return new("PvP", "对战奖励");
            case "Series":
                return new("PvP", $"星里路标第 {id} 轮系列赛 · 等级 {key[1]}");
            case "Retainer":
                var task = Sheet<RetainerTask>().GetRowOrDefault(id)?.Task.RowId;
                return new("雇员探险", Sheet<RetainerTaskRandom>().GetRowOrDefault(task ?? 0)?.Name.ExtractText() ?? "");
            case "Bonus":
                return new("特典", "特典奖励");
            case "Novice":
                return new("训练", "初学者学堂");
            case "Bond":
                return new("典礼", "永结同心典礼");
            case "Moogle":
                return new("活动", "莫古莫古★大收集");
            case "Unavailable":
                return new("绝版", "当前无法获取");
            case "DeepDungeon":
                return new("深层迷宫", "深层迷宫奖励");
            case "Restoration":
                return new("重建", "重建伊修加德");
            case "Field":
                return new("特殊场景", "特殊场景奖励");
            case "BlueZone":
                return new("野外", Sheet<TerritoryType>().GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "");
            case "Fishing":
                return FishingSource(id);
            case "Folklore":
                return new("传承录", Sheet<GatheringSubCategory>().GetRowOrDefault(id)?.FolkloreBook.ExtractText() ?? "");
            case "Time":
                return new("艾欧泽亚时间", $"{Clock(id)}–{Clock(uint.Parse(key[1]))}");
            case "Previous":
            case "Weather":
                return new(kind == "Previous" ? "前一时段天气" : "天气",
                    Sheet<Weather>().GetRowOrDefault(id)?.Name.ExtractText() ?? "");
        }

        var category = kind switch
        {
            "Shop" => "商店",
            "Gil" => "金币",
            "Seals" => "军票",
            "FateShop" => "双色宝石",
            "HuntShop" => "狩猎",
            "PvpShop" => "PvP",
            "Scrip" => "工票",
            "Mgp" => "金碟币",
            "Tomes" => "神典石",
            "Duel" => "幻卡对战",
            _ => throw new InvalidOperationException($"Unknown source kind {kind}."),
        };
        var npc = kind == "Duel" ? "对战奖励" :
            id >= 2_000_000 ? Sheet<EObjName>().GetRowOrDefault(id)?.Singular.ExtractText() :
            Sheet<ENpcResident>().GetRowOrDefault(id)?.Singular.ExtractText();
        if (key.Length != 4)
            return new(category, npc ?? "");

        var map = uint.Parse(key[1]);
        var x = int.Parse(key[2]) / 10f;
        var y = int.Parse(key[3]) / 10f;
        var place = Sheet<Map>().GetRowOrDefault(map)?.PlaceName.ValueNullable?.Name.ExtractText();
        return new(category, $"{npc}  {place} ({x:0.0}, {y:0.0})".Trim(), map, x, y);
    }

    private static string Clock(uint minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    private CollectionSource FishingSource(uint spotId)
    {
        if (Sheet<FishingSpot>().GetRowOrDefault(spotId) is not { } spot)
            return new("钓场", "");
        var zone = spot.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText();
        var place = spot.PlaceName.ValueNullable?.Name.ExtractText();
        return new("钓场", $"{zone}  {place}".Trim());
    }

    private static void AddSource(Dictionary<uint, List<CollectionSource>> index, uint id, CollectionSource source)
    {
        if (id == 0 || source.Name.Length == 0)
            return;
        if (!index.TryGetValue(id, out var values))
            index[id] = values = [];
        if (!values.Contains(source))
            values.Add(source);
    }

    private void AddClientSources(CancellationToken token)
    {
        foreach (var row in Sheet<Achievement>())
            if (row.Item.RowId != 0 && !row.Name.IsEmpty)
                AddSource(sources, row.Item.RowId, new("成就", row.Name.ExtractText()));

        foreach (var row in Sheet<Quest>())
        {
            token.ThrowIfCancellationRequested();
            if (row.Name.IsEmpty)
                continue;
            var source = new CollectionSource("任务", row.Name.ExtractText());
            foreach (var item in row.Reward)
                if (item.Is<Item>())
                    AddSource(sources, item.RowId, source);
            foreach (var item in row.OptionalItemReward)
                AddSource(sources, item.RowId, source);
            if (row.EmoteReward.RowId != 0)
                emoteQuests[row.EmoteReward.RowId] = source;
        }

        foreach (var recipe in Sheet<Recipe>())
        {
            token.ThrowIfCancellationRequested();
            if (recipe.Number == 0 || recipe.ItemResult.RowId == 0)
                continue;
            var job = recipe.CraftType.Value.Name.ExtractText();
            var level = recipe.RecipeLevelTable.Value.ClassJobLevel;
            var book = recipe.SecretRecipeBook.RowId == 0 ? "" : $"  {recipe.SecretRecipeBook.Value.Name.ExtractText()}";
            AddSource(sources, recipe.ItemResult.RowId, new("制作", $"{job} Lv.{level}{book}"));
        }
    }
}
