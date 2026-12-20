using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BatLedLights.Core;

/// <summary>
/// RetroBat's front end (EmulationStation) runs every script in scripts\&lt;event&gt;\ when something happens. These
/// put a small script there for each event that hands it to BatLedLights.exe, and read what RetroBat passes.
/// </summary>
public static class RetroBatScripts
{
    public const string ScriptName = "batledlights.bat";

    /// <summary>The events BatLedLights listens to, as RetroBat names its script folders.</summary>
    public static readonly string[] Events =
        { "startup", "quit", "system-selected", "game-selected", "game-start", "game-end", "screensaver-start", "screensaver-stop" };

    /// <summary>BatLedBlinky's scripts, which call LEDBlinky. Both answering the same event would fight over the lights.</summary>
    public const string OtherScriptName = "ledblinky-nowait.bat";
    public const string SwitchedOff = ".off";

    public static string ScriptsFolder(string retroBat) => Path.Combine(retroBat, "emulationstation", ".emulationstation", "scripts");

    public static string Content(string eventName, string exe) => string.Join("\r\n", new[]
    {
        "@echo off",
        "rem BatLedLights: passes this RetroBat event on to the lights, then gets out of the way.",
        $"start \"\" /b \"{exe.Replace("\"", "")}\" retrobat {eventName} %*",
        "exit /b 0",
        "",
    });

    public sealed record State(bool Connected, bool PartlyConnected, string? ExeInScripts, List<string> OtherScripts);

    public static State Check(string retroBat)
    {
        var folder = ScriptsFolder(retroBat);
        var ours = Events.Select(e => Path.Combine(folder, e, ScriptName)).Where(File.Exists).ToList();
        string? exe = null;
        if (ours.Count > 0)
        {
            var line = File.ReadAllLines(ours[0]).FirstOrDefault(l => l.Contains(" retrobat ")) ?? "";
            int a = line.IndexOf("/b \"", StringComparison.Ordinal);
            int b = a < 0 ? -1 : line.IndexOf('"', a + 4);
            if (a >= 0 && b > a) exe = line[(a + 4)..b];
        }
        var others = Directory.Exists(folder)
            ? Directory.GetDirectories(folder).Select(d => Path.Combine(d, OtherScriptName)).Where(File.Exists).ToList()
            : new List<string>();
        return new State(ours.Count == Events.Length, ours.Count > 0 && ours.Count < Events.Length, exe, others);
    }

    /// <summary>Puts a script in every event folder that calls <paramref name="exe"/>. Returns what was done.</summary>
    public static List<string> Connect(string retroBat, string exe)
    {
        var done = new List<string>();
        foreach (var e in Events)
        {
            var dir = Path.Combine(ScriptsFolder(retroBat), e);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, ScriptName), Content(e, exe), Encoding.ASCII);
            done.Add(e);
        }
        return done;
    }

    public static int Disconnect(string retroBat)
    {
        int n = 0;
        foreach (var e in Events)
        {
            var f = Path.Combine(ScriptsFolder(retroBat), e, ScriptName);
            if (File.Exists(f)) { File.Delete(f); n++; }
        }
        return n;
    }

    /// <summary>Renames the LEDBlinky scripts so RetroBat stops running them. Undo with <see cref="SwitchOtherScriptsOn"/>.</summary>
    public static int SwitchOtherScriptsOff(string retroBat)
    {
        int n = 0;
        foreach (var f in Check(retroBat).OtherScripts)
        {
            var off = f + SwitchedOff;
            if (File.Exists(off)) File.Delete(off);
            File.Move(f, off);
            n++;
        }
        return n;
    }

    public static int SwitchOtherScriptsOn(string retroBat)
    {
        var folder = ScriptsFolder(retroBat);
        if (!Directory.Exists(folder)) return 0;
        int n = 0;
        foreach (var off in Directory.GetDirectories(folder).Select(d => Path.Combine(d, OtherScriptName + SwitchedOff)).Where(File.Exists))
        {
            var on = off[..^SwitchedOff.Length];
            if (!File.Exists(on)) { File.Move(off, on); n++; }
        }
        return n;
    }

    // ------------------------------------------------------------------ what RetroBat passes

    static readonly string[] NotGames = { ".exe", ".bat", ".cmd", ".dll", ".ini", ".cfg", ".xml", ".json", ".lnk", ".ps1" };

    static string Clean(string? s) => (s ?? "").Trim().Trim('"');

    static string[] Parts(string path) => path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The system and game in what RetroBat passed. RetroBat doesn't document the order, so this looks for a path
    /// under ...\roms\&lt;system&gt;\ (game name = file or folder name without extension), and otherwise takes a plain
    /// word as the system.
    /// </summary>
    public static (string? System, string? Game) Read(IReadOnlyList<string> args)
    {
        var cleaned = args.Select(Clean).Where(a => a.Length > 0).ToList();
        foreach (var a in cleaned.Where(a => a.Contains('\\') || a.Contains('/')))
        {
            if (NotGames.Contains(Path.GetExtension(a).ToLowerInvariant())) continue;
            var parts = Parts(a);
            for (int i = 0; i < parts.Length - 2; i++)
                if (parts[i].Equals("roms", StringComparison.OrdinalIgnoreCase))
                    return (parts[i + 1], Path.GetFileNameWithoutExtension(parts[^1]));
        }
        var path = cleaned.LastOrDefault(a => (a.Contains('\\') || a.Contains('/')) && !NotGames.Contains(Path.GetExtension(a).ToLowerInvariant()));
        if (path != null)
        {
            var parts = Parts(path);
            return (parts.Length >= 2 ? parts[^2] : null, Path.GetFileNameWithoutExtension(parts[^1]));
        }
        var word = cleaned.FirstOrDefault(a => ConfigFolder.IsSafeName(a) && !a.Contains(' '));
        return (word, null);
    }

    /// <summary>A RetroBat event and its arguments as a BatLedLights command. Unknown events come back Unknown.</summary>
    public static Command ToCommand(string eventName, IReadOnlyList<string> args)
    {
        var (system, game) = Read(args);
        return eventName.ToLowerInvariant() switch
        {
            "startup" => new Command(CommandKind.FrontEndStart),
            "quit" => new Command(CommandKind.FrontEndQuit),
            "system-selected" => new Command(CommandKind.SystemSelected, system ?? ""),
            "game-selected" when game != null => new Command(CommandKind.GameSelected, system ?? "", game),
            "game-start" when game != null => new Command(CommandKind.GameStart, system ?? "", game),
            "game-end" => new Command(CommandKind.GameStop),
            "screensaver-start" => new Command(CommandKind.ScreenSaverStart),
            "screensaver-stop" => new Command(CommandKind.ScreenSaverStop),
            _ => new Command(CommandKind.Unknown, Text: $"retrobat {eventName} {string.Join(" ", args)}"),
        };
    }
}
