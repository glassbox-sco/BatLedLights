using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using BatLedLights.Core;
using BatLedLights.Core.Hardware;

namespace BatLedLights.Setup;

/// <summary>One button on a panel picture.</summary>
public sealed class CabButtonVm
{
    public string Name { get; init; } = "";
    public string Panel { get; init; } = "";
    public string Label { get; init; } = "";
    public double Size { get; init; } = 58;
    public Brush Face { get; init; } = Brushes.Black;
    public Brush Glow { get; init; } = Brushes.Transparent;
    public double GlowOpacity { get; init; }
    public Brush Ring { get; init; } = Brushes.Transparent;
    public DoubleCollection? Dash { get; init; }
    public double ShineOpacity { get; init; }
    public string ColourName { get; init; } = "";
    public string Tip { get; init; } = "";
    public Visibility Shown { get; init; } = Visibility.Visible;

    static readonly Brush Unlit = Frozen(Color.FromRgb(0x1A, 0x1F, 0x2C));
    static readonly Brush UnlitRing = Frozen(Color.FromRgb(0x3A, 0x42, 0x58));

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Brush BrushOf(Rgb c) => Frozen(Color.FromRgb(c.R, c.G, c.B));

    /// <summary>A button showing a colour (null or black for off), with the colour's name under it.</summary>
    public static CabButtonVm Make(string panel, string name, Rgb? colour, string colourName, double size)
    {
        bool lit = colour is { IsOff: false };
        var brush = lit ? BrushOf(colour!.Value) : Unlit;
        return new CabButtonVm
        {
            Name = name,
            Panel = panel,
            Label = name,
            Size = size,
            Face = brush,
            Glow = brush,
            GlowOpacity = lit ? 0.45 : 0,
            Ring = lit ? Brushes.Transparent : UnlitRing,
            Dash = lit ? null : new DoubleCollection { 2, 2 },
            ShineOpacity = lit ? 0.35 : 0.06,
            ColourName = lit ? colourName : "off",
            Tip = lit ? $"{name}: {colourName}" : $"{name}: off",
        };
    }

    public static CabButtonVm Gap(double size) => new() { Size = size, Shown = Visibility.Hidden };
}

public sealed class PlayerVm
{
    public string Title { get; init; } = "";
    public IReadOnlyList<CabButtonVm> StartCoin { get; init; } = Array.Empty<CabButtonVm>();
    public IReadOnlyList<CabButtonVm> Buttons { get; init; } = Array.Empty<CabButtonVm>();
    public int Columns { get; init; } = 3;
}

/// <summary>One player's line in "Your panel".</summary>
public sealed class PlayerRowVm
{
    public string Title { get; set; } = "";
    public IReadOnlyList<int> Choices { get; } = Enumerable.Range(0, 11).ToList();
    public int Buttons { get; set; } = 6;
    public bool Start { get; set; } = true;
    public bool Coin { get; set; } = true;
    public bool Joystick { get; set; }
}

/// <summary>One row of the wiring list. Ports are text so a cell can be left blank.</summary>
public sealed class WiringRow
{
    public string Name { get; set; } = "";
    public BoardKind Board { get; set; } = BoardKind.UltimateIo;
    public string BoardId { get; set; } = "1";
    public string Red { get; set; } = "";
    public string Green { get; set; } = "";
    public string Blue { get; set; } = "";
    public string White { get; set; } = "";
    public bool Assigned { get; set; }

    /// <summary>"UltimateIo:1": the board and its number together, for the Board dropdown.</summary>
    public string BoardKey
    {
        get => BoardOption.KeyOf(Board, Math.Max(1, Num(BoardId)));
        set
        {
            if (BoardOption.Parse(value) is { } k) { Board = k.Kind; BoardId = k.Id.ToString(); }
        }
    }

    public string Status => Assigned ? "assigned" : "";

    static string Port(int p) => p > 0 ? p.ToString() : "";
    static int Num(string s) => int.TryParse(s.Trim(), out var n) && n > 0 ? n : 0;

    public static WiringRow From(ButtonWiring b) => new()
    {
        Name = b.Name, Board = b.Board, BoardId = b.BoardId.ToString(),
        Red = Port(b.Red), Green = Port(b.Green), Blue = Port(b.Blue), White = Port(b.White), Assigned = b.Assigned,
    };

    public ButtonWiring ToWiring() => new()
    {
        Name = Name.Trim().ToUpperInvariant(), Board = Board, BoardId = Math.Max(1, Num(BoardId)),
        Red = Num(Red), Green = Num(Green), Blue = Num(Blue), White = Num(White), Assigned = Assigned,
    };
}

public sealed record BoardChoice(BoardKind Kind, int Id, string Name);

/// <summary>One entry in the wiring list's Board dropdown.</summary>
public sealed record BoardOption(string Key, string Name)
{
    public static string KeyOf(BoardKind kind, int id) => $"{kind}:{id}";

    public static (BoardKind Kind, int Id)? Parse(string? key)
    {
        var parts = (key ?? "").Split(':');
        return parts.Length == 2 && Enum.TryParse<BoardKind>(parts[0], out var k) && int.TryParse(parts[1], out var id) ? (k, id) : null;
    }
}

/// <summary>A board that was found, with the name the user gave it.</summary>
public sealed class FoundBoard
{
    public BoardKind Kind { get; init; }
    public int Id { get; init; }
    public string Plain { get; init; } = "";
    public string Name { get; set; } = "";
}

public sealed record SystemChoice(string Key, string Title);

public sealed class GameItem
{
    /// <summary>Null for the system default.</summary>
    public string? Rom { get; init; }
    public string Title { get; init; } = "";
    public string Mark { get; init; } = "";
    public FontWeight Weight { get; init; } = FontWeights.Normal;
}

public sealed class ColourItem
{
    public string Name { get; init; } = "";
    public string Note { get; init; } = "";
    public Rgb Value { get; init; }
    public bool IsUser { get; init; }
    public Brush Brush => CabButtonVm.BrushOf(Value);
}
