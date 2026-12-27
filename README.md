# KeitaToolbox

KeitaToolbox is a Dalamud CN plugin providing duty, recruitment, movement, combat, Occult Crescent, global frosted-glass theme blur, and quality-of-life automation.

Startup, floating icon docking, and PvP switching support AEAssist V3 and AEAssist4. Startup prefers a loaded version and defaults to AEAssist4 when both are idle. Dalamud manages AEAssist4 updates.

Magic Pot automation integrates with DailyRoutines, BOCCHI, AEAssist, vnavmesh, Lifestream, and EdgeTTS.

Item Collection tracks equipment, weapon stages, materials, unlocks, and logs. It uses local game sheets and bundled ID tables from [OmniToolbox.Common](https://github.com/YouShux/OmniToolbox.Common), [HuijiWiki](https://ff14.huijiwiki.com/), and [FF14 Fish](https://fish.ffmomola.com/).

## Development

Run `pwsh -NoProfile -File .\scripts\verify.ps1` for the Release build, core tests, stats Worker checks, architecture limits, and diff validation. The plugin build requires a local Dalamud CN development runtime.

## Distribution

Install through the [DalamudPlugins repository](https://github.com/zhui-zi/DalamudPlugins) using its existing subscription URL.

## License

Project source is licensed under the [MIT License](LICENSE). Bundled third-party components remain subject to their respective licenses.
