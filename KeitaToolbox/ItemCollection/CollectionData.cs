using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace KeitaToolbox;

internal static class CollectionData
{
    // The tables store CN item, duty, achievement and map IDs. Display names come from the current client.
    public static IEnumerable<string[]> Rows(string file)
    {
        using var stream = typeof(CollectionData).Assembly.GetManifestResourceStream($"KeitaToolbox.ItemCollection.{file}.csv")
            ?? throw new InvalidDataException($"Missing item collection table {file}.");
        using var reader = new StreamReader(stream);
        reader.ReadLine();
        while (reader.ReadLine() is { Length: > 0 } line)
            yield return line.Split(',');
    }

    public static IEnumerable<uint> ExpandIds(string[] fields, int first)
    {
        for (var i = first; i < fields.Length; i++)
        {
            var field = fields[i].AsSpan();
            var split = field.IndexOf('-');
            if (split < 0)
            {
                yield return uint.Parse(field, CultureInfo.InvariantCulture);
                continue;
            }

            var start = uint.Parse(field[..split], CultureInfo.InvariantCulture);
            var end = uint.Parse(field[(split + 1)..], CultureInfo.InvariantCulture);
            if (end < start || end > 1_000_000)
                throw new InvalidDataException($"Invalid item range {fields[i]}.");
            for (var id = start; id <= end; id++)
                yield return id;
        }
    }

    public static IEnumerable<WeaponMaterial> ReadMaterials(Func<uint, string> resolveName)
    {
        foreach (var f in Rows("WeaponMaterials"))
        {
            var item = uint.TryParse(f[3], out var id) ? resolveName(id) : f[3];
            yield return new WeaponMaterial(
                f[0], int.Parse(f[1]), uint.Parse(f[2]), id, item, f[4],
                f[5] == "1", int.Parse(f[6]), uint.Parse(f[7]));
        }
    }
}
