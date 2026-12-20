using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BatLedLights.Core;

/// <summary>A colour as red, green and blue levels of 0-255.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Off = new(0, 0, 0);
    public bool IsOff => R == 0 && G == 0 && B == 0;
    public byte Brightest => Math.Max(R, Math.Max(G, B));

    /// <summary>The same colour at a percentage of its brightness.</summary>
    public Rgb Dimmed(int percent)
    {
        if (percent >= 100) return this;
        int p = Math.Clamp(percent, 0, 100);
        return new((byte)(R * p / 100), (byte)(G * p / 100), (byte)(B * p / 100));
    }

    /// <summary>Part way from this colour to another: 0 is this one, 1 the other.</summary>
    public Rgb Blend(Rgb to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return new(Mix(R, to.R), Mix(G, to.G), Mix(B, to.B));
    }

    /// <summary>Each of red, green and blue at its own percentage, to even out LEDs where one colour looks stronger.</summary>
    public Rgb Balanced(int red, int green, int blue)
    {
        static byte P(byte v, int pct) => (byte)Math.Round(v * Math.Clamp(pct, 0, 100) / 100.0);
        return new(P(R, red), P(G, green), P(B, blue));
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>
/// Named colours. A built-in set of ordinary colour names, plus any the user adds in colours.json, which win when
/// the names clash.
/// </summary>
public sealed class Palette
{
    readonly Dictionary<string, Rgb> _named = new(StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyDictionary<string, Rgb> BuiltIn = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase)
    {
        ["Off"] = new(0, 0, 0),
        ["Black"] = new(0, 0, 0),
        ["White"] = new(255, 255, 255),
        ["Red"] = new(255, 0, 0),
        ["Green"] = new(0, 255, 0),
        ["Blue"] = new(0, 0, 255),
        ["Yellow"] = new(255, 255, 0),
        ["Cyan"] = new(0, 255, 255),
        ["Magenta"] = new(255, 0, 255),
        ["Orange"] = new(255, 96, 0),
        ["Purple"] = new(128, 0, 255),
        ["Pink"] = new(255, 64, 128),
        ["Lime"] = new(128, 255, 0),
        ["Teal"] = new(0, 160, 128),
        ["Amber"] = new(255, 160, 0),
        ["Gold"] = new(255, 192, 0),
        ["Violet"] = new(160, 64, 255),
        ["Sky"] = new(64, 160, 255),
        ["Grey"] = new(96, 96, 96),
    };

    public Palette(IReadOnlyDictionary<string, string>? userColours = null)
    {
        foreach (var (k, v) in BuiltIn) _named[k] = v;
        if (userColours == null) return;
        foreach (var (k, v) in userColours)
        {
            var c = ParseValue(v);
            if (c != null && !string.IsNullOrWhiteSpace(k)) _named[k.Trim()] = c.Value;
        }
    }

    public IEnumerable<string> Names => _named.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);

    /// <summary>A colour name, "#RRGGBB", or "r,g,b" (0-255 each). Null if it isn't any of those.</summary>
    public Rgb? Parse(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        return _named.TryGetValue(t, out var c) ? c : ParseValue(t);
    }

    /// <summary>"#RRGGBB" or "r,g,b", without names.</summary>
    public static Rgb? ParseValue(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith('#') && t.Length == 7 &&
            int.TryParse(t.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return new Rgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

        var parts = t.Split(',');
        if (parts.Length != 3) return null;
        var n = new int[3];
        for (int i = 0; i < 3; i++)
            if (!int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]) || n[i] < 0 || n[i] > 255)
                return null;
        return new Rgb((byte)n[0], (byte)n[1], (byte)n[2]);
    }
}
