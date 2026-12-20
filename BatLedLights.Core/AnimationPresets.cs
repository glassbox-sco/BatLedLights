using System;
using System.Collections.Generic;
using System.Linq;

namespace BatLedLights.Core;

/// <summary>
/// Ready-made animations, built for the cabinet's own buttons. Buttons are taken in panel order (menu buttons,
/// trackballs, then each player's start, coin, joystick and buttons) so waves and chases run across the panel.
/// </summary>
public static class AnimationPresets
{
    public sealed record Preset(string Name, string Description, bool UsesColour);

    public static readonly IReadOnlyList<Preset> All = new[]
    {
        new Preset("Rainbow", "Every button fades through the colours together", false),
        new Preset("Rainbow wave", "Colours roll across the panel", false),
        new Preset("Wave", "A wave of the chosen colour rolls across the panel", true),
        new Preset("Breathing", "Slowly fades the chosen colour in and out", true),
        new Preset("Chase", "One button at a time runs along the panel in the chosen colour", true),
        new Preset("Scanner", "A light with a fading tail sweeps back and forth in the chosen colour", true),
        new Preset("Sparkle", "White twinkles over dark blue", false),
        new Preset("Fire", "Flickering reds, oranges and yellows", false),
        new Preset("Police", "Red and blue flashing, half the panel each", false),
        new Preset("Press Start", "Start buttons blink white, coin buttons amber, the rest off", false),
        new Preset("Colour flash", "Every button flashes the chosen colour on and off", true),
    };

    /// <summary>Button names in the order the panel picture shows them.</summary>
    public static List<string> PanelOrder(Cabinet cabinet)
    {
        var pic = PanelLayout.For(cabinet);
        var list = new List<string>(pic.Menu);
        list.AddRange(pic.Balls);
        foreach (var p in pic.Players)
        {
            list.AddRange(p.StartCoin);
            if (p.Joystick != null) list.Add(p.Joystick);
            // Bottom row first, left to right, as the buttons are numbered.
            list.AddRange(p.Buttons.OfType<string>().OrderBy(n => n, ButtonOrder.Instance));
        }
        return list;
    }

    sealed class ButtonOrder : IComparer<string>
    {
        public static readonly ButtonOrder Instance = new();
        public int Compare(string? a, string? b) => Number(a).CompareTo(Number(b));
        static int Number(string? n)
        {
            int i = (n ?? "").IndexOf('B', 2);
            return i > 0 && int.TryParse(n![(i + 1)..], out var v) ? v : 0;
        }
    }

