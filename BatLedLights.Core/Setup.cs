using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace BatLedLights.Core;

public static class AppInfo
{
    public const string Name = "BatLedLights";
    public const string Author = "Calum Roberts and Claude (Anthropic)";
    public const int YearMade = 2026;
    public const string Stage = "Beta";
    public const string RepoUrl = "https://github.com/glassbox-sco/BatLedLights";
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string LatestReleaseApi = "https://api.github.com/repos/glassbox-sco/BatLedLights/releases/latest";

    public static string Version =>
        (Assembly.GetEntryAssembly() ?? typeof(AppInfo).Assembly).GetName().Version is { } v ? v.ToString(3) : "0.0.0";

    public static string VersionWithStage => $"{Version} {Stage}";
}

/// <summary>
/// How the setup window lights the cabinet: through the BatLedLights.exe running in the background, starting it
/// from beside the setup window if it isn't running yet.
/// </summary>
public static class EngineLink
{
    public static string ExePath => Path.Combine(AppContext.BaseDirectory, "BatLedLights.exe");

    /// <summary>False if it isn't running and BatLedLights.exe isn't beside the setup window to start.</summary>
    public static bool Send(params string[] args)
    {
        if (Host.Send(args)) return true;
        if (!File.Exists(ExePath)) return false;
        var start = new ProcessStartInfo(ExePath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        try { Process.Start(start)?.Dispose(); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>"set" arguments for a set of button colours.</summary>
    public static string[] SetArgs(IReadOnlyDictionary<string, Rgb> colours) =>
        new[] { "set" }.Concat(colours.Select(kv => $"{kv.Key}={kv.Value}")).ToArray();
}

/// <summary>The setup window's own settings, kept in setup.json beside the lighting settings.</summary>
public sealed class SetupSettings
{
    public string RetroBatFolder { get; set; } = "";
    public bool CheckForUpdates { get; set; } = true;
    public string SkippedVersion { get; set; } = "";
    public bool LiveOnCabinet { get; set; } = true;

    public static string FileIn(ConfigFolder c) => Path.Combine(c.Path, "setup.json");

    public static SetupSettings Load(ConfigFolder c)
    {
        try
        {
            var f = FileIn(c);
            return File.Exists(f) ? JsonSerializer.Deserialize<SetupSettings>(File.ReadAllText(f), ConfigFolder.Json) ?? new() : new();
        }
        catch (JsonException) { return new(); }
        catch (IOException) { return new(); }
    }

    public void Save(ConfigFolder c) => c.Write(FileIn(c), this);
}

public sealed record UpdateInfo(string Version, string Url, string Notes);

/// <summary>Asks GitHub for the newest release. Nothing is downloaded; the window only offers the release page.</summary>
public static class UpdateCheck
{
    /// <summary>"v0.2.0", "0.2", "v0.2.0Beta" become comparable versions; anything else gives null.</summary>
    public static Version? Parse(string? tag)
    {
        var t = (tag ?? "").Trim().TrimStart('v', 'V');
        int cut = 0;
        while (cut < t.Length && (char.IsDigit(t[cut]) || t[cut] == '.')) cut++;
        t = t[..cut].TrimEnd('.');
        if (t.Length == 0) return null;
        if (!System.Version.TryParse(t.Contains('.') ? t : t + ".0", out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    public static bool IsNewer(string? latest, string? current)
    {
        var l = Parse(latest);
        var c = Parse(current);
        return l != null && c != null && l > c;
    }

    public static UpdateInfo? FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string Str(string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        var v = Parse(Str("tag_name"));
        if (v == null) return null;
        var url = Str("html_url");
        return new UpdateInfo(v.ToString(3), url.Length > 0 ? url : AppInfo.ReleasesUrl, Str("body"));
    }

    /// <summary>The newest release if it is newer, otherwise null. Never throws.</summary>
    public static async Task<(UpdateInfo? Update, string? Problem)> CheckAsync(string current, CancellationToken token = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"BatLedLights/{current}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.GetAsync(AppInfo.LatestReleaseApi, token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return (null, "No releases have been published yet.");
            if (!response.IsSuccessStatusCode) return (null, $"GitHub answered {(int)response.StatusCode}.");
            var info = FromJson(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            if (info == null) return (null, "The newest release has no version number.");
            return (IsNewer(info.Version, current) ? info : null, null);
        }
        catch (Exception ex)
        {
            return (null, "Couldn't reach GitHub: " + ex.Message);
        }
    }
}

public sealed record GameEntry(string Rom, string Title);

/// <summary>RetroBat's systems and games, read from its roms folder.</summary>
public static class RetroBatGames
{
    static readonly HashSet<string> SkipExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xml", ".txt", ".cfg", ".ini", ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".mp4", ".mkv", ".avi",
        ".pdf", ".nfo", ".dat", ".sav", ".srm", ".state", ".md", ".db", ".old", ".bak", ".json", ".log",
        ".sfv", ".md5", ".htm", ".html", ".url",
    };

    static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "images", "videos", "media", "manuals", "downloaded_images", "downloaded_videos", "downloaded_media",
        "snap", "snaps", "marquees", "wheel", "boxart", "screenshots", "titles", "fanart", "thumbnails", "covers",
        "logos", "bezels", "music", "saves",
    };

    /// <summary>Where RetroBat is usually installed, first one that exists. Empty if none.</summary>
    public static string Find()
    {
        foreach (var drive in new[] { "C", "D", "E", "F", "G" })
            foreach (var dir in new[] { "RetroBat", @"Games\RetroBat", @"Program Files\RetroBat" })
            {
                var path = $@"{drive}:\{dir}";
                if (Directory.Exists(Path.Combine(path, "roms"))) return path;
            }
        return "";
    }

    public static string RomsFolder(string retroBat) => Path.Combine(retroBat, "roms");

    /// <summary>System folder names that have at least one game in them.</summary>
    public static List<string> Systems(string retroBat)
    {
        var roms = RomsFolder(retroBat);
        if (retroBat.Length == 0 || !Directory.Exists(roms)) return new();
        return Dirs(roms).Where(d => Visible(d) && (Files(d).Any(IsGame) || Dirs(d).Any(IsGameFolder)))
            .Select(Path.GetFileName).OfType<string>()
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// A system's games by the name RetroBat passes on (the file or folder name without extension), with the
    /// title from gamelist.xml where there is one.
    /// </summary>
    public static List<GameEntry> Games(string retroBat, string system)
    {
        var folder = Path.Combine(RomsFolder(retroBat), system);
        if (!ConfigFolder.IsSafeName(system) || !Directory.Exists(folder)) return new();
        var titles = Gamelist(folder);
        var roms = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Files(folder).Where(IsGame)) roms.Add(Path.GetFileNameWithoutExtension(f));
        foreach (var d in Dirs(folder).Where(IsGameFolder)) roms.Add(Path.GetFileNameWithoutExtension(d));
        return roms.Where(r => r.Length > 0)
            .Select(r => new GameEntry(r, titles.TryGetValue(r, out var t) ? t : r)).ToList();
    }

    public static Dictionary<string, string> Gamelist(string systemFolder)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(systemFolder, "gamelist.xml");
        try
        {
            if (!File.Exists(file)) return map;
            var doc = XDocument.Load(file);
            foreach (var g in doc.Descendants("game").Concat(doc.Descendants("folder")))
            {
                var path = ((string?)g.Element("path") ?? "").Trim().TrimEnd('/', '\\').Replace('\\', '/');
                var name = ((string?)g.Element("name") ?? "").Trim();
                var rom = Path.GetFileNameWithoutExtension(path[(path.LastIndexOf('/') + 1)..]);
                if (rom.Length > 0 && name.Length > 0) map.TryAdd(rom, name);
            }
        }
        catch (Exception) { /* a broken gamelist just means no titles */ }
        return map;
    }

    static bool Visible(string path)
    {
        var n = Path.GetFileName(path);
        return !(n.StartsWith('.') || n.StartsWith('_'));
    }

    static bool IsGame(string f) => Visible(f) && !SkipExtensions.Contains(Path.GetExtension(f));
    static bool IsGameFolder(string d) => Visible(d) && !SkipFolders.Contains(Path.GetFileName(d));

    static IEnumerable<string> Files(string d) { try { return Directory.GetFiles(d); } catch (Exception) { return Array.Empty<string>(); } }
    static IEnumerable<string> Dirs(string d) { try { return Directory.GetDirectories(d); } catch (Exception) { return Array.Empty<string>(); } }
}

/// <summary>How the panel picture is laid out: menu buttons in a strip, trackballs in another, then one area per player.</summary>
public sealed record PlayerArea(int Player, IReadOnlyList<string> StartCoin, IReadOnlyList<string?> Buttons, int Columns, string? Joystick = null);

public sealed record PanelPicture(IReadOnlyList<string> Menu, IReadOnlyList<PlayerArea> Players, IReadOnlyList<string>? Trackballs = null)
{
    public IReadOnlyList<string> Balls => Trackballs ?? Array.Empty<string>();
}

public static class PanelLayout
{
    public static PanelPicture For(Cabinet cabinet)
    {
        var names = cabinet.Buttons.Select(b => b.Name.Trim()).Where(n => n.Length > 0).ToList();
        var players = new List<PlayerArea>();
        foreach (var g in names.Where(n => ButtonNames.PlayerOf(n) != null).GroupBy(n => ButtonNames.PlayerOf(n)!.Value).OrderBy(g => g.Key))
        {
            var startCoin = g.Where(n => ButtonNames.KindOf(n) is ControlKind.Start or ControlKind.Coin)
                .OrderBy(n => ButtonNames.KindOf(n) == ControlKind.Coin).ToList();
            var joystick = g.FirstOrDefault(n => ButtonNames.KindOf(n) == ControlKind.Joystick);
            var buttons = g.Where(n => ButtonNames.KindOf(n) == ControlKind.Button).OrderBy(ButtonNumber).ToList();
            int columns = ColumnsFor(buttons.Count);
            players.Add(new PlayerArea(g.Key, startCoin, BottomUp(buttons, columns), columns, joystick));
        }
        var menu = names.Where(n => ButtonNames.KindOf(n) == ControlKind.Menu).ToList();
        var balls = names.Where(n => ButtonNames.KindOf(n) == ControlKind.Trackball).ToList();
        return new PanelPicture(menu, players, balls);
    }

    static int ButtonNumber(string name)
    {
        int b = name.IndexOf('B', 2);
        return b > 0 && int.TryParse(name[(b + 1)..], out var n) ? n : 99;
    }

    /// <summary>Up to 4 buttons in one row, more in two rows (4 = 4, 6 = 3+3, 8 = 4+4).</summary>
    public static int ColumnsFor(int buttons) => buttons <= 4 ? Math.Max(1, buttons) : (buttons + 1) / 2;

    /// <summary>
    /// Orders buttons for a grid filled from the top so button 1 starts the bottom row, as on most panels: with 6
    /// buttons, 4 5 6 on top and 1 2 3 underneath. A short row is padded with gaps (null).
    /// </summary>
    public static List<string?> BottomUp(IReadOnlyList<string> buttons, int columns)
    {
        if (columns <= 0 || buttons.Count <= columns) return buttons.Cast<string?>().ToList();
        var rows = new List<List<string?>>();
        for (int i = 0; i < buttons.Count; i += columns)
        {
            var row = buttons.Skip(i).Take(columns).Cast<string?>().ToList();
            while (row.Count < columns) row.Add(null);
            rows.Add(row);
        }
        rows.Reverse();
        return rows.SelectMany(r => r).ToList();
    }
}

/// <summary>Changes to a system's colours, as the setup window makes them.</summary>
public static class ColourEditing
{
    /// <summary>
    /// Sets one button's colour for a game (or the system default when <paramref name="game"/> is blank). Null
    /// turns the button off. A game without colours of its own first gets a copy of the default, so the other
    /// buttons keep what they showed.
    /// </summary>
    public static void Set(SystemColours colours, string? game, string button, string? colour)
    {
        var target = Target(colours, game, create: true)!;
        if (colour == null) target.Remove(button);
        else target[button] = colour;
    }

    public static Dictionary<string, string>? Target(SystemColours colours, string? game, bool create)
    {
        if (string.IsNullOrWhiteSpace(game)) return colours.Default;
        if (colours.Games.TryGetValue(game.Trim(), out var own)) return own;
        if (!create) return null;
        var copy = new Dictionary<string, string>(colours.Default, StringComparer.OrdinalIgnoreCase);
        colours.Games[game.Trim()] = copy;
        return copy;
    }

    /// <summary>What a game shows: its own colours, otherwise the default.</summary>
    public static IReadOnlyDictionary<string, string> Shown(SystemColours colours, string? game, SystemColours? fallback = null)
    {
        var own = Target(colours, game, create: false);
        if (own != null) return own;
        if (colours.Default.Count > 0 || fallback == null) return colours.Default;
        return fallback.Default;
    }

    /// <summary>Drops a game's own colours, so it goes back to the system default.</summary>
    public static bool UseDefault(SystemColours colours, string game) => colours.Games.Remove(game.Trim());

    public static bool HasOwn(SystemColours colours, string? game) =>
        !string.IsNullOrWhiteSpace(game) && colours.Games.ContainsKey(game.Trim());
}
