using System;
using System.IO;
using System.Linq;
using System.Windows;
using BatLedLights.Core;

namespace BatLedLights.Setup;

/// <summary>A one-off import of MAME game colours from the user's own Colors.ini.</summary>
public partial class ImportWindow : Window
{
    readonly ConfigFolder _config;

    public bool Imported { get; private set; }

    public ImportWindow(ConfigFolder config)
    {
        InitializeComponent();
        _config = config;
        FileBox.Text = ColorsIniImport.Find();
    }

    void Choose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Where is Colors.ini?",
            Filter = "Colors.ini|Colors.ini|INI files|*.ini|All files|*.*",
        };
        if (File.Exists(FileBox.Text)) dialog.InitialDirectory = Path.GetDirectoryName(FileBox.Text);
        if (dialog.ShowDialog(this) == true) FileBox.Text = dialog.FileName;
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var file = FileBox.Text.Trim().Trim('"');
        if (!File.Exists(file)) { ResultText.Text = "Choose the Colors.ini file first."; return; }
        var systems = SystemsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(ConfigFolder.IsSafeName).ToList();
        if (systems.Count == 0) { ResultText.Text = "Type at least one system, like mame."; return; }

        try
        {
            // The colour list beside it gives values for any colour names BatLedLights doesn't have.
            var listFile = Path.Combine(Path.GetDirectoryName(file) ?? "", "Color-RGB.ini");
            var list = File.Exists(listFile) ? File.ReadAllText(listFile) : null;
            var r = ColorsIniImport.Import(_config, systems, File.ReadAllText(file), list, ReplaceBox.IsChecked == true);
            Imported = true;

            var lines = new System.Collections.Generic.List<string>
            {
                $"Done. {r.Games} games read; {r.Added} added" + (r.Replaced > 0 ? $", {r.Replaced} replaced" : "") + $" across {string.Join(", ", systems)}.",
            };
            if (r.KeptYours > 0) lines.Add($"{r.KeptYours} you had already coloured were kept as they were.");
            if (r.Skipped > 0) lines.Add($"{r.Skipped} had no lit buttons (only dials, paddles or lightguns) and were skipped.");
            if (r.NewColours.Count > 0) lines.Add($"New colour names added: {string.Join(", ", r.NewColours)}.");
            if (r.UnknownColours.Count > 0) lines.Add($"These colour names had no value anywhere, so those buttons were left off: {string.Join(", ", r.UnknownColours)}.");
            ResultText.Text = string.Join("\n", lines);
            ImportButton.IsEnabled = false;
            CloseButton.Content = "Close";
        }
        catch (Exception ex)
        {
            ResultText.Text = "Couldn't import: " + ex.Message;
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => DialogResult = Imported;
}
