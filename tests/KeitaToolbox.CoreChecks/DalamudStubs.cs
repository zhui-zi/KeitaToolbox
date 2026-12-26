namespace Dalamud.Configuration
{
    public interface IPluginConfiguration
    {
        int Version { get; set; }
    }
}

namespace Dalamud.Game.Text
{
    public enum XivChatType
    {
        Shout,
    }
}

namespace Dalamud.Plugin
{
    public interface IExposedPlugin
    {
        string InternalName { get; }
        bool IsLoaded { get; }
        bool IsDev { get; }
    }

    public interface IDalamudPluginInterface
    {
        void SavePluginConfig(object configuration);
    }
}
