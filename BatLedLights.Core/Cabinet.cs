using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BatLedLights.Core.Hardware;

namespace BatLedLights.Core;

/// <summary>
/// One button's LEDs: which board, and which port drives red, green and blue (0 when not wired). A one-colour
/// button sets White instead.
/// </summary>
public sealed class ButtonWiring
{
    public string Name { get; set; } = "";
    public BoardKind Board { get; set; } = BoardKind.UltimateIo;
    public int BoardId { get; set; } = 1;
    public int Red { get; set; }
    public int Green { get; set; }
    public int Blue { get; set; }
    public int White { get; set; }
    /// <summary>The user has gone through this button's ports one by one in the setup window.</summary>
    public bool Assigned { get; set; }

    public IEnumerable<int> UsedPorts => new[] { Red, Green, Blue, White }.Where(p => p > 0);
}

public sealed class BoardName
{
    public BoardKind Board { get; set; } = BoardKind.UltimateIo;
    public int BoardId { get; set; } = 1;
    public string Name { get; set; } = "";
}

/// <summary>
/// The user's cabinet: every lit button and how it is wired. Kept in cabinet.json. Button names are free text,
/// but player buttons follow P1B1, P1B2... and P1START, P1COIN, so game colours can be shared between cabinets.
/// </summary>
public sealed class Cabinet
{
    /// <summary>Names the user gave their boards, so a cabinet with more than one can tell them apart.</summary>
    public List<BoardName> Boards { get; set; } = new();

    public List<ButtonWiring> Buttons { get; set; } = new();

    /// <summary>The user's name for a board, or its kind and number ("I-PAC Ultimate I/O #1").</summary>
    public string NameOf(BoardKind kind, int id)
    {
        var given = Boards.FirstOrDefault(b => b.Board == kind && b.BoardId == id)?.Name?.Trim();
        var plain = $"{UltimarcProtocol.DisplayName(kind)} #{id}";
        return string.IsNullOrEmpty(given) ? plain : given;
    }

    /// <summary>Gives a board a name. Blank takes the name away.</summary>
    public void SetName(BoardKind kind, int id, string? name)
    {
        Boards.RemoveAll(b => b.Board == kind && b.BoardId == id);
        if (!string.IsNullOrWhiteSpace(name)) Boards.Add(new BoardName { Board = kind, BoardId = id, Name = name.Trim() });
    }

    public ButtonWiring? Find(string name) =>
        Buttons.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Wiring for a new cabinet with buttons on one board, three ports each in order: the first button gets ports
    /// 1, 2 and 3 as red, green and blue, the next 4, 5 and 6, and so on. The user corrects any that differ.
    /// </summary>
    public static Cabinet InOrder(IEnumerable<string> buttonNames, BoardKind board = BoardKind.UltimateIo, int boardId = 1)
    {
        var cab = new Cabinet();
        int port = 1, max = UltimarcProtocol.LedCount(board);
        foreach (var name in buttonNames)
        {
            if (port + 2 > max) break;
            cab.Buttons.Add(new ButtonWiring { Name = name, Board = board, BoardId = boardId, Red = port, Green = port + 1, Blue = port + 2 });
            port += 3;
        }
        return cab;
    }

    /// <summary>
    /// A new button list for the names given, in that order. Buttons already wired keep their wiring; new ones get
    /// the first three free ports in a row on the chosen board. Names that don't fit are returned in Skipped.
    /// </summary>
    public static (Cabinet Cabinet, List<string> Skipped) Rebuild(Cabinet existing, IEnumerable<string> names, BoardKind board, int boardId)
    {
        var result = new Cabinet { Boards = existing.Boards.ToList() };
        var skipped = new List<string>();
        var list = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var kept = list.Select(existing.Find).OfType<ButtonWiring>().ToList();
        var used = new HashSet<int>(kept.Where(b => b.Board == board && b.BoardId == boardId).SelectMany(b => b.UsedPorts));
        int max = UltimarcProtocol.LedCount(board);

        foreach (var name in list)
        {
            var old = existing.Find(name);
            if (old != null) { result.Buttons.Add(old); continue; }
            int port = 1;
            while (port + 2 <= max && (used.Contains(port) || used.Contains(port + 1) || used.Contains(port + 2))) port++;
            if (port + 2 > max) { skipped.Add(name); continue; }
            used.UnionWith(new[] { port, port + 1, port + 2 });
            result.Buttons.Add(new ButtonWiring { Name = name, Board = board, BoardId = boardId, Red = port, Green = port + 1, Blue = port + 2 });
        }
        return (result, skipped);
    }

