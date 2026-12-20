using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace BatLedLights.Core.Hardware;

/// <summary>An LED board: takes every LED's level (0-255) at once and sends only what changed.</summary>
public interface ILedBoard : IDisposable
{
    BoardKind Kind { get; }
    int Id { get; }
    int LedCount { get; }
    string Name { get; }
    /// <summary>Levels 0-255, one per LED, port 1 first.</summary>
    IReadOnlyList<byte> Levels { get; }
    void Show(IReadOnlyList<byte> levels);
}

/// <summary>Where a board's reports go: its USB interfaces, or a list in the tests.</summary>
public interface IReportWriter : IDisposable
{
    bool HasCommands { get; }
    bool HasBulk { get; }
    void Command(byte[] report);
    void Bulk(byte[] report);
}

public sealed class UltimarcBoard : ILedBoard
{
    /// <summary>Ultimarc's kit asks for this gap after an all-LEDs report before the next one.</summary>
    public static readonly TimeSpan BulkGap = TimeSpan.FromMilliseconds(20);

    readonly IReportWriter _writer;
    readonly byte[] _levels;
    bool _known;
    readonly Stopwatch _sinceBulk = new();
    readonly object _lock = new();

    public UltimarcBoard(BoardKind kind, int id, IReportWriter writer)
    {
        Kind = kind;
        Id = id;
        _writer = writer;
        LedCount = UltimarcProtocol.LedCount(kind);
        _levels = new byte[LedCount];
    }

    public BoardKind Kind { get; }
    public int Id { get; }
    public int LedCount { get; }
    public string Name => $"{UltimarcProtocol.DisplayName(Kind)} #{Id}";
    public IReadOnlyList<byte> Levels => _levels;

    /// <summary>How this board is being updated, for the log.</summary>
    public string Link => _writer.HasBulk
        ? (_writer.HasCommands ? "all LEDs in one report" : "all LEDs in one report (no single-LED interface)")
        : _writer.HasCommands ? "LED by LED (no all-at-once interface found)" : "no way to send to it";

    /// <summary>Updates sent, and how long the slowest took, for spotting a slow board.</summary>
    public int Sent { get; private set; }
    public TimeSpan Slowest { get; private set; }

    public void Show(IReadOnlyList<byte> levels)
    {
        var timer = Stopwatch.StartNew();
        lock (_lock)
        {
            var target = new byte[LedCount];
            for (int i = 0; i < LedCount && i < levels.Count; i++) target[i] = levels[i];

            var changed = new List<int>();
            for (int i = 0; i < LedCount; i++)
                if (!_known || target[i] != _levels[i]) changed.Add(i);
            if (changed.Count == 0) return;

            if (_writer.HasBulk && (changed.Count > 4 || !_writer.HasCommands))
            {
                WaitForGap();
                _writer.Bulk(UltimarcProtocol.Bulk(target));
                _sinceBulk.Restart();
            }
            else if (_writer.HasCommands)
            {
                WaitForGap();
                if (changed.Count > LedCount / 2)
                    foreach (var r in UltimarcProtocol.Batched(Kind, target)) _writer.Command(r);
                else
                    foreach (var i in changed) _writer.Command(UltimarcProtocol.SetOne(Kind, i, target[i]));
            }
            else return;

            Array.Copy(target, _levels, LedCount);
            _known = true;
            Sent++;
            if (timer.Elapsed > Slowest) Slowest = timer.Elapsed;
        }
    }

    void WaitForGap()
    {
        if (!_sinceBulk.IsRunning) return;
        var left = BulkGap - _sinceBulk.Elapsed;
        if (left > TimeSpan.Zero) Thread.Sleep(left);
    }

    public void Dispose() => _writer.Dispose();
}

/// <summary>A board that isn't there: remembers what it was told. For tests, and to try things without a cabinet.</summary>
public sealed class SimulatedBoard : ILedBoard
{
    readonly byte[] _levels;

