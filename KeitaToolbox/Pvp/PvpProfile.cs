using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KeitaToolbox;

internal sealed record PvpProfile(PvpSettings Pvp, MachinistTriggerSettings Machinist)
{
    private const string Format = "KeitaToolbox.PvP/2";
    private const int MaxBytes = 4 * 1024 * 1024;

    internal string ToJson()
    {
        Pvp.Schema = PvpSettings.CurrentSchema;
        return JsonConvert.SerializeObject(new { Format, Pvp, Machinist }, Formatting.Indented,
            new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, MaxDepth = 32 });
    }

    internal static PvpProfile Parse(string json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("Profile too large.");
        using var input = new StringReader(json);
        using var reader = new JsonTextReader(input) { MaxDepth = 32, DateParseHandling = DateParseHandling.None };
        var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (reader.Read() || root["Format"]?.Type != JTokenType.String || (string?)root["Format"] != Format ||
            root["Pvp"] is not JObject pvp || !JToken.DeepEquals(pvp["Schema"], new JValue(PvpSettings.CurrentSchema)) ||
            root["Machinist"] is not JObject mch)
            throw new InvalidDataException("Invalid PvP profile.");
        var serializer = JsonSerializer.Create(new() { TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore, MaxDepth = 32 });
        var settings = pvp.ToObject<PvpSettings>(serializer) ?? throw new InvalidDataException("Missing PvP settings.");
        var trigger = mch.ToObject<MachinistTriggerSettings>(serializer) ?? throw new InvalidDataException("Missing trigger settings.");
        trigger.Sanitize();
        settings.Paused = true;
        return new(settings, trigger);
    }

    internal static PvpProfile Read(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Profile too large.");
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    internal void Write(string path)
    {
        var content = ToJson();
        if (Encoding.UTF8.GetByteCount(content) > MaxBytes) throw new InvalidDataException("Profile too large.");
        Parse(content);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
