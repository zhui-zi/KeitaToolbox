namespace KeitaToolbox;

public sealed partial class Plugin
{
    internal static void DrawCommandHelp(params string[] commands) =>
        PluginUi.DrawCommandPills(commands);

    private static void DrawHelpWithCommand(string description, string command)
    {
        DrawHelp(description);
        DrawCommandHelp(command);
    }
}
