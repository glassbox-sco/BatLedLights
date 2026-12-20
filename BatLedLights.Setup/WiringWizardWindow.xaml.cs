using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BatLedLights.Core;
using BatLedLights.Core.Hardware;

namespace BatLedLights.Setup;

/// <summary>
/// Lights each port of a board in turn and asks which button lit up, and in which colour. Saving hands back the
/// wiring with the answers in.
/// </summary>
public partial class WiringWizardWindow : Window
{
    readonly WiringWizard _wizard;
    readonly string _boardName;
    readonly Action<string[]> _send;
    string? _button;

    public Cabinet? Result { get; private set; }

    public WiringWizardWindow(Cabinet cabinet, BoardKind board, int boardId, int firstPort, Action<string[]> send)
    {
        InitializeComponent();
        _wizard = new WiringWizard(cabinet, board, boardId, firstPort);
        _boardName = cabinet.NameOf(board, boardId);
        _send = send;
        Closed += (_, _) => _send(new[] { "off" });
        Loaded += (_, _) => Show();
    }

    new void Show()
    {
        var w = _wizard;
        BoardText.Text = $"{_boardName}: {w.Answered} answered";
        Progress.Maximum = w.Count;
        Progress.Value = Math.Min(w.Port - 1, w.Count);
        BackButton.IsEnabled = w.Answered > 0;

        if (w.Finished)
        {
            PortText.Text = "Every port is done";
            AskText.Text = "Save the wiring to finish.";
            ColourButtons.IsEnabled = false;
            _send(new[] { "off" });
        }
        else
        {
            PortText.Text = $"Port {w.Port} of {w.Count} is lit";
            AskText.Text = "Which button lit up?";
            ColourButtons.IsEnabled = true;
            _send(new[] { "port", w.Board.ToString(), w.BoardId.ToString(), w.Port.ToString() });
        }

        _button = w.Suggested;
        ButtonChips.Children.Clear();
        foreach (var b in w.Cabinet.Buttons)
        {
            var done = w.ColoursOf(b.Name);
            bool complete = w.IsComplete(b.Name);
            var chip = new RadioButton
            {
                GroupName = "button",
                Style = (Style)FindResource("SwatchButton"),
                Content = done.Count == 0 ? b.Name : $"{b.Name}  {(complete ? "done" : string.Join(" ", done.Select(c => c[..1])))}",
                Tag = complete ? Fill(0x35, 0xC4, 0x6A) : done.Count > 0 ? Fill(0xF5, 0xA6, 0x2B) : Fill(0x3A, 0x42, 0x58),
                IsChecked = string.Equals(b.Name, _button, StringComparison.OrdinalIgnoreCase),
                ToolTip = complete ? "All its colours are done" : done.Count > 0 ? "Some of its colours are done" : null,
            };
            var name = b.Name;
            chip.Checked += (_, _) => _button = name;
            ButtonChips.Children.Add(chip);
        }
        StatusText.Text = w.Cabinet.Buttons.Count(b => w.IsComplete(b.Name)) is var n && n > 0
            ? $"{n} of {w.Cabinet.Buttons.Count} buttons done."
            : "";
    }

    static Brush Fill(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    void Answer(string colour)
    {
        if (_wizard.Finished) return;
        if (_button == null) { StatusText.Text = "Pick the button that lit up first."; return; }
        _wizard.Answer(_button, colour);
        Show();
    }

    void Colour_Click(object sender, RoutedEventArgs e) => Answer((sender as Button)?.Tag as string ?? "");

    void Nothing_Click(object sender, RoutedEventArgs e)
    {
        if (_wizard.Finished) return;
        _wizard.Nothing();
        Show();
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_wizard.Back()) Show();
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.R: Answer(WiringWizard.Red); break;
            case Key.G: Answer(WiringWizard.Green); break;
            case Key.B: Answer(WiringWizard.Blue); break;
            case Key.W: Answer(WiringWizard.White); break;
            case Key.N: Nothing_Click(sender, e); break;
            case Key.Back: Back_Click(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        Result = _wizard.Apply();
        DialogResult = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_wizard.Answered > 0 &&
            MessageBox.Show(this, "Leave without saving these answers?", "Wiring wizard",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        DialogResult = false;
    }
}
