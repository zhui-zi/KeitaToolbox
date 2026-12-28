using System.Collections.Generic;

namespace KeitaToolbox;

internal sealed class PvpFocus(uint id, string name, uint world)
{
    internal uint Id { get; private set; } = id;
    internal uint LastId { get; private set; } = id;
    internal readonly string Name = name;
    internal readonly uint World = world;
    internal bool Marker = true;

    private bool Matches(PvpUnit u) => u.Player && u.Name == Name && (World == 0 || World == u.World);

    internal PvpUnit? Resolve(Dictionary<uint, PvpUnit> units, uint self, bool refocus)
    {
        if (units.TryGetValue(LastId, out var same) && same.Id != self && Matches(same))
        {
            Id = LastId;
            return same;
        }
        Id = 0;
        if (!refocus || World == 0 || string.IsNullOrWhiteSpace(Name)) return null;
        PvpUnit? candidate = null;
        foreach (var unit in units.Values)
        {
            if (unit.Id == self || !Matches(unit)) continue;
            if (candidate != null) return null;
            candidate = unit;
        }
        if (candidate != null) Id = LastId = candidate.Id;
        return candidate;
    }
}
