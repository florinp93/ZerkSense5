using System.Globalization;
using System.Text.RegularExpressions;

namespace ZerkSense5.GameConfig;

static class ConfigMatcher
{
    sealed record Concept(string Name, string[] Terms, ValueKind Kind, string[]? Not = null);

    enum ValueKind { Level, Toggle, Fps, Percent, Mode, Text }

    sealed record Candidate(string Name, string Value, SettingStatus Status, ConfigEntry Entry, int Order);

    static readonly Concept[] Concepts =
    [
        new("Quality preset", ["graphicspreset", "qualitypreset", "videopreset", "overallquality", "graphicsquality", "presetquality", "preset", "unitygraphicsquality"], ValueKind.Level, ["upscal", "dlss", "fsr", "xess", "controller", "audio"]),
        new("Display mode", ["fullscreenmode", "windowmode", "displaymode", "screenmode", "windowtype", "fullscreen", "borderless", "windowed"], ValueKind.Mode, ["ssao", "ambient", "shadow", "effect", "blur", "width", "height"]),
        new("V-Sync", ["verticalsync", "vsync", "waitforvertical"], ValueKind.Toggle),
        new("Frame rate limit", ["frameratelimit", "frameratecap", "fpslimit", "fpscap", "maxfps", "fpsmax", "framelimit", "maxframerate", "targetframerate", "framecap", "fpstarget"], ValueKind.Fps),
        new("Render scale", ["resolutionscale", "renderscale", "resolutionquality", "renderresolution", "screenpercentage", "resolutionpercentage", "renderingscale"], ValueKind.Percent),
        new("Upscaler", ["upscaler", "upscaling", "upscalemode", "dlss", "fsr", "xess", "superresolution"], ValueKind.Text, ["framegen", "sharpen"]),
        new("Frame generation", ["framegeneration", "framegen", "dlssg", "fsrfg", "fsr3fg"], ValueKind.Toggle),
        new("Ray tracing", ["raytracing", "raytraced", "pathtracing", "rtx"], ValueKind.Level),
        new("Textures", ["texturequality", "texturedetail", "textureresolution", "texturelevel", "textures", "texture"], ValueKind.Level, ["filter", "aniso", "pool", "stream", "cache", "budget"]),
        new("Shadows", ["shadowquality", "shadowdetail", "shadowresolution", "shadows", "shadow"], ValueKind.Level),
        new("Anti-aliasing", ["antialiasing", "antialias", "msaa", "taa", "fxaa", "smaa"], ValueKind.Level),
        new("Anisotropic filtering", ["anisotropic", "anisotropy", "texturefilter", "aniso"], ValueKind.Level),
        new("Ambient occlusion", ["ambientocclusion", "ssao", "hbao"], ValueKind.Level),
        new("Global illumination", ["globalillumination"], ValueKind.Level),
        new("Reflections", ["reflectionquality", "reflections", "reflection", "ssr"], ValueKind.Level),
        new("View distance", ["viewdistance", "drawdistance", "lodquality", "lodbias", "lod"], ValueKind.Level),
        new("Foliage", ["foliage", "grassquality", "vegetation", "grass"], ValueKind.Level),
        new("Effects", ["effectsquality", "effectquality", "particlequality", "particles", "effects"], ValueKind.Level),
        new("Post-processing", ["postprocessquality", "postprocess", "postfx"], ValueKind.Level),
        new("Volumetrics", ["volumetric", "fogquality", "cloudquality"], ValueKind.Level),
        new("Tessellation", ["tessellation"], ValueKind.Level),
        new("Motion blur", ["motionblur"], ValueKind.Toggle),
        new("Depth of field", ["depthoffield", "dof"], ValueKind.Toggle),
        new("Field of view", ["fieldofview", "fov"], ValueKind.Text),
        new("HDR", ["hdr"], ValueKind.Toggle),
    ];

    static readonly string[] Filler =
    [
        "settings", "setting", "quality", "level", "detail", "enabled", "enable", "mode", "type", "value", "graphics", "graphic", "video", "option", "options", "use", "current", "user", "selected", "index", "gfx", "game", "display",
    ];

