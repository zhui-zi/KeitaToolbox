using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KeitaToolbox;

internal sealed unsafe partial class PvpFeature
{
    private readonly Dictionary<uint, Vector2> mapPins = [];
    private readonly List<PvpMapAnchor> mapAnchors = new(8);
    private PvpMapCalibration? crystalFit;
    private nint lastCrystalMap;
    private long nextCalibration;
    private int crystalMatches;
    private Vector2 crystalOrigin, crystalMax;

    private void ClearCrystalMap()
    {
        lastCrystalMap = 0;
        nextCalibration = crystalMatches = 0;
        crystalFit = null;
        mapPins.Clear();
        mapAnchors.Clear();
    }

    private void DrawCrystalMap(PvpRadarSettings opt)
    {
        var map = Plugin.GameGui.GetAddonByName<AtkUnitBase>("PvPMap");
        if (map == null) map = Plugin.GameGui.GetAddonByName<AtkUnitBase>("_PvPMap");
        if (map == null || !map->IsReady || !map->IsVisible || map->RootNode == null ||
            !map->RootNode->IsVisible() || !combat.Self.Live || map->Scale is <= 0 or > 6)
        {
            if (lastCrystalMap != 0) ClearCrystalMap();
            return;
        }
        var root = map->RootNode;
        var min = Screen(root);
        var max = min + new Vector2(root->Width, root->Height) * map->Scale;
        if (lastCrystalMap != (nint)root || combat.Now >= nextCalibration || min != crystalOrigin ||
            crystalMax != max)
        {
            lastCrystalMap = (nint)root;
            crystalOrigin = min;
            crystalMax = max;
            nextCalibration = combat.Now + 150;
            mapPins.Clear();
            mapAnchors.Clear();
            crystalFit = null;
            crystalMatches = 0;
            var budget = 1200;
            CollectMapPins(&map->UldManager, min, max, map->Scale, 0, ref budget);
            if (mapPins.TryGetValue(0, out var pin) && float.IsFinite(pin.X))
                mapAnchors.Add(new(combat.Self.Xz, pin, true));
            foreach (var (key, center) in mapPins)
            {
                if (key == 0 || !float.IsFinite(center.X)) continue;
                PvpUnit? match = null;
                foreach (var ally in combat.Allies)
                {
                    if (!ally.Live || ally.Job != key) continue;
                    if (match != null) { match = null; break; }
                    match = ally;
                }
                if (match == null || match.Id == character && mapAnchors.Count > 0 && mapAnchors[0].Local) continue;
                mapAnchors.Add(new(match.Xz, center, match.Id == character));
            }
            if (PvpMapCalibration.Fit(mapAnchors, 7 * map->Scale) is { } fit)
            {
                var local = fit.Project(combat.Self.Xz);
                if (local.X < min.X || local.Y < min.Y || local.X > max.X || local.Y > max.Y) return;
                crystalMatches = fit.Matches;
                crystalFit = fit;
            }
        }
        if (crystalFit is { } calibration)
            DrawRadar(calibration.View(min, max, combat.Self.Xz), opt, true, true);
    }

    private void CollectMapPins(AtkUldManager* manager, Vector2 min, Vector2 max, float scale, int depth, ref int budget)
    {
        if (depth >= 5 || manager->NodeList == null || manager->NodeListCount > 1024) return;
        for (var i = 0; i < manager->NodeListCount && --budget > 0; i++)
        {
            var node = manager->NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            if ((int)node->Type >= 1000)
            {
                var child = node->GetAsAtkComponentNode();
                if (child != null && child->Component != null)
                    CollectMapPins(&child->Component->UldManager, min, max, scale, depth + 1, ref budget);
                continue;
            }
            if (node->Type != NodeType.Image || node->Width is < 4 or > 128 || node->Height is < 4 or > 128) continue;
            var icon = ((AtkImageNode*)node);
            var parts = icon->PartsList;
            if (parts == null || parts->Parts == null || icon->PartId >= parts->PartCount) continue;
            var asset = parts->Parts[icon->PartId].UldAsset;
            if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource ||
                asset->AtkTexture.Resource == null) continue;
            var id = asset->AtkTexture.Resource->IconId;
            var key = id switch
            {
                60443 => 0u,
                >= 62019 and <= 62042 or >= 62119 and <= 62142 or >= 62819 and <= 62842 => id % 100,
                _ => uint.MaxValue,
            };
            if (key == uint.MaxValue) continue;
            var center = Center(node, scale);
            if (center.X < min.X || center.Y < min.Y || center.X > max.X || center.Y > max.Y) continue;
            if (!mapPins.TryAdd(key, center) && Vector2.DistanceSquared(mapPins[key], center) > 9)
                mapPins[key] = new(float.NaN);
        }
    }
}
