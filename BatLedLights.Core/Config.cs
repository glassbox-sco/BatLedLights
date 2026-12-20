using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BatLedLights.Core;

/// <summary>
/// The colours for one system (systems/snes.json, say): a default for every game, and games of its own. A
/// button a game doesn't list is off in that game.
/// </summary>
public sealed class SystemColours
{
    Dictionary<string, string> _default = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, Dictionary<string, string>> _games = new(StringComparer.OrdinalIgnoreCase);

    // Names are matched without caring about case, whatever the file reader hands over.
    public Dictionary<string, string> Default { get => _default; set => _default = Names.Free(value); }
    public Dictionary<string, Dictionary<string, string>> Games
    {
        get => _games;
        set
        {
            _games = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in value ?? new()) _games[k.Trim()] = Names.Free(v);
        }
    }
}

static class Names
{
    public static Dictionary<string, string> Free(Dictionary<string, string>? d)
    {
        var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in d ?? new()) r[k.Trim()] = v;
        return r;
    }
}

/// <summary>An animation: frames shown one after another. Each frame can set every button, then single buttons.</summary>
public sealed class Animation
{
    public bool Loop { get; set; } = true;
    /// <summary>Fade smoothly from each frame to the next, instead of jumping.</summary>
    public bool Smooth { get; set; }
    public List<AnimationFrame> Frames { get; set; } = new();

    public int TotalMs => Frames.Sum(f => Math.Max(f.Ms, 10));
}

public sealed class AnimationFrame
{
    public int Ms { get; set; } = 200;
    /// <summary>A colour for every button first. Blank means off.</summary>
    public string? All { get; set; }
    /// <summary>Button name to colour, over the top of All.</summary>
    public Dictionary<string, string> Buttons { get => _buttons; set => _buttons = Names.Free(value); }
    Dictionary<string, string> _buttons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every button's colour in this frame.</summary>
    public Dictionary<string, Rgb> Resolve(Cabinet cabinet, Palette palette)
    {
        var result = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        var all = palette.Parse(All) ?? Rgb.Off;
        foreach (var b in cabinet.Buttons) result[b.Name] = all;
        foreach (var (name, colour) in Buttons) result[name] = palette.Parse(colour) ?? Rgb.Off;
        return result;
    }
}

/// <summary>When animations play and how browsing works. Kept in settings.json.</summary>
public sealed class LightsSettings
{
    /// <summary>Animation names (files in the animations folder, without .json) for each moment. Blank for none.</summary>
    public EventAnimations Animations { get; set; } = new();
    public BrowseSettings Browse { get; set; } = new();
    /// <summary>The whole panel's brightness, as a percentage.</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>Show an icon in the notification area while the lights are running.</summary>
    public bool TrayIcon { get; set; } = true;
    /// <summary>How strong red, green and blue are, as percentages, for LEDs where one colour looks stronger.</summary>
    public ColourBalance Balance { get; set; } = new();
}

public sealed class ColourBalance
{
    public int Red { get; set; } = 100;
    public int Green { get; set; } = 100;
    public int Blue { get; set; } = 100;
}

public sealed class EventAnimations
{
    public string FrontEndStart { get; set; } = "";
    public string FrontEnd { get; set; } = "";
    public string GameSelected { get; set; } = "";
    public string ScreenSaver { get; set; } = "";
    public string FrontEndQuit { get; set; } = "";
    public string GameStart { get; set; } = "";
    public string GamePlaying { get; set; } = "";
}

public sealed class BrowseSettings
{
    /// <summary>Light a game's buttons as you land on it in a list.</summary>
    public bool LightGames { get; set; } = true;
    /// <summary>How long to stay on a game before its buttons light, so fast scrolling doesn't flicker.</summary>
    public int DelayMs { get; set; } = 150;
    /// <summary>How long they stay lit before going back to the front end lighting. 0 means until you move on.</summary>
    public int ShowForSeconds { get; set; } = 0;
}

/// <summary>
/// The folder everything is kept in:
///   cabinet.json      the buttons and their wiring
///   colours.json      the user's own named colours
///   settings.json     animations for each moment, browsing, brightness
///   systems\*.json    colours for each system's games; _all.json is for systems with no file of their own
///   animations\*.json animations
/// Files are read again when they change, so edits show on the next command.
/// </summary>
public sealed class ConfigFolder
{
    public const string AllSystems = "_all";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public ConfigFolder(string path) => Path = path;

