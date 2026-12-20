using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace BatLedLights.Core;

/// <summary>
/// A one-off import of MAME game colours from a Colors.ini the user already has (it comes with LEDBlinky). The
/// file is read where it is and only the colours are copied into BatLedLights' own system files; nothing is kept
/// of the file itself.
/// </summary>
public static class ColorsIniImport
{
    public sealed record Result(int Games, int Added, int Replaced, int KeptYours, int Skipped, List<string> NewColours, List<string> UnknownColours);

    static readonly Regex Control = new(@"^P(\d)_(?:BUTTON(\d{1,2})|(START)|(COIN)|(JOYSTICK|STICK)|(TRACKBALL))$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>A Colors.ini control as BatLedLights button names (none for dials, paddles, lightguns and the like).</summary>
    public static IEnumerable<string> Names(string control)
    {
        var m = Control.Match(control.Trim());
        if (!m.Success) yield break;
        int p = m.Groups[1].Value[0] - '0';
        if (m.Groups[2].Success) yield return ButtonNames.Button(p, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        else if (m.Groups[3].Success) yield return ButtonNames.Start(p);
        else if (m.Groups[4].Success) yield return ButtonNames.Coin(p);
        else if (m.Groups[5].Success) yield return ButtonNames.Joystick(p);
        else if (m.Groups[6].Success)
        {
            // One trackball is TRACKBALL; with two, player 1's is TRACKBALL1 and player 2's TRACKBALL2.
            if (p == 1) { yield return "TRACKBALL"; yield return "TRACKBALL1"; }
            else yield return $"TRACKBALL{p}";
        }
    }

    /// <summary>Game (ROM name) to button to colour name. Black means off, so it's left out.</summary>
    public static Dictionary<string, Dictionary<string, string>> Read(string text)
    {
        var games = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var rom = line[1..^1].Trim();
                if (rom.Length == 0) { current = null; continue; }
                if (!games.TryGetValue(rom, out current)) games[rom] = current = new(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int eq = line.IndexOf('=');
            if (current == null || eq <= 0) continue;
            var colour = line[(eq + 1)..].Trim();
            if (colour.Length == 0 || colour.Equals("Black", StringComparison.OrdinalIgnoreCase) || colour.Equals("Off", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var name in Names(line[..eq])) current.TryAdd(name, colour);
        }
        return games;
    }

    /// <summary>
    /// Colour names from a colour list in "Name=R,G,B" lines with levels of 0-48 (as LEDBlinky's Color-RGB.ini
    /// has), turned into BatLedLights colours of 0-255.
    /// </summary>
    public static Dictionary<string, Rgb> ReadColourList(string text)
    {
        var result = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith(';') || line.StartsWith('[')) continue;
            var parts = line[(eq + 1)..].Split(',');
            if (parts.Length != 3) continue;
            var v = parts.Select(p => int.TryParse(p.Trim(), out var n) ? n : -1).ToArray();
            if (v.Any(n => n < 0 || n > 48)) continue;
            byte B(int n) => (byte)Math.Round(n * 255 / 48.0);
            result[line[..eq].Trim()] = new Rgb(B(v[0]), B(v[1]), B(v[2]));
        }
        return result;
    }

    /// <summary>
    /// Puts the colours into each system's file. Games that already have colours of their own are kept unless
    /// <paramref name="replace"/>. Colour names BatLedLights doesn't know are added to colours.json from
    /// <paramref name="colourList"/> when it has them.
    /// </summary>
    public static Result Import(ConfigFolder config, IEnumerable<string> systems, string colorsIni, string? colourList, bool replace)
    {
        var games = Read(colorsIni);
        var palette = config.Palette;
        var extra = colourList == null ? new Dictionary<string, Rgb>() : ReadColourList(colourList);

        var used = games.Values.SelectMany(g => g.Values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var newColours = new List<string>();
        var unknown = new List<string>();
        var user = config.UserColours;
        foreach (var name in used.Where(n => palette.Parse(n) == null))
        {
            if (extra.TryGetValue(name, out var c)) { user[name] = c.ToString(); newColours.Add(name); }
            else unknown.Add(name);
        }
        if (newColours.Count > 0) config.Write(config.ColoursFile, user);

        int added = 0, replaced = 0, kept = 0, skipped = 0;
        foreach (var system in systems.Select(s => s.Trim()).Where(ConfigFolder.IsSafeName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var file = config.ColoursFor(system) ?? new SystemColours();
            foreach (var (rom, colours) in games)
            {
                var usable = colours.Where(kv => !unknown.Contains(kv.Value, StringComparer.OrdinalIgnoreCase))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                if (usable.Count == 0) { skipped++; continue; }
                if (file.Games.ContainsKey(rom))
                {
                    if (!replace) { kept++; continue; }
                    replaced++;
                }
                else added++;
                file.Games[rom] = usable;
            }
            config.Write(config.SystemFile(system), file);
        }
        return new Result(games.Count, added, replaced, kept, skipped, newColours, unknown);
    }

    /// <summary>Where Colors.ini usually is, if it's in one of those places. Empty if not found.</summary>
    public static string Find()
    {
        foreach (var drive in new[] { "C", "D", "E" })
            foreach (var dir in new[] { "LEDBlinky", @"Program Files (x86)\LEDBlinky", @"Program Files\LEDBlinky", @"Games\LEDBlinky", @"RetroBat\LEDBlinky" })
            {
                var f = $@"{drive}:\{dir}\Colors.ini";
                if (File.Exists(f)) return f;
            }
        return "";
    }
}