    static readonly string[] Skip = ["tooltip", "desc", "label", "hint", "text", "binding", "button", "key", "input", "sound", "audio", "volume", "subtitle", "language", "hud", "crosshair", "achievement", "camera", "mouse", "sensitivity", "invert", "tutorial", "save", "checksum", "version", "path", "date", "time", "count", "id"];

    static readonly string[] NoiseSections = ["stats", "remotecontrol", "core", "devoptions", "unrealed", "sfxweapon", "sfxgamecontent"];

    static readonly string[] Levels = ["Low", "Medium", "High", "Epic", "Cinematic"];

    public static List<GameSetting> Match(List<ConfigEntry> entries)
    {
        var candidates = new List<Candidate>();
        var widths = new List<(ConfigEntry Entry, SettingStatus Status)>();
        var heights = new List<(ConfigEntry Entry, SettingStatus Status)>();
        foreach (var entry in entries)
        {
            if (entry.Value.Length == 0 || entry.Value.Length > 48 || entry.Value.Contains('\\') || entry.Value.Contains('/')) continue;
            string key = Joined(entry.Key);
            string section = Joined(entry.Section);
            if (Exact(entry, key, section, widths, heights) is { } exact)
            {
                candidates.Add(exact);
                continue;
            }
            if (Dimension(key) is { } dimension)
            {
                if (Number(entry.Value) is { } n && n >= 320 && n <= 16384)
                    (dimension ? widths : heights).Add((entry, key.Length <= 18 ? SettingStatus.Inferred : SettingStatus.Uncertain));
                continue;
            }
            if (key is "resolution" or "screenresolution" or "displayresolution" && Regex.Match(entry.Value, @"^(\d{3,5})\s*[x×,* ]\s*(\d{3,5})$") is { Success: true } r)
            {
                candidates.Add(new Candidate("Resolution", $"{r.Groups[1].Value} × {r.Groups[2].Value}", SettingStatus.Inferred, entry, 0));
                continue;
            }
            if (Skip.Any(s => Words(entry.Key).Contains(s)) || NoiseSections.Any(section.StartsWith)) continue;
            var words = Words(entry.Key);
            for (int i = 0; i < Concepts.Length; i++)
            {
                var concept = Concepts[i];
                string? term = concept.Terms.FirstOrDefault(t => t.Length <= 4 ? words.Any(w => w.StartsWith(t)) : key.Contains(t));
                if (term == null || concept.Not?.Any(key.Contains) == true) continue;
                if (Format(concept.Kind, entry.Value, key) is not { } value) break;
                string rest = key.Replace(term, "");
                foreach (var f in Filler.OrderByDescending(f => f.Length)) rest = rest.Replace(f, "");
                rest = Regex.Replace(rest, @"\d", "");
                if (rest.Length > 10) break;
                var status = rest.Length <= 2 ? SettingStatus.Inferred : SettingStatus.Uncertain;
                candidates.Add(new Candidate(concept.Name, value, status, entry, i + 1));
                break;
            }
        }
        if (Pair(widths, heights) is { } resolution) candidates.Add(resolution);
        return candidates
            .GroupBy(c => c.Name)
            .Select(g => g.OrderBy(c => c.Status).ThenBy(c => Joined(c.Entry.Key).Length).First())
            .OrderBy(c => c.Order)
            .Select(c => new GameSetting(c.Name, c.Value, c.Status, c.Entry.File, c.Entry.Section.Length > 0 ? $"[{c.Entry.Section}] {c.Entry.Key}" : c.Entry.Key, c.Order))
            .ToList();
    }

