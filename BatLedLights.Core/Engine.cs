using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BatLedLights.Core;

public enum CommandKind
{
    Unknown,
    FrontEndStart,
    FrontEndQuit,
    SystemSelected,
    GameSelected,
    GameStart,
    GameStop,
    ScreenSaverStart,
    ScreenSaverStop,
    Light,
    Animation,
    Set,
    Port,
    Off,
    Quit,
}

public sealed record Command(CommandKind Kind, string System = "", string Game = "", string Text = "", IReadOnlyList<string>? Items = null);

/// <summary>
/// BatLedLights' commands, given as arguments to BatLedLights.exe:
///   frontend-start | frontend-quit
///   system-selected &lt;system&gt;
///   game-selected &lt;system&gt; &lt;game&gt;     (browsing a list)
///   game-start &lt;system&gt; &lt;game&gt; | game-stop
///   screensaver-start | screensaver-stop
///   light &lt;system&gt; &lt;game&gt;             (show a game's colours now)
///   animation &lt;name&gt;
///   set P1B1=Red P2B3=#00FF00 ...         (other buttons go off)
///   port &lt;board&gt; &lt;id&gt; &lt;port&gt;            (only that port lit, for finding the wiring)
///   retrobat &lt;event&gt; ...                 (what RetroBat's scripts send; see RetroBatScripts)
///   off | quit
/// </summary>
public static class Commands
{
    public static Command Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new(CommandKind.Unknown);
        string A(int i) => i < args.Count ? args[i].Trim() : "";
        var word = A(0).ToLowerInvariant().TrimStart('-', '/');

        return word switch
        {
            "frontend-start" => new(CommandKind.FrontEndStart),
            "frontend-quit" => new(CommandKind.FrontEndQuit),
            "system-selected" => new(CommandKind.SystemSelected, A(1)),
            "game-selected" => new(CommandKind.GameSelected, A(1), A(2)),
            "game-start" => new(CommandKind.GameStart, A(1), A(2)),
            "game-stop" => new(CommandKind.GameStop),
            "screensaver-start" => new(CommandKind.ScreenSaverStart),
            "screensaver-stop" => new(CommandKind.ScreenSaverStop),
            "light" => new(CommandKind.Light, A(1), A(2)),
            "animation" => new(CommandKind.Animation, Text: A(1)),
            "set" => new(CommandKind.Set, Items: args.Skip(1).ToList()),
            "port" => new(CommandKind.Port, Items: args.Skip(1).ToList()),
            "off" => new(CommandKind.Off),
            "quit" => new(CommandKind.Quit),
            "retrobat" => RetroBatScripts.ToCommand(A(1), args.Skip(2).ToList()),
            _ => new(CommandKind.Unknown, Text: string.Join(" ", args)),
        };
    }

    /// <summary>"UltimateIo 1 7" as board, id and port. Null if it doesn't read.</summary>
    public static (Hardware.BoardKind Kind, int Id, int Port)? PortOf(IReadOnlyList<string> items)
    {
        if (items.Count != 3) return null;
        if (!Enum.TryParse<Hardware.BoardKind>(items[0], true, out var kind) || !Enum.IsDefined(kind)) return null;
        if (!int.TryParse(items[1], out var id) || !int.TryParse(items[2], out var port) || id < 1 || port < 1) return null;
        return (kind, id, port);
    }

    /// <summary>"P1B1=Red" items as button to colour. Items that don't read are left out.</summary>
    public static Dictionary<string, Rgb> SetItems(IEnumerable<string> items, Palette palette)
    {
        var result = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            int eq = item.IndexOf('=');
            if (eq <= 0) continue;
            var c = palette.Parse(item[(eq + 1)..]);
            if (c != null) result[item[..eq].Trim()] = c.Value;
        }
        return result;
    }
}

