using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KeitaToolbox;

// Earlier development builds used incompatible field types under the same configuration key.
internal sealed class PvpSettingsConverter : JsonConverter<PvpSettings>
{
    public override bool CanWrite => false;

    public override void WriteJson(JsonWriter writer, PvpSettings? value, JsonSerializer serializer) =>
        throw new NotSupportedException();

    public override PvpSettings ReadJson(JsonReader reader, Type objectType, PvpSettings? existingValue,
        bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null) return new();
        var root = JObject.Load(reader);
        foreach (var property in root.Descendants().OfType<JProperty>()
            .Where(p => p.Name == "$type" || p.Value.Type == JTokenType.Null).ToArray())
            property.Remove();
        var finish = root["Finish"] as JObject;
        if (root["Schema"] == null && (root["Radar"] is JObject || root["Enabled"]?.Type == JTokenType.Boolean ||
            root["Sync"] is JObject || (root["Limit"] as JObject)?["Jobs"] is JObject ||
            (root["Rotation"] as JObject)?["Aoe"]?.Type == JTokenType.Boolean ||
            finish?["SmitePercent"]?.Type == JTokenType.Boolean || finish?["SmiteAbsolute"] != null))
            Upgrade(root);
        var result = new PvpSettings();
        using var data = root.CreateReader();
        serializer.Populate(data, result);
        result.Normalize();
        return result;
    }

    private static void Copy(JObject from, JObject to, params (string Old, string New)[] aliases)
    {
        foreach (var (source, dest) in aliases)
            if (from[source] is { Type: not JTokenType.Null } value) to[dest] = value.DeepClone();
    }

    private static JArray Names(JToken? text) => new((text?.ToString() ?? "")
        .Split([',', '，', ';', '；', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    private static void Upgrade(JObject root)
    {
        var r = root["Rotation"] as JObject ?? new();
        var t = root["Targets"] as JObject ?? new();
        var s = root["Survival"] as JObject ?? new();
        var f = root["Finish"] as JObject ?? new();
        var l = root["Limit"] as JObject ?? new();
        var m = root["Marks"] as JObject ?? new();
        var d = root["Radar"] as JObject ?? new();
        var a = root["Sync"] as JObject ?? new();
        var enabled = root.Value<bool>("Enabled");
        var rotate = enabled && r.Value<bool>("Enabled");
        Copy(root, r, ("Tooltips", "Tooltips"), ("ShowNextTarget", "TeachTargetName"), ("ShowAdvice", "TeachName"));
        root["Log"] = root.Value<bool>("ChatLog") || root.Value<bool>("Debug");
        root["FastScan"] = root.Value<int?>("ScanMs") is <= 16;
        Copy(root, r, ("ShowControl", "ShowControl"), ("HighlightNext", "Highlight"), ("TintDisabled", "TintDisabled"),
            ("ShowBar", "ShowBar"), ("BarCycle", "Cycle"), ("ShowToast", "Toast"), ("ShowNext", "ShowNext"),
            ("ShowCooldowns", "ShowCooldown"), ("ShowTimeline", "ShowTimeline"), ("OnlyInDuty", "OnlyInDuty"));
        r["Locked"] = root.Value<bool>("LockHud") || root.Value<bool>("LockControl");
        Copy(r, r, ("StartOnMatch", "AutoStart"), ("StopOnEnd", "AutoEnd"), ("StopOnJobChange", "StopOnJob"),
            ("StopOnCutscene", "StopCutscene"), ("StopAfterCombat", "StopAfter"), ("OutOfCombatSeconds", "StopSeconds"),
            ("UseAbilities", "Abilities"), ("UseRoleAction", "RoleActions"), ("UseMovement", "Movement"),
            ("AutoHeal", "HealAllies"), ("MatchDuties", "Duties"));
        if (!rotate) r["Mode"] = 0;
        if (r["Aoe"]?.Type == JTokenType.Boolean)
            r["Aoe"] = !r.Value<bool>("Aoe") ? 0 : r.Value<bool>("CleaveOnly") ? 1 : 2;
        var immunity = new JArray();
        if (r["Jobs"] is JObject jobs)
            foreach (var p in jobs.Properties())
            {
                if (!uint.TryParse(p.Name, out var id) || p.Value is not JObject o) continue;
                Copy(o, o, ("CleanseAlly", "Esuna"), ("CoverAlly", "Guardian"), ("CoverHp", "GuardianHp"),
                    ("CoverDuringLimit", "HallowedGuardian"), ("CoverLimitHp", "HallowedHp"), ("SmiteHp", "Smite"),
                    ("JumpEngage", "Jump"), ("StunAny", "MineuchiAny"), ("DashEngage", "Dash"),
                    ("EarlyCommunio", "ImmediateCommunio"), ("PerfectioHp", "Perfectio"), ("XenoHigh", "HighHp"),
                    ("XenoLow", "LowHp"), ("TemperaHp", "Tempera"), ("UseRoleAbility", "RoleActions"));
                if (o.Value<bool>("IgnoreImmunity")) immunity.Add(id);
                if (id == 27) Copy(o, l, ("Phoenix", "PreferPhoenix"));
            }
        r["IgnoreImmune"] = immunity;
        Copy(t, t, ("UpdateMs", "Interval"), ("Guarded", "SkipGuard"), ("Protected", "ExcludeProtected"), ("Chiten", "AvoidChiten"));
        t["ExcludedNames"] = Names(t["ExcludedNames"]);
        Copy(s, s, ("HoldGuard", "LockGuard"), ("DragoonRadius", "DragoonRange"), ("PurifyMinMs", "PurifyMin"),
            ("PurifyMaxMs", "PurifyMax"), ("AoeActions", "AreaActions"), ("Recover", "Recuperate"),
            ("RecoverHp", "HealHp"), ("SkipLivingDead", "SkipHealWalking"), ("LivingDeadMs", "HealAdvance"),
            ("NinjaHeal", "HealOnNinja"), ("Shield", "Shields"), ("SkipShields", "DisabledShields"),
            ("Cover", "Guardian"), ("TrackSamuraiLb", "TrackGauge"));
        s["Protected"] = Names(s["CoverNames"]);
        s["ListedOnly"] = s["Protected"]!.HasValues;
        s["HealByLoss"] = s.Value<int>("MissingHp") > 0;
        if (!s.Value<bool>("HealByLoss")) s["MissingHp"] = 15000;
        Copy(r, s, ("ReserveHealing", "HoldGcd"), ("SprintWithoutTarget", "SprintWithoutTarget"));
        s["Defensives"] = rotate && r.Value<bool>("Defensives");
        s["Sprint"] = rotate && r.Value<bool>("Sprint");
        Copy(f, s, ("Counter", "Counter"), ("CounterRange", "CounterRange"), ("CounterSeconds", "Reapply"),
            ("SkipGuard", "SkipGuarded"), ("CounterJobs", "CounterJobs"), ("CounterStatuses", "CounterStatuses"),
            ("CounterActions", "Responses"));
        Copy(f, f, ("NinjaCurrent", "CurrentOnly"), ("NinjaMax", "NinjaHp"), ("NinjaMin", "NinjaFloor"),
            ("NinjaDelay", "Delay"), ("AllowMain", "UnmarkedCenter"), ("MultiRadius", "Radius"), ("MultiMinimum", "Minimum"),
            ("FollowSmite", "ChainSmite"), ("SetTarget", "SelectSamurai"), ("SetTarget", "SelectNinja"),
            ("PredictAllies", "Allied"), ("CreditMs", "AlliedMs"), ("CreditPercent", "AlliedPercent"),
            ("ShowSmite", "DrawSmite"), ("HoldSmite", "PauseDuringLb"));
        // The old threshold names overlap the new mode and percentage keys.
        var smiteMode = f["SmitePercent"];
        var smitePercent = f["SmiteHp"];
        f.Remove("SmitePercent");
        f.Remove("SmiteHp");
        if (smiteMode?.Type == JTokenType.Boolean) f["SmitePercentage"] = smiteMode;
        if (smitePercent != null) f["SmitePercent"] = smitePercent;
        Copy(f, f, ("SmiteAbsolute", "SmiteHp"));
        f["Samurai"] = f.Value<bool>("Multi") ? 2 : f.Value<bool>("Samurai") ? 1 : 0;
        Copy(l, l, ("PresetIpc", "AcceptPresets"), ("OptimizeWar", "OptimizeWarrior"), ("OptimizeDrk", "OptimizeKnight"),
            ("Log", "Chat"), ("Fires", "Uses"), ("Hits", "Affected"), ("Kills", "Defeated"));
        Copy(root, l, ("ShowLbHud", "Hud"), ("LockHud", "Locked"));
        l["Global"] = LegacyRule(l, false);
        if (l["Jobs"] is JObject rules && rules.HasValues)
        {
            var mapped = JObject.FromObject(PvpLbSettings.Presets(), new JsonSerializer());
            var edited = l["Edited"]?.Values<uint>().ToHashSet() ?? [];
            foreach (var p in rules.Properties())
            {
                if (!uint.TryParse(p.Name, out var id) || p.Value is not JObject rule) continue;
                if (rule.Value<bool>("UseGlobal")) mapped.Remove(p.Name);
                else mapped[p.Name] = LegacyRule(rule, edited.Contains(id));
            }
            l["Rules"] = mapped;
        }
        Copy(m, m, ("Samurai", "Chiten"), ("Approach", "Incoming"), ("Low", "Wounded"), ("FastSpeed", "RearSpeed"),
            ("ClusterHeight", "MaxHeight"), ("ClusterMinimum", "Minimum"), ("ClusterSelect", "SelectCluster"),
            ("ClusterSign", "ClusterSlot"), ("DarkKnight", "Knight"));
        m["LocalOnly"] = !m.Value<bool>("Share");
        foreach (var key in new[] { "Dancer", "Knight", "Rear" })
            if (m[key] is JObject alert)
            {
                var mode = alert.Value<int>("Mode");
                alert["Speak"] = enabled && mode is 1 or 3;
                alert["Send"] = enabled && mode is 2 or 3;
                Copy(m, alert, ("Cooldown", "Cooldown"));
            }
        Copy(d, d, ("World", "Radar"), ("TeamColors", "FollowTeam"), ("Jobs", "Job"), ("ShowName", "Names"),
            ("ShowSigns", "Signs"), ("Edge", "Edges"), ("Field", "Fields"), ("Incoming", "LinesSelf"),
            ("Friends", "LinesParty"), ("Target", "LinesTarget"), ("WatchDots", "ThreatDots"), ("Range", "Distance"),
            ("LineWidth", "PartyWidth"), ("CrystalMap", "MapIcons"), ("CrystalSkills", "Monitor"),
            ("Skills", "Cooldowns"), ("MaxFocus", "FocusCount"), ("SyncFocus", "FollowFocus"),
            ("FocusHeads", "FocusHead"), ("DancerDistance", "WarningRange"));
        Copy(root, d, ("ShowLbTimer", "Timer"));
        Copy(m, d, ("Custom", "Custom"), ("Field", "Feet"));
        Copy(m, d, ("FieldInterval", "FieldInterval"));
        if (m["Rules"] is JArray { Count: > 0 } rulesToCopy)
        {
            d["Rules"] = rulesToCopy.DeepClone();
            if (enabled && m.Value<bool>("Field")) d["FieldsMode"] = (int)PvpFieldMode.Local;
        }
        d["Occluded"] = (d.Value<int?>("Opacity") ?? 50) / 100f;
        foreach (var (oldName, newName) in new[] { ("EnemyColor", "EnemyColor"), ("PartyColor", "AllyColor"),
                     ("TargetColor", "TargetColor"), ("FriendLineColor", "PartyColor") })
            if (d[oldName]?.Type == JTokenType.Integer)
            {
                var color = unchecked((uint)d.Value<long>(oldName));
                if (oldName != newName) d.Remove(oldName);
                d[newName] = new JObject { ["X"] = (color & 255) / 255f, ["Y"] = (color >> 8 & 255) / 255f,
                    ["Z"] = (color >> 16 & 255) / 255f, ["W"] = (color >> 24) / 255f };
            }
        foreach (var key in new[] { "BigMap", "Mini" })
        {
            var map = new JObject { ["Enabled"] = enabled && d.Value<bool>(key), ["ShowEnemies"] = !d.Value<bool>("HideEnemy") };
            Copy(d, map, ("MapHealth", "Health"), ("MapNames", "Names"), ("MapJobs", "JobIcons"),
                ("MapObjectives", "Points"), ("MapTime", "Countdown"), ("Highlight", "Highlight"),
                ("IncludeParty", "Party"), ("IncludeAlliance", "Alliance"), ("IncludeFriends", "Friends"), ("IncludeOthers", "Others"));
            d[key == "Mini" ? "Mini" : "Map"] = map;
        }
        Copy(a, a, ("Enabled", "Sync"), ("Gate", "HostGate"), ("Map", "Mappings"), ("Height", "Ground"),
            ("Heights", "GroundOverrides"), ("CheckSource", "CheckCaster"));
        if (a["GroundRange"]?.Type == JTokenType.Boolean) a["LimitRange"] = a.Value<bool>("GroundRange");
        a["Members"] = Names(a["Followers"]);
        a["HeightOffset"] = a.Value<int>("OffsetCm") / 100f;
        if (a["Map"] is JObject mapActions)
            a["Actions"] = new JArray(mapActions.Properties().Where(p => uint.TryParse(p.Name, out _)).Select(p => p.Name));
        if (!enabled)
        {
            foreach (var part in new[] { t, s, f, l, m, d, a })
                foreach (var key in new[] { "Enabled", "Guard", "Purify", "Recuperate", "Elixir", "Sprint", "Shields",
                    "Guardian", "Counter", "Defensives", "Smite", "ChainSmite", "DrawSmite", "Ninja", "Eagle", "Marksman", "Reaper", "Chiten",
                    "Incoming", "Wounded", "Radar", "Watch", "Custom", "Focus", "Dragoon", "DancerWarning", "Timer",
                    "Score", "Monitor", "MapIcons", "Cluster", "Aoe", "Sync", "AcceptPresets", "Hud", "ManualOptimization" })
                    if (part[key]?.Type == JTokenType.Boolean) part[key] = false;
            d["Dancer"] = false;
            f["Samurai"] = 0;
        }
        root["Rotation"] = r;
        root["Targets"] = t;
        root["Survival"] = s;
        root["Finish"] = f;
        root["Limit"] = l;
        root["Marks"] = m;
        root["Display"] = d;
        root["Assist"] = a;
        root["Schema"] = PvpSettings.CurrentSchema;
    }

    private static JObject LegacyRule(JObject from, bool edited)
    {
        var rule = new JObject
        {
            ["Mode"] = Math.Clamp(from.Value<int>("Style") - 1, 0, 2),
            ["Source"] = edited ? 1 : 0,
            ["EnemyHpMode"] = from.Value<bool?>("Percent") == false ? 1 : 0,
        };
        Copy(from, rule, ("Hp", "EnemyHpPercent"), ("Absolute", "EnemyHpAbsolute"), ("Minimum", "MinEnemiesInAoe"),
            ("AllyHp", "AllyHpPercent"), ("Allies", "AllyCountNear"), ("AllyRadius", "AllyRadiusYalms"),
            ("Enemies", "EnemyCountNear"), ("EnemyRadius", "EnemyRadiusYalms"));
        return rule;
    }
}
