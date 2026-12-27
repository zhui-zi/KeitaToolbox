using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.Exd;

namespace KeitaToolbox;

internal sealed unsafe class ItemCollectionStorage(CollectionCatalog catalog)
{
    private static readonly InventoryType[] Personal =
    [
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.EquippedItems, InventoryType.Currency, InventoryType.Crystals, InventoryType.ArmoryMainHand,
        InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands,
        InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar, InventoryType.ArmoryNeck,
        InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    ];
    private static readonly InventoryType[] Saddle = [InventoryType.SaddleBag1, InventoryType.SaddleBag2];
    private static readonly InventoryType[] Premium = [InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2];
    private static readonly InventoryType[] Retainer =
    [
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3,
        InventoryType.RetainerPage4, InventoryType.RetainerPage5, InventoryType.RetainerPage6,
        InventoryType.RetainerPage7, InventoryType.RetainerEquippedItems, InventoryType.RetainerCrystals,
    ];

    private static ItemCollectionSettings Settings => Plugin.Config.ItemCollection;
    private readonly Dictionary<uint, int> owned = [];
    private readonly uint[] achievements = catalog.Milestones.Values.Distinct().ToArray();
    private bool achievementRequested;
    private bool dirty;

    public CollectionStorage Saved { get; private set; } = new();
    public ulong Character { get; private set; }
    public bool BagsLoaded { get; private set; }
    public int Count(uint id) => owned.GetValueOrDefault(id);

    public void SwitchCharacter(ulong id)
    {
        Character = id;
        achievementRequested = BagsLoaded = dirty = false;
        owned.Clear();
        Saved = Settings.Characters.GetValueOrDefault(id) ?? new CollectionStorage();
        Saved.Inventories ??= [];
        foreach (var entries in catalog.Entries.Values)
            foreach (var entry in entries)
                entry.Status = CollectionStatus.Pending;
    }

    public void Refresh(bool readAchievements)
    {
        var manager = InventoryManager.Instance();
        var ui = UIState.Instance();
        if (manager == null || ui == null || Character == 0)
            return;

        var personal = new Dictionary<uint, int>();
        BagsLoaded = ReadContainers(manager, Personal, personal, false);
        if (!BagsLoaded)
            return;

        SaveContainers(manager, 1, Saddle);
        SaveContainers(manager, 2, Premium);
        var retainers = RetainerManager.Instance();
        var current = retainers == null ? null : retainers->GetActiveRetainer();
        if (current != null && current->RetainerId > 2 && current->Available)
            SaveContainers(manager, current->RetainerId, Retainer);

        owned.Clear();
        foreach (var (id, count) in personal)
            owned[id] = count;
        foreach (var inventory in Saved.Inventories.Values)
            if (inventory != null)
                foreach (var (id, count) in inventory)
                    owned[id] = owned.GetValueOrDefault(id) + count;

        ReadDresser();
        if (ui->Cabinet.IsCabinetLoaded())
        {
            var cabinet = new HashSet<uint>();
            foreach (var (itemId, row) in catalog.CabinetRows)
                if (ui->Cabinet.IsItemInCabinet(row))
                    cabinet.Add(itemId);
            Saved.Cabinet = Update(Saved.Cabinet, cabinet);
        }
        ReadZoneCollections(ui);

        if (readAchievements && Settings.UseAchievements)
            ReadAchievements();

        if (dirty)
        {
            Settings.Characters[Character] = Saved;
            Plugin.Config.Save();
            dirty = false;
        }
    }

    private void SaveContainers(InventoryManager* manager, ulong key, InventoryType[] types)
    {
        var snapshot = new Dictionary<uint, int>();
        if (!ReadContainers(manager, types, snapshot, true))
            return;

        if (Saved.Inventories.TryGetValue(key, out var previous) && previous != null &&
            previous.Count == snapshot.Count && snapshot.All(p => previous.GetValueOrDefault(p.Key) == p.Value))
            return;

        Saved.Inventories[key] = snapshot;
        dirty = true;
    }

