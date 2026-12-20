using System;
using System.Collections.Generic;
using System.Linq;
using BatLedLights.Core.Hardware;

namespace BatLedLights.Core;

/// <summary>
/// Goes through a board's ports one at a time: each is lit, and the user says which button lit up and in which
/// colour, or that nothing did. At the end the answers become the wiring.
/// </summary>
public sealed class WiringWizard
{
    public const string Red = "Red", Green = "Green", Blue = "Blue", White = "White";

    readonly List<(int Port, string? Button, string? Colour)> _answers = new();

    public WiringWizard(Cabinet cabinet, BoardKind board, int boardId, int firstPort = 1)
    {
        Cabinet = cabinet;
        Board = board;
        BoardId = boardId;
        Count = UltimarcProtocol.LedCount(board);
        Port = Math.Clamp(firstPort, 1, Count);
        Suggested = Next(null);
    }

    public Cabinet Cabinet { get; }
    public BoardKind Board { get; }
    public int BoardId { get; }
    public int Count { get; }

    /// <summary>The port being asked about. Past Count when every port has been answered.</summary>
    public int Port { get; private set; }

    public bool Finished => Port > Count;
    public int Answered => _answers.Count;

    /// <summary>The button the user most likely wants next: the same one until it has all three colours.</summary>
    public string? Suggested { get; private set; }

    /// <summary>The colours answered so far for a button, in the order given.</summary>
    public List<string> ColoursOf(string button) =>
        _answers.Where(a => string.Equals(a.Button, button, StringComparison.OrdinalIgnoreCase)).Select(a => a.Colour!).ToList();

    /// <summary>A button has everything it needs: red, green and blue, or one single colour.</summary>
    public bool IsComplete(string button)
    {
        var c = ColoursOf(button);
        return c.Contains(White) || (c.Contains(Red) && c.Contains(Green) && c.Contains(Blue));
    }

    /// <summary>This port lights <paramref name="button"/> in <paramref name="colour"/> (Red, Green, Blue or White).</summary>
    public void Answer(string button, string colour)
    {
        if (Finished) return;
        // Saying a colour again for the same button replaces the earlier port for that colour.
        _answers.RemoveAll(a => string.Equals(a.Button, button, StringComparison.OrdinalIgnoreCase)
            && (a.Colour == colour || colour == White || a.Colour == White));
        _answers.Add((Port, button, colour));
        Port++;
        Suggested = Next(button);
    }

    /// <summary>Nothing lit up on this port.</summary>
    public void Nothing()
    {
        if (Finished) return;
        _answers.Add((Port, null, null));
        Port++;
    }

    /// <summary>Goes back one port, forgetting its answer.</summary>
    public bool Back()
    {
        if (_answers.Count == 0) return false;
        var last = _answers[^1];
        _answers.RemoveAt(_answers.Count - 1);
        Port = last.Port;
        Suggested = last.Button ?? Suggested;
        return true;
    }

    string? Next(string? last)
    {
        if (last != null && !IsComplete(last)) return last;
        var names = Cabinet.Buttons.Select(b => b.Name).ToList();
        int from = last == null ? 0 : names.FindIndex(n => n.Equals(last, StringComparison.OrdinalIgnoreCase)) + 1;
        for (int i = 0; i < names.Count; i++)
        {
            var n = names[(from + i) % names.Count];
            if (!IsComplete(n) && !ColoursOf(n).Any()) return n;
        }
        return names.FirstOrDefault(n => !IsComplete(n));
    }

    /// <summary>
    /// The wiring with the answers in. A button that was answered gets exactly the ports given for it on this
    /// board, and is marked assigned if it has all its colours. Ports that were answered are taken off any other
    /// button that had them, and so are ports where nothing lit.
    /// </summary>
    public Cabinet Apply()
    {
        var result = new Cabinet { Boards = Cabinet.Boards.ToList() };
        var asked = new HashSet<int>(_answers.Select(a => a.Port));
        foreach (var old in Cabinet.Buttons)
        {
            var b = new ButtonWiring
            {
                Name = old.Name, Board = old.Board, BoardId = old.BoardId,
                Red = old.Red, Green = old.Green, Blue = old.Blue, White = old.White, Assigned = old.Assigned,
            };
            var mine = _answers.Where(a => string.Equals(a.Button, b.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Count > 0)
            {
                b.Board = Board;
                b.BoardId = BoardId;
                b.Red = mine.FirstOrDefault(a => a.Colour == Red).Port;
                b.Green = mine.FirstOrDefault(a => a.Colour == Green).Port;
                b.Blue = mine.FirstOrDefault(a => a.Colour == Blue).Port;
                b.White = mine.FirstOrDefault(a => a.Colour == White).Port;
                b.Assigned = IsComplete(b.Name);
            }
            else if (b.Board == Board && b.BoardId == BoardId)
            {
                int Clear(int p) => asked.Contains(p) ? 0 : p;
                int before = b.UsedPorts.Count();
                b.Red = Clear(b.Red); b.Green = Clear(b.Green); b.Blue = Clear(b.Blue); b.White = Clear(b.White);
                if (b.UsedPorts.Count() != before) b.Assigned = false;
            }
            result.Buttons.Add(b);
        }
        return result;
    }
}