    static Candidate? Exact(ConfigEntry entry, string key, string section, List<(ConfigEntry, SettingStatus)> widths, List<(ConfigEntry, SettingStatus)> heights)
    {
        if (section.EndsWith("scalabilitygroups") && key.StartsWith("sg") && Number(entry.Value) is { } level)
        {
            string name = key[2..] switch
            {
                "resolutionquality" => "Render scale",
                "viewdistancequality" => "View distance",
                "antialiasingquality" => "Anti-aliasing",
                "shadowquality" => "Shadows",
                "globalilluminationquality" => "Global illumination",
                "reflectionquality" => "Reflections",
                "postprocessquality" => "Post-processing",
                "texturequality" => "Textures",
                "effectsquality" => "Effects",
                "foliagequality" => "Foliage",
                "shadingquality" => "Shading",
                _ => "",
            };
            if (name.Length == 0) return null;
            string value = name == "Render scale" ? level <= 0 ? "Auto" : $"{level:0.#}%" : level is >= 0 and <= 4 && level == Math.Floor(level) ? Levels[(int)level] : Clean(entry.Value);
            return new Candidate(name, value, SettingStatus.Verified, entry, Order(name));
        }
        if (section.EndsWith("gameusersettings"))
        {
            switch (key)
            {
                case "busevsync":
                    return new Candidate("V-Sync", Toggle(entry.Value) ?? Clean(entry.Value), SettingStatus.Verified, entry, Order("V-Sync"));
                case "resolutionsizex":
                    widths.Add((entry, SettingStatus.Verified));
                    return null;
                case "resolutionsizey":
                    heights.Add((entry, SettingStatus.Verified));
                    return null;
                case "fullscreenmode":
                    return new Candidate("Display mode", entry.Value.Trim() switch { "0" => "Fullscreen", "1" => "Borderless", "2" => "Windowed", var v => Clean(v) }, SettingStatus.Verified, entry, Order("Display mode"));
                case "busehdrdisplayoutput":
                    return new Candidate("HDR", Toggle(entry.Value) ?? Clean(entry.Value), SettingStatus.Verified, entry, Order("HDR"));
                case "frameratelimit":
                    return new Candidate("Frame rate limit", Fps(entry.Value) ?? Clean(entry.Value), SettingStatus.Verified, entry, Order("Frame rate limit"));
            }
        }
        if (key.StartsWith("screenmanager") || key == "unitygraphicsquality")
        {
            switch (key)
            {
                case "screenmanagerresolutionwidth":
                    widths.Add((entry, SettingStatus.Verified));
                    return null;
                case "screenmanagerresolutionheight":
                    heights.Add((entry, SettingStatus.Verified));
                    return null;
                case "screenmanagerisfullscreenmode":
                    return new Candidate("Display mode", entry.Value.Trim() == "0" ? "Windowed" : "Fullscreen", SettingStatus.Verified, entry, Order("Display mode"));
                case "screenmanagerfullscreenmode":
                    return new Candidate("Display mode", entry.Value.Trim() switch { "0" => "Fullscreen", "1" => "Borderless", "2" => "Maximised window", "3" => "Windowed", var v => Clean(v) }, SettingStatus.Verified, entry, Order("Display mode"));
                case "unitygraphicsquality":
                    return new Candidate("Quality preset", $"Level {Clean(entry.Value)}", SettingStatus.Verified, entry, Order("Quality preset"));
            }
        }
        if (entry.Origin == "Source")
        {
            switch (key)
            {
                case "settingdefaultres":
                    widths.Add((entry, SettingStatus.Verified));
                    return null;
                case "settingdefaultresheight":
                    heights.Add((entry, SettingStatus.Verified));
                    return null;
                case "settingfullscreen":
                    return new Candidate("Display mode", entry.Value.Trim() == "1" ? "Fullscreen" : "Windowed", SettingStatus.Verified, entry, Order("Display mode"));
                case "settingmatvsync":
                    return new Candidate("V-Sync", Toggle(entry.Value) ?? Clean(entry.Value), SettingStatus.Verified, entry, Order("V-Sync"));
            }
        }
        return null;
    }

    static int Order(string name)
    {
        int i = Array.FindIndex(Concepts, c => c.Name == name);
        return i < 0 ? Concepts.Length + 1 : i + 1;
    }

    static bool? Dimension(string key) => key switch
    {
        "resolutionx" or "resolutionwidth" or "screenwidth" or "resx" or "width" or "displaywidth" or "windowwidth" or "resolutionsizex" or "screenresolutionwidth" or "fullscreenwidth" or "videowidth" => true,
        "resolutiony" or "resolutionheight" or "screenheight" or "resy" or "height" or "displayheight" or "windowheight" or "resolutionsizey" or "screenresolutionheight" or "fullscreenheight" or "videoheight" => false,
        _ => null,
    };