    private bool ReadContainers(InventoryManager* manager, InventoryType[] types, Dictionary<uint, int> result, bool requireAll)
    {
        var loaded = false;
        foreach (var type in types)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded || container->Items == null || container->Size is <= 0 or > 1000)
            {
                if (requireAll || type is >= InventoryType.Inventory1 and <= InventoryType.Inventory4)
                    return false;
                continue;
            }
            loaded = true;
            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->Items + slot;
                if (item->IsSymbolic || item->ItemId == 0 || item->Quantity <= 0)
                    continue;
                var id = item->ItemId % 1_000_000;
                if (requireAll && !catalog.MaterialIds.Contains(id) && !catalog.GearIds.Contains(id))
                    continue;
                result[id] = result.GetValueOrDefault(id) + item->Quantity;
            }
        }

        return loaded;
    }

    private void ReadDresser()
    {
        var dresser = MirageManager.Instance();
        if (dresser == null || !dresser->PrismBoxLoaded)
            return;
        var stored = new HashSet<uint>();
        var ids = dresser->PrismBoxItemIds;
        for (var index = 0; index < ids.Length; index++)
        {
            var id = ids[index] % 1_000_000;
            if (id == 0)
                continue;
            if (!catalog.Sets.TryGetValue(id, out var parts))
            {
                stored.Add(id);
                continue;
            }
            // Outfit rows may represent a partial set. Slot numbers include empty equipment positions.
            for (var slot = 0; slot < parts.Length; slot++)
                if (parts[slot] != 0 && dresser->IsSetSlotUnlocked((uint)index, slot))
                    stored.Add(parts[slot]);
        }

        Saved.Dresser = Update(Saved.Dresser, stored);
    }

    private void ReadZoneCollections(UIState* ui)
    {
        var island = PublicContentOccultCrescent.GetInstance();
        var state = PublicContentOccultCrescent.GetState();
        if (island != null && island->StateLoaded && state != null)
        {
            var shards = new HashSet<uint>();
            foreach (var item in catalog.Entries[CollectionKind.Shard])
                if (Plugin.UnlockState.IsItemUnlocked(Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRow(item.ItemId)))
                    shards.Add(item.ItemId);
            Saved.Shards = Update(Saved.Shards, shards);
        }

        var beasts = XBMManager.Instance();
        if (beasts != null && beasts->State == XBMManager.DataState.Received && catalog.Entries[CollectionKind.Beast].Count > 0)
        {
            var captured = new HashSet<uint>();
            foreach (var entry in catalog.Entries[CollectionKind.Beast])
                if (beasts->IsPetUnlocked(entry.Id))
                    captured.Add(entry.Id);
            Saved.Beasts = Update(Saved.Beasts, captured);
        }

        var notes = new HashSet<uint>();
        foreach (var entry in catalog.Entries[CollectionKind.FieldNote])
        {
            var row = ExdModule.GetItemRowById(entry.ItemId);
            if (row == null)
                return;
            var result = ui->IsItemActionUnlocked(row);
            if (result == 1)
                notes.Add(entry.ItemId);
            else if (result != 2)
                return;
        }
        Saved.FieldNotes = Update(Saved.FieldNotes, notes);
    }

    private void ReadAchievements()
    {
        var achievement = Achievement.Instance();
        if (achievement == null)
            return;
        if (achievement->IsLoaded())
        {
            var completed = new HashSet<uint>();
            foreach (var id in achievements)
                if (achievement->IsComplete((int)id))
                    completed.Add(id);
            Saved.Achievements = Update(Saved.Achievements, completed);
        }
        else if (!achievementRequested && achievement->State == Achievement.AchievementState.Invalid &&
                 !Plugin.Condition.Any(ConditionFlag.InCombat, ConditionFlag.BoundByDuty, ConditionFlag.BoundByDuty56,
                     ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.WatchingCutscene))
        {
            achievementRequested = true;
            achievement->RequestCompletedAchievements();
        }
    }

    private HashSet<uint> Update(HashSet<uint>? previous, HashSet<uint> current)
    {
        if (previous != null && previous.SetEquals(current))
            return previous;
        dirty = true;
        return current;
    }

    public bool HasGear(uint id)
        => owned.ContainsKey(id) || Saved.Dresser?.Contains(id) == true || Saved.Cabinet?.Contains(id) == true;

    public bool HasWeapon(uint id)
    {
        if (HasGear(id))
            return true;
        if (Settings.IncludeEarlierStages && catalog.Replicas.TryGetValue(id, out var copies) && copies.Any(HasGear))
            return true;
        return Settings.UseAchievements && catalog.Milestones.TryGetValue(id, out var achievement) &&
               Saved.Achievements?.Contains(achievement) == true;
    }
}
