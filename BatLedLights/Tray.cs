using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using BatLedLights.Core;

namespace BatLedLights;

/// <summary>
/// The icon in the notification area while the lights are running, with a menu to open the setup window, turn
/// the lights off, see the log or quit.
/// </summary>
internal sealed class Tray : ApplicationContext
{
    readonly NotifyIcon _icon;
    readonly Control _invoker = new();
    readonly string _logPath;

    public Tray(string status, string logPath)
    {
        _logPath = logPath;
        _invoker.CreateControl();

        var menu = new ContextMenuStrip();
        var open = menu.Items.Add("Open setup", null, (_, _) => OpenSetup());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add("Lights off", null, (_, _) => Host.Send(new[] { "off" }));
        menu.Items.Add("Open the log", null, (_, _) => Open(_logPath));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Host.Send(new[] { "quit" }));

        _icon = new NotifyIcon
        {
            Icon = AppIcon(),
            Text = Fit($"BatLedLights: {status}"),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenSetup();
    }

    /// <summary>Closes the icon and ends Application.Run, from whichever thread finished the lights.</summary>
    public void CloseFromAnyThread()
    {
        if (_invoker.IsHandleCreated) _invoker.BeginInvoke(new Action(ExitThread));
    }

    protected override void ExitThreadCore()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _invoker.Dispose();
        base.ExitThreadCore();
    }

    static Icon AppIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe && Icon.ExtractAssociatedIcon(exe) is { } icon) return icon;
        }
        catch (Exception) { /* fall back below */ }
        return SystemIcons.Application;
    }

    /// <summary>Windows cuts tray tooltips at 63 characters.</summary>
    static string Fit(string text) => text.Length <= 63 ? text : text[..60] + "...";

    static void OpenSetup()
    {
        var setup = Path.Combine(AppContext.BaseDirectory, "BatLedLightsSetup.exe");
        if (File.Exists(setup)) Open(setup);
        else MessageBox.Show("BatLedLightsSetup.exe isn't in the same folder as BatLedLights.exe.", "BatLedLights",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { /* nothing to open it with */ }
    }
}
