using System;
using System.Collections.Generic;

namespace KeitaToolbox;

[Serializable]
public sealed class ItemCollectionSettings
{
    public HashSet<ulong> Favorites { get; set; } = [];
    public Dictionary<ulong, CollectionStorage> Characters { get; set; } = [];
    public bool IncludeEarlierStages { get; set; } = true;
    public bool UseAchievements { get; set; } = true;
    public bool HideCompletedMaterials { get; set; }
}

[Serializable]
public sealed class CollectionStorage
{
    public HashSet<uint>? Dresser { get; set; }
    public HashSet<uint>? Cabinet { get; set; }
    public HashSet<uint>? Shards { get; set; }
    public HashSet<uint>? FieldNotes { get; set; }
    public HashSet<uint>? Beasts { get; set; }
    public HashSet<uint>? Achievements { get; set; }
    public Dictionary<ulong, Dictionary<uint, int>> Inventories { get; set; } = [];
}

internal enum CollectionKind
{
    Weapon = 1, Equipment, Mount, Minion, Music, Hair, Card, Emote, Barding, Portrait, Ornament, Glasses, Box,
    Map, BlueSpell, Beast, Sightseeing, Crafting, Gathering, Fishing, RecipeBook, Folklore, FacePaint, Mahjong,
    Landmark, FieldNote, Survey, Shard,
}

internal enum CollectionStatus { Pending, Missing, Collected }
internal enum CollectionFilter { All, Collected, Missing }
internal enum StorageFilter { All, Cabinet, Dresser }

internal readonly record struct CollectionSource(string Kind, string Name, uint Map = 0, float X = 0, float Y = 0);

internal sealed record WeaponStage(string Series, string Stage, int Index, uint Token, uint Job, bool Shield);

internal sealed record WeaponMaterial(
    string Series, int Stage, uint Job, uint ItemId, string Name, string Amount, bool Once, int Free, uint Target);

internal sealed class CollectionEntry(CollectionKind kind, uint id, uint itemId, uint icon, string name)
{
    public CollectionKind Kind { get; } = kind;
    public uint Id { get; } = id;
    public ulong Key { get; } = ((ulong)kind << 32) | id;
    public uint ItemId { get; } = itemId;
    public uint Icon { get; } = icon;
    public string Name { get; } = name;
    public string ItemName { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public bool? Tradable { get; init; }
    public bool CanStore { get; init; }
    public uint? CabinetRow { get; init; }
    public string Group { get; init; } = string.Empty;
    public int Patch { get; init; }
    public WeaponStage? Weapon { get; init; }
    public List<CollectionSource> Sources { get; init; } = [];
    public CollectionStatus Status { get; set; }
}

internal readonly record struct CollectionProgress(int Total, int Collected, int Pending)
{
    public int Missing => Total - Collected - Pending;
    public float Fraction => Total == 0 ? 0f : (float)Collected / Total;

    public CollectionProgress Add(CollectionStatus status) => status switch
    {
        CollectionStatus.Collected => new(Total + 1, Collected + 1, Pending),
        CollectionStatus.Missing => this with { Total = Total + 1 },
        CollectionStatus.Pending => new(Total + 1, Collected, Pending + 1),
        _ => this,
    };

    public static CollectionProgress Count(IEnumerable<CollectionEntry> entries)
    {
        var progress = new CollectionProgress();
        foreach (var entry in entries)
            progress = progress.Add(entry.Status);
        return progress;
    }
}

internal sealed class CollectionQuery
{
    public string Search = string.Empty;
    public CollectionFilter State;
    public bool FavoritesOnly;
    public bool? Tradable;
    public int Expansion;
    public string Source = string.Empty;
    public StorageFilter Storage;
    public string Group = string.Empty;

    public bool HasFilters => FavoritesOnly || Tradable.HasValue || Expansion != 0 ||
                              Source.Length > 0 || Storage != StorageFilter.All || Group.Length > 0;

    public bool Matches(CollectionEntry entry, HashSet<ulong> favorites)
    {
        if (State == CollectionFilter.Collected && entry.Status != CollectionStatus.Collected ||
            State == CollectionFilter.Missing && entry.Status != CollectionStatus.Missing ||
            FavoritesOnly && !favorites.Contains(entry.Key) ||
            Tradable.HasValue && entry.Tradable != Tradable ||
            Expansion != 0 && entry.Patch / 100 != Expansion ||
            Storage == StorageFilter.Cabinet && entry.CabinetRow == null ||
            Storage == StorageFilter.Dresser && !entry.CanStore ||
            Group.Length != 0 && entry.Group != Group)
            return false;

        if (Source.Length > 0 && !entry.Sources.Exists(s => s.Kind == Source))
            return false;

        var term = Search.AsSpan().Trim();
        if (term.IsEmpty)
            return true;
        if (uint.TryParse(term.TrimStart('#'), out var id))
            return entry.Id == id || entry.ItemId != 0 && entry.ItemId == id;
        return entry.Name.AsSpan().Contains(term, StringComparison.OrdinalIgnoreCase) ||
               entry.ItemName.AsSpan().Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class CollectionPolicy
{
    public static bool HasCompleteSet(IEnumerable<uint> parts, Func<uint, bool> hasItem)
    {
        var any = false;
        foreach (var part in parts)
        {
            if (part == 0)
                continue;
            if (!hasItem(part))
                return false;
            any = true;
        }
        return any;
    }

    public static void ApplyEarlierStages(IEnumerable<CollectionEntry> entries)
    {
        // Only successive upgrades consume the previous weapon. Raid and trial rewards are independent.
        var latest = new Dictionary<(string, uint, bool), int>();
        foreach (var entry in entries)
        {
            if (entry.Status != CollectionStatus.Collected || entry.Weapon is not { } w ||
                w.Series is not ("古武" or "魂武" or "优武" or "义武" or "曼武" or "幻武" or "天钢" or "莫雯" or "宇宙"))
                continue;
            var key = (w.Series, w.Job, w.Shield);
            latest[key] = Math.Max(latest.GetValueOrDefault(key), w.Index);
        }

        foreach (var entry in entries)
            if (entry.Weapon is { } w && latest.GetValueOrDefault((w.Series, w.Job, w.Shield)) > w.Index)
                entry.Status = CollectionStatus.Collected;
    }

    public static int RemainingWeapons(IEnumerable<CollectionEntry> entries, WeaponMaterial material)
    {
        var total = 0;
        var completed = 0;
        foreach (var item in entries)
        {
            if (item.Weapon is not { } w || w.Series != material.Series || w.Index != material.Stage ||
                w.Shield || material.Job != 0 && w.Job != material.Job)
                continue;
            total++;
            if (item.Status == CollectionStatus.Collected)
                completed++;
        }

        return material.Once
            ? (total > 0 && completed == 0 ? 1 : 0)
            : Math.Max(0, total - Math.Max(material.Free, completed));
    }
}