    public SimulatedBoard(BoardKind kind, int id)
    {
        Kind = kind;
        Id = id;
        LedCount = UltimarcProtocol.LedCount(kind);
        _levels = new byte[LedCount];
    }

    public BoardKind Kind { get; }
    public int Id { get; }
    public int LedCount { get; }
    public string Name => $"Simulated {UltimarcProtocol.DisplayName(Kind)} #{Id}";
    public IReadOnlyList<byte> Levels => _levels;
    public int Updates { get; private set; }

    public void Show(IReadOnlyList<byte> levels)
    {
        for (int i = 0; i < LedCount; i++) _levels[i] = i < levels.Count ? levels[i] : (byte)0;
        Updates++;
    }

    public void Dispose() { }
}

/// <summary>Writes reports to a board's USB interfaces, padded to the length Windows says each one takes.</summary>
sealed class HidReportWriter : IReportWriter
{
    readonly Stream? _commands;
    readonly int _commandLength;
    readonly Stream? _bulk;
    readonly int _bulkLength;

    public HidReportWriter(HidInterface? commands, HidInterface? bulk)
    {
        if (commands != null) { _commands = HidDevices.OpenForWriting(commands.Path); _commandLength = commands.OutputLength; }
        if (bulk != null)
        {
            try { _bulk = HidDevices.OpenForWriting(bulk.Path); _bulkLength = bulk.OutputLength; }
            catch (IOException) when (_commands != null) { _bulk = null; }
        }
    }

    public bool HasCommands => _commands != null;
    public bool HasBulk => _bulk != null;
    public void Command(byte[] report) => Write(_commands, _commandLength, report);
    public void Bulk(byte[] report) => Write(_bulk, _bulkLength, report);

    static void Write(Stream? s, int length, byte[] report)
    {
        if (s == null) return;
        var buffer = new byte[Math.Max(length, report.Length)];
        Array.Copy(report, buffer, report.Length);
        s.Write(buffer, 0, buffer.Length);
        s.Flush();
    }

    public void Dispose()
    {
        _commands?.Dispose();
        _bulk?.Dispose();
    }
}

public static class BoardFinder
{
    /// <summary>
    /// Which of the HID interfaces belong to Ultimarc LED boards, and which interface of each takes commands and
    /// which takes all levels at once. Pure, so the self-test can check it with made-up interfaces.
    /// </summary>
    public static List<(BoardKind Kind, int Id, HidInterface? Commands, HidInterface? Bulk)> Match(IEnumerable<HidInterface> all)
    {
        var result = new List<(BoardKind, int, HidInterface?, HidInterface?)>();
        foreach (var g in all.GroupBy(h => (h.VendorId, h.ProductId)))
        {
            var who = UltimarcProtocol.Identify(g.Key.VendorId, g.Key.ProductId);
            if (who == null) continue;
            var commands = g.FirstOrDefault(h => h.UsagePage == 1 && h.Usage == 0 && h.OutputLength > 0);
            var bulk = who.Value.Kind == BoardKind.UltimateIo
                ? g.FirstOrDefault(h => h.UsagePage == 6 && h.Usage == 0 && h.OutputLength == UltimarcProtocol.BulkReportLength)
                : null;
            if (commands == null && bulk == null) continue;
            result.Add((who.Value.Kind, who.Value.Id, commands, bulk));
        }
        return result.OrderBy(r => r.Item1).ThenBy(r => r.Item2).ToList();
    }

    /// <summary>Opens every Ultimarc LED board plugged in. Problems opening one go in <paramref name="problems"/>.</summary>
    public static List<ILedBoard> Open(List<string> problems)
    {
        var boards = new List<ILedBoard>();
        foreach (var (kind, id, commands, bulk) in Match(HidDevices.List()))
        {
            try { boards.Add(new UltimarcBoard(kind, id, new HidReportWriter(commands, bulk))); }
            catch (Exception ex) { problems.Add($"{UltimarcProtocol.DisplayName(kind)} #{id}: {ex.Message}"); }
        }
        return boards;
    }
}
