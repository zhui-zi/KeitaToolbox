# KeitaToolbox Agent Guide

## Architecture
- `KeitaToolbox/`: Dalamud CN plugin (`net10.0`, `Dalamud.CN.NET.Sdk/15.0.0`, ImGui 1.89 bindings via `Dalamud.Bindings.ImGui`).
- `Pvp/PvpAvailability.cs`: Runtime-only PvP access policy shared by navigation, commands, overlays, and automation. Refresh loaded plugin IDs at startup and on the framework thread after `ActivePluginsChanged`, with a three-second fallback. FFXIVPVPAuto limits the suite to Marks, Radar, and Experimental; never implement this by rewriting saved switches or pausing the entire suite.
- PvP: `PvpRotation.cs` evaluates Auto fallback per skill through `PvpCombat.SelectTarget` and the same native readiness checks. Keep manual targets, ground placement and multi-hit optimization separate. `MchEffects.Add` owns signed Overheat normalization for both scans.
- Settings UI architecture:
  - `SettingsNavigationPolicy.cs`: Pure navigation descriptors (`SettingsPageId`, sidebar groups, tabs), global search catalog and ranking, command reference entries, and toggle label formatting (unit-tested in `tests/KeitaToolbox.CoreChecks`).
  - `PluginUi.cs`: Theme-aware (dark/light + frosted blur safe) ImGui component library (`BeginFeatureCard`, `DrawSectionHeader`, `DrawStatusBanner`, `DrawCommandPills`, pills, DPI scaling helpers).
  - `Plugin.Settings.cs`: Main settings window shell, disclaimer window, navigation routing (`NavigateTo`), and shared helpers. **Hard architecture limit: <= 400 lines.**
  - `Plugin.Settings.Sidebar.cs`: Brand header, global search input, grouped nav items with active badges, and footer summary.
  - `Plugin.Settings.Overview.cs`: Overview dashboard, quick actions, global search results, and active feature count aggregation.
  - `Plugin.Settings.Pages.cs`: Tab bar and per-page settings composition, command reference table, and About section.
- `tests/KeitaToolbox.CoreChecks/`: MSTest suite (`Microsoft.Testing.Platform`, links pure policy/model files directly from `KeitaToolbox/`).
- `workers/keita-toolbox-stats/`: Cloudflare Worker for anonymous install stats.

## Build & Verification
Run the full verification script from the repository root (Release build, manifest/DLL hash verification, core unit tests, architecture line limits, stats worker checks, and `git diff --check`):
```powershell
pwsh -NoProfile -File .\scripts\verify.ps1
```
(Requires PowerShell 7+ `pwsh` for `[Convert]::ToHexString` in package hash verification; omit `-SkipNpmInstall` in clean CI environments.)

## Key Constraints
- Respect file line limits enforced by `scripts/verify.ps1` and `.github/workflows/check.yml`:
  - `KeitaToolbox\Plugin.Settings.cs` <= 400 lines
  - `KeitaToolbox\OccultPotFeature.cs` <= 5000 lines
  - `KeitaToolbox\OccultPotFeature.AutoDig.cs` <= 3500 lines
  - `KeitaToolbox\OccultPotFeature.CofferHunt.cs` <= 1000 lines
  - `KeitaToolbox\OccultPotFeature.TrackerModels.cs` <= 200 lines
  - `KeitaToolbox\AsyncOperationGate.cs` <= 100 lines
- Keep `PvP/PacketLogs` payload disclosure intact in `README.md` (validated by `PvpExperimentalTests`).
- `Dalamud.Bindings.ImGui` targets ImGui 1.89 (no `ImGuiChildFlags` / `AutoResizeY` / `SeparatorText`). Always scale pixel dimensions by `PluginUi.Scale` and ensure colors adapt cleanly to both light/dark themes and `WindowBlurFeature`.
