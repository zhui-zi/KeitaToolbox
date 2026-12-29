using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;

namespace KeitaToolbox;

internal enum AutoDigRunMode
{
    ReturnToBase,
    ReenterCurrentIslandWhenTimeLow,
    AlternateIslands,
    // Retained for deserialization of pre-merge CN configurations; normalized on load.
    CrossDataCenter
}

internal static class AutoDigRunModePolicy
{
    internal const uint SouthTerritory = 1252;
    internal const uint NorthTerritory = 1346;

    internal static AutoDigRunMode NormalizeMode(AutoDigRunMode mode) =>
        mode == AutoDigRunMode.CrossDataCenter
            ? AutoDigRunMode.ReenterCurrentIslandWhenTimeLow
            : mode;

    internal static uint? SelectIslandDestination(
        AutoDigRunMode mode,
        uint currentTerritory,
        float? islandTimeLeftSeconds) => NormalizeMode(mode) switch
    {
        AutoDigRunMode.ReenterCurrentIslandWhenTimeLow
            when currentTerritory is SouthTerritory or NorthTerritory &&
                 IslandTransferPolicy.ShouldForceReenter(islandTimeLeftSeconds) => currentTerritory,
        AutoDigRunMode.AlternateIslands when currentTerritory == SouthTerritory => NorthTerritory,
        AutoDigRunMode.AlternateIslands when currentTerritory == NorthTerritory => SouthTerritory,
        _ => null
    };

    internal static AutoDigRunMode ResolveLegacyMode(
        AutoDigRunMode configuredMode,
        bool? legacyCrossDataCenter,
        bool? legacyReenterCurrentIsland) =>
        legacyCrossDataCenter == true || legacyReenterCurrentIsland == true
            ? AutoDigRunMode.ReenterCurrentIslandWhenTimeLow
            : NormalizeMode(configuredMode);
}

internal static class IslandTransferPolicy
{
    private const float ForcedReenterThresholdSeconds = 90 * 60;

    internal static bool ShouldForceReenter(float? islandTimeLeftSeconds) =>
        islandTimeLeftSeconds is > 0 and < ForcedReenterThresholdSeconds;
}

internal readonly record struct OccultTrackerCandidate(
    long RowID,
    ushort Datacenter,
    uint Server,
    long LastUpdate);

internal static class OccultTrackerDatacenterPolicy
{
    internal const byte ChinaRegionID = 5;
    internal const ushort CanonicalChinaDataCenterID = 101;
    private static readonly ushort[] ChinaDataCenterIDs = [101, 102, 103, 104];

    internal static bool IsChinaDataCenter(ushort dataCenterID, byte regionID) =>
        regionID == ChinaRegionID || dataCenterID is 101 or 102 or 103 or 104;

    // Upstream OccultTrackerV3 still keys CN rows by legacy DC IDs (101..104);
    // merged CN worlds all report under DC 101, so normalize CN writes to 101.
    internal static ushort NormalizeUploadDataCenter(ushort dataCenterID, byte regionID) =>
        IsChinaDataCenter(dataCenterID, regionID)
            ? CanonicalChinaDataCenterID
            : dataCenterID;

    // Query canonical 101 plus legacy 102..104 (and any future CN DC ID) in one request
    // so un-updated clients/rows remain readable after the CN datacenter merge.
    internal static ushort[] GetQueryDataCenters(ushort rawDataCenterID, byte regionID)
    {
        if (IsChinaDataCenter(rawDataCenterID, regionID))
        {
            if (rawDataCenterID != 0 && Array.IndexOf(ChinaDataCenterIDs, rawDataCenterID) < 0)
                return [101, 102, 103, 104, rawDataCenterID];

            return [101, 102, 103, 104];
        }

        return rawDataCenterID > 0 ? [rawDataCenterID] : [];
    }

    internal static ushort ResolvePatchDataCenter(ushort rowDataCenterID, ushort uploadDataCenterID) =>
        rowDataCenterID > 0 ? rowDataCenterID : uploadDataCenterID;

