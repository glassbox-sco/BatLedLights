using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using BatLedLights.Core.Hardware;

namespace BatLedLights.Core;

/// <summary>
/// BatLedLights.exe runs once in the background and keeps the boards open. Calling it again (from a RetroBat
/// script, say) hands the command to the copy that's running, through a named pipe, and exits straight away.
/// </summary>
public static class Host
{
    public const string DefaultPipe = "BatLedLights";

    /// <summary>Sends a command to the running copy. False if none is running.</summary>
    public static bool Send(IReadOnlyList<string> args, string pipe = DefaultPipe, int timeoutMs = 250)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out);
            client.Connect(timeoutMs);
            var line = JsonSerializer.Serialize(args) + "\n";
            var bytes = Encoding.UTF8.GetBytes(line);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
            return true;
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// Runs the engine, taking commands from the pipe until "quit" or <paramref name="stop"/>. Handles
    /// <paramref name="first"/> before listening.
    /// </summary>
    public static void Serve(Engine engine, IReadOnlyList<string> first, CancellationToken stop, string pipe = DefaultPipe, Action<string>? log = null)
    {
        if (first.Count > 0 && !engine.Handle(Commands.Parse(first))) { engine.Dispose(); return; }

        // The next listener is always open before the last caller is read, so commands sent close together
        // (scrolling fast through a list) wait their turn instead of being dropped.
        NamedPipeServerStream NewListener() => new(pipe, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var listening = NewListener();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { listening.WaitForConnectionAsync(stop).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { break; }
                catch (IOException) { listening.Dispose(); listening = NewListener(); continue; }

                var caller = listening;
                listening = NewListener();
                var line = ReadLine(caller);
                if (string.IsNullOrWhiteSpace(line)) continue;

                List<string>? args;
                try { args = JsonSerializer.Deserialize<List<string>>(line); }
                catch (JsonException) { log?.Invoke("Ignored a message that wasn't a command."); continue; }
                if (args == null || args.Count == 0) continue;

                log?.Invoke("> " + string.Join(" ", args));
                if (!engine.Handle(Commands.Parse(args))) break;
            }
        }
        finally
        {
            listening.Dispose();
        }
        engine.Dispose();
    }

    static string? ReadLine(NamedPipeServerStream caller)
    {
        try
        {
            using (caller)
            using (var reader = new StreamReader(caller, Encoding.UTF8))
                return reader.ReadLine();
        }
        catch (IOException) { return null; }
    }

    /// <summary>The boards plugged in, or one pretend I-PAC Ultimate I/O with --simulate.</summary>
    public static List<ILedBoard> OpenBoards(bool simulate, Action<string> log)
    {
        if (simulate) return new List<ILedBoard> { new SimulatedBoard(BoardKind.UltimateIo, 1) };
        var problems = new List<string>();
        var boards = BoardFinder.Open(problems);
        foreach (var p in problems) log("Couldn't open " + p);
        log(boards.Count == 0 ? "No Ultimarc LED boards found." : "Boards: " + string.Join(", ", boards.Select(b => b.Name)));
        foreach (var b in boards.OfType<UltimarcBoard>()) log($"  {b.Name}: updated {b.Link}");
        foreach (var other in OtherLightPrograms())
            log($"Warning: {other} is running too. Two programs driving the same board make the lights flicker; close it.");
        return boards;
    }

    /// <summary>Other programs that drive LED boards and would fight over them, if any are running.</summary>
    public static List<string> OtherLightPrograms()
    {
        var found = new List<string>();
        foreach (var name in new[] { "LEDBlinky", "LEDSpicer", "ledspicerd" })
        {
            try
            {
                var p = System.Diagnostics.Process.GetProcessesByName(name);
                if (p.Length > 0) found.Add(name);
                foreach (var x in p) x.Dispose();
            }
            catch (Exception) { /* can't look; carry on */ }
        }
        return found;
    }
}

/// <summary>A small log file that starts again once it passes 1 MB.</summary>
public sealed class LogFile
{
    readonly string _path;
    readonly object _lock = new();

    public LogFile(string path) => _path = path;

    public string Path => _path;

    public void Write(string message)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                if (File.Exists(_path) && new FileInfo(_path).Length > 1_000_000) File.Delete(_path);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
