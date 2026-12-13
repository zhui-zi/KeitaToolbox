using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace KeitaToolbox;

public enum TreasureDungeonKind
{
    DoorSelection,
    ShiftingWheel,
    Hypnoslot,
}

public enum TreasureForecastEventKind
{
    GateOpen,
    GateFail,
    WheelLow,
    WheelMedium,
    WheelHigh,
    WheelShift,
    WheelSpecial,
    WheelEnd,
    HypnoslotAllDiff,
    HypnoslotAllSame,
    HypnoslotPreserve,
    HypnoslotReroll,
    HypnoslotResume,
    HypnoslotEnd,
}

public readonly record struct TreasureTerritoryInfo(
    ushort TerritoryId,
    string Name,
    TreasureDungeonKind Kind);

public readonly record struct TreasureForecastResult(
    TreasureForecastEventKind Kind,
    string DungeonName,
    int Round,
    bool IsSuccess,
    string Summary,
    string TtsText);

internal static class TreasureForecastPolicy
{
    internal const uint GateEventFlag = 0x04482C03u;
    internal const uint WheelG10LevelId = 7_636_061u;
    internal const uint WheelG12LevelId = 8_508_181u;
    internal const uint WheelG15LevelId = 9_413_549u;
    internal const uint HypnoslotActorControlCategory = 407u;
    internal const ushort HypnoslotTerritoryId = 1279;
    internal const long DefaultDedupWindowMs = 1500;

    private static readonly int[] CandidateBodyOffsets = [0x00, 0x10, 0x20];

    private static readonly TreasureTerritoryInfo[] Territories =
    [
        new(588, "G8 水城宝物库", TreasureDungeonKind.DoorSelection),
        new(712, "G10 运河宝物库", TreasureDungeonKind.DoorSelection),
        new(725, "深绿 运河宝物库深层", TreasureDungeonKind.DoorSelection),
        new(794, "G10 运河宝物库神殿", TreasureDungeonKind.ShiftingWheel),
        new(879, "G12 梦羽宝境", TreasureDungeonKind.DoorSelection),
        new(924, "G12 梦羽宝殿", TreasureDungeonKind.ShiftingWheel),
        new(1000, "G14 惊奇百宝城", TreasureDungeonKind.DoorSelection),
        new(1123, "G15 厄尔庇斯育体宝殿", TreasureDungeonKind.ShiftingWheel),
        new(1209, "G17 加加财富天坑", TreasureDungeonKind.DoorSelection),
        new(1279, "G18 巡梦金库", TreasureDungeonKind.Hypnoslot),
    ];

    private static readonly Dictionary<ushort, TreasureTerritoryInfo> TerritoryMap = BuildTerritoryMap();

    private static Dictionary<ushort, TreasureTerritoryInfo> BuildTerritoryMap()
    {
        var map = new Dictionary<ushort, TreasureTerritoryInfo>(Territories.Length);
        foreach (var territory in Territories)
            map[territory.TerritoryId] = territory;
        return map;
    }

    public static IReadOnlyList<TreasureTerritoryInfo> SupportedTerritories => Territories;

    public static bool IsTreasureTerritory(ushort territoryId) =>
        TerritoryMap.ContainsKey(territoryId);

    public static bool TryGetTerritory(ushort territoryId, out TreasureTerritoryInfo territory) =>
        TerritoryMap.TryGetValue(territoryId, out territory);

    public static string GetTerritoryName(ushort territoryId) =>
        TerritoryMap.TryGetValue(territoryId, out var info) ? info.Name : "宝物库";

    public static bool TryParseRawPacket(
        ReadOnlySpan<byte> rawPacket,
        ushort territoryId,
        bool enableGate,
        bool enableWheel,
        out TreasureForecastResult result)
    {
        result = default;
        if (!enableGate && !enableWheel)
            return false;

        foreach (var bodyOffset in CandidateBodyOffsets)
        {
            if (rawPacket.Length < bodyOffset + 41)
                continue;

            if (enableWheel)
            {
                var levelId = BinaryPrimitives.ReadUInt32LittleEndian(rawPacket.Slice(bodyOffset + 24, 4));
                var wheelSource = levelId switch
                {
                    WheelG10LevelId => "G10 运河宝物库神殿",
                    WheelG12LevelId => "G12 梦羽宝殿",
                    WheelG15LevelId => "G15 厄尔庇斯育体宝殿",
                    _ => null,
                };

                if (wheelSource != null)
                {
                    var resultCode = rawPacket[bodyOffset + 40];
                    if (TryCreateWheelResult(wheelSource, resultCode, out result))
                        return true;
                }
            }

            if (enableGate)
            {
                var flag = BinaryPrimitives.ReadUInt32LittleEndian(rawPacket.Slice(bodyOffset + 16, 4));
                if (flag == GateEventFlag)
                {
                    var rawRound = BinaryPrimitives.ReadUInt32LittleEndian(rawPacket.Slice(bodyOffset + 32, 4));
                    var round = rawRound < int.MaxValue ? (int)rawRound + 1 : int.MaxValue;
                    var gateResult = rawPacket[bodyOffset + 40];
                    var open = gateResult == 1;
                    var dungeonName = GetTerritoryName(territoryId);
                    result = CreateGateResult(dungeonName, round, open);
                    return true;
                }
            }
        }

        return false;
    }

