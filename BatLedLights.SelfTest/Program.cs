using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BatLedLights.Core;
using BatLedLights.Core.Hardware;

namespace BatLedLights.SelfTest;

public static class Program
{
    static int _passed, _failed;

    static void Check(bool ok, string name)
    {
        if (ok) { _passed++; Console.WriteLine("  ok    " + name); }
        else { _failed++; Console.WriteLine("  FAIL  " + name); }
    }

    public static int Main()
    {
        Section("USB reports", Protocol);
        Section("Finding boards", Finder);
        Section("Sending to a board", Board);
        Section("Colours", Colours);
        Section("Cabinet wiring", CabinetWiring);
        Section("Settings folder", ConfigFiles);
        Section("Commands", CommandParsing);
        Section("Engine", EngineRuns);
        Section("Background copy", PipeRoundTrip);
        Section("Setup window helpers", SetupHelpers);
        Section("Wiring wizard", Wizard);
        Section("RetroBat", RetroBat);
        Section("Animation presets", Presets);
        Section("Importing Colors.ini", ImportColours);

        Console.WriteLine($"\n{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    static void Section(string name, Action test)
    {
        Console.WriteLine(name);
        try { test(); }
        catch (Exception ex) { Check(false, $"{name} threw {ex.GetType().Name}: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ hardware

    static void Protocol()
    {
        Check(UltimarcProtocol.Identify(0xD209, 0x0410) == (BoardKind.UltimateIo, 1), "first Ultimate I/O");
        Check(UltimarcProtocol.Identify(0xD209, 0x0413) == (BoardKind.UltimateIo, 4), "fourth Ultimate I/O");
        Check(UltimarcProtocol.Identify(0xD209, 0x1402) == (BoardKind.PacLed64, 2), "second PacLED64");
        Check(UltimarcProtocol.Identify(0xD209, 0x1481) == (BoardKind.NanoLed, 1), "Nano-LED");
        Check(UltimarcProtocol.Identify(0x1234, 0x0410) == null, "other makers ignored");
        Check(UltimarcProtocol.Identify(0xD209, 0x1500) == null, "PacDrive isn't an RGB board");

        Check(UltimarcProtocol.SetOne(BoardKind.UltimateIo, 5, 200).SequenceEqual(new byte[] { 3, 5, 200, 0, 0 }), "one LED on the Ultimate I/O uses report 3");
        Check(UltimarcProtocol.SetOne(BoardKind.PacLed64, 5, 200).SequenceEqual(new byte[] { 0, 5, 200, 0, 0 }), "one LED on the PacLED64 uses report 0");
        Check(UltimarcProtocol.SetOne(BoardKind.PacLed64, 70, 1)[1] == (70 & 0x3F), "PacLED64 port masked to 6 bits");
        Check(UltimarcProtocol.SetEvery(BoardKind.UltimateIo, 9).SequenceEqual(new byte[] { 3, 0x80, 9, 0, 0 }), "every LED at once");
        Check(UltimarcProtocol.FadeTime(BoardKind.UltimateIo, 4).SequenceEqual(new byte[] { 3, 0xC0, 4, 0, 0 }), "fade time");

        var levels = Enumerable.Range(0, 96).Select(i => (byte)i).ToArray();
        var bulk = UltimarcProtocol.Bulk(levels);
        Check(bulk.Length == 97 && bulk[0] == 4 && bulk[1] == 0 && bulk[96] == 95, "bulk report: report 4 then 96 levels");

        var batched = UltimarcProtocol.Batched(BoardKind.PacLed64, levels);
        Check(batched.Count == 33 && batched[0][1] == 0xFE, "batched: a start command then 32 pairs for 64 LEDs");
        Check(batched[1].SequenceEqual(new byte[] { 0, 0, 1, 0, 0 }) && batched[32][1] == 62 && batched[32][2] == 63, "batched pairs in order");
        Check(UltimarcProtocol.Batched(BoardKind.NanoLed, levels).Count == 31, "Nano-LED: 30 pairs");
    }

    static void Finder()
    {
        var all = new[]
        {
            new HidInterface("kbd", 0xD209, 0x0410, 1, 6, 0),       // its keyboard
            new HidInterface("cmd", 0xD209, 0x0410, 1, 0, 5),       // LED commands
            new HidInterface("bulk", 0xD209, 0x0410, 6, 0, 97),     // all LEDs at once
            new HidInterface("pac", 0xD209, 0x1401, 1, 0, 5),
            new HidInterface("mouse", 0x046D, 0xC077, 1, 2, 0),
        };
        var found = BoardFinder.Match(all);
        Check(found.Count == 2, "two boards found, other devices ignored");
        var ultimate = found.First(f => f.Kind == BoardKind.UltimateIo);
        Check(ultimate.Commands?.Path == "cmd" && ultimate.Bulk?.Path == "bulk", "Ultimate I/O: command and bulk interfaces picked, keyboard left alone");
        var pac = found.First(f => f.Kind == BoardKind.PacLed64);
        Check(pac.Commands?.Path == "pac" && pac.Bulk == null, "PacLED64 has no bulk interface");
        Check(HidDevices.List().Count == 0 || OperatingSystem.IsWindows(), "listing devices is harmless off Windows");
    }

    sealed class FakeWriter : IReportWriter
    {
        public bool HasCommands { get; set; } = true;
        public bool HasBulk { get; set; } = true;
        public List<byte[]> Commands { get; } = new();
        public List<byte[]> Bulks { get; } = new();
        public void Command(byte[] r) => Commands.Add(r);
        public void Bulk(byte[] r) => Bulks.Add(r);
        public void Dispose() { }
    }

    static void Board()
    {
        var w = new FakeWriter();
        var board = new UltimarcBoard(BoardKind.UltimateIo, 1, w);
        var l = new byte[96];
        l[0] = 255;
        board.Show(l);
        Check(w.Bulks.Count == 1 && w.Commands.Count == 0, "first update sends everything at once");

        l[1] = 128;
        board.Show(l);
        Check(w.Bulks.Count == 1 && w.Commands.Count == 1 && w.Commands[0].SequenceEqual(new byte[] { 3, 1, 128, 0, 0 }),
            "one change afterwards is one small command");

        board.Show(l);
        Check(w.Commands.Count == 1 && w.Bulks.Count == 1, "nothing changed, nothing sent");

        for (int i = 10; i < 30; i++) l[i] = 50;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        board.Show(l);
        Check(w.Bulks.Count == 2, "many changes go as one bulk report");
        board.Show(new byte[96]);
        Check(sw.ElapsedMilliseconds >= 19, "waits the 20 ms Ultimarc asks for between bulk reports");
        Check(board.Levels.All(v => v == 0), "remembers what it shows");

        var pw = new FakeWriter { HasBulk = false };
        var pac = new UltimarcBoard(BoardKind.PacLed64, 1, pw);
        pac.Show(Enumerable.Repeat((byte)10, 64).ToArray());
        Check(pw.Commands.Count == 33, "a board without bulk gets the batched form");
    }

    // ------------------------------------------------------------------ model

    static void Colours()
    {
        var p = new Palette(new Dictionary<string, string> { ["Street Red"] = "#C00000", ["Red"] = "200,0,0", ["Bad"] = "300,0,0" });
        Check(p.Parse("red") == new Rgb(200, 0, 0), "user colours replace built-in ones of the same name");
        Check(p.Parse("Street Red") == new Rgb(0xC0, 0, 0), "names with spaces, hex values");
        Check(p.Parse("Bad") == null, "out-of-range values refused");
        Check(p.Parse("10, 20 ,30") == new Rgb(10, 20, 30), "r,g,b with spaces");
        Check(p.Parse("#00ff80") == new Rgb(0, 255, 128), "hex is case-free");
        Check(p.Parse("") == null && p.Parse("nonsense") == null, "blank and unknown are null");
        Check(new Rgb(200, 100, 50).Dimmed(50) == new Rgb(100, 50, 25), "brightness");
    }

    static void CabinetWiring()
    {
        var names = ButtonNames.For(new[] { (6, true, true), (6, true, true), (4, true, false), (4, true, false) }, new[] { "exit", "select", "pause", "configure" });
        Check(names.Count == 6 + 2 + 6 + 2 + 4 + 1 + 4 + 1 + 4, "4 players (6+Start+Coin, 6+Start+Coin, 4+Start, 4+Start) and 4 menu buttons");
        Check(names.Contains("P3START") && !names.Contains("P3COIN") && names.Contains("EXIT"), "names follow the players' set-up");
        Check(ButtonNames.PlayerOf("p2b5") == 2 && ButtonNames.PlayerOf("P4START") == 4 && ButtonNames.PlayerOf("EXIT") == null, "players read from names");

        var cab = Cabinet.InOrder(names);
        Check(cab.Buttons.Count == 30 && cab.Buttons[0].Red == 1 && cab.Buttons[29].Blue == 90, "30 buttons take ports 1 to 90");
        Check(cab.Problems().Count == 0, "in-order wiring has no problems");
        var full = Cabinet.InOrder(names.Concat(new[] { "A", "B", "C" }));
        Check(full.Buttons.Count == 32 && full.Buttons[31].Blue == 96, "32 buttons fill an Ultimate I/O's 96 ports; a 33rd is left out");

        cab.Buttons[1].Red = 1;
        cab.Buttons.Add(new ButtonWiring { Name = "p1b1", Red = 99 });
        var problems = cab.Problems();
        Check(problems.Any(p => p.Contains("2 times")), "duplicate names caught");
        Check(problems.Any(p => p.Contains("port 99")), "ports past the end caught");
        Check(problems.Any(p => p.Contains("Port 1 ") && p.Contains("P1B2")), "two buttons on one port caught");

        var sim = new SimulatedBoard(BoardKind.UltimateIo, 1);
        var panel = new Panel(new[] { sim });
        var good = Cabinet.InOrder(new[] { "P1B1", "P1B2" });
        good.Buttons.Add(new ButtonWiring { Name = "EXIT", White = 10 });
        panel.Show(good, new Dictionary<string, Rgb> { ["p1b2"] = new(255, 128, 0), ["EXIT"] = new(10, 200, 30), ["NOPE"] = new(1, 1, 1) });
        Check(sim.Levels[3] == 255 && sim.Levels[4] == 128 && sim.Levels[5] == 0, "button 2's red, green and blue ports");
        Check(sim.Levels[0] == 0 && sim.Levels[9] == 200, "unlisted buttons off; a one-colour button takes the brightest");
        panel.Show(good, new Dictionary<string, Rgb> { ["P1B1"] = new(200, 200, 200) }, 50);
        Check(sim.Levels[0] == 100 && sim.Levels[3] == 0, "panel brightness, and the last colours cleared");
        panel.SetPort(BoardKind.UltimateIo, 1, 50, 77);
        Check(sim.Levels[49] == 77 && sim.Levels[0] == 100, "setting one port keeps the rest");
        var other = new ButtonWiring { Name = "P2B1", Board = BoardKind.PacLed64, Red = 1 };
        panel.Show(new Cabinet { Buttons = { other } }, new Dictionary<string, Rgb> { ["P2B1"] = new(9, 9, 9) });
        Check(sim.Levels.All(v => v == 0), "a button on a board that isn't plugged in is skipped");
    }

    static string TempConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), "batledlights-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "systems"));
        Directory.CreateDirectory(Path.Combine(dir, "animations"));
        File.WriteAllText(Path.Combine(dir, "cabinet.json"), @"{
  // comments are allowed
  ""buttons"": [
    { ""name"": ""P1B1"", ""board"": ""UltimateIo"", ""boardId"": 1, ""red"": 1, ""green"": 2, ""blue"": 3 },
    { ""name"": ""P1B2"", ""board"": ""UltimateIo"", ""boardId"": 1, ""red"": 4, ""green"": 5, ""blue"": 6 },
    { ""name"": ""P1START"", ""board"": ""UltimateIo"", ""boardId"": 1, ""white"": 7 },
  ]
}");
        File.WriteAllText(Path.Combine(dir, "colours.json"), @"{ ""Ryu Red"": ""#E00000"" }");
        File.WriteAllText(Path.Combine(dir, "settings.json"), @"{ ""browse"": { ""lightGames"": true, ""delayMs"": 300 } }");
        File.WriteAllText(Path.Combine(dir, "systems", "snes.json"), @"{
  ""default"": { ""P1B1"": ""Yellow"", ""P1B2"": ""Green"" },
  ""games"": { ""smw"": { ""P1B1"": ""Ryu Red"", ""P1START"": ""White"" } }
}");
        File.WriteAllText(Path.Combine(dir, "systems", "_all.json"), @"{ ""default"": { ""P1START"": ""White"" } }");
        File.WriteAllText(Path.Combine(dir, "animations", "blink.json"), @"{
  ""loop"": false,
  ""frames"": [ { ""ms"": 30, ""all"": ""Blue"" }, { ""ms"": 30, ""buttons"": { ""P1B2"": ""Red"" } } ]
}");
        return dir;
    }

    static void ConfigFiles()
    {
        var c = new ConfigFolder(TempConfig());
        Check(c.Cabinet.Buttons.Count == 3 && c.Cabinet.Buttons[2].White == 7, "cabinet.json read, comments and trailing commas allowed");
        Check(c.Settings.Browse.DelayMs == 300 && c.Settings.Brightness == 100, "settings.json read; missing values keep their defaults");
        Check(c.Settings.TrayIcon, "the tray icon is on unless turned off");

        var own = c.GameColours("snes", "SMW");
        Check(own.Count == 2 && own["P1B1"] == new Rgb(0xE0, 0, 0) && !own.ContainsKey("P1B2"), "a game's own colours, with the user's colour names");
        var fallback = c.GameColours("SNES", "zelda");
        Check(fallback["P1B1"] == new Rgb(255, 255, 0) && fallback.Count == 2, "other games take the system default");
        var all = c.GameColours("megadrive", "sonic");
        Check(all.Count == 1 && all.ContainsKey("P1START"), "systems with no file take _all.json");

        Check(c.Animation("blink")?.Frames.Count == 2, "animations by name");
        Check(c.Animation("../cabinet") == null && c.Animation("..\\x") == null && c.Animation("") == null, "names can't leave the animations folder");
        var frame2 = c.Animation("blink")!.Frames[1].Resolve(c.Cabinet, c.Palette);
        Check(frame2["P1B2"] == new Rgb(255, 0, 0) && frame2["P1B1"] == Rgb.Off, "a frame without 'all' starts from off");

        File.WriteAllText(Path.Combine(c.Path, "systems", "snes.json"), @"{ ""default"": { ""P1B1"": ""Blue"" } }");
        File.SetLastWriteTimeUtc(Path.Combine(c.Path, "systems", "snes.json"), DateTime.UtcNow.AddSeconds(5));
        Check(c.GameColours("snes", "zelda")["P1B1"] == new Rgb(0, 0, 255), "edited files are read again");

        File.WriteAllText(Path.Combine(c.Path, "settings.json"), "{ not json");
        File.SetLastWriteTimeUtc(Path.Combine(c.Path, "settings.json"), DateTime.UtcNow.AddSeconds(5));
        try { _ = c.Settings; Check(false, "a broken file says so"); }
        catch (InvalidDataException ex) { Check(ex.Message.Contains("settings.json"), "a broken file says which one"); }

        var saved = new ConfigFolder(TempConfig());
        saved.Write(saved.CabinetFile, Cabinet.InOrder(new[] { "P1B1" }));
        Check(saved.Cabinet.Buttons.Single().Green == 2 && File.ReadAllText(saved.CabinetFile).Contains("\"UltimateIo\""), "writes cabinet.json with board names, not numbers");
    }

    static void CommandParsing()
    {
        Check(Commands.Parse(new[] { "game-start", "snes", "smw" }) == new Command(CommandKind.GameStart, "snes", "smw"), "game-start system game");
        Check(Commands.Parse(new[] { "GAME-SELECTED", "mame", "sf2" }).Kind == CommandKind.GameSelected, "words are case-free");
        Check(Commands.Parse(new[] { "--frontend-start" }).Kind == CommandKind.FrontEndStart, "leading dashes allowed");
        Check(Commands.Parse(new[] { "1" }).Kind == CommandKind.Unknown, "no number commands");
        Check(Commands.Parse(Array.Empty<string>()).Kind == CommandKind.Unknown, "nothing is unknown");
        Check(Commands.PortOf(new[] { "ultimateio", "1", "7" }) == (BoardKind.UltimateIo, 1, 7), "port command reads board, id and port");
        Check(Commands.PortOf(new[] { "9", "1", "7" }) == null && Commands.PortOf(new[] { "PacLed64", "1" }) == null, "bad port commands refused");
        var set = Commands.SetItems(new[] { "P1B1=Red", "P1B2=#0000FF", "junk", "P1B3=notacolour" }, new Palette());
        Check(set.Count == 2 && set["p1b2"] == new Rgb(0, 0, 255), "set reads button=colour pairs and skips the rest");
    }

    static void EngineRuns()
    {
        var c = new ConfigFolder(TempConfig());
        var sim = new SimulatedBoard(BoardKind.UltimateIo, 1);
        var log = new List<string>();
        using var engine = new Engine(new Panel(new[] { sim }), c, m => { lock (log) log.Add(m); });

        engine.Handle(Commands.Parse(new[] { "light", "snes", "smw" }));
        engine.Running.Wait(1000);
        Check(sim.Levels[0] == 0xE0 && sim.Levels[6] == 255 && sim.Levels[3] == 0, "light shows a game straight away");

        engine.Handle(Commands.Parse(new[] { "off" }));
        engine.Running.Wait(1000);
        int before = sim.Updates;
        engine.Handle(Commands.Parse(new[] { "game-selected", "snes", "smw" }));
        Thread.Sleep(80);
        engine.Handle(Commands.Parse(new[] { "game-selected", "snes", "zelda" }));
        Check(sim.Updates == before, "scrolling past a game before the delay lights nothing");
        engine.Running.Wait(2000);
        Check(sim.Levels[0] == 255 && sim.Levels[1] == 255 && sim.Levels[4] == 255, "lights where you stop, after the delay");

        engine.Handle(Commands.Parse(new[] { "animation", "blink" }));
        Check(engine.Running.Wait(2000), "a non-looping animation finishes");
        Check(sim.Levels[3] == 255 && sim.Levels[2] == 0, "and leaves its last frame showing");

        engine.Handle(Commands.Parse(new[] { "set", "P1B1=Green" }));
        engine.Running.Wait(1000);
        Check(sim.Levels[1] == 255 && sim.Levels[3] == 0, "set lights one button, others off");

        engine.Handle(Commands.Parse(new[] { "game-start", "snes", "smw" }));
        engine.Running.Wait(1000);
        Check(engine.State.Contains("smw") && sim.Levels[0] == 0xE0, "game start lights the game");

        engine.Handle(Commands.Parse(new[] { "animation", "nothere" }));
        engine.Running.Wait(1000);
        lock (log) Check(log.Any(l => l.Contains("no animation called nothere")), "missing animations are logged");

        engine.Handle(Commands.Parse(new[] { "port", "UltimateIo", "1", "40" }));
        engine.Running.Wait(1000);
        Check(sim.Levels[39] == 255 && sim.Levels.Count(v => v > 0) == 1, "port lights that one port and nothing else");

        File.WriteAllText(Path.Combine(c.Path, "animations", "fade.json"),
            @"{ ""loop"": false, ""smooth"": true, ""frames"": [ { ""ms"": 200, ""all"": ""#000000"" }, { ""ms"": 30, ""all"": ""#C80000"" } ] }");
        int beforeFade = sim.Updates;
        var seen = new List<byte>();
        engine.Handle(Commands.Parse(new[] { "animation", "fade" }));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!engine.Running.IsCompleted && watch.ElapsedMilliseconds < 2000) { seen.Add(sim.Levels[0]); Thread.Sleep(5); }
        Check(sim.Updates - beforeFade >= 6, $"a smooth animation sends in-between steps ({sim.Updates - beforeFade} updates)");
        Check(seen.Distinct().Count(v => v > 0 && v < 200) >= 3 && sim.Levels[0] == 200, "climbing through in-between levels to the last frame");
        Check(watch.ElapsedMilliseconds >= 200 && watch.ElapsedMilliseconds < 600, $"in about the time it should take ({watch.ElapsedMilliseconds} ms)");

        File.WriteAllText(Path.Combine(c.Path, "settings.json"), @"{ ""balance"": { ""red"": 50, ""green"": 100, ""blue"": 100 } }");
        File.SetLastWriteTimeUtc(Path.Combine(c.Path, "settings.json"), DateTime.UtcNow.AddSeconds(10));
        engine.Handle(Commands.Parse(new[] { "set", "P1B1=#C8C8C8" }));
        engine.Running.Wait(1000);
        Check(sim.Levels[0] == 100 && sim.Levels[1] == 200, "colour balance turns red down on the cabinet");

        Check(!engine.Handle(Commands.Parse(new[] { "quit" })), "quit says stop");
        engine.Running.Wait(1000);
        Check(sim.Levels.All(v => v == 0), "and turns everything off");
    }

    static void PipeRoundTrip()
    {
        var pipe = "BatLedLightsTest" + Guid.NewGuid().ToString("N")[..8];
        Check(!Host.Send(new[] { "off" }, pipe, 100), "no running copy: send says so");

        var c = new ConfigFolder(TempConfig());
        var sim = new SimulatedBoard(BoardKind.UltimateIo, 1);
        var engine = new Engine(new Panel(new[] { sim }), c);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = Task.Run(() => Host.Serve(engine, new[] { "light", "snes", "smw" }, stop.Token, pipe));

        Thread.Sleep(200);
        Check(sim.Levels[0] == 0xE0, "the first copy runs its own command");
        bool sent = false;
        for (int i = 0; i < 20 && !sent; i++) { sent = Host.Send(new[] { "set", "P1B2=Blue" }, pipe, 200); if (!sent) Thread.Sleep(50); }
        Check(sent, "a second call reaches the running copy");
        Thread.Sleep(300);
        Check(sim.Levels[5] == 255 && sim.Levels[0] == 0, "and its command is carried out");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 19; i++) Host.Send(new[] { "set", "P1B1=Red" }, pipe, 500);
        Host.Send(new[] { "set", "P1B1=Blue" }, pipe, 500);
        Check(sw.ElapsedMilliseconds < 2000, $"handing over is quick ({sw.ElapsedMilliseconds / 20.0:0.#} ms each)");
        Thread.Sleep(500);
        Check(sim.Levels[2] == 255 && sim.Levels[0] == 0, "commands sent close together all arrive, the last one wins");

        bool quitSent = Host.Send(new[] { "quit" }, pipe, 1000);
        Check(quitSent, "quit reaches the running copy");
        Check(server.Wait(3000), "quit stops the running copy");
    }

    static void SetupHelpers()
    {
        var names = ButtonNames.For(new[] { (6, true, true), (6, true, true), (4, true, false), (4, true, false) }, new[] { "exit", "select", "pause", "configure" });
        var pic = PanelLayout.For(Cabinet.InOrder(names));
        Check(pic.Menu.SequenceEqual(new[] { "EXIT", "SELECT", "PAUSE", "CONFIGURE" }), "menu buttons in their own strip");
        Check(pic.Players.Count == 4 && pic.Players[0].Columns == 3 && pic.Players[2].Columns == 4, "6 buttons in rows of 3, 4 buttons in one row");
        Check(pic.Players[0].Buttons.SequenceEqual(new[] { "P1B4", "P1B5", "P1B6", "P1B1", "P1B2", "P1B3" }), "button 1 starts the bottom row");
        Check(pic.Players[0].StartCoin.SequenceEqual(new[] { "P1START", "P1COIN" }) && pic.Players[2].StartCoin.Single() == "P3START", "start then coin");
        Check(PanelLayout.BottomUp(new[] { "1", "2", "3", "4", "5" }, 3).SequenceEqual(new string?[] { "4", "5", null, "1", "2", "3" }), "short top row padded");
        var ten = Enumerable.Range(1, 10).Select(i => ButtonNames.Button(1, i)).ToList();
        Check(PanelLayout.For(Cabinet.InOrder(ten)).Players[0].Buttons[5] == "P1B1", "10 buttons: 1 starts the bottom row of 5");

        var old = Cabinet.InOrder(new[] { "P1B1", "P1B2" });
        old.Buttons[1].Red = 50; old.Buttons[1].Green = 51; old.Buttons[1].Blue = 52;
        var (rebuilt, skipped) = Cabinet.Rebuild(old, new[] { "P1B2", "P1B3", "p1b1", "EXIT" }, BoardKind.UltimateIo, 1);
        Check(rebuilt.Buttons.Select(b => b.Name).SequenceEqual(new[] { "P1B2", "P1B3", "P1B1", "EXIT" }), "rebuilt list follows the new order");
        Check(rebuilt.Find("P1B2")!.Red == 50 && rebuilt.Find("P1B1")!.Red == 1, "wired buttons keep their ports");
        Check(rebuilt.Find("P1B3")!.Red == 4 && rebuilt.Find("EXIT")!.Red == 7 && skipped.Count == 0, "new buttons take the free ports");
        var named = new Cabinet();
        Check(named.NameOf(BoardKind.UltimateIo, 2) == "I-PAC Ultimate I/O #2", "boards without a name show kind and number");
        named.SetName(BoardKind.UltimateIo, 2, "  Players 3 and 4 ");
        named.SetName(BoardKind.UltimateIo, 1, "Players 1 and 2");
        named.SetName(BoardKind.UltimateIo, 1, "Main panel");
        Check(named.NameOf(BoardKind.UltimateIo, 2) == "Players 3 and 4" && named.NameOf(BoardKind.UltimateIo, 1) == "Main panel" && named.Boards.Count == 2, "boards can be named and renamed");
        named.SetName(BoardKind.UltimateIo, 2, "");
        Check(named.Boards.Count == 1 && named.NameOf(BoardKind.UltimateIo, 2).StartsWith("I-PAC"), "a blank name takes it away");
        Check(Cabinet.Rebuild(named, new[] { "P1B1" }, BoardKind.UltimateIo, 1).Cabinet.NameOf(BoardKind.UltimateIo, 1) == "Main panel", "remaking the button list keeps board names");
        var crowded = Cabinet.Rebuild(new Cabinet(), Enumerable.Range(1, 40).Select(i => "B" + i), BoardKind.NanoLed, 1);
        Check(crowded.Cabinet.Buttons.Count == 20 && crowded.Skipped.Count == 20, "buttons that don't fit are reported");
        var playersBack = Cabinet.InOrder(names).Players();
        Check(playersBack.SequenceEqual(new[] { new PlayerSetup(6, true, true), new(6, true, true), new(4, true, false), new(4, true, false) }), "players read back from a saved cabinet");

        var withExtras = ButtonNames.For(new[] { new PlayerSetup(6, true, true, Joystick: true), new PlayerSetup(6, true, true) }, 1, new[] { "exit" });
        Check(withExtras.Contains("P1JOY") && !withExtras.Contains("P2JOY") && withExtras.Contains("TRACKBALL") && withExtras[^1] == "EXIT",
            "lit joysticks per player, a trackball, then menu buttons");
        Check(ButtonNames.For(new[] { new PlayerSetup(2, false, false) }, 2).TakeLast(2).SequenceEqual(new[] { "TRACKBALL1", "TRACKBALL2" }), "two trackballs are numbered");
        var extrasCab = Cabinet.InOrder(withExtras);
        Check(extrasCab.Players()[0] == new PlayerSetup(6, true, true, true) && extrasCab.Players()[1].Joystick == false, "joysticks read back, not counted as buttons");
        Check(extrasCab.Trackballs() == 1 && extrasCab.MenuButtons().SequenceEqual(new[] { "EXIT" }), "trackballs read back, not counted as menu buttons");
        var extrasPic = PanelLayout.For(extrasCab);
        Check(extrasPic.Players[0].Joystick == "P1JOY" && extrasPic.Players[1].Joystick == null && extrasPic.Players[0].Buttons.Count == 6, "the picture puts the joystick in the player's area");
        Check(extrasPic.Balls.SequenceEqual(new[] { "TRACKBALL" }) && extrasPic.Menu.SequenceEqual(new[] { "EXIT" }), "and trackballs in their own strip");
        Check(ButtonNames.KindOf("p2joy") == ControlKind.Joystick && ButtonNames.PlayerOf("P2JOY") == 2 && ButtonNames.KindOf("JOYSTICK") == ControlKind.Menu, "names read case-free");
        Check(Cabinet.InOrder(names).MenuButtons().Count == 4, "menu buttons read back");

        var sys = new SystemColours();
        ColourEditing.Set(sys, null, "P1B1", "Red");
        ColourEditing.Set(sys, null, "P1B2", "Blue");
        ColourEditing.Set(sys, "sf2", "P1B1", "Green");
        Check(sys.Games["SF2"]["P1B2"] == "Blue" && sys.Games["sf2"]["P1B1"] == "Green", "a game's first change copies the default");
        Check(sys.Default["P1B1"] == "Red", "and leaves the default alone");
        ColourEditing.Set(sys, "sf2", "P1B2", null);
        Check(!sys.Games["sf2"].ContainsKey("P1B2") && ColourEditing.HasOwn(sys, "sf2"), "null turns a button off for that game");
        Check(ColourEditing.Shown(sys, "mk")["P1B1"] == "Red", "games without their own show the default");
        Check(ColourEditing.UseDefault(sys, "sf2") && !ColourEditing.HasOwn(sys, "sf2"), "back to the default");
        var fallback = new SystemColours { Default = new() { ["P1START"] = "White" } };
        Check(ColourEditing.Shown(new SystemColours(), "x", fallback).ContainsKey("P1START"), "an empty system shows the all-systems default");

        var rb = Path.Combine(Path.GetTempPath(), "rb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(rb, "roms", "snes", "images"));
        Directory.CreateDirectory(Path.Combine(rb, "roms", "empty"));
        Directory.CreateDirectory(Path.Combine(rb, "roms", "_hidden"));
        Directory.CreateDirectory(Path.Combine(rb, "roms", "ps2", "God of War"));
        File.WriteAllText(Path.Combine(rb, "roms", "snes", "smw.sfc"), "");
        File.WriteAllText(Path.Combine(rb, "roms", "snes", "zelda.zip"), "");
        File.WriteAllText(Path.Combine(rb, "roms", "snes", "readme.txt"), "");
        File.WriteAllText(Path.Combine(rb, "roms", "_hidden", "x.zip"), "");
        File.WriteAllText(Path.Combine(rb, "roms", "snes", "gamelist.xml"),
            "<gameList><game><path>./smw.sfc</path><name>Super Mario World</name></game></gameList>");
        Check(RetroBatGames.Systems(rb).SequenceEqual(new[] { "ps2", "snes" }), "systems with games, hidden and empty ones skipped");
        var games = RetroBatGames.Games(rb, "snes");
        Check(games.Count == 2 && games[0] == new GameEntry("smw", "Super Mario World") && games[1].Title == "zelda", "games with gamelist titles; media and text skipped");
        Check(RetroBatGames.Games(rb, "ps2").Single().Rom == "God of War", "a game in a folder");
        Check(RetroBatGames.Games(rb, "..").Count == 0 && RetroBatGames.Systems("").Count == 0, "bad names and no folder are empty");

        Check(UpdateCheck.IsNewer("v0.2.0Beta", "0.1.0") && !UpdateCheck.IsNewer("v0.1.0Beta", "0.1.0"), "update check reads tags like v0.1.0Beta");
        Check(UpdateCheck.FromJson(@"{""tag_name"":""v0.3.0"",""html_url"":""u"",""draft"":true}") == null, "drafts ignored");
        Check(EngineLink.SetArgs(new Dictionary<string, Rgb> { ["P1B1"] = new(255, 0, 0) }).SequenceEqual(new[] { "set", "P1B1=#FF0000" }), "set arguments for the live preview");

        var cfg = new ConfigFolder(TempConfig());
        Check(cfg.UserColours["ryu red"] == "#E00000" && cfg.AnimationNames.Single() == "blink", "own colours and animation names listed");
        Check(cfg.SystemFile("SNES").EndsWith("snes.json", StringComparison.OrdinalIgnoreCase) && File.Exists(cfg.SystemFile("SNES")) && cfg.SystemFile("n64").EndsWith("n64.json"), "system files found in any case, new ones named as given");
        var st = SetupSettings.Load(cfg);
        st.RetroBatFolder = rb;
        st.Save(cfg);
        Check(SetupSettings.Load(cfg).RetroBatFolder == rb && SetupSettings.Load(new ConfigFolder(rb)).CheckForUpdates, "setup settings saved; defaults when missing");
    }

    static void Wizard()
    {
        // Wired in a different order from the defaults: P1B1 is on 4,5,6 as blue, red, green; P1B2 on 1,2,3.
        var cab = Cabinet.InOrder(new[] { "P1B1", "P1B2", "EXIT" });
        var w = new WiringWizard(cab, BoardKind.UltimateIo, 1);
        Check(w.Port == 1 && w.Count == 96 && w.Suggested == "P1B1", "starts at port 1, suggesting the first button");
        w.Answer("P1B2", WiringWizard.Red);
        Check(w.Port == 2 && w.Suggested == "P1B2", "stays on a button until it has all three colours");
        w.Answer("P1B2", WiringWizard.Green);
        w.Answer("P1B2", WiringWizard.Blue);
        Check(w.IsComplete("P1B2") && w.Suggested == "EXIT", "then suggests the next button not yet done");
        w.Answer("P1B1", WiringWizard.Blue);
        w.Answer("P1B1", WiringWizard.Red);
        w.Nothing();
        Check(w.Back() && w.Port == 6, "back goes to the last port");
        w.Answer("P1B1", WiringWizard.Green);
        w.Nothing();
        Check(w.Port == 8 && !w.Finished && w.Answered == 7, "nothing-lit ports count as answered");

        var done = w.Apply();
        var b1 = done.Find("P1B1")!; var b2 = done.Find("P1B2")!; var exit = done.Find("EXIT")!;
        Check(b2.Red == 1 && b2.Green == 2 && b2.Blue == 3 && b2.Assigned, "answers become the wiring, marked assigned");
        Check(b1.Blue == 4 && b1.Red == 5 && b1.Green == 6 && b1.Assigned, "in whatever order the colours came");
        Check(exit.Red == 0 && exit.Green == 8 && exit.Blue == 9 && !exit.Assigned, "ports answered for others are taken off a button; ones not asked stay");
        Check(done.Problems().All(p => p.Contains("EXIT") == false || p.Contains("no ports") == false), "no clashes left behind");

        var single = new WiringWizard(Cabinet.InOrder(new[] { "COIN" }), BoardKind.UltimateIo, 1, 50);
        single.Answer("COIN", WiringWizard.White);
        var coin = single.Apply().Find("COIN")!;
        Check(single.Port == 51 && coin.White == 50 && coin.Red == 0 && coin.Assigned, "one-colour buttons, starting part way");

        var again = new WiringWizard(Cabinet.InOrder(new[] { "P1B1" }), BoardKind.UltimateIo, 1);
        again.Answer("P1B1", WiringWizard.Red);
        again.Answer("P1B1", WiringWizard.Red);
        Check(again.Apply().Find("P1B1")!.Red == 2 && again.ColoursOf("P1B1").Count == 1, "the same colour twice keeps the later port");

        var moved = new WiringWizard(Cabinet.InOrder(new[] { "P3B1" }), BoardKind.UltimateIo, 2);
        moved.Answer("P3B1", WiringWizard.Red);
        var p3 = moved.Apply().Find("P3B1")!;
        Check(p3.BoardId == 2 && p3.Red == 1 && p3.Green == 0 && !p3.Assigned, "answering on another board moves the button there");

        var end = new WiringWizard(Cabinet.InOrder(new[] { "A" }), BoardKind.NanoLed, 1, 60);
        end.Nothing();
        Check(end.Finished, "finished after the last port");
    }

    static void RetroBat()
    {
        var start = Commands.Parse(new[] { "retrobat", "game-start", @"C:\RetroBat\roms\snes\smw.sfc", "smw", "Super Mario World" });
        Check(start == new Command(CommandKind.GameStart, "snes", "smw"), "game-start: system and game from the rom path");
        var sel = Commands.Parse(new[] { "retrobat", "game-selected", "mame", @"D:\RetroBat\roms\mame\sf2.zip", "Street Fighter II" });
        Check(sel == new Command(CommandKind.GameSelected, "mame", "sf2"), "game-selected: same, whatever the order");
        Check(Commands.Parse(new[] { "retrobat", "game-selected", @"E:\Games\RetroBat\roms\ps2\God of War\" }) == new Command(CommandKind.GameSelected, "ps2", "God of War"),
            "a game in a folder");
        Check(Commands.Parse(new[] { "retrobat", "game-start", "./roms/n64/mario kart 64.z64" }) == new Command(CommandKind.GameStart, "n64", "mario kart 64"), "forward slashes");
        Check(Commands.Parse(new[] { "retrobat", "system-selected", "snes" }) == new Command(CommandKind.SystemSelected, "snes"), "system-selected");
        Check(Commands.Parse(new[] { "retrobat", "startup" }).Kind == CommandKind.FrontEndStart && Commands.Parse(new[] { "retrobat", "quit" }).Kind == CommandKind.FrontEndQuit, "startup and quit");
        Check(Commands.Parse(new[] { "retrobat", "game-end", @"C:\RetroBat\roms\snes\smw.sfc" }).Kind == CommandKind.GameStop, "game-end");
        Check(Commands.Parse(new[] { "retrobat", "screensaver-start" }).Kind == CommandKind.ScreenSaverStart, "screen saver");
        Check(Commands.Parse(new[] { "retrobat", "game-selected" }).Kind == CommandKind.Unknown, "a game event with no game is ignored");
        Check(Commands.Parse(new[] { "retrobat", "something-new", "x" }).Kind == CommandKind.Unknown, "unknown events ignored");
        Check(Commands.Parse(new[] { "retrobat", "game-start", @"C:\RetroBat\emulators\x.exe", @"C:\RetroBat\roms\gba\pokemon.gba" }).System == "gba", "program paths aren't taken for games");

        var rb = Path.Combine(Path.GetTempPath(), "rbs-" + Guid.NewGuid().ToString("N"));
        var scripts = RetroBatScripts.ScriptsFolder(rb);
        Directory.CreateDirectory(Path.Combine(scripts, "game-start"));
        Directory.CreateDirectory(Path.Combine(scripts, "game-selected"));
        File.WriteAllText(Path.Combine(scripts, "game-start", RetroBatScripts.OtherScriptName), "old");
        File.WriteAllText(Path.Combine(scripts, "game-selected", RetroBatScripts.OtherScriptName), "old");
        var before = RetroBatScripts.Check(rb);
        Check(!before.Connected && !before.PartlyConnected && before.OtherScripts.Count == 2, "finds the LEDBlinky scripts before connecting");

        RetroBatScripts.Connect(rb, @"C:\Tools\BatLedLights\BatLedLights.exe");
        var after = RetroBatScripts.Check(rb);
        Check(after.Connected && after.ExeInScripts == @"C:\Tools\BatLedLights\BatLedLights.exe", "connects every event, and remembers which exe");
        var bat = File.ReadAllText(Path.Combine(scripts, "game-selected", RetroBatScripts.ScriptName));
        Check(bat.Contains("retrobat game-selected %*") && bat.Contains("\r\n") && bat.Contains("exit /b 0"), "the script passes everything on with Windows line endings");

        Check(RetroBatScripts.SwitchOtherScriptsOff(rb) == 2 && RetroBatScripts.Check(rb).OtherScripts.Count == 0, "LEDBlinky scripts switched off");
        Check(File.Exists(Path.Combine(scripts, "game-start", RetroBatScripts.OtherScriptName + ".off")), "by renaming, so it can be undone");
        Check(RetroBatScripts.SwitchOtherScriptsOn(rb) == 2 && RetroBatScripts.Check(rb).OtherScripts.Count == 2, "and switched back on");

        Check(RetroBatScripts.Disconnect(rb) == RetroBatScripts.Events.Length && !RetroBatScripts.Check(rb).Connected, "disconnect removes only ours");
        Check(File.Exists(Path.Combine(scripts, "game-start", RetroBatScripts.OtherScriptName)), "leaving other scripts alone");
    }

    static void Presets()
    {
        var names = ButtonNames.For(new[] { new PlayerSetup(6, true, true), new PlayerSetup(6, true, true), new PlayerSetup(4, true, false), new PlayerSetup(4, true, false) }, 1, new[] { "EXIT", "SELECT" });
        var cab = Cabinet.InOrder(names);
        var order = AnimationPresets.PanelOrder(cab);
        Check(order.Count == cab.Buttons.Count && order.Distinct().Count() == order.Count, "panel order has every button once");
        Check(order[0] == "EXIT" && order.IndexOf("TRACKBALL") < order.IndexOf("P1START") && order.IndexOf("P1B1") < order.IndexOf("P1B6"), "menu, trackball, then players, buttons in number order");

        var palette = new Palette();
        var red = new Rgb(255, 0, 0);
        foreach (var p in AnimationPresets.All)
        {
            var a = AnimationPresets.Make(p.Name, cab, red);
            bool framesOk = a.Frames.Count > 0 && a.Frames.All(f => f.Ms >= 10);
            bool coloursOk = a.Frames.All(f => (f.All == null || palette.Parse(f.All) != null) && f.Buttons.Values.All(v => palette.Parse(v) != null));
            bool namesOk = a.Frames.All(f => f.Buttons.Keys.All(k => cab.Find(k) != null));
            Check(framesOk && coloursOk && namesOk, $"{p.Name}: {a.Frames.Count} frames, valid colours and buttons");
        }

        var rainbow = AnimationPresets.Make("Rainbow", cab, red);
        Check(rainbow.Smooth && rainbow.Frames.Select(f => f.All).Distinct().Count() == 12, "rainbow fades smoothly through twelve colours");
        var random = AnimationPresets.Make("Random colours", cab, red);
        var r0 = random.Frames[0].Resolve(cab, palette);
        var r1 = random.Frames[1].Resolve(cab, palette);
        Check(random.Smooth && r0.Values.Distinct().Count() >= 8, "random colours: buttons get many different colours at once");
        Check(r0.All(kv => r1[kv.Key] != kv.Value), "and every button changes colour each step");
        int reddish = r0.Values.Count(c => c.R > 200 && c.G < 120 && c.B < 120);
        Check(reddish <= r0.Count / 3, $"and they aren't mostly red ({reddish} of {r0.Count})");
        var confetti = AnimationPresets.Make("Confetti", cab, red);
        Check(confetti.Smooth && confetti.Frames.All(f => f.Buttons.Count > 0 && f.Buttons.Count < cab.Buttons.Count), "confetti lights some buttons each step");
        Check(!AnimationPresets.Make("Chase", cab, red).Smooth && !AnimationPresets.Make("Police", cab, red).Smooth, "crisp effects stay crisp");
        var wave = AnimationPresets.Make("Rainbow wave", cab, red).Frames[0].Resolve(cab, palette);
        Check(wave.Values.Distinct().Count() > 10, "rainbow wave gives buttons different colours at once");
        var chase = AnimationPresets.Make("Chase", cab, red);
        Check(chase.Frames.Count == cab.Buttons.Count && chase.Frames.All(f => f.Buttons.Count == 1 && f.Buttons.Values.Single() == "#FF0000"), "chase lights one button at a time in the chosen colour");
        var start = AnimationPresets.Make("Press Start", cab, red).Frames[0];
        Check(start.Buttons.Keys.All(k => k.EndsWith("START") || k.EndsWith("COIN")) && start.Buttons["P1START"] == "#FFFFFF", "press start lights only start and coin");
        var breathe = AnimationPresets.Make("Breathing", cab, new Rgb(0, 0, 200)).Frames.Select(f => palette.Parse(f.All)!.Value.B).ToList();
        Check(breathe.Max() == 200 && breathe.Min() < 30 && AnimationPresets.Make("Breathing", cab, red).Smooth, "breathing fades smoothly between dim and full");
        Check(new Rgb(0, 0, 0).Blend(new Rgb(200, 100, 50), 0.5) == new Rgb(100, 50, 25) && new Rgb(10, 10, 10).Blend(new Rgb(0, 0, 0), 2) == Rgb.Off, "blending between colours");
        Check(new Rgb(200, 200, 200).Balanced(70, 100, 50) == new Rgb(140, 200, 100), "colour balance");
        Check(AnimationPresets.Hue(0) == new Rgb(255, 0, 0) && AnimationPresets.Hue(1.0 / 3) == new Rgb(0, 255, 0) && AnimationPresets.Hue(-1.0 / 3) == new Rgb(0, 0, 255), "colour wheel");
        Check(AnimationPresets.Make("Rainbow", new Cabinet(), red).Frames.Count > 0, "works with no buttons yet");
        try { AnimationPresets.Make("Nope", cab, red); Check(false, "unknown preset refused"); }
        catch (ArgumentException) { Check(true, "unknown preset refused"); }
    }

    static void ImportColours()
    {
        // A made-up sample in Colors.ini's layout.
        const string sample = "[gamea]\r\nP1_COIN=Cyan\r\nP1_START=Cyan\r\nP1_BUTTON1=Red\r\nP1_BUTTON2=Black\r\nP1_JOYSTICK=Red\r\nP1_DIAL=Blue\r\n" +
                              "[gameb]\nP2_START=White\nP2_BUTTON3=Mud\nP1_TRACKBALL=Brown\nP2_TRACKBALL=Blue\n[onlyoff]\nP1_BUTTON1=Black\n";
        var games = ColorsIniImport.Read(sample);
        Check(games.Count == 3 && games["GAMEA"]["P1B1"] == "Red" && games["gamea"]["P1START"] == "Cyan" && games["gamea"]["P1COIN"] == "Cyan", "reads games and renames controls");
        Check(!games["gamea"].ContainsKey("P1B2") && games["gamea"]["P1JOY"] == "Red" && games["gamea"].Count == 4, "black is off, joysticks kept, dials skipped");
        Check(games["gameb"]["TRACKBALL"] == "Brown" && games["gameb"]["TRACKBALL1"] == "Brown" && games["gameb"]["TRACKBALL2"] == "Blue", "trackballs for one or two");
        Check(ColorsIniImport.Names("P1_STICK").Single() == "P1JOY" && !ColorsIniImport.Names("P1_LIGHTGUN").Any(), "stick is a joystick; lightguns skipped");

        var list = ColorsIniImport.ReadColourList("[Colors]\nBrown=24,12,0\nRed=48,0,0\nBad=60,0,0\n");
        Check(list["Brown"] == new Rgb(128, 64, 0) && list["Red"] == new Rgb(255, 0, 0) && !list.ContainsKey("Bad"), "colour list levels 0-48 become 0-255");

        var cfg = new ConfigFolder(TempConfig());
        var own = new SystemColours();
        own.Games["gamea"] = new() { ["P1B1"] = "Green" };
        cfg.Write(cfg.SystemFile("mame"), own);
        var r = ColorsIniImport.Import(cfg, new[] { "mame", "fbneo" }, sample, "Brown=24,12,0", replace: false);
        Check(r.Games == 3 && r.Skipped == 2 && r.KeptYours == 1 && r.Added == 3, $"imports into each system, skipping games with no lit buttons, keeping yours (added {r.Added}, kept {r.KeptYours}, skipped {r.Skipped})");
        Check(cfg.ColoursFor("mame")!.Games["gamea"]["P1B1"] == "Green" && cfg.ColoursFor("fbneo")!.Games["gamea"]["P1B1"] == "Red", "your own colours aren't overwritten");
        Check(r.NewColours.SequenceEqual(new[] { "Brown" }) && cfg.Palette.Parse("Brown") == new Rgb(128, 64, 0), "colour names it doesn't know come from the colour list");
        Check(r.UnknownColours.SequenceEqual(new[] { "Mud" }) && !cfg.ColoursFor("mame")!.Games["gameb"].ContainsKey("P2B3"), "colours with no value anywhere are left out and reported");
        Check(cfg.GameColours("mame", "gameb")["P2START"] == new Rgb(255, 255, 255), "the lights use the imported colours");
        var again = ColorsIniImport.Import(cfg, new[] { "mame" }, sample, null, replace: true);
        Check(again.Replaced == 2 && cfg.ColoursFor("mame")!.Games["gamea"]["P1B1"] == "Red", "replace overwrites when asked");

        // A real Colors.ini, only where one has been provided for testing. It isn't part of the project.
        var real = Environment.GetEnvironmentVariable("BATLED_COLORS_INI");
        if (real != null && File.Exists(real))
        {
            var all = ColorsIniImport.Read(File.ReadAllText(real));
            Check(all.Count > 1000 && all.Values.Any(g => g.ContainsKey("P1JOY")), $"a real Colors.ini reads ({all.Count} games)");
            var rc = ColorsIniImport.Import(new ConfigFolder(TempConfig()), new[] { "mame" }, File.ReadAllText(real), null, false);
            Console.WriteLine($"        real file: {rc.Added} added, {rc.Skipped} skipped, unknown colours: {string.Join(", ", rc.UnknownColours)}");
        }
    }
}
