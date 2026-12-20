using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BatLedLights.Core;

namespace BatLedLights;

// BatLedLights.exe <command> [arguments]
// The first call starts the lighting engine in the background; later calls pass their command to it and exit.
// See Commands in BatLedLights.Core for the list. Two commands run here instead of being passed on:
//   boards    writes the LED boards it can find to the log
//   --simulate (anywhere in the arguments) runs without hardware, for trying things out
internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    [STAThread]
    static int Main(string[] argv)
    {
        var args = argv.Where(a => !a.Equals("--simulate", StringComparison.OrdinalIgnoreCase)).ToList();
        bool simulate = args.Count != argv.Length;

        var log = new LogFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatLedLights", "lights.log"));

        // Double-clicked: there's nothing to light, so open the setup window instead.
        if (argv.Length == 0)
        {
            var setup = Path.Combine(AppContext.BaseDirectory, "BatLedLightsSetup.exe");
            if (File.Exists(setup))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup) { UseShellExecute = true })?.Dispose();
                return 0;
            }
            if (OperatingSystem.IsWindows())
                MessageBoxW(IntPtr.Zero,
                    "BatLedLights runs in the background and is started by RetroBat.\n\n" +
                    "To set up your buttons, put BatLedLightsSetup.exe in the same folder and open that.",
                    "BatLedLights", 0x40);
            return 0;
        }

        if (args.Count == 1 && args[0].Equals("boards", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var b in Host.OpenBoards(false, log.Write)) b.Dispose();
            return 0;
        }

        // Already running: hand over the command and leave.
        if (args.Count > 0 && Host.Send(args)) return 0;

        using var mutex = new Mutex(true, @"Local\BatLedLights", out bool first);
        if (!first)
        {
            // Another copy is just starting up. Give it a moment, then hand over.
            for (int i = 0; i < 20; i++) { if (Host.Send(args, timeoutMs: 100)) return 0; Thread.Sleep(100); }
            log.Write("Another copy is running but not answering: " + string.Join(" ", args));
            return 1;
        }

        var config = ConfigFolder.Default();
        log.Write($"Starting. Settings in {config.Path}");
        var boards = Host.OpenBoards(simulate, log.Write);
        try
        {
            using var engine = new Engine(new Panel(boards), config, log.Write);
            Host.Serve(engine, args, CancellationToken.None, log: log.Write);
        }
        finally
        {
            foreach (var b in boards) b.Dispose();
            log.Write("Stopped.");
        }
        return 0;
    }
}