    public static bool TryParseHypnoslotActorControl(
        uint category,
        uint arg1,
        ushort territoryId,
        bool enableHypnoslot,
        out TreasureForecastResult result)
    {
        result = default;
        if (!enableHypnoslot ||
            category != HypnoslotActorControlCategory ||
            territoryId != HypnoslotTerritoryId ||
            arg1 > byte.MaxValue)
        {
            return false;
        }

        return (byte)arg1 switch
        {
            156 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.HypnoslotAllDiff,
                    "G18 巡梦金库",
                    0,
                    true,
                    "巡梦金库：各不相同（继续）",
                    "巡梦金库，各不相同，继续"),
                out result),
            157 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.HypnoslotAllSame,
                    "G18 巡梦金库",
                    0,
                    true,
                    "巡梦金库：全部相同（大奖继续）",
                    "巡梦金库，全部相同，大奖继续"),
                out result),
            158 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.HypnoslotPreserve,
                    "G18 巡梦金库",
                    0,
                    true,
                    "巡梦金库：保留（继续）",
                    "巡梦金库，保留，继续"),
                out result),
            159 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.HypnoslotReroll,
                    "G18 巡梦金库",
                    0,
                    true,
                    "巡梦金库：重摇（继续）",
                    "巡梦金库，重摇，继续"),
                out result),
            160 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.HypnoslotEnd,
                    "G18 巡梦金库",
                    0,
                    false,
                    "巡梦金库：结束退场",
                    "巡梦金库，结束退场"),
                out result),
            161 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.HypnoslotResume,
                    "G18 巡梦金库",
                    0,
                    true,
                    "巡梦金库：逆转复活（继续）",
                    "巡梦金库，逆转复活，继续"),
                out result),
            _ => false,
        };
    }

    public static TreasureForecastResult CreateGateResult(string dungeonName, int round, bool open)
    {
        var normalizedRound = Math.Max(1, round);
        return open
            ? new TreasureForecastResult(
                TreasureForecastEventKind.GateOpen,
                dungeonName,
                normalizedRound,
                true,
                $"第 {normalizedRound} 轮开门成功",
                $"第{normalizedRound}轮开门成功")
            : new TreasureForecastResult(
                TreasureForecastEventKind.GateFail,
                dungeonName,
                normalizedRound,
                false,
                $"第 {normalizedRound} 轮开门失败（退场）",
                $"第{normalizedRound}轮开门失败，准备退场");
    }

    public static bool TryCreateWheelResult(
        string dungeonName,
        byte resultCode,
        out TreasureForecastResult result)
    {
        result = default;
        return resultCode switch
        {
            191 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.WheelLow,
                    dungeonName,
                    0,
                    true,
                    "转盘结果：低级魔物（继续）",
                    "转盘结果，低级魔物"),
                out result),
            192 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.WheelMedium,
                    dungeonName,
                    0,
                    true,
                    "转盘结果：中级魔物（继续）",
                    "转盘结果，中级魔物"),
                out result),
            193 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.WheelHigh,
                    dungeonName,
                    0,
                    true,
                    "转盘结果：高级魔物（继续）",
                    "转盘结果，高级魔物"),
                out result),
            194 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.WheelShift,
                    dungeonName,
                    0,
                    true,
                    "转盘结果：强敌来袭（继续）",
                    "转盘结果，强敌来袭"),
                out result),
            195 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.WheelSpecial,
                    dungeonName,
                    0,
                    true,
                    "转盘结果：特殊魔物大奖（继续）",
                    "转盘结果，特殊魔物大奖"),
                out result),
            196 => Assign(
                new TreasureForecastResult(
                    TreasureForecastEventKind.WheelEnd,
                    dungeonName,
                    0,
                    false,
                    "转盘结果：退场结束",
                    "转盘结果，退场结束"),
                out result),
            _ => false,
        };
    }

    public static bool ShouldEmit(
        TreasureForecastResult candidate,
        TreasureForecastResult? lastResult,
        long nowMs,
        long lastEmittedAtMs,
        long dedupWindowMs = DefaultDedupWindowMs)
    {
        if (lastResult == null)
            return true;

        if (nowMs - lastEmittedAtMs >= Math.Max(0, dedupWindowMs))
            return true;

        var previous = lastResult.Value;
        return previous.Kind != candidate.Kind ||
               previous.Round != candidate.Round ||
               !string.Equals(previous.DungeonName, candidate.DungeonName, StringComparison.Ordinal);
    }

    public static string FormatPartyMessage(
        TreasureForecastResult result,
        string? prefix,
        int soundEffect)
    {
        var cleanPrefix = SanitizeText(prefix);
        var core = string.IsNullOrEmpty(cleanPrefix)
            ? result.Summary
            : $"{cleanPrefix} {result.Summary}";

        return soundEffect is >= 1 and <= 16
            ? $"{core} <se.{soundEffect}>"
            : core;
    }

    public static string FormatLocalMessage(TreasureForecastResult result) =>
        $"[挖宝预测] {result.DungeonName} - {result.Summary}";

    public static string FormatCustomTtsCommand(string? template, string text)
    {
        var cleanText = SanitizeText(text);
        if (cleanText.Length == 0)
            return string.Empty;

        var cleanTemplate = SanitizeText(template);
        if (cleanTemplate.Length == 0)
            return $"/edgetts speak {cleanText}";

        return cleanTemplate.Contains("{text}", StringComparison.OrdinalIgnoreCase)
            ? cleanTemplate.Replace("{text}", cleanText, StringComparison.OrdinalIgnoreCase)
            : $"{cleanTemplate} {cleanText}";
    }

    public static string SanitizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return text.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static bool Assign(TreasureForecastResult value, out TreasureForecastResult target)
    {
        target = value;
        return true;
    }
}
