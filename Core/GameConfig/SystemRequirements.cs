using System.Text.RegularExpressions;

namespace ZerkSense5.GameConfig;

static class SystemRequirements
{
    public static string Format(IReadOnlyDictionary<string, string>? fields, string tier)
    {
        if (fields == null) return "";
        string Field(string name) => Clean(fields.GetValueOrDefault(tier + name) ?? "");
        string Pair(string name) => string.Join(" / ", new[] { Field(name), Field(name + "2") }.Where(v => v.Length > 0));
        var lines = new List<string>();
        if (Field("TGT") is { Length: > 0 } target) lines.Add(target);
        if (Pair("CPU") is { Length: > 0 } cpu) lines.Add(cpu);
        if (Pair("GPU") is { Length: > 0 } gpu) lines.Add(Field("VRAM") is { Length: > 0 } vram && !gpu.Contains(vram) ? $"{gpu} · {vram}" : gpu);
        var memory = new[] { Field("RAM") is { Length: > 0 } ram ? $"{ram} RAM" : "", Field("HD") }.Where(v => v.Length > 0).ToList();
        if (memory.Count > 0) lines.Add(string.Join(" · ", memory));
        return string.Join("\n", lines);
    }

    static string Clean(string value)
    {
        string v = Regex.Replace(value, @"<ref[^>]*/>|<ref[^>]*>.*?</ref>", "", RegexOptions.Singleline);
        v = Regex.Replace(v, @"<br\s*/?>", ", ", RegexOptions.IgnoreCase);
        v = Regex.Replace(v, @"\[\[(?:[^\]|]*\|)?([^\]]*)\]\]", "$1");
        v = Regex.Replace(v, @"\{\{[^}]*\}\}|<[^>]+>", "");
        return Regex.Replace(v, @"\s+", " ").Trim().Trim(',').Trim();
    }
}
