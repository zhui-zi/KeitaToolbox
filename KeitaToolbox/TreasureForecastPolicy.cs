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
    HypnoslotPreview,
    HypnoslotRoll,
    HypnoslotReversal,
    HypnoslotShift,
    HypnoslotEnd,
}

public enum HypnoslotSymbol
{
    Heartbreak,
    SmallDiamond,
    TripleDiamond,
    FinalDiamond,
    Chest,
    Rainbow,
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

internal sealed class HypnoslotMapEffectTracker
{
    private const long ReelCollectTimeoutMs = 5000;

    private readonly HypnoslotSymbol[] previewReels = new HypnoslotSymbol[3];
    private readonly HypnoslotSymbol[] revealReels = new HypnoslotSymbol[3];
    private readonly HypnoslotSymbol[] reversalReels = new HypnoslotSymbol[3];
    private int previewCount;
    private long lastPreviewAtMs;
    private int revealCount;
    private long lastRevealAtMs;
    private int reversalCount;
    private long lastReversalAtMs;

    public void Reset()
    {
        previewCount = 0;
        lastPreviewAtMs = 0;
        revealCount = 0;
        lastRevealAtMs = 0;
        reversalCount = 0;
        lastReversalAtMs = 0;
    }

    public bool TryProcess(
        uint index,
        uint flags,
        long nowMs,
        out TreasureForecastResult result)
    {
        result = default;

        if (TreasureForecastPolicy.IsHypnoslotShiftMapEffect(index, flags))
        {
            Reset();
            result = TreasureForecastPolicy.CreateHypnoslotShiftResult();
            return true;
        }

        if (TreasureForecastPolicy.IsHypnoslotPreStageFlags(flags))
        {
            return TryCollectReel(
                index,
                nowMs,
                previewReels,
                ref previewCount,
                ref lastPreviewAtMs,
                HypnoslotRollStage.Preview,
                out result);
        }

        if (TreasureForecastPolicy.IsHypnoslotReversalFlags(flags))
        {
            return TryCollectReel(
                index,
                nowMs,
                reversalReels,
                ref reversalCount,
                ref lastReversalAtMs,
                HypnoslotRollStage.Reversal,
                out result);
        }

        if (TreasureForecastPolicy.IsHypnoslotReelRevealFlags(flags))
        {
            return TryCollectReel(
                index,
                nowMs,
                revealReels,
                ref revealCount,
                ref lastRevealAtMs,
                HypnoslotRollStage.Reveal,
                out result);
        }

        return false;
    }

    private static bool TryCollectReel(
        uint index,
        long nowMs,
        HypnoslotSymbol[] buffer,
        ref int count,
        ref long lastAtMs,
        HypnoslotRollStage stage,
        out TreasureForecastResult result)
    {
        result = default;
        if (!TreasureForecastPolicy.TryGetHypnoslotSymbol(index, out var symbol))
            return false;

        if (count > 0 && nowMs - lastAtMs > ReelCollectTimeoutMs)
            count = 0;

        buffer[count++] = symbol;
        lastAtMs = nowMs;

        if (count < 3)
            return false;

        var s1 = buffer[0];
        var s2 = buffer[1];
        var s3 = buffer[2];
        count = 0;
        lastAtMs = 0;
        result = TreasureForecastPolicy.CreateHypnoslotRollResult(s1, s2, s3, stage);
        return true;
    }
}

public enum HypnoslotRollStage
{
    Preview,
    Reveal,
    Reversal,
}

internal static class TreasureForecastPolicy
{
    internal const uint GateEventFlag = 0x04482C03u;
    internal const uint WheelG10LevelId = 7_636_061u;
    internal const uint WheelG12LevelId = 8_508_181u;
    internal const uint WheelG15LevelId = 9_413_549u;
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

    public static uint CombineMapEffectFlags(ushort state, ushort timelineIndex)
    {
        var high = Math.Max(state, timelineIndex);
        var low = Math.Min(state, timelineIndex);
        return ((uint)high << 16) | low;
    }

    public static bool IsHypnoslotPreStageFlags(uint flags) =>
        flags is 0x00020001u or 0x00040002u;

    public static bool IsHypnoslotReversalFlags(uint flags) =>
        flags == 0x40000010u;

    public static bool IsHypnoslotReelRevealFlags(uint flags) =>
        (flags & 0xFFFFu) == 0x0010u &&
        (flags >> 16) >= 0x0020u &&
        flags != 0x40000010u;

    public static bool IsHypnoslotShiftMapEffect(uint index, uint flags)
    {
        if (index is >= 0x15u and <= 0x1Au)
            return false;

        return flags is
            0x00800040u or
            0x01000080u or
            0x02000100u or
            0x04000200u or
            0x08000400u or
            0x10000800u or
            0x20001000u or
            0x40002000u or
            0x80004000u;
    }