    public string Path { get; }
    public string CabinetFile => System.IO.Path.Combine(Path, "cabinet.json");
    public string ColoursFile => System.IO.Path.Combine(Path, "colours.json");
    public string SettingsFile => System.IO.Path.Combine(Path, "settings.json");
    public string SystemsFolder => System.IO.Path.Combine(Path, "systems");
    public string AnimationsFolder => System.IO.Path.Combine(Path, "animations");

    /// <summary>%AppData%\BatLedLights, unless a "config" folder sits next to the program (a portable setup).</summary>
    public static ConfigFolder Default()
    {
        var portable = System.IO.Path.Combine(AppContext.BaseDirectory, "config");
        if (Directory.Exists(portable)) return new ConfigFolder(portable);
        return new ConfigFolder(System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BatLedLights"));
    }

    readonly Dictionary<string, (DateTime Stamp, object? Value)> _cache = new(StringComparer.OrdinalIgnoreCase);

    T? Read<T>(string file) where T : class
    {
        if (file.Length == 0 || !File.Exists(file)) return null;
        var stamp = File.GetLastWriteTimeUtc(file);
        if (_cache.TryGetValue(file, out var c) && c.Stamp == stamp) return c.Value as T;
        T? value;
        try { value = JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json); }
        catch (JsonException ex) { throw new InvalidDataException($"{System.IO.Path.GetFileName(file)} isn't valid: {ex.Message}"); }
        _cache[file] = (stamp, value);
        return value;
    }

    public void Write<T>(string file, T value)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, file, true);
        _cache.Remove(file);
    }

    public Cabinet Cabinet => Read<Cabinet>(CabinetFile) ?? new Cabinet();
    public LightsSettings Settings => Read<LightsSettings>(SettingsFile) ?? new LightsSettings();
    public Palette Palette => new(Read<Dictionary<string, string>>(ColoursFile));

    /// <summary>The user's own colours as written in colours.json (name to "#RRGGBB" or "r,g,b").</summary>
    public Dictionary<string, string> UserColours =>
        new(Read<Dictionary<string, string>>(ColoursFile) ?? new(), StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> AnimationNames =>
        Directory.Exists(AnimationsFolder)
            ? Directory.GetFiles(AnimationsFolder, "*.json").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            : Enumerable.Empty<string>();

    public IEnumerable<string> SystemFileNames =>
        Directory.Exists(SystemsFolder)
            ? Directory.GetFiles(SystemsFolder, "*.json").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)!)
            : Enumerable.Empty<string>();

    public string SystemFile(string system) => FileIn(SystemsFolder, system) is { Length: > 0 } f ? f : System.IO.Path.Combine(SystemsFolder, system + ".json");
    public string AnimationFile(string name) => FileIn(AnimationsFolder, name) is { Length: > 0 } f ? f : System.IO.Path.Combine(AnimationsFolder, name + ".json");

    public SystemColours? ColoursFor(string system) => Read<SystemColours>(FileIn(SystemsFolder, system));

    public Animation? Animation(string? name) => Read<Animation>(FileIn(AnimationsFolder, name));

    /// <summary>name.json in a folder, matching the name in any case. Empty when unsafe or missing.</summary>
    static string FileIn(string folder, string? name)
    {
        if (!IsSafeName(name)) return "";
        var exact = System.IO.Path.Combine(folder, name!.Trim() + ".json");
        if (File.Exists(exact) || !Directory.Exists(folder)) return exact;
        return Directory.EnumerateFiles(folder, "*.json")
            .FirstOrDefault(f => string.Equals(System.IO.Path.GetFileNameWithoutExtension(f), name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? exact;
    }

    /// <summary>Only plain names, so a command can't point outside the folder.</summary>
    public static bool IsSafeName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0
        && !name.Contains("..") && !name.Contains('/') && !name.Contains('\\');

    /// <summary>
    /// A game's button colours: its own if the system file has them, otherwise the system's default, otherwise
    /// the default in _all.json. Empty if none of those exist.
    /// </summary>
    public Dictionary<string, Rgb> GameColours(string system, string game)
    {
        var palette = Palette;
        var sys = ColoursFor(system);
        Dictionary<string, string>? chosen = null;
        if (sys != null && sys.Games.TryGetValue(game.Trim(), out var own)) chosen = own;
        else if (sys != null && sys.Default.Count > 0) chosen = sys.Default;
        else
        {
            var all = ColoursFor(AllSystems);
            if (all != null && all.Default.Count > 0) chosen = all.Default;
        }

        var result = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        if (chosen == null) return result;
        foreach (var (button, colour) in chosen)
        {
            var c = palette.Parse(colour);
            if (c != null) result[button] = c.Value;
        }
        return result;
    }
}
