using System;
using System.Collections.Generic;

namespace KeitaToolbox;

internal enum PvpLevel { Trace, Debug, Info, Warning, Error }

internal readonly record struct PvpLogEntry(DateTime At, PvpLevel Level, string Source, string Text);

internal sealed class PvpHistory
{
    internal const int Capacity = 3000;
    private readonly Queue<PvpLogEntry> entries = new();
    internal readonly List<string> Lines = new();
    private int version, filteredAt = -1, lastLevel;
    private string query = "";

    internal void Record(PvpLevel level, string section, string message)
    {
        if (entries.Count >= Capacity) entries.Dequeue();
        entries.Enqueue(new(DateTime.Now, level, section, message));
        version++;
    }

    internal IReadOnlyList<string> Filter(int level, string search)
    {
        if (filteredAt == version && level == lastLevel && query == search) return Lines;
        Lines.Clear();
        foreach (var entry in entries)
        {
            if (level > 0 && (int)entry.Level + 1 != level) continue;
            if (search.Length > 0 && !entry.Source.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !entry.Text.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
            Lines.Add($"{entry.At:HH:mm:ss.fff}   {entry.Level}   {entry.Source}   {entry.Text}");
        }
        lastLevel = level;
        query = search;
        filteredAt = version;
        return Lines;
    }

    internal void Clear()
    {
        entries.Clear();
        Lines.Clear();
        version++;
    }
}