    public static bool TryGetHypnoslotSymbol(uint index, out HypnoslotSymbol symbol)
    {
        switch (index)
        {
            case 0x00u or 0x07u or 0x0Eu or 0x1Bu:
                symbol = HypnoslotSymbol.Heartbreak;
                return true;
            case 0x01u or 0x06u or 0x08u or 0x0Du or 0x0Fu or 0x14u or 0x1Cu:
                symbol = HypnoslotSymbol.SmallDiamond;
                return true;
            case 0x02u or 0x09u or 0x10u or 0x1Du:
                symbol = HypnoslotSymbol.TripleDiamond;
                return true;
            case 0x03u or 0x0Au or 0x11u or 0x1Eu:
                symbol = HypnoslotSymbol.FinalDiamond;
                return true;
            case 0x04u or 0x0Bu or 0x12u or 0x1Fu:
                symbol = HypnoslotSymbol.Chest;
                return true;
            case 0x05u or 0x0Cu or 0x13u:
                symbol = HypnoslotSymbol.Rainbow;
                return true;
            default:
                symbol = default;
                return false;
        }
    }

    public static string GetHypnoslotSymbolName(HypnoslotSymbol symbol) => symbol switch
    {
        HypnoslotSymbol.Heartbreak => "心碎",
        HypnoslotSymbol.SmallDiamond => "小钻",
        HypnoslotSymbol.TripleDiamond => "三钻",
        HypnoslotSymbol.FinalDiamond => "终钻",
        HypnoslotSymbol.Chest => "宝箱",
        HypnoslotSymbol.Rainbow => "彩",
        _ => symbol.ToString(),
    };

    public static TreasureForecastResult CreateHypnoslotRollResult(
        HypnoslotSymbol first,
        HypnoslotSymbol second,
        HypnoslotSymbol third,
        HypnoslotRollStage stage = HypnoslotRollStage.Reveal)
    {
        var n1 = GetHypnoslotSymbolName(first);
        var n2 = GetHypnoslotSymbolName(second);
        var n3 = GetHypnoslotSymbolName(third);
        var combo = $"{n1} / {n2} / {n3}";

        var isSuccess = true;
        string summaryBody;
        string ttsBody;

        if (first == second && second == third)
        {
            switch (first)
            {
                case HypnoslotSymbol.Heartbreak:
                    isSuccess = false;
                    summaryBody = $"{combo}（可能退场）";
                    ttsBody = "三个心碎，可能退场";
                    break;
                case HypnoslotSymbol.SmallDiamond:
                    summaryBody = $"{combo}（中梦悦性）";
                    ttsBody = "三个小钻，中梦悦性";
                    break;
                case HypnoslotSymbol.TripleDiamond:
                    summaryBody = $"{combo}（大梦安神）";
                    ttsBody = "三个三钻，大梦安神";
                    break;
                case HypnoslotSymbol.FinalDiamond:
                    summaryBody = $"{combo}（终梦修身）";
                    ttsBody = "三个终钻，终梦修身";
                    break;
                case HypnoslotSymbol.Chest:
                    summaryBody = $"{combo}（奇梦抚心）";
                    ttsBody = "三个宝箱，奇梦抚心";
                    break;
                case HypnoslotSymbol.Rainbow:
                    summaryBody = $"{combo}（大奖）";
                    ttsBody = "三个彩，大奖";
                    break;
                default:
                    summaryBody = combo;
                    ttsBody = $"{n1}，{n2}，{n3}";
                    break;
            }
        }
        else
        {
            summaryBody = combo;
            ttsBody = $"{n1}，{n2}，{n3}";
        }

        if (stage == HypnoslotRollStage.Preview)
        {
            return new TreasureForecastResult(
                TreasureForecastEventKind.HypnoslotPreview,
                "G18 巡梦金库",
                0,
                isSuccess,
                $"预告：{summaryBody}",
                $"下轮预告，{ttsBody}");
        }

        if (stage == HypnoslotRollStage.Reversal)
        {
            return new TreasureForecastResult(
                TreasureForecastEventKind.HypnoslotReversal,
                "G18 巡梦金库",
                0,
                isSuccess,
                $"逆转变动：{summaryBody}",
                $"逆转变动，{ttsBody}");
        }

        var kind = isSuccess
            ? TreasureForecastEventKind.HypnoslotRoll
            : TreasureForecastEventKind.HypnoslotEnd;
        return new TreasureForecastResult(
            kind,
            "G18 巡梦金库",
            0,
            isSuccess,
            summaryBody,
            ttsBody);
    }

    public static TreasureForecastResult CreateHypnoslotShiftResult() =>
        new(
            TreasureForecastEventKind.HypnoslotShift,
            "G18 巡梦金库",
            0,
            true,
            "变动",
            "巡梦金库，变动");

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
               !string.Equals(previous.Summary, candidate.Summary, StringComparison.Ordinal) ||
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
