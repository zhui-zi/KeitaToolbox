# KeitaToolbox

KeitaToolbox is a Dalamud CN plugin providing duty, recruitment, movement, combat, Occult Crescent, global frosted-glass theme blur, and quality-of-life automation.

## Settings Interface

Open the main window with `/ktb` (or `/keitatoolbox`). The settings layout provides an Overview dashboard with quick actions and clickable live module status, a sidebar global search bar (supporting feature names, keywords, and `/ktb` commands), grouped navigation with active feature counts, a dedicated Appearance page for theme blur and floating dock settings, unified collapsible feature cards, and a searchable Command Reference tab with click-to-copy command pills.

Startup, floating icon docking, and PvP switching support AEAssist V3 and AEAssist4. Startup prefers a loaded version and defaults to AEAssist4 when both are idle. Dalamud manages AEAssist4 updates.

Magic Pot automation integrates with DailyRoutines, BOCCHI, AEAssist, vnavmesh, Lifestream, and EdgeTTS.

Item Collection tracks equipment, weapon stages, materials, unlocks, and logs. It uses local game sheets and bundled ID tables from [OmniToolbox.Common](https://github.com/YouShux/OmniToolbox.Common), [HuijiWiki](https://ff14.huijiwiki.com/), and [FF14 Fish](https://fish.ffmomola.com/).

## PvP

**FFXIVPVPAuto compatibility**: While FFXIVPVPAuto is loaded, only Alerts & Marking, Radar & Maps, and Experimental Modules remain available in the PvP suite. Other PvP commands, overlays, and automation are disabled until it unloads. Saved settings, manual pause, and conflict handling for other plugins are preserved.

Use `/ktb pvp help` for commands. The PvP panel groups job rotations, target selection, survival actions, finishers, limit breaks, and party coordination. Teaching mode shows recommendations without submitting actions.

- **Auto rotation**: If a skill cannot hit the preferred enemy, Auto retries that skill using the configured target priorities. Manual targeting stays locked. The low-HP weaponskill and spell reserve requires automatic Recuperate and its healing conditions. During Overheat, Analysis gives a usable tool priority over Blazing Shot without blocking the shot when the tool cannot fire.

Select a status in the PvP overview to open its settings. Rear alerts follow the camera. Automatic signs apply within 30 yalms. The toolbox clears its own signs on death or beyond 40 yalms and can transfer numbers directly. When a marked Samurai uses Zantetsuken, Ignore 1 or 2 changes to Attack 3 or 4.

The radar supports world, area map, minimap, and Crystalline Conflict overlays. Frontline job icons use white strokes with a faction glow. The Maelstrom uses coral red, the Twin Adder uses warm gold, and the Immortal Flames use sky blue. Frontline scores and objective timers depend on visible game data.

Limit break alerts and counters require a matching action effect. Machinist plans account for shields, buffs, cooldowns, and estimated impact times. Select a training dummy at the Wolves' Den Pier to practice.

Experimental movement, targeting, and network modules are off by default. Optional zone diagnostics store metadata and the first 32–64 bytes of each outgoing packet in the local `PvP/PacketLogs` directory. This can include part of the payload. Keep these logs private.

Local PvP backups include Machinist settings, experimental options, macros, and player lists. The restore preview flags enabled experimental modules. Restored profiles stay paused until resumed.

## Development

Run `pwsh -NoProfile -File .\scripts\verify.ps1` for the Release build, core tests, stats Worker checks, architecture limits, and diff validation. The plugin build requires a local Dalamud CN development runtime.

## Distribution

Install through the [DalamudPlugins repository](https://github.com/zhui-zi/DalamudPlugins) using its existing subscription URL.

## License

Project source is licensed under the [MIT License](LICENSE). Bundled third-party components remain subject to their respective licenses.