    internal static string? BuildCrowdsourceUrl(
        string baseUrl,
        ushort dataCenterID,
        byte regionID,
        uint zoneServerID)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || zoneServerID == 0)
            return null;

        var trimmedBase = baseUrl.TrimEnd('/');
        var effectiveRegion = regionID > 0
            ? regionID
            : IsChinaDataCenter(dataCenterID, 0)
                ? ChinaRegionID
                : (byte)0;
        if (effectiveRegion > 0)
            return $"{trimmedBase}/region/{effectiveRegion}/instance/{zoneServerID}";

        return dataCenterID > 0
            ? $"{trimmedBase}/dc/{dataCenterID}/instance/{zoneServerID}"
            : null;
    }

    internal static int SelectBestIndex(
        IReadOnlyList<OccultTrackerCandidate> candidates,
        long currentRowID,
        uint preferredServerID,
        ushort canonicalDataCenterID)
    {
        if (candidates.Count == 0)
            return -1;

        if (currentRowID > 0)
        {
            for (var i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].RowID == currentRowID)
                    return i;
            }
        }

        var bestIndex = 0;
        for (var i = 1; i < candidates.Count; i++)
        {
            if (IsBetterCandidate(
                    candidates[i],
                    candidates[bestIndex],
                    preferredServerID,
                    canonicalDataCenterID))
            {
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private static bool IsBetterCandidate(
        OccultTrackerCandidate candidate,
        OccultTrackerCandidate currentBest,
        uint preferredServerID,
        ushort canonicalDataCenterID)
    {
        if (preferredServerID > 0)
        {
            var candidateServerMatch = candidate.Server == preferredServerID;
            var bestServerMatch = currentBest.Server == preferredServerID;
            if (candidateServerMatch != bestServerMatch)
                return candidateServerMatch;
        }

        if (canonicalDataCenterID > 0)
        {
            var candidateCanonical = candidate.Datacenter == canonicalDataCenterID;
            var bestCanonical = currentBest.Datacenter == canonicalDataCenterID;
            if (candidateCanonical != bestCanonical)
                return candidateCanonical;
        }

        if (candidate.LastUpdate != currentBest.LastUpdate)
            return candidate.LastUpdate > currentBest.LastUpdate;

        return candidate.RowID > currentBest.RowID;
    }
}

internal static class AethernetMenuPolicy
{
    private const uint OccultNorthTerritory = 1346;

    internal static bool TryGetCrescentMenuIndex(
        uint territoryID,
        uint dataID,
        byte libraryIndex,
        out byte index)
    {
        if (territoryID != OccultNorthTerritory)
        {
            index = libraryIndex;
            return true;
        }

        index = dataID switch
        {
            5571 => 0,
            5576 => 1,
            5572 => 2,
            5573 => 3,
            5574 => 4,
            5575 => 5,
            _    => byte.MaxValue
        };
        return index != byte.MaxValue;
    }
}

internal static class AutoInvitePolicy
{
    internal static bool? ResolveRuntimeCommand(string argument, bool current) =>
        argument.Trim().ToLowerInvariant() switch
        {
            "on" => true,
            "off" => false,
            "" or "toggle" => !current,
            _ => null,
        };

    internal static bool CanInvite(
        bool featureEnabled,
        bool runtimeEnabled,
        bool betweenAreas,
        bool hasLocalPlayer,
        bool hasGroup,
        int memberCount,
        bool isPartyLeader,
        bool targetAlreadyInParty,
        bool hasPendingInvitation) =>
        featureEnabled &&
        runtimeEnabled &&
        !betweenAreas &&
        hasLocalPlayer &&
        hasGroup &&
        memberCount is >= 0 and < 8 &&
        (memberCount == 0 || isPartyLeader) &&
        !targetAlreadyInParty &&
        !hasPendingInvitation;
}

internal static class AutoAcceptRaisePolicy
{
    private static readonly Regex RaisePromptRegex = new(
        @"要接受.*的救助吗？",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    internal static bool MatchesPrompt(string promptText) => RaisePromptRegex.IsMatch(promptText);

    internal static bool CanAccept(
        bool featureEnabled,
        bool inOccultCrescent,
        bool localPlayerDead,
        bool betweenAreas,
        string promptText) =>
        featureEnabled &&
        inOccultCrescent &&
        localPlayerDead &&
        !betweenAreas &&
        MatchesPrompt(promptText);
}

internal static class OccultAutoDiscardPolicy
{
    internal const long ReadyGraceMs = 2_000;

    internal static string? BuildCommand(bool featureEnabled, uint territoryID, string groupName)
    {
        var normalizedGroupName = groupName.Trim();
        if (!featureEnabled ||
            territoryID is not 1252 and not 1346 ||
            normalizedGroupName.Length == 0 ||
            normalizedGroupName.IndexOfAny(['\r', '\n']) >= 0)
            return null;

        return $"/pdrdiscard {normalizedGroupName}";
    }

    internal static bool HasStableReadyState(
        bool dailyRoutinesLoaded,
        bool playerAvailable,
        bool stateAllowsInventoryAction,
        long readyDurationMs) =>
        dailyRoutinesLoaded &&
        playerAvailable &&
        stateAllowsInventoryAction &&
        readyDurationMs >= ReadyGraceMs;
}

internal static class OccultAutoBocchiPolicy
{
    internal static bool IsBaseAetheryteRoute(Vector3 crystal, IReadOnlyList<Vector3>? waypoints)
    {
        if (waypoints is not { Count: > 0 }) return false;

        // The crystal coordinates use rounded XZ and the landing point's elevation.
        var offset = waypoints[^1] - crystal;
        return MathF.Abs(offset.Y) <= 2f && offset.X * offset.X + offset.Z * offset.Z <= 0.25f * 0.25f;
    }

    internal static bool ShouldSchedule(bool featureEnabled, uint territoryID) =>
        featureEnabled && territoryID is 1252 or 1346;

    internal static string? BuildCommand(
        bool featureEnabled,
        uint territoryID,
        bool bocchiLoaded,
        bool playerAvailable,
        bool betweenAreas) =>
        ShouldSchedule(featureEnabled, territoryID) &&
        bocchiLoaded &&
        playerAvailable &&
        !betweenAreas
            ? "/bocchiillegal on"
            : null;
}

internal static class CurrencyExchangeConfirmationPolicy
{
    internal static bool MatchesPrompt(string promptText, string currencyName, string rewardName) =>
        !string.IsNullOrWhiteSpace(promptText) &&
        promptText.Contains(currencyName, StringComparison.OrdinalIgnoreCase) &&
        promptText.Contains(rewardName, StringComparison.OrdinalIgnoreCase);
}

internal static class CurrencyExchangeLocationPolicy
{
    internal const float InitialAetheryteRadius = 10f;

    internal static bool IsNearInitialAetheryte(Vector3 playerPosition, Vector3 aetherytePosition)
    {
        var deltaX = playerPosition.X - aetherytePosition.X;
        var deltaZ = playerPosition.Z - aetherytePosition.Z;
        return (deltaX * deltaX) + (deltaZ * deltaZ) <= InitialAetheryteRadius * InitialAetheryteRadius;
    }
}

internal static class CurrencyExchangeRetryPolicy
{
    internal static bool ShouldQueueAutomatic(int count, int stackCap, long now, long retryAfter) =>
        count >= stackCap && now >= retryAfter;
}

internal static class MagicPotStandbyPolicy
{
    internal const float DesiredOffsetRadius = 15f;
    internal const float ArrivalTolerance = 4f;

    internal static float GetOffsetRadius(
        Vector3 targetPosition,
        Vector3 fateCenter,
        float fateRadius)
    {
        var deltaX = targetPosition.X - fateCenter.X;
        var deltaZ = targetPosition.Z - fateCenter.Z;
        var centerOffset = MathF.Sqrt((deltaX * deltaX) + (deltaZ * deltaZ));
        var boundaryLimitedRadius = Math.Max(0f, fateRadius - centerOffset - ArrivalTolerance);
        return Math.Min(DesiredOffsetRadius, boundaryLimitedRadius);
    }
}

internal static class CurrencyExchangeBocchiPolicy
{
    internal static bool ShouldResume(
        bool wasEnabled,
        bool inOccultMap,
        bool automationBlocked,
        bool returnSuppressed) =>
        wasEnabled && inOccultMap && !automationBlocked && !returnSuppressed;
}

internal enum CofferHuntExecutor
{
    DailyRoutines,
    Bocchi,
}

internal enum CofferHuntHandoffMode
{
    InterruptForMagicPot = 0,
    FinishCurrentHunt    = 1,
}

internal static class CofferHuntHandoffPolicy
{
    internal const long LeadSeconds = 300;

    internal static bool IsMagicPotDue(long now, long nextSpawnTime) =>
        nextSpawnTime > 0 && nextSpawnTime - now < LeadSeconds;

    internal static bool ShouldInterrupt(
        CofferHuntHandoffMode mode,
        long now,
        long nextSpawnTime) =>
        mode == CofferHuntHandoffMode.InterruptForMagicPot &&
        IsMagicPotDue(now, nextSpawnTime);
}

internal enum CurrencyExchangeReward
{
    UltimateFixative,
    OldCoffer,
}

internal readonly record struct CurrencyExchangeSpec(
    string CurrencyName,
    uint CurrencyItemID,
    uint EventID,
    int Cost,
    string RewardName,
    uint RewardItemID);

internal static class CurrencyExchangeCatalog
{
    private const uint UltimateFixativeItemID = 51978;
    private const uint OldCofferItemID = 47740;

    private static readonly CurrencyExchangeSpec[] NorthFixativeExchanges =
    [
        new("十二城邦白银币", 51975, 0x1B0614, 1200, "终极固定剂", UltimateFixativeItemID),
        new("十二城邦白金币", 51976, 0x1B0615, 1920, "终极固定剂", UltimateFixativeItemID),
    ];

    private static readonly CurrencyExchangeSpec[] NorthCofferExchanges =
    [
        new("十二城邦白银币", 51975, 0x1B0614, 40, "辅助道具：古旧的钱箱", OldCofferItemID),
        new("十二城邦白金币", 51976, 0x1B0615, 50, "辅助道具：古旧的钱箱", OldCofferItemID),
    ];

    private static readonly CurrencyExchangeSpec[] SouthCofferExchanges =
    [
        new("十二城邦银币", 45043, 0x1B05B0, 40, "辅助道具：古旧的钱箱", OldCofferItemID),
        new("十二城邦金币", 45044, 0x1B05B2, 50, "辅助道具：古旧的钱箱", OldCofferItemID),
    ];

    internal static IReadOnlyList<CurrencyExchangeSpec> Get(uint territoryID, CurrencyExchangeReward reward) =>
        (territoryID, reward) switch
        {
            (1252, CurrencyExchangeReward.OldCoffer) => SouthCofferExchanges,
            (1346, CurrencyExchangeReward.OldCoffer) => NorthCofferExchanges,
            (1346, CurrencyExchangeReward.UltimateFixative) => NorthFixativeExchanges,
            _ => Array.Empty<CurrencyExchangeSpec>(),
        };
}

internal enum PotFateSupportJobTarget
{
    Ninja,
    Samurai,
}

internal static class PotFateSupportJobPolicy
{
    internal const long SwitchLeadSeconds = 1;
    private const long StartDetectionGraceSeconds = 30;

    internal static bool ShouldUseSupportJob(
        long now,
        long nextSpawnTime,
        bool participating,
        bool switchActive)
    {
        if (participating)
            return true;
        if (nextSpawnTime <= 0)
            return false;

        var remaining = nextSpawnTime - now;
        if (remaining is >= 0 and <= SwitchLeadSeconds)
            return true;

        return switchActive && remaining is >= -StartDetectionGraceSeconds and < 0;
    }
}

internal sealed class DrHuntStartConfirmation(Vector2 origin, float minimumDistance, long holdDurationMs)
{
    private long? candidateSince;
    private bool pathObserved;

    internal bool Update(
        long now,
        Vector2 position,
        bool betweenAreas,
        bool? pathRunning,
        bool routeMovementLocked)
    {
        if (pathRunning == true)
            pathObserved = true;

        if (routeMovementLocked)
        {
            candidateSince ??= now;
            return now - candidateSince.Value >= holdDurationMs;
        }

        var hasMovementEvidence = pathRunning is null || pathObserved;
        if (betweenAreas ||
            !hasMovementEvidence ||
            Vector2.Distance(position, origin) <= minimumDistance)
        {
            candidateSince = null;
            return false;
        }

        candidateSince ??= now;
        return now - candidateSince.Value >= holdDurationMs;
    }
}

internal sealed class BoundedRetryGate(int maxAttempts, long intervalMs, long timeoutMs)
{
    private int attempts;
    private long deadline;
    private long nextAttemptAt;

    internal bool Active => deadline != 0;

    internal void Start(long now)
    {
        attempts = 0;
        deadline = now + timeoutMs;
        nextAttemptAt = now;
    }

    internal bool TryTake(long now)
    {
        if (!Active || attempts >= maxAttempts || now >= deadline || now < nextAttemptAt)
            return false;

        attempts++;
        nextAttemptAt = now + intervalMs;
        return true;
    }

    internal bool IsExpired(long now) =>
        Active && (attempts >= maxAttempts || now >= deadline);

    internal void Clear()
    {
        attempts = 0;
        deadline = 0;
        nextAttemptAt = 0;
    }
}

internal static class CombatUtilityPolicy
{
    internal static float GetFrontlineRangeBonus(
        uint actionId,
        bool actionExists,
        bool isHostileMovementAction,
        float configuredBonus)
    {
        if (!actionExists || actionId is 34675 or 3573 or 2262 or 29513)
            return 0f;

        if (actionId == 29066 || isHostileMovementAction)
            return configuredBonus;

        return configuredBonus >= 2f ? 3f : configuredBonus;
    }
}
