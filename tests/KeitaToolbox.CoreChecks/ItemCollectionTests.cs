using KeitaToolbox;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class ItemCollectionTests
{
    [TestMethod]
    public void PendingEntriesAreNeitherCollectedNorMissing()
    {
        var unknown = new CollectionEntry(CollectionKind.Beast, 1, 0, 1, "Pet");
        var missing = new CollectionEntry(CollectionKind.Mount, 1, 6001, 1, "Mount") { Status = CollectionStatus.Missing };
        var collected = new CollectionEntry(CollectionKind.Minion, 1, 6003, 1, "Minion") { Status = CollectionStatus.Collected };
        var progress = CollectionProgress.Count([unknown, missing, collected]);
        Assert.AreEqual(new CollectionProgress(3, 1, 1), progress);
        Assert.AreEqual(1, progress.Missing);
        Assert.AreEqual(0f, new CollectionProgress().Fraction);

        var query = new CollectionQuery { State = CollectionFilter.Missing };
        Assert.IsFalse(query.Matches(unknown, []));
        Assert.IsTrue(query.Matches(missing, []));
        query.State = CollectionFilter.Collected;
        Assert.IsFalse(query.Matches(unknown, []));
        Assert.IsTrue(query.Matches(collected, []));
    }

    [TestMethod]
    public void SearchMatchesBothUnlockAndItemIdentifiers()
    {
        var mount = new CollectionEntry(CollectionKind.Mount, 12, 6345, 42, "Personal Chocobo")
        {
            ItemName = "Chocobo Whistle",
        };
        var query = new CollectionQuery();
        foreach (var text in new[] { "personal", " WHISTLE ", "12", "6345", "#6345", "   " })
        {
            query.Search = text;
            Assert.IsTrue(query.Matches(mount, []), text);
        }
        query.Search = "634";
        Assert.IsFalse(query.Matches(mount, []));
    }

    [TestMethod]
    public void FiltersIntersectAndFavoritesAreScopedByCollection()
    {
        var first = new CollectionEntry(CollectionKind.Equipment, 33, 33, 1, "Ring")
        {
            Tradable = false, Patch = 745, CabinetRow = 0, Group = "Rings", Sources = [new("Duty", "Raid")],
        };
        var second = new CollectionEntry(CollectionKind.Minion, 33, 77, 1, "Wind-up");
        var query = new CollectionQuery
        {
            FavoritesOnly = true, Expansion = 7, Source = "Duty", Group = "Rings",
            Storage = StorageFilter.Cabinet, Tradable = false,
        };
        Assert.IsTrue(query.Matches(first, [first.Key]));
        Assert.IsFalse(query.Matches(first, [second.Key]));
        query.Storage = StorageFilter.Dresser;
        Assert.IsFalse(query.Matches(first, [first.Key]));
        query.Storage = StorageFilter.All;
        query.Source = "Quest";
        Assert.IsFalse(query.Matches(first, [first.Key]));
        query.Source = "";
        query.Expansion = 6;
        Assert.IsFalse(query.Matches(first, [first.Key]));
    }

    [TestMethod]
    public void OutfitsRequireEveryPopulatedSlot()
    {
        var owned = new HashSet<uint> { 10, 20 };
        Assert.IsTrue(CollectionPolicy.HasCompleteSet([0, 10, 0, 20], owned.Contains));
        Assert.IsFalse(CollectionPolicy.HasCompleteSet([0, 10, 30, 20], owned.Contains));
        Assert.IsFalse(CollectionPolicy.HasCompleteSet([0, 0], owned.Contains));
    }

    [TestMethod]
    public void ProgressiveWeaponsMatchSeriesJobAndHandOnly()
    {
        var first = Weapon(0, 19);
        var later = Weapon(3, 19, true);
        var next = Weapon(4, 19);
        var shield = Weapon(0, 19, shield: true);
        var otherJob = Weapon(0, 20);
        var otherSeries = Weapon(0, 19, series: "古武");
        var unrelated = Weapon(0, 19, series: "绝境战");
        CollectionPolicy.ApplyEarlierStages([first, later, next, shield, otherJob, otherSeries, unrelated,
            Weapon(1, 19, true, "绝境战")]);
        Assert.AreEqual(CollectionStatus.Collected, first.Status);
        foreach (var row in new[] { next, shield, otherJob, otherSeries, unrelated })
            Assert.AreEqual(CollectionStatus.Missing, row.Status);
    }

    [TestMethod]
    public void MaterialsCountJobsOnceAndRespectFreeFirstWeapon()
    {
        var material = new WeaponMaterial("幻武", 1, 0, 5, "Item", "3", false, 0, 0);
        CollectionEntry[] rows = [Weapon(1, 19), Weapon(1, 19, shield: true), Weapon(1, 20), Weapon(0, 20)];
        Assert.AreEqual(2, CollectionPolicy.RemainingWeapons(rows, material));
        Assert.AreEqual(1, CollectionPolicy.RemainingWeapons(rows, material with { Once = true }));
        Assert.AreEqual(1, CollectionPolicy.RemainingWeapons(rows, material with { Free = 1 }));
        rows[0].Status = CollectionStatus.Collected;
        Assert.AreEqual(1, CollectionPolicy.RemainingWeapons(rows, material with { Free = 1 }));
        Assert.AreEqual(0, CollectionPolicy.RemainingWeapons(rows, material with { Once = true }));
        Assert.AreEqual(0, CollectionPolicy.RemainingWeapons(rows, material with { Job = 19 }));
    }

    [TestMethod]
    public void EmbeddedWeaponTablesCoverEveryReferencedStage()
    {
        var stages = CollectionData.Rows("WeaponStages").ToArray();
        var weapons = stages.SelectMany(s => CollectionData.ExpandIds(s, 3)).ToArray();
        Assert.HasCount(weapons.Distinct().Count(), weapons);
        Assert.IsFalse(weapons.Contains(0u));
        var series = stages.GroupBy(s => s[0]).ToDictionary(g => g.Key, g => g.Count());
        Assert.AreEqual(25, series.Count);
        var materials = CollectionData.ReadMaterials(id => id.ToString()).ToArray();
        foreach (var m in materials)
        {
            Assert.IsTrue(m.Stage >= 0 && m.Stage < series[m.Series]);
            Assert.IsFalse(string.IsNullOrWhiteSpace(m.Name));
            if (m.Target != 0)
                Assert.IsTrue(materials.Any(t => t.Series == m.Series && t.Stage == m.Stage && t.ItemId == m.Target));
        }
    }

    [TestMethod]
    public void BoxTotalsUseUniqueRewardsAcrossAllContainers()
    {
        var boxes = CollectionData.Rows("ItemRelations").Where(row => row[0] == "Box")
            .ToDictionary(row => uint.Parse(row[1]), row => CollectionData.ExpandIds(row, 2).ToArray());
        Assert.AreEqual(20, boxes.Count);
        Assert.HasCount(86, boxes[36635]);
        Assert.HasCount(55, boxes[36636]);
        Assert.HasCount(34, boxes[22357]);
        Assert.HasCount(154, boxes[52450]);
        Assert.AreEqual(745, boxes.Values.SelectMany(x => x).Distinct().Count());
        foreach (var rewards in boxes.Values)
            Assert.AreEqual(rewards.Length, rewards.Distinct().Count());
    }

    [TestMethod]
    public void MissingCollectionSettingsAreRestoredWithoutSharingCharacterData()
    {
        var config = new Configuration { ItemCollection = null! };
        Assert.IsTrue(config.Migrate());
        var settings = config.ItemCollection;
        settings.Characters[1] = new CollectionStorage { Shards = [7] };
        settings.Characters[2] = new CollectionStorage();
        Assert.IsNull(settings.Characters[2].Shards);
        Assert.IsEmpty(settings.Favorites);
    }

    private static CollectionEntry Weapon(int index, uint job, bool complete = false, string series = "幻武", bool shield = false)
        => new(CollectionKind.Weapon, (uint)index, 1, 1, "Weapon")
        {
            Weapon = new WeaponStage(series, index.ToString(), index, 0, job, shield),
            Status = complete ? CollectionStatus.Collected : CollectionStatus.Missing,
        };
}
