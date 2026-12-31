using System;

namespace KeitaToolbox;

internal static class AdventurerPlateNames
{
    public static string? Pose(string name, byte type, uint referenceId,
        Func<uint, string?> emoteName, Func<uint, string?> actionName)
    {
        if (!string.IsNullOrWhiteSpace(name))
            return name;
        if (referenceId == 0)
            return null;

        // Type 10 also references Emote, but Lumina exposes it as an untyped row.
        return type switch
        {
            10 or 11 => emoteName(referenceId),
            2 => actionName(referenceId),
            _ => null,
        };
    }

    public static string? Expression(string? name)
    {
        const string prefix = "表情：";
        return name?.StartsWith(prefix, StringComparison.Ordinal) == true ? name[prefix.Length..] : name;
    }
}