    /// <summary>
    /// Players worked out from the button names: how many numbered buttons each has, and whether it has Start,
    /// Coin and a lit joystick. Used to fill in the setup window from a saved cabinet.
    /// </summary>
    public List<PlayerSetup> Players()
    {
        var result = new List<PlayerSetup>();
        int top = Buttons.Select(b => ButtonNames.PlayerOf(b.Name) ?? 0).DefaultIfEmpty(0).Max();
        for (int p = 1; p <= top; p++)
        {
            var mine = Buttons.Where(b => ButtonNames.PlayerOf(b.Name) == p).Select(b => b.Name.ToUpperInvariant()).ToList();
            int count = mine.Count(n => ButtonNames.KindOf(n) == ControlKind.Button);
            result.Add(new PlayerSetup(count, mine.Contains(ButtonNames.Start(p)), mine.Contains(ButtonNames.Coin(p)), mine.Contains(ButtonNames.Joystick(p))));
        }
        return result;
    }

    /// <summary>How many lit trackballs the cabinet has.</summary>
    public int Trackballs() => Buttons.Count(b => ButtonNames.KindOf(b.Name) == ControlKind.Trackball);

    /// <summary>Buttons that aren't a player's or a trackball: Exit, Select and the like.</summary>
    public List<string> MenuButtons() => Buttons.Where(b => ButtonNames.KindOf(b.Name) == ControlKind.Menu).Select(b => b.Name).ToList();

    /// <summary>Things wrong with the wiring, in plain words. Empty when it's all fine.</summary>
    public List<string> Problems()
    {
        var list = new List<string>();
        foreach (var g in Buttons.GroupBy(b => b.Name.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            if (g.Key.Length == 0) list.Add("A button has no name.");
            else if (g.Count() > 1) list.Add($"{g.Key} is in the list {g.Count()} times.");
        }
        foreach (var b in Buttons)
        {
            int max = UltimarcProtocol.LedCount(b.Board);
            foreach (var p in b.UsedPorts.Where(p => p > max))
                list.Add($"{b.Name}: port {p} is past the end of a {UltimarcProtocol.DisplayName(b.Board)} ({max} ports).");
            if (!b.UsedPorts.Any()) list.Add($"{b.Name} has no ports.");
        }
        foreach (var g in Buttons.SelectMany(b => b.UsedPorts.Select(p => (b.Board, b.BoardId, Port: p, b.Name)))
                     .GroupBy(x => (x.Board, x.BoardId, x.Port)).Where(g => g.Count() > 1))
            list.Add($"Port {g.Key.Port} on {NameOf(g.Key.Board, g.Key.BoardId)} is used by {string.Join(" and ", g.Select(x => x.Name))}.");
        return list;
    }
}

/// <summary>What a control on the panel is, going by its name.</summary>
public enum ControlKind { Button, Start, Coin, Joystick, Trackball, Menu }

/// <summary>One player's controls: numbered buttons, and whether it has Start, Coin and a lit joystick.</summary>
public sealed record PlayerSetup(int Buttons, bool Start, bool Coin, bool Joystick = false);

/// <summary>
/// Control names: P1B1 for player 1 button 1, P1START, P1COIN, P1JOY for a lit joystick, TRACKBALL (or
/// TRACKBALL1 and TRACKBALL2) for lit trackballs. Anything else is a menu button.
/// </summary>
public static class ButtonNames
{
    static readonly Regex Player = new(@"^P(\d)(?:B(\d{1,2})|(START)|(COIN)|(JOY))$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Ball = new(@"^TRACKBALL\d?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Button(int player, int index) => $"P{player}B{index}";
    public static string Start(int player) => $"P{player}START";
    public static string Coin(int player) => $"P{player}COIN";
    public static string Joystick(int player) => $"P{player}JOY";

    /// <summary>TRACKBALL when there's one, TRACKBALL1 and TRACKBALL2 when there are two.</summary>
    public static string Trackball(int index, int count) => count <= 1 ? "TRACKBALL" : $"TRACKBALL{index}";

    /// <summary>The player a control belongs to, or null for menu buttons and trackballs.</summary>
    public static int? PlayerOf(string name)
    {
        var m = Player.Match(name.Trim());
        return m.Success ? m.Groups[1].Value[0] - '0' : null;
    }

    public static ControlKind KindOf(string name)
    {
        var m = Player.Match(name.Trim());
        if (m.Success)
            return m.Groups[3].Success ? ControlKind.Start
                : m.Groups[4].Success ? ControlKind.Coin
                : m.Groups[5].Success ? ControlKind.Joystick
                : ControlKind.Button;
        return Ball.IsMatch(name.Trim()) ? ControlKind.Trackball : ControlKind.Menu;
    }

    public static List<string> For(IEnumerable<(int Buttons, bool Start, bool Coin)> players, IEnumerable<string>? menu = null) =>
        For(players.Select(p => new PlayerSetup(p.Buttons, p.Start, p.Coin)), 0, menu);

    /// <summary>
    /// Control names for a cabinet: each player's buttons, Start, Coin and joystick, then the trackballs, then
    /// the menu buttons.
    /// </summary>
    public static List<string> For(IEnumerable<PlayerSetup> players, int trackballs, IEnumerable<string>? menu = null)
    {
        var list = new List<string>();
        int n = 0;
        foreach (var p in players)
        {
            n++;
            for (int i = 1; i <= p.Buttons; i++) list.Add(Button(n, i));
            if (p.Start) list.Add(Start(n));
            if (p.Coin) list.Add(Coin(n));
            if (p.Joystick) list.Add(Joystick(n));
        }
        for (int i = 1; i <= trackballs; i++) list.Add(Trackball(i, trackballs));
        if (menu != null) list.AddRange(menu.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim().ToUpperInvariant()));
        return list;
    }
}

/// <summary>Sends button colours to the boards through the cabinet's wiring.</summary>
public sealed class Panel
{
    readonly List<ILedBoard> _boards;

