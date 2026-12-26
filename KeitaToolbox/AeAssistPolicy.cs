using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;

namespace KeitaToolbox;

internal static class AeAssistPolicy
{
    internal const string V3 = "AEAssistV3";
    internal const string V4 = "AEAssist4";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static bool Matches(string name) => Names.Equals(name, V3) || Names.Equals(name, V4);

    internal static IExposedPlugin? SelectPlugin(
        IEnumerable<IExposedPlugin> plugins, string? internalName = null) =>
        plugins.Where(plugin => internalName == null
                ? Matches(plugin.InternalName)
                : Names.Equals(plugin.InternalName, internalName))
            .OrderByDescending(plugin => plugin.IsLoaded)
            .ThenByDescending(plugin => Names.Equals(plugin.InternalName, V4))
            .ThenBy(plugin => plugin.IsDev)
            .FirstOrDefault();

    internal static PluginSwitchRule ResolvePvpRule(
        PluginSwitchRule rule,
        IEnumerable<IExposedPlugin> plugins,
        IReadOnlyDictionary<string, bool> originalStates)
    {
        var disable = PluginSwitchingPolicy.ParseList(rule.DisableList);
        var enable = PluginSwitchingPolicy.ParseList(rule.EnableList);
        if ((!disable.Contains(V3, Names) && !enable.Contains(V3, Names)) ||
            disable.Contains(V4, Names) || enable.Contains(V4, Names))
            return rule;

        var current = SelectPlugin(plugins, V4);
        if (current == null)
            return rule;

        // A temporary unload must not redirect the rule on the next update.
        var legacyActive = originalStates.GetValueOrDefault(V3) || SelectPlugin(plugins, V3)?.IsLoaded == true;
        if (legacyActive)
        {
            if (!disable.Contains(V3, Names) || !(originalStates.GetValueOrDefault(V4) || current.IsLoaded))
                return rule;
            disable.Add(V4);
        }
        else
        {
            ReplaceLegacyName(disable);
            ReplaceLegacyName(enable);
        }

        return new PluginSwitchRule(string.Join(", ", disable), string.Join(", ", enable));
    }

    private static void ReplaceLegacyName(List<string> names)
    {
        var index = names.FindIndex(name => Names.Equals(name, V3));
        if (index >= 0)
            names[index] = V4;
    }
}