/// <summary>
/// Decides what the panel shows for each command. One thing runs at a time (an animation, a delay before
/// lighting a game); each new command stops the last one, so fast scrolling only lights where you stop.
/// </summary>
public sealed class Engine : IDisposable
{
    readonly Panel _panel;
    readonly ConfigFolder _config;
    readonly Action<string> _log;
    readonly object _lock = new();
    CancellationTokenSource? _current;
    Task _running = Task.CompletedTask;

    public Engine(Panel panel, ConfigFolder config, Action<string>? log = null)
    {
        _panel = panel;
        _config = config;
        _log = log ?? (_ => { });
    }

    public string State { get; private set; } = "idle";

    /// <summary>Done when whatever the last command started is done. A looping animation never is.</summary>
    public Task Running => _running;

    /// <summary>Handles one command. False means quit.</summary>
    public bool Handle(Command cmd)
    {
        var s = _config.Settings;
        var a = s.Animations;
        switch (cmd.Kind)
        {
            case CommandKind.FrontEndStart:
                Start("front end", async ct => { await Once(a.FrontEndStart, ct); await FrontEnd(ct); });
                break;
            case CommandKind.FrontEndQuit:
                Start("front end closed", async ct => { await Once(a.FrontEndQuit, ct); _panel.AllOff(); });
                break;
            case CommandKind.SystemSelected:
            case CommandKind.GameStop:
            case CommandKind.ScreenSaverStop:
                Start("front end", FrontEnd);
                break;
            case CommandKind.ScreenSaverStart:
                Start("screen saver", ct => PlayOrOff(a.ScreenSaver, ct));
                break;
            case CommandKind.GameSelected:
                Start($"browsing {cmd.Game} ({cmd.System})", ct => Browse(cmd.System, cmd.Game, ct));
                break;
            case CommandKind.GameStart:
                Start($"playing {cmd.Game} ({cmd.System})", async ct =>
                {
                    await Once(a.GameStart, ct);
                    if (_config.Animation(a.GamePlaying) is { } during) await Play(during, ct);
                    else LightGame(cmd.System, cmd.Game);
                });
                break;
            case CommandKind.Light:
                Start($"showing {cmd.Game} ({cmd.System})", _ => { LightGame(cmd.System, cmd.Game); return Task.CompletedTask; });
                break;
            case CommandKind.Animation:
                Start($"animation {cmd.Text}", async ct =>
                {
                    var anim = _config.Animation(cmd.Text);
                    if (anim == null) _log($"  no animation called {cmd.Text}");
                    else await Play(anim, ct);
                });
                break;
            case CommandKind.Set:
                var colours = Commands.SetItems(cmd.Items ?? Array.Empty<string>(), _config.Palette);
                Start("buttons set", _ => { Show(colours); return Task.CompletedTask; });
                break;
            case CommandKind.Port:
                var p = Commands.PortOf(cmd.Items ?? Array.Empty<string>());
                if (p == null) { _log("port needs a board, its number and a port, like: port UltimateIo 1 7"); break; }
                Start($"port {p.Value.Port} on {p.Value.Kind} #{p.Value.Id}", _ =>
                {
                    _panel.AllOff();
                    _panel.SetPort(p.Value.Kind, p.Value.Id, p.Value.Port, 255);
                    return Task.CompletedTask;
                });
                break;
            case CommandKind.Off:
                Start("off", _ => { _panel.AllOff(); return Task.CompletedTask; });
                break;
            case CommandKind.Quit:
                Start("off", _ => { _panel.AllOff(); return Task.CompletedTask; });
                return false;
            default:
                _log($"Didn't understand: {cmd.Text}");
                break;
        }
        return true;
    }