    static Candidate? Pair(List<(ConfigEntry Entry, SettingStatus Status)> widths, List<(ConfigEntry Entry, SettingStatus Status)> heights)
    {
        foreach (var w in widths.OrderBy(w => w.Status).ThenBy(w => w.Entry.Key.Contains("window", StringComparison.OrdinalIgnoreCase)))
        {
            var h = heights.Where(h => h.Entry.File == w.Entry.File && h.Entry.Section == w.Entry.Section).OrderBy(h => h.Status).FirstOrDefault();
            if (h.Entry == null) continue;
            var status = (SettingStatus)Math.Max((int)w.Status, (int)h.Status);
            return new Candidate("Resolution", $"{Clean(w.Entry.Value)} × {Clean(h.Entry.Value)}", status, w.Entry, 0);
        }
        return null;
    }

    static string Joined(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    static HashSet<string> Words(string key)
    {
        var spaced = Regex.Replace(key, @"([a-z0-9])([A-Z])", "$1 $2");
        spaced = Regex.Replace(spaced, @"([A-Z]+)([A-Z][a-z])", "$1 $2");
        return spaced.ToLowerInvariant().Split([' ', '_', '.', '-', '/', ':'], StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    static double? Number(string value) =>
        double.TryParse(value.Trim().TrimEnd('f', 'F'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;

    static string? Format(ValueKind kind, string raw, string key)
    {
        string value = raw.Trim();
        switch (kind)
        {
            case ValueKind.Toggle:
                return Toggle(value) ?? Named(value) ?? (Number(value) is not null ? Clean(value) : null);
            case ValueKind.Fps:
                return Fps(value);
            case ValueKind.Percent:
                if (Number(value) is not { } p) return Named(value);
                return p > 0 && p <= 4 && value.Contains('.') ? $"{p * 100:0.#}%" : p > 4 && p <= 400 ? $"{p:0.#}%" : Clean(value);
            case ValueKind.Mode:
                if (key.Contains("fullscreen") && !key.Contains("mode") && Toggle(value) is { } f) return f == "On" ? "Fullscreen" : "Windowed";
                if (key == "windowed" && value == "2") return "Borderless";
                if (key.Contains("windowed") && !key.Contains("mode") && Toggle(value) is { } w) return w == "On" ? "Windowed" : "Fullscreen";
                if (key.Contains("borderless") && Toggle(value) is { } b) return b == "On" ? "Borderless" : "Not borderless";
                return Named(value) ?? (Number(value) is not null ? Clean(value) : null);
            default:
                if (Number(value) is not null) return Clean(value);
                return Toggle(value) ?? Named(value);
        }
    }

    static string? Toggle(string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "on" or "yes" or "enabled" or "1" => "On",
        "false" or "off" or "no" or "disabled" or "0" => "Off",
        _ => null,
    };

    static string? Fps(string value)
    {
        if (Number(value) is not { } n) return Named(value);
        if (n <= 0 || n >= 1000) return "Unlimited";
        return $"{n:0.#} fps";
    }

    static string? Named(string value)
    {
        string v = value.Trim().Trim('"');
        if (v.Length == 0 || v.Length > 32 || !v.Any(char.IsLetter) || v.Contains(' ') && v.Split(' ').Length > 3) return null;
        int cut = v.LastIndexOf('_');
        if (cut >= 0 && cut < v.Length - 1) v = v[(cut + 1)..];
        if (v.StartsWith('k') && v.Length > 1 && char.IsUpper(v[1])) v = v[1..];
        v = Regex.Replace(v, @"([a-z])([A-Z])", "$1 $2");
        return char.ToUpperInvariant(v[0]) + v[1..];
    }

    static string Clean(string value)
    {
        string v = value.Trim().Trim('"');
        if (Number(v) is { } n && v.Contains('.')) return n.ToString("0.###", CultureInfo.InvariantCulture);
        return v;
    }
}