    public Panel(IEnumerable<ILedBoard> boards) => _boards = boards.ToList();

    public IReadOnlyList<ILedBoard> Boards => _boards;

    /// <summary>
    /// Lights buttons by name; every button not named, and every port no button uses, goes off. Names not in the
    /// wiring are ignored. Brightness is a percentage for the whole panel.
    /// </summary>
    public void Show(Cabinet cabinet, IReadOnlyDictionary<string, Rgb> given, int brightness = 100, ColourBalance? balance = null)
    {
        var colours = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in given) colours[k.Trim()] = v;
        var levels = _boards.ToDictionary(b => b, b => new byte[b.LedCount]);
        foreach (var button in cabinet.Buttons)
        {
            if (!colours.TryGetValue(button.Name, out var c)) continue;
            var board = _boards.FirstOrDefault(b => b.Kind == button.Board && b.Id == button.BoardId);
            if (board == null) continue;
            c = c.Dimmed(brightness);
            if (balance != null) c = c.Balanced(balance.Red, balance.Green, balance.Blue);
            var l = levels[board];
            void Set(int port, byte v) { if (port >= 1 && port <= l.Length) l[port - 1] = v; }
            Set(button.Red, c.R);
            Set(button.Green, c.G);
            Set(button.Blue, c.B);
            Set(button.White, c.Brightest);
        }
        foreach (var (board, l) in levels) board.Show(l);
    }

    public void AllOff()
    {
        foreach (var b in _boards) b.Show(new byte[b.LedCount]);
    }

    /// <summary>One port on one board to a level, leaving the rest as they are. For finding which port is which.</summary>
    public void SetPort(BoardKind kind, int id, int port, byte level)
    {
        var board = _boards.FirstOrDefault(b => b.Kind == kind && b.Id == id);
        if (board == null || port < 1 || port > board.LedCount) return;
        var l = board.Levels.ToArray();
        l[port - 1] = level;
        board.Show(l);
    }
}