    /// <summary>Builds a preset for this cabinet. <paramref name="colour"/> is used by those that take one.</summary>
    public static Animation Make(string preset, Cabinet cabinet, Rgb colour)
    {
        var buttons = PanelOrder(cabinet);
        if (buttons.Count == 0) buttons = cabinet.Buttons.Select(b => b.Name).ToList();
        int n = Math.Max(1, buttons.Count);
        var anim = new Animation { Loop = true };

        AnimationFrame Frame(int ms, Func<int, string, Rgb?> colourOf)
        {
            var f = new AnimationFrame { Ms = ms };
            for (int i = 0; i < buttons.Count; i++)
                if (colourOf(i, buttons[i]) is { IsOff: false } c) f.Buttons[buttons[i]] = c.ToString();
            return f;
        }

        switch (preset)
        {
            case "Rainbow":
                for (int s = 0; s < 36; s++)
                {
                    var c = Hue(s / 36.0);
                    anim.Frames.Add(new AnimationFrame { Ms = 80, All = c.ToString() });
                }
                break;

            case "Rainbow wave":
                for (int s = 0; s < 30; s++)
                    anim.Frames.Add(Frame(70, (i, _) => Hue(s / 30.0 + (double)i / n)));
                break;

            case "Wave":
                for (int s = 0; s < 24; s++)
                    anim.Frames.Add(Frame(70, (i, _) =>
                        Scale(colour, 0.05 + 0.95 * Math.Pow((1 + Math.Cos(2 * Math.PI * (s / 24.0 - (double)i / Math.Max(n, 8)))) / 2, 2))));
                break;

            case "Breathing":
                for (int s = 0; s < 30; s++)
                {
                    double level = 0.08 + 0.92 * (1 - Math.Cos(2 * Math.PI * s / 30)) / 2;
                    anim.Frames.Add(new AnimationFrame { Ms = 70, All = Scale(colour, level).ToString() });
                }
                break;

            case "Chase":
                for (int s = 0; s < n; s++)
                    anim.Frames.Add(Frame(90, (i, _) => i == s ? colour : null));
                break;

            case "Scanner":
            {
                var path = Enumerable.Range(0, n).Concat(Enumerable.Range(1, Math.Max(0, n - 2)).Reverse()).ToList();
                for (int s = 0; s < path.Count; s++)
                {
                    int head = path[s];
                    int prev1 = s >= 1 ? path[s - 1] : -1, prev2 = s >= 2 ? path[s - 2] : -1;
                    anim.Frames.Add(Frame(60, (i, _) =>
                        i == head ? colour : i == prev1 ? Scale(colour, 0.35) : i == prev2 ? Scale(colour, 0.1) : null));
                }
                break;
            }

            case "Sparkle":
            {
                var rnd = new Random(7);
                var dark = new Rgb(0, 0, 40);
                for (int s = 0; s < 24; s++)
                {
                    var lit = Enumerable.Range(0, n).OrderBy(_ => rnd.Next()).Take(Math.Max(1, n / 6)).ToHashSet();
                    var f = Frame(110, (i, _) => lit.Contains(i) ? new Rgb(255, 255, 255) : null);
                    f.All = dark.ToString();
                    anim.Frames.Add(f);
                }
                break;
            }

            case "Fire":
            {
                var rnd = new Random(3);
                for (int s = 0; s < 20; s++)
                    anim.Frames.Add(Frame(90, (_, _) =>
                    {
                        double heat = rnd.NextDouble();
                        return new Rgb(255, (byte)(20 + heat * 150), (byte)(heat > 0.85 ? 40 : 0));
                    }));
                break;
            }

            case "Police":
            {
                var red = new Rgb(255, 0, 0);
                var blue = new Rgb(0, 0, 255);
                bool Left(int i) => i < n / 2;
                for (int s = 0; s < 8; s++)
                {
                    bool redSide = s < 4;
                    bool on = s % 2 == 0;
                    anim.Frames.Add(Frame(110, (i, _) => !on ? null : Left(i) == redSide ? red : blue));
                }
                break;
            }

            case "Press Start":
            {
                Rgb? Starts(string name, bool on) =>
                    !on ? null
                    : ButtonNames.KindOf(name) == ControlKind.Start ? new Rgb(255, 255, 255)
                    : ButtonNames.KindOf(name) == ControlKind.Coin ? new Rgb(255, 160, 0)
                    : null;
                anim.Frames.Add(Frame(600, (_, b) => Starts(b, true)));
                anim.Frames.Add(Frame(400, (_, b) => Starts(b, false)));
                break;
            }

            case "Colour flash":
                anim.Frames.Add(new AnimationFrame { Ms = 400, All = colour.ToString() });
                anim.Frames.Add(new AnimationFrame { Ms = 400 });
                break;

            default:
                throw new ArgumentException($"There's no preset called {preset}.");
        }
        return anim;
    }

    /// <summary>A fully bright, fully saturated colour around the colour wheel (0 to 1, wrapping).</summary>
    public static Rgb Hue(double h)
    {
        h = (h % 1 + 1) % 1 * 6;
        int sector = (int)h;
        double f = h - sector;
        byte up = (byte)Math.Round(255 * f), down = (byte)Math.Round(255 * (1 - f));
        return sector switch
        {
            0 => new Rgb(255, up, 0),
            1 => new Rgb(down, 255, 0),
            2 => new Rgb(0, 255, up),
            3 => new Rgb(0, down, 255),
            4 => new Rgb(up, 0, 255),
            _ => new Rgb(255, 0, down),
        };
    }

    static Rgb Scale(Rgb c, double level) =>
        new((byte)Math.Round(c.R * level), (byte)Math.Round(c.G * level), (byte)Math.Round(c.B * level));
}
