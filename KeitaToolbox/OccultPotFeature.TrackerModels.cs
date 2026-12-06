using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace KeitaToolbox;

internal sealed partial class OccultPotFeature
{
    private struct SyncContext
    {
        public string Fingerprint;
        public string[] LookupFingerprints;
        public ushort Datacenter;
        public uint Territory;
        public uint Server;
        public uint FateID;
        public int FateTimestamp;
        public ushort NorthFateID;
        public ushort SouthFateID;
        public PotObs North;
        public PotObs South;

        public readonly bool HasObservation =>
            (North.Observed && North.Spawn > 0) || (South.Observed && South.Spawn > 0);
    }

    private readonly struct PotObs
    {
        public bool Observed { get; init; }
        public long Spawn    { get; init; }
        public long Death    { get; init; }
        public long LastSeen { get; init; }

        public static PotObs From(Pot pot) => new()
        {
            Observed = pot.LocallyObserved,
            Spawn    = pot.SpawnTime,
            Death    = pot.DeathTime,
            LastSeen = pot.LastSeenAlive
        };
    }

    private class TrackerRow
    {
        [JsonProperty("id")]
        public long RowID { get; set; }

        [JsonProperty("territory")]
        public uint Territory { get; set; }

        [JsonProperty("datacenter")]
        public ushort Datacenter { get; set; }

        [JsonProperty("tracker_id")]
        public string TrackerID = string.Empty;

        [JsonProperty("last_update")]
        public long LastUpdate;

        [JsonProperty("last_fate")]
        public string LastFateHash = string.Empty;

        [JsonProperty("server")]
        public uint Server;

        [JsonProperty("fate")]
        public uint Fate;

        [JsonProperty("fate_timestamp")]
        public int FateTimestamp;

        [JsonProperty("pot_history")]
        public string PotHistory = string.Empty;
    }

    private struct SharedPot
    {
        [JsonProperty("fate_id")]
        public uint FateID { get; set; }

        [JsonProperty("spawn_time")]
        public long SpawnTime { get; set; }

        [JsonProperty("death_time")]
        public long DeathTime { get; set; }

        [JsonProperty("last_seen")]
        public long LastSeen { get; set; }
    }

    private class UploadPot
    {
        [JsonProperty("fate_id")]
        public uint FateID;

        [JsonProperty("spawn_time")]
        public long SpawnTime;

        [JsonProperty("death_time")]
        public long DeathTime;

        [JsonProperty("last_seen")]
        public long LastSeen;

        [JsonProperty("respawn_times")]
        public long[] RespawnTimes = [];

        public static UploadPot From(uint fateID, PotObs obs) => new()
        {
            FateID    = fateID,
            SpawnTime = obs.Observed ? obs.Spawn    : -1,
            DeathTime = obs.Observed ? obs.Death    : 0,
            LastSeen  = obs.Observed ? obs.LastSeen : -1
        };
    }

    private static string ComputeHash(uint dcID, uint fateID, int timestamp)
    {
        Span<byte> buffer = stackalloc byte[12];
        BitConverter.TryWriteBytes(buffer[..4],  dcID);
        BitConverter.TryWriteBytes(buffer[4..8], fateID);
        BitConverter.TryWriteBytes(buffer[8..],  timestamp);

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(buffer, hash);

        var sb = new StringBuilder(64);
        foreach (var b in hash)
            sb.Append(b.ToString("X2"));
        return sb.ToString();
    }

    private static string BuildLastFateFilter(SyncContext context)
    {
        var hashes = context.LookupFingerprints;
        return hashes is { Length: > 1 }
            ? $"last_fate=in.({string.Join(',', hashes)})"
            : $"last_fate=eq.{context.Fingerprint}";
    }

    private TrackerRow SelectTracker(TrackerRow[] rows, SyncContext context)
    {
        var candidates = new OccultTrackerCandidate[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            candidates[i] = new OccultTrackerCandidate(
                row.RowID,
                row.Datacenter,
                row.Server,
                row.LastUpdate);
        }

        var selectedIndex = OccultTrackerDatacenterPolicy.SelectBestIndex(
            candidates,
            currentTracker?.RowID ?? 0,
            context.Server,
            context.Datacenter);
        return rows[selectedIndex >= 0 ? selectedIndex : 0];
    }

    private static SharedPot[]? ParseSharedPotHistory(TrackerRow row)
    {
        if (string.IsNullOrEmpty(row.PotHistory)) return null;

        try
        {
            return JsonConvert.DeserializeObject<SharedPot[]>(row.PotHistory);
        }
        catch
        {
            return null;
        }
    }
}