    async Task Browse(string system, string game, CancellationToken ct)
    {
        var b = _config.Settings.Browse;
        if (!b.LightGames) { await FrontEnd(ct); return; }
        if (b.DelayMs > 0) await Task.Delay(Math.Clamp(b.DelayMs, 0, 30000), ct);
        await Once(_config.Settings.Animations.GameSelected, ct);
        LightGame(system, game);
        if (b.ShowForSeconds <= 0) return;
        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(b.ShowForSeconds, 1, 3600)), ct);
        await FrontEnd(ct);
    }

    Task FrontEnd(CancellationToken ct) => PlayOrOff(_config.Settings.Animations.FrontEnd, ct);

    async Task PlayOrOff(string name, CancellationToken ct)
    {
        var anim = _config.Animation(name);
        if (anim != null) await Play(anim, ct); else _panel.AllOff();
    }

    void LightGame(string system, string game)
    {
        var colours = _config.GameColours(system, game);
        _log($"  {game} ({system}): {colours.Count} buttons");
        Show(colours);
    }

    void Show(IReadOnlyDictionary<string, Rgb> colours) =>
        _panel.Show(_config.Cabinet, colours, _config.Settings.Brightness, _config.Settings.Balance);

    /// <summary>Plays an animation through once, whether or not it is set to loop.</summary>
    async Task Once(string name, CancellationToken ct)
    {
        var anim = _config.Animation(name);
        if (anim != null) await Frames(anim, ct);
    }

    async Task Play(Animation anim, CancellationToken ct)
    {
        if (anim.Frames.Count == 0) return;
        do await Frames(anim, ct); while (anim.Loop);
    }

    bool _warnedSlow;

    /// <summary>How often a smooth animation updates the lights while fading between frames.</summary>
    public const int SmoothStepMs = 25;

    async Task Frames(Animation anim, CancellationToken ct)
    {
        var cabinet = _config.Cabinet;
        var palette = _config.Palette;
        var settings = _config.Settings;
        var frames = anim.Frames.Select(f => (Ms: Math.Max(f.Ms, 10), Colours: f.Resolve(cabinet, palette))).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var due = TimeSpan.Zero;

        for (int i = 0; i < frames.Count; i++)
        {
            var (ms, from) = frames[i];
            var to = i + 1 < frames.Count ? frames[i + 1].Colours : anim.Loop ? frames[0].Colours : from;
            int steps = anim.Smooth ? Math.Max(1, ms / SmoothStepMs) : 1;
            for (int k = 0; k < steps; k++)
            {
                ct.ThrowIfCancellationRequested();
                var shown = steps == 1 ? from : Blend(from, to, (double)k / steps);
                var started = clock.Elapsed;
                _panel.Show(cabinet, shown, settings.Brightness, settings.Balance);
                var took = clock.Elapsed - started;
                if (!_warnedSlow && took.TotalMilliseconds > (double)ms / steps + 5)
                {
                    _warnedSlow = true;
                    _log($"  an update took {took.TotalMilliseconds:0} ms to send, longer than it should last: the board is slow to update");
                }
                // Keep to the animation's own clock, so time spent sending doesn't slow it down.
                due += TimeSpan.FromMilliseconds((double)ms / steps);
                var wait = due - clock.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
        }
    }

    /// <summary>Every button part way between two frames.</summary>
    public static Dictionary<string, Rgb> Blend(IReadOnlyDictionary<string, Rgb> from, IReadOnlyDictionary<string, Rgb> to, double t)
    {
        var result = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, a) in from) result[name] = a.Blend(to.TryGetValue(name, out var b) ? b : Rgb.Off, t);
        foreach (var (name, b) in to) if (!result.ContainsKey(name)) result[name] = Rgb.Off.Blend(b, t);
        return result;
    }

    void Start(string state, Func<CancellationToken, Task> work)
    {
        lock (_lock)
        {
            Stop();
            var cts = new CancellationTokenSource();
            _current = cts;
            State = state;
            _log(state);
            _running = Task.Run(async () =>
            {
                try { await work(cts.Token); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { _log("Problem: " + ex.Message); }
            });
        }
    }

    void Stop()
    {
        _current?.Cancel();
        try { _running.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _current?.Dispose();
        _current = null;
    }

    public void Dispose()
    {
        lock (_lock) Stop();
    }
}
