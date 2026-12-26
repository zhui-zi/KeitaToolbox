using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Dalamud.Plugin;

namespace KeitaToolbox;

internal static class AeAssistPluginControl
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static bool TrySetEnabled(IExposedPlugin target, bool enabled, bool temporary)
    {
        if (target.IsLoaded == enabled)
            return true;

        var first = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(plugin =>
            plugin.InternalName == target.InternalName ||
            plugin.Name.Equals(target.InternalName, StringComparison.CurrentCultureIgnoreCase));
        var action = enabled ? "enable" : "disable";
        if (ReferenceEquals(first?.Manifest, target.Manifest))
        {
            var suffix = temporary ? "temp" : string.Empty;
            return Plugin.CommandManager.ProcessCommand($"/xl{action}plugin{suffix} {target.InternalName}");
        }

        // Name-based commands always pick the first copy. Use the same Dalamud
        // operation by ID when the selected dev or release copy is not first.
        var local = FindLocalPlugin(target);
        if (local?.GetType().GetProperty("EffectiveWorkingPluginId", Instance)?.GetValue(local)
            is not Guid id || id == Guid.Empty)
            throw new InvalidOperationException("Cannot identify the selected AEAssist installation.");

        var profiles = GetService("Dalamud.Plugin.Internal.Profiles.ProfileManager");
        if (profiles.GetType().GetProperty("IsBusy", Instance)?.GetValue(profiles) is true)
            return false;

        var handler = GetService("Dalamud.Plugin.Internal.Profiles.PluginManagementCommandHandler");
        var method = handler.GetType().GetMethod("HandlePluginOperation", Instance)
            ?? throw new MissingMethodException("Dalamud plugin operation unavailable.");
        var operation = enabled ? "Enable" : "Disable";
        if (temporary)
            operation += "Ephemeral";
        return method.Invoke(handler, [id, Enum.Parse(method.GetParameters()[1].ParameterType, operation)]) is true;
    }

    internal static object? FindLocalPlugin(IExposedPlugin target)
    {
        var manager = GetService("Dalamud.Plugin.Internal.PluginManager");
        var plugins = manager.GetType().GetProperty("InstalledPlugins", Instance)?.GetValue(manager) as IEnumerable;
        return plugins?.Cast<object>().FirstOrDefault(plugin =>
            ReferenceEquals(plugin.GetType().GetProperty("Manifest", Instance)?.GetValue(plugin), target.Manifest));
    }

    private static object GetService(string name)
    {
        var assembly = typeof(IDalamudPluginInterface).Assembly;
        var service = assembly.GetType("Dalamud.Service`1", true)!
            .MakeGenericType(assembly.GetType(name, true)!);
        return service.GetMethod("Get", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?.Invoke(null, null) ?? throw new InvalidOperationException($"Cannot resolve {name}.");
    }
}
