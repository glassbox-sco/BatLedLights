using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BatLedLights.Core;

namespace BatLedLights.Setup;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnUnhandled;
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var folder = ConfigFolder.Default().Path;
        var file = Path.Combine(folder, "crash.log");
        try
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(file, $"{DateTime.Now:u}{Environment.NewLine}{e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* nothing more we can do */ }

        MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message + "\n\nDetails were saved to:\n" + file,
            "BatLedLights Setup", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        if (MainWindow == null || !MainWindow.IsVisible) Shutdown(1);
    }
}
