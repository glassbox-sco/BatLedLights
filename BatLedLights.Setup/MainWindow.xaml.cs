using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BatLedLights.Core;
using BatLedLights.Core.Hardware;

namespace BatLedLights.Setup;

public partial class MainWindow : Window
{
    readonly ConfigFolder _config = ConfigFolder.Default();
    SetupSettings _setup = new();
    bool _ready;

    /// <summary>
    /// Set by "--screenshots &lt;folder&gt;": the build uses it to save a picture of every tab and close, so the look can
    /// be checked without a person. Nothing is sent to the lights in this mode.
    /// </summary>
    readonly string? _shots = ShotsFolder();

    static string? ShotsFolder()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.FindIndex(args, a => a.Equals("--screenshots", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public MainWindow()
    {
        InitializeComponent();
        Directory.CreateDirectory(_config.Path);
        _setup = SetupSettings.Load(_config);
        if (_setup.RetroBatFolder.Length == 0)
        {
            _setup.RetroBatFolder = RetroBatGames.Find();
            if (_setup.RetroBatFolder.Length > 0) _setup.Save(_config);
        }

        var ports = new[] { "" }.Concat(Enumerable.Range(1, 96).Select(n => n.ToString())).ToList();
        RedColumn.ItemsSource = ports;
        GreenColumn.ItemsSource = ports;
        BlueColumn.ItemsSource = ports;
        WhiteColumn.ItemsSource = ports;

        LiveBox.IsChecked = _setup.LiveOnCabinet;
        AutoUpdateBox.IsChecked = _setup.CheckForUpdates;
        RetroBatBox.Text = _setup.RetroBatFolder;
        SettingsBox.Text = _config.Path;
        LogBox.Text = LogPath;
        AboutVersion.Text = $"Version {AppInfo.VersionWithStage}";
        AboutAuthors.Text = $"Made by {AppInfo.Author}, {AppInfo.YearMade}.";
        FooterRight.Text = "Settings: " + _config.Path;

        Loaded += (_, _) => Start();
    }

    static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatLedLights", "lights.log");

    async void Start()
    {
        LoadCabinet();
        RefreshBoards();
        BuildPalettes();
        LoadSystems();
        FillPresets();
        LoadAnimations();
        LoadWhen();
        LoadColours();
        ShowRetroBatState();
        _ready = true;

        if (_shots != null) { await TakeShots(_shots); return; }
        if (_setup.CheckForUpdates) await CheckForUpdates(quiet: true);
    }

    void Saved(string what) => FooterText.Text = $"Saved {what} at {DateTime.Now:HH:mm:ss}.";

    void Problem(string message) => MessageBox.Show(this, message, "BatLedLights Setup", MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>Sends a command to the lighting in the background. Quietly does nothing if it can't be started.</summary>
    void Send(params string[] args)
    {
        if (_shots != null) return;
        if (!EngineLink.Send(args))
            FooterText.Text = "Couldn't reach BatLedLights.exe. Keep it in the same folder as this window.";
    }

    T? Safe<T>(Func<T?> read, string what) where T : class
    {
        try { return read(); }
        catch (InvalidDataException ex) { Problem($"{what} couldn't be read, so it was left alone.\n\n{ex.Message}"); return null; }
    }

    async System.Threading.Tasks.Task TakeShots(string folder)
    {
        Directory.CreateDirectory(folder);
        string[] names = { "1-cabinet", "2-games", "3-animations", "4-when", "5-colours", "6-settings", "7-about" };
        for (int i = 0; i < Tabs.Items.Count && i < names.Length; i++)
        {
            Tabs.SelectedIndex = i;
            await Settle();
            Shot(Path.Combine(folder, names[i] + ".png"));
            if (i == 0 && _rows.Count > 0)
            {
                WiringGrid.SelectedIndex = 0;
                WiringGrid.CurrentCell = new DataGridCellInfo(_rows[0], BoardColumn);
                WiringGrid.BeginEdit();
                await Settle();
                Shot(Path.Combine(folder, "1b-cabinet-editing.png"));
                WiringGrid.CancelEdit();

                var wizard = new WiringWizardWindow(_cabinet, BoardKind.UltimateIo, 1, 1, _ => { }) { Owner = this };
                wizard.Show();
                await Settle();
                ShotOf(wizard, Path.Combine(folder, "1c-wiring-wizard.png"));
                wizard.Close();
            }
        }
        Close();
    }

    async System.Threading.Tasks.Task Settle()
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await System.Threading.Tasks.Task.Delay(500);
    }

    void Shot(string file) => ShotOf(this, file);

    static void ShotOf(Window window, string file)
    {
        window.UpdateLayout();
        var picture = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        picture.Render(window);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(picture));
        using var f = File.Create(file);
        png.Save(f);
    }

    // ================================================================== cabinet

    Cabinet _cabinet = new();
    readonly ObservableCollection<WiringRow> _rows = new();
    List<PlayerRowVm> _playerRows = new();

    void LoadCabinet()
    {
        _cabinet = Safe(() => _config.Cabinet, "cabinet.json") ?? new Cabinet();
        _rows.Clear();
        foreach (var b in _cabinet.Buttons) _rows.Add(WiringRow.From(b));
        WiringGrid.ItemsSource = _rows;

        var players = _cabinet.Players();
        if (players.Count == 0) players = new() { new PlayerSetup(6, true, true), new PlayerSetup(6, true, true) };
        _playerRows = players.Select((p, i) => new PlayerRowVm { Title = $"Player {i + 1}", Buttons = p.Buttons, Start = p.Start, Coin = p.Coin, Joystick = p.Joystick }).ToList();
        TrackballsBox.ItemsSource = new[] { 0, 1, 2 };
        TrackballsBox.SelectedItem = Math.Clamp(_cabinet.Trackballs(), 0, 2);
        PlayersSlider.Value = _playerRows.Count;
        PlayersValue.Text = _playerRows.Count.ToString();
        PlayerRows.ItemsSource = _playerRows.ToList();
        var menu = _cabinet.MenuButtons();
        if (menu.Count > 0) MenuNames.Text = string.Join(", ", menu);

        ShowWiringProblems();
    }

    void PlayersSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PlayerRows == null) return;
        int n = (int)PlayersSlider.Value;
        PlayersValue.Text = n.ToString();
        while (_playerRows.Count < n)
        {
            var copy = _playerRows.LastOrDefault();
            _playerRows.Add(new PlayerRowVm { Title = $"Player {_playerRows.Count + 1}", Buttons = copy?.Buttons ?? 6, Start = copy?.Start ?? true, Coin = copy?.Coin ?? true, Joystick = copy?.Joystick ?? false });
        }
        if (_playerRows.Count > n) _playerRows.RemoveRange(n, _playerRows.Count - n);
        PlayerRows.ItemsSource = _playerRows.ToList();
    }

    void MakeButtons_Click(object sender, RoutedEventArgs e)
    {
        CommitGrid();
        var names = ButtonNames.For(_playerRows.Select(p => new PlayerSetup(p.Buttons, p.Start, p.Coin, p.Joystick)),
            TrackballsBox.SelectedItem is int balls ? balls : 0,
            MenuNames.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var choice = NewBoard.SelectedItem as BoardChoice;
        var board = choice?.Kind ?? BoardKind.UltimateIo;
        int id = choice?.Id ?? 1;

        var current = BuildCabinet();
        var dropped = current.Buttons.Where(b => !names.Contains(b.Name, StringComparer.OrdinalIgnoreCase)).Select(b => b.Name).ToList();
        if (dropped.Count > 0 &&
            MessageBox.Show(this, $"These buttons aren't in the new list and will be removed:\n\n{string.Join(", ", dropped)}\n\nCarry on?",
                "BatLedLights Setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var (cabinet, skipped) = Cabinet.Rebuild(current, names, board, id);
        _rows.Clear();
        foreach (var b in cabinet.Buttons) _rows.Add(WiringRow.From(b));
        SaveWiring();
        if (skipped.Count > 0)
            Problem($"There weren't enough free ports on {cabinet.NameOf(board, id)} for: {string.Join(", ", skipped)}.\n\nAdd them by hand on another board.");
    }

    Cabinet BuildCabinet() => new()
    {
        Boards = _cabinet.Boards,
        Buttons = _rows.Select(r => r.ToWiring()).Where(b => b.Name.Length > 0).ToList(),
    };

    /// <summary>Finishes any cell being edited, so its value is in the rows.</summary>
    void CommitGrid()
    {
        WiringGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        WiringGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    /// <summary>A board or port changed by hand is no longer one the wizard checked.</summary>
    void WiringGrid_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Column.SortMemberPath != "Name" && e.Row.Item is WiringRow row) row.Assigned = false;
    }

    /// <summary>Dropdowns in the list open straight away, rather than needing a second click.</summary>
    void WiringGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.EditingElement is ComboBox box) box.IsDropDownOpen = true;
    }

    void WiringGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction == DataGridEditAction.Commit)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(SaveWiring));
    }

    void SaveWiring()
    {
        _cabinet = BuildCabinet();
        _config.Write(_config.CabinetFile, _cabinet);
        Saved("the wiring");
        ShowWiringProblems();
        DrawGamePanel();
        DrawAnimPanel();
    }

    void ShowWiringProblems()
    {
        var problems = _cabinet.Problems();
        WiringProblems.Text = _cabinet.Buttons.Count == 0
            ? "No buttons yet. Fill in Your panel and press Make the button list."
            : string.Join("\n", problems.Take(8)) + (problems.Count > 8 ? $"\n...and {problems.Count - 8} more." : "");
    }

    void TestColour_Click(object sender, RoutedEventArgs e)
    {
        CommitGrid();
        if (WiringGrid.SelectedItem is not WiringRow row || row.Name.Trim().Length == 0)
        {
            FooterText.Text = "Pick a button in the wiring list first.";
            return;
        }
        SaveWiring();
        Send("set", $"{row.Name.Trim()}={(sender as Button)?.Tag}");
    }

    void AllOff_Click(object sender, RoutedEventArgs e) => Send("off");

    void RefreshBoards_Click(object sender, RoutedEventArgs e) => RefreshBoards();

    List<(BoardKind Kind, int Id)> _found = new();

    void RefreshBoards()
    {
        try { _found = BoardFinder.Match(HidDevices.List()).Select(f => (f.Kind, f.Id)).ToList(); }
        catch (Exception ex) { _found = new(); BoardsText.Text = "Couldn't look for boards: " + ex.Message; }

        if (_found.Count == 0)
        {
            BoardsText.Text = "None found. You can still set everything up here and try it on the cabinet later.";
            StatusText.Text = "No LED board plugged in";
        }
        else
        {
            BoardsText.Text = _found.Count == 1
                ? "Give it a name if you like."
                : "Give each one a name so you can tell them apart. Two boards of the same kind need different board numbers, set with Ultimarc's own tool.";
            StatusText.Text = _found.Count == 1 ? _cabinet.NameOf(_found[0].Kind, _found[0].Id) + " found" : $"{_found.Count} LED boards found";
        }
        var others = Host.OtherLightPrograms();
        if (others.Count > 0)
        {
            StatusText.Text = $"{string.Join(" and ", others)} is running";
            BoardsText.Text = $"{string.Join(" and ", others)} is running too. Two programs driving the same board make the lights flicker, so close it (and switch off its RetroBat scripts on the Settings tab). " + BoardsText.Text;
        }

        var listed = new List<(BoardKind Kind, int Id)>(_found);
        foreach (var b in _cabinet.Buttons) if (!listed.Contains((b.Board, b.BoardId))) listed.Add((b.Board, b.BoardId));
        BoardNames.ItemsSource = listed.Select(f => new FoundBoard
        {
            Kind = f.Kind, Id = f.Id,
            Plain = $"{UltimarcProtocol.DisplayName(f.Kind)} #{f.Id}" + (_found.Contains(f) ? "" : "  (in your wiring, not plugged in)"),
            Name = _cabinet.Boards.FirstOrDefault(b => b.Board == f.Kind && b.BoardId == f.Id)?.Name ?? "",
        }).ToList();
        if (_found.Count == 0 && listed.Count > 0)
            BoardsText.Text = "None plugged in. You can still name the boards your wiring uses, and set everything up here to try on the cabinet later.";
        FillBoardChoices();
    }

    /// <summary>
    /// Boards to wire buttons to or light ports on: the ones plugged in first, by name, then the rest (so a cabinet
    /// can be set up away from it), and any already used in the wiring.
    /// </summary>
    void FillBoardChoices()
    {
        var keys = new List<(BoardKind Kind, int Id)>(_found);
        foreach (var b in _cabinet.Buttons) if (!keys.Contains((b.Board, b.BoardId))) keys.Add((b.Board, b.BoardId));
        foreach (var k in new[] { BoardKind.UltimateIo, BoardKind.PacLed64, BoardKind.NanoLed })
            for (int i = 1; i <= 4; i++)
                if (!keys.Contains((k, i))) keys.Add((k, i));

        var choices = keys.Select(k => new BoardChoice(k.Kind, k.Id,
            _cabinet.NameOf(k.Kind, k.Id) + (_found.Contains(k) || _found.Count == 0 ? "" : "  (not plugged in)"))).ToList();

        BoardChoice? Keep(ComboBox box) => box.SelectedItem is BoardChoice c ? choices.FirstOrDefault(x => x.Kind == c.Kind && x.Id == c.Id) : null;
        var first = _cabinet.Buttons.FirstOrDefault();
        var newPick = Keep(NewBoard) ?? (first != null ? choices.FirstOrDefault(c => c.Kind == first.Board && c.Id == first.BoardId) : null) ?? choices[0];
        var findPick = Keep(FindBoard) ?? choices[0];
        BoardColumn.ItemsSource = keys.Select(k => new BoardOption(BoardOption.KeyOf(k.Kind, k.Id), _cabinet.NameOf(k.Kind, k.Id))).ToList();
        NewBoard.ItemsSource = choices;
        NewBoard.SelectedItem = newPick;
        FindBoard.ItemsSource = choices;
        FindBoard.SelectedItem = findPick;
    }

    void BoardName_LostFocus(object sender, RoutedEventArgs e)
    {
        if ((sender as TextBox)?.Tag is not FoundBoard b) return;
        var name = ((TextBox)sender).Text.Trim();
        if (name == _cabinet.Boards.FirstOrDefault(x => x.Board == b.Kind && x.BoardId == b.Id)?.Name) return;
        _cabinet.SetName(b.Kind, b.Id, name);
        CommitGrid();
        SaveWiring();
        RefreshBoards();
    }

    (BoardChoice Board, int Port)? FindTarget()
    {
        if (FindBoard.SelectedItem is not BoardChoice b) return null;
        if (!int.TryParse(FindPort.Text.Trim(), out var port) || port < 1) port = 1;
        port = Math.Min(port, UltimarcProtocol.LedCount(b.Kind));
        FindPort.Text = port.ToString();
        return (b, port);
    }

    void LightPort_Click(object sender, RoutedEventArgs e)
    {
        if (FindTarget() is not { } t) return;
        Send("port", t.Board.Kind.ToString(), t.Board.Id.ToString(), t.Port.ToString());
        FooterText.Text = $"Port {t.Port} on {t.Board.Name} is lit. Which button lit up, and in which colour?";
    }

    void NextPort_Click(object sender, RoutedEventArgs e)
    {
        if (FindTarget() is not { } t) return;
        int next = t.Port >= UltimarcProtocol.LedCount(t.Board.Kind) ? 1 : t.Port + 1;
        FindPort.Text = next.ToString();
        LightPort_Click(sender, e);
    }

    void Wizard_Click(object sender, RoutedEventArgs e)
    {
        CommitGrid();
        SaveWiring();
        if (_cabinet.Buttons.Count == 0)
        {
            Problem("Make the button list first (under Your panel), so the wizard has buttons to ask about.");
            return;
        }
        if (FindTarget() is not { } t) return;
        var wizard = new WiringWizardWindow(_cabinet, t.Board.Kind, t.Board.Id, 1, args => Send(args)) { Owner = this };
        if (wizard.ShowDialog() != true || wizard.Result == null) return;
        _rows.Clear();
        foreach (var b in wizard.Result.Buttons) _rows.Add(WiringRow.From(b));
        _cabinet = wizard.Result;
        SaveWiring();
        FooterText.Text = $"Wiring saved. {_cabinet.Buttons.Count(b => b.Assigned)} of {_cabinet.Buttons.Count} buttons are assigned.";
    }

    void AddButton_Click(object sender, RoutedEventArgs e)
    {
        CommitGrid();
        var t = FindTarget();
        var row = new WiringRow { Name = "NEW" + (_rows.Count + 1) };
        if (t is { } target)
        {
            row.Board = target.Board.Kind;
            row.BoardId = target.Board.Id.ToString();
            row.Red = target.Port.ToString();
            row.Green = (target.Port + 1).ToString();
            row.Blue = (target.Port + 2).ToString();
        }
        _rows.Add(row);
        WiringGrid.SelectedItem = row;
        WiringGrid.ScrollIntoView(row);
        SaveWiring();
    }

    void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        CommitGrid();
        if (WiringGrid.SelectedItem is WiringRow row)
        {
            _rows.Remove(row);
            SaveWiring();
        }
    }

    // ================================================================== panel pictures and palettes

    string _gamesColour = "Red";
    string _animColour = "Red";

    void BuildPalettes()
    {
        var palette = _config.Palette;
        Fill(GamesPalette, "games", _gamesColour, c => _gamesColour = c);
        Fill(AnimPalette, "anim", _animColour, c => _animColour = c);

        void Fill(WrapPanel panel, string group, string selected, Action<string> pick)
        {
            panel.Children.Clear();
            foreach (var name in palette.Names.Where(n => !n.Equals("Black", StringComparison.OrdinalIgnoreCase)))
            {
                var rb = new RadioButton
                {
                    Content = name,
                    GroupName = group,
                    Style = (Style)FindResource("SwatchButton"),
                    Tag = CabButtonVm.BrushOf(palette.Parse(name) ?? Rgb.Off),
                    IsChecked = name.Equals(selected, StringComparison.OrdinalIgnoreCase),
                };
                rb.Checked += (_, _) => pick(name);
                panel.Children.Add(rb);
            }
        }

        var names = palette.Names.Where(n => !n.Equals("Black", StringComparison.OrdinalIgnoreCase)).ToList();
        _fillingFrame = true;
        FrameAll.ItemsSource = names;
        _fillingFrame = false;
        ShowFrame();
    }

    /// <summary>Draws the cabinet's buttons into a menu strip and player areas, each in the colour it is given.</summary>
    void DrawPanel(string panel, ItemsControl menu, Border strip, ItemsControl balls, Border ballStrip, ItemsControl players,
        IReadOnlyDictionary<string, string> named, Palette palette)
    {
        var pic = PanelLayout.For(_cabinet);
        CabButtonVm Vm(string name, double size)
        {
            named.TryGetValue(name, out var colourName);
            var rgb = palette.Parse(colourName);
            return CabButtonVm.Make(panel, name, rgb, colourName ?? "", size);
        }

        menu.ItemsSource = pic.Menu.Select(n => Vm(n, 42)).ToList();
        strip.Visibility = pic.Menu.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        balls.ItemsSource = pic.Balls.Select(n => Vm(n, 52)).ToList();
        ballStrip.Visibility = pic.Balls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        players.Tag = pic.Players.Count <= 1 ? 1 : 2;
        players.ItemsSource = pic.Players.Select(p => new PlayerVm
        {
            Title = $"PLAYER {p.Player}",
            StartCoin = (p.Joystick == null ? Enumerable.Empty<CabButtonVm>() : new[] { Vm(p.Joystick, 48) })
                .Concat(p.StartCoin.Select(n => Vm(n, 40))).ToList(),
            Buttons = p.Buttons.Select(n => n == null ? CabButtonVm.Gap(56) : Vm(n, 56)).ToList(),
            Columns = p.Columns,
        }).ToList();
    }

    void CabButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CabButtonVm vm || vm.Name.Length == 0) return;
        if (vm.Panel == "games") PaintGameButton(vm.Name, _gamesColour);
        else if (vm.Panel == "anim") PaintFrameButton(vm.Name, _animColour);
    }

    void CabButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CabButtonVm vm || vm.Name.Length == 0) return;
        if (vm.Panel == "games") PaintGameButton(vm.Name, null);
        else if (vm.Panel == "anim") PaintFrameButton(vm.Name, null);
        e.Handled = true;
    }

    // ================================================================== games

    SystemColours? _system;
    string _systemKey = "";
    string? _game;
    List<GameEntry> _games = new();

    void LoadSystems()
    {
        var keep = (SystemsBox.SelectedItem as SystemChoice)?.Key;
        var keys = RetroBatGames.Systems(_setup.RetroBatFolder)
            .Concat(_config.SystemFileNames.Where(n => !n.Equals(ConfigFolder.AllSystems, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        var list = new List<SystemChoice> { new(ConfigFolder.AllSystems, "Every system (used when a system has no colours of its own)") };
        list.AddRange(keys.Select(k => new SystemChoice(k, k)));
        SystemsBox.ItemsSource = list;
        SystemsBox.SelectedItem = list.FirstOrDefault(s => s.Key.Equals(keep ?? "", StringComparison.OrdinalIgnoreCase)) ?? (list.Count > 1 ? list[1] : list[0]);
        GamesNote.Text = _setup.RetroBatFolder.Length == 0
            ? "RetroBat wasn't found, so only systems you've already coloured are listed. Choose its folder on the Settings tab."
            : "";
    }

    void SystemsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SystemsBox.SelectedItem is not SystemChoice s) return;
        _systemKey = s.Key;
        _system = Safe(() => _config.ColoursFor(s.Key), s.Key + ".json") ?? new SystemColours();
        _games = s.Key == ConfigFolder.AllSystems ? new() : RetroBatGames.Games(_setup.RetroBatFolder, s.Key);
        foreach (var own in _system.Games.Keys.Where(k => !_games.Any(g => g.Rom.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
            _games.Add(new GameEntry(own, own));
        _game = null;
        FillGames();
    }

    void ImportMame_Click(object sender, RoutedEventArgs e)
    {
        var import = new ImportWindow(_config) { Owner = this };
        import.ShowDialog();
        if (!import.Imported) return;
        BuildPalettes();
        LoadColours();
        var keep = _systemKey;
        LoadSystems();
        if (SystemsBox.ItemsSource is IEnumerable<SystemChoice> list)
            SystemsBox.SelectedItem = list.FirstOrDefault(x => x.Key.Equals(keep, StringComparison.OrdinalIgnoreCase)) ?? SystemsBox.SelectedItem;
        SystemsBox_SelectionChanged(SystemsBox, null!);
        Saved("the imported MAME colours");
    }

    void GameSearch_TextChanged(object sender, TextChangedEventArgs e) => FillGames();

    void FillGames()
    {
        if (_system == null) return;
        var search = GameSearch.Text.Trim();
        var items = new List<GameItem> { new() { Rom = null, Title = "System default", Weight = FontWeights.SemiBold, Mark = "all games" } };
        items.AddRange(_games
            .Where(g => search.Length == 0 || g.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || g.Rom.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(g => new GameItem { Rom = g.Rom, Title = g.Title, Mark = ColourEditing.HasOwn(_system, g.Rom) ? "own colours" : "" }));
        GamesList.ItemsSource = items;
        GamesList.SelectedItem = items.FirstOrDefault(i => string.Equals(i.Rom, _game, StringComparison.OrdinalIgnoreCase)) ?? items[0];
    }

    void GamesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GamesList.SelectedItem is not GameItem g) return;
        _game = g.Rom;
        DrawGamePanel();
        ShowOnCabinet();
    }

    IReadOnlyDictionary<string, string> GameShows()
    {
        if (_system == null) return new Dictionary<string, string>();
        var fallback = _systemKey == ConfigFolder.AllSystems ? null : Safe(() => _config.ColoursFor(ConfigFolder.AllSystems), "_all.json");
        return ColourEditing.Shown(_system, _game, fallback);
    }

    void DrawGamePanel()
    {
        if (!IsLoaded || _system == null) return;
        GamesEmpty.Visibility = _cabinet.Buttons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawPanel("games", GamesMenu, GamesMenuStrip, GamesBalls, GamesBallStrip, GamesPlayers, GameShows(), _config.Palette);

        var title = _games.FirstOrDefault(x => x.Rom.Equals(_game ?? "", StringComparison.OrdinalIgnoreCase))?.Title ?? _game;
        bool all = _systemKey == ConfigFolder.AllSystems;
        if (_game == null)
        {
            GameTitle.Text = all ? "Every system: default" : $"{_systemKey}: default for every game";
            GameWhere.Text = all
                ? "Used for games on systems that have no colours of their own."
                : "Games without colours of their own use these." + (_system.Default.Count == 0 ? " None yet, so they use the colours for every system." : "");
            UseDefaultButton.IsEnabled = false;
        }
        else
        {
            bool own = ColourEditing.HasOwn(_system, _game);
            GameTitle.Text = $"{title}";
            GameWhere.Text = own ? $"{_game} has its own colours." : $"{_game} uses the system default. Painting a button gives it colours of its own.";
            UseDefaultButton.IsEnabled = own;
        }
    }

    void PaintGameButton(string button, string? colour)
    {
        if (_system == null) return;
        bool hadOwn = ColourEditing.HasOwn(_system, _game);
        if (colour != null && colour.Equals("Off", StringComparison.OrdinalIgnoreCase)) colour = null;
        ColourEditing.Set(_system, _game, button, colour);
        SaveSystem();
        if (!hadOwn && _game != null) FillGames();
        DrawGamePanel();
        ShowOnCabinet();
    }

    void SaveSystem()
    {
        if (_system == null || _systemKey.Length == 0) return;
        _config.Write(_config.SystemFile(_systemKey), _system);
        Saved(_systemKey == ConfigFolder.AllSystems ? "the colours for every system" : $"{_systemKey} colours");
    }

    void UseDefault_Click(object sender, RoutedEventArgs e)
    {
        if (_system == null || _game == null) return;
        ColourEditing.UseDefault(_system, _game);
        SaveSystem();
        FillGames();
        DrawGamePanel();
        ShowOnCabinet();
    }

    void PaintAll_Click(object sender, RoutedEventArgs e)
    {
        if (_system == null) return;
        foreach (var b in _cabinet.Buttons) ColourEditing.Set(_system, _game, b.Name, _gamesColour.Equals("Off", StringComparison.OrdinalIgnoreCase) ? null : _gamesColour);
        SaveSystem();
        FillGames();
        DrawGamePanel();
        ShowOnCabinet();
    }

    void GameAllOff_Click(object sender, RoutedEventArgs e)
    {
        if (_system == null) return;
        foreach (var b in _cabinet.Buttons) ColourEditing.Set(_system, _game, b.Name, null);
        SaveSystem();
        FillGames();
        DrawGamePanel();
        ShowOnCabinet();
    }

    void LiveBox_Click(object sender, RoutedEventArgs e)
    {
        _setup.LiveOnCabinet = LiveBox.IsChecked == true;
        _setup.Save(_config);
        if (_setup.LiveOnCabinet) ShowOnCabinet(); else Send("off");
    }

    void ShowOnCabinet()
    {
        if (!_ready || LiveBox.IsChecked != true || Tabs.SelectedIndex != 1) return;
        var palette = _config.Palette;
        var colours = new Dictionary<string, Rgb>(StringComparer.OrdinalIgnoreCase);
        foreach (var (button, name) in GameShows())
            if (palette.Parse(name) is { } c) colours[button] = c;
        Send(EngineLink.SetArgs(colours));
    }

    // ================================================================== animations

    Animation? _anim;
    string _animName = "";
    bool _fillingFrame;
    DispatcherTimer? _playTimer;

    AnimationFrame? Frame => _anim != null && FrameList.SelectedIndex >= 0 && FrameList.SelectedIndex < _anim.Frames.Count
        ? _anim.Frames[FrameList.SelectedIndex] : null;

    void LoadAnimations(string? select = null)
    {
        var names = _config.AnimationNames.ToList();
        AnimList.ItemsSource = names;
        AnimList.SelectedItem = names.FirstOrDefault(n => n.Equals(select ?? _animName, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        if (names.Count == 0) { _anim = null; _animName = ""; FillFrames(); }
        if (_ready) LoadWhen();
    }

    void AnimList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StopPlaying();
        if (AnimList.SelectedItem is not string name) return;
        _animName = name;
        _anim = Safe(() => _config.Animation(name), name + ".json") ?? new Animation();
        AnimTitle.Text = name;
        AnimLoop.IsChecked = _anim.Loop;
        AnimSmooth.IsChecked = _anim.Smooth;
        FillFrames(0);
    }

    void FillFrames(int select = -1)
    {
        var palette = _config.Palette;
        if (_anim == null) { FrameList.ItemsSource = null; DrawAnimPanel(); return; }
        FrameList.ItemsSource = _anim.Frames.Select((f, i) =>
        {
            var start = string.IsNullOrWhiteSpace(f.All) ? "off" : f.All;
            var extra = f.Buttons.Count == 0 ? "" : $", {f.Buttons.Count} button{(f.Buttons.Count == 1 ? "" : "s")}";
            return $"{i + 1}.  {f.Ms} ms  {start}{extra}";
        }).ToList();
        if (_anim.Frames.Count > 0) FrameList.SelectedIndex = Math.Clamp(select < 0 ? 0 : select, 0, _anim.Frames.Count - 1);
        else ShowFrame();
    }

    void FrameList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowFrame();

    void ShowFrame()
    {
        if (FrameMs == null) return;
        _fillingFrame = true;
        var f = Frame;
        FrameMs.Text = f?.Ms.ToString() ?? "";
        FrameAll.SelectedItem = f == null ? null
            : (FrameAll.ItemsSource as IEnumerable<string>)?.FirstOrDefault(n => n.Equals(string.IsNullOrWhiteSpace(f.All) ? "Off" : f.All, StringComparison.OrdinalIgnoreCase));
        _fillingFrame = false;
        DrawAnimPanel();
    }

    void DrawAnimPanel(AnimationFrame? frame = null)
    {
        if (!IsLoaded) return;
        frame ??= Frame;
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (frame != null)
        {
            foreach (var b in _cabinet.Buttons) named[b.Name] = string.IsNullOrWhiteSpace(frame.All) ? "Off" : frame.All!;
            foreach (var (k, v) in frame.Buttons) named[k] = v;
        }
        DrawPanel("anim", AnimMenu, AnimMenuStrip, AnimBalls, AnimBallStrip, AnimPlayers, named, _config.Palette);
    }

    void SaveAnim()
    {
        if (_anim == null || _animName.Length == 0) return;
        _config.Write(_config.AnimationFile(_animName), _anim);
        Saved($"the {_animName} animation");
    }

    void PaintFrameButton(string button, string? colour)
    {
        var f = Frame;
        if (f == null) return;
        if (colour == null) f.Buttons.Remove(button);
        else f.Buttons[button] = colour;
        SaveAnim();
        FillFrames(FrameList.SelectedIndex);
    }

    void AnimLoop_Click(object sender, RoutedEventArgs e)
    {
        if (_anim == null) return;
        _anim.Loop = AnimLoop.IsChecked == true;
        SaveAnim();
    }

    void AnimSmooth_Click(object sender, RoutedEventArgs e)
    {
        if (_anim == null) return;
        _anim.Smooth = AnimSmooth.IsChecked == true;
        SaveAnim();
    }

    void FrameMs_LostFocus(object sender, RoutedEventArgs e)
    {
        var f = Frame;
        if (f == null || _fillingFrame) return;
        if (int.TryParse(FrameMs.Text.Trim(), out var ms) && ms >= 10 && ms <= 60000 && ms != f.Ms)
        {
            f.Ms = ms;
            SaveAnim();
            FillFrames(FrameList.SelectedIndex);
        }
        else FrameMs.Text = f.Ms.ToString();
    }

    void FrameAll_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var f = Frame;
        if (f == null || _fillingFrame || FrameAll.SelectedItem is not string name) return;
        f.All = name.Equals("Off", StringComparison.OrdinalIgnoreCase) ? null : name;
        SaveAnim();
        FillFrames(FrameList.SelectedIndex);
    }

    void AddFrame_Click(object sender, RoutedEventArgs e)
    {
        if (_anim == null) return;
        int at = FrameList.SelectedIndex + 1;
        _anim.Frames.Insert(Math.Clamp(at, 0, _anim.Frames.Count), new AnimationFrame { Ms = Frame?.Ms ?? 300 });
        SaveAnim();
        FillFrames(at);
    }

    void CopyFrame_Click(object sender, RoutedEventArgs e)
    {
        var f = Frame;
        if (_anim == null || f == null) return;
        var copy = new AnimationFrame { Ms = f.Ms, All = f.All, Buttons = new Dictionary<string, string>(f.Buttons) };
        int at = FrameList.SelectedIndex + 1;
        _anim.Frames.Insert(at, copy);
        SaveAnim();
        FillFrames(at);
    }

    void DeleteFrame_Click(object sender, RoutedEventArgs e)
    {
        if (_anim == null || Frame == null) return;
        int at = FrameList.SelectedIndex;
        _anim.Frames.RemoveAt(at);
        SaveAnim();
        FillFrames(Math.Max(0, at - 1));
    }

    void FrameUp_Click(object sender, RoutedEventArgs e) => MoveFrame(-1);
    void FrameDown_Click(object sender, RoutedEventArgs e) => MoveFrame(1);

    void MoveFrame(int by)
    {
        if (_anim == null || Frame == null) return;
        int from = FrameList.SelectedIndex, to = from + by;
        if (to < 0 || to >= _anim.Frames.Count) return;
        (_anim.Frames[from], _anim.Frames[to]) = (_anim.Frames[to], _anim.Frames[from]);
        SaveAnim();
        FillFrames(to);
    }

    static readonly AnimationPresets.Preset Blank = new("Blank", "Two frames to start from, to make your own", false);

    void FillPresets()
    {
        PresetBox.ItemsSource = new[] { Blank }.Concat(AnimationPresets.All).ToList();
        PresetBox.SelectedIndex = 0;
    }

    void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedItem is not AnimationPresets.Preset p) return;
        PresetNote.Text = p.UsesColour ? p.Description + ", picked under the picture on the right." : p.Description + ".";
    }

    /// <summary>The name typed, or the preset's name with a number if that's taken.</summary>
    string? NewName(string? fallback = null)
    {
        var name = NewAnimName.Text.Trim();
        if (name.Length == 0 && fallback != null)
        {
            var taken = _config.AnimationNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
            name = fallback;
            for (int i = 2; taken.Contains(name); i++) name = $"{fallback} {i}";
        }
        if (!ConfigFolder.IsSafeName(name)) { Problem("Type a name for the animation first (letters, numbers and spaces)."); return null; }
        if (_config.AnimationNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) { Problem($"There's already an animation called {name}."); return null; }
        return name;
    }

    void NewAnim_Click(object sender, RoutedEventArgs e)
    {
        var preset = PresetBox.SelectedItem as AnimationPresets.Preset ?? Blank;
        if (NewName(preset == Blank ? null : preset.Name) is not { } name) return;
        if (preset != Blank && _cabinet.Buttons.Count == 0)
        {
            Problem("Set up your buttons on the Cabinet tab first, so the animation can be made for them.");
            return;
        }
        var anim = preset == Blank
            ? new Animation
            {
                Loop = true,
                Frames = { new AnimationFrame { Ms = 400, All = "Blue" }, new AnimationFrame { Ms = 400, All = "Purple" } },
            }
            : AnimationPresets.Make(preset.Name, _cabinet, _config.Palette.Parse(_animColour) ?? new Rgb(0, 0, 255));
        _config.Write(_config.AnimationFile(name), anim);
        NewAnimName.Text = "";
        LoadAnimations(name);
    }

    void CopyAnim_Click(object sender, RoutedEventArgs e)
    {
        if (_anim == null) return;
        if (NewName() is not { } name) return;
        _config.Write(_config.AnimationFile(name), _anim);
        NewAnimName.Text = "";
        LoadAnimations(name);
    }

    void DeleteAnim_Click(object sender, RoutedEventArgs e)
    {
        if (_animName.Length == 0) return;
        if (MessageBox.Show(this, $"Delete the {_animName} animation?", "BatLedLights Setup",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StopPlaying();
        try { File.Delete(_config.AnimationFile(_animName)); }
        catch (IOException ex) { Problem("Couldn't delete it: " + ex.Message); return; }
        _animName = "";
        LoadAnimations();
    }

    void PlayHere_Click(object sender, RoutedEventArgs e)
    {
        if (_playTimer != null) { StopPlaying(); return; }
        if (_anim == null || _anim.Frames.Count == 0) return;
        var anim = _anim;
        var palette = _config.Palette;
        var frames = anim.Frames.Select(f => (Ms: Math.Max(f.Ms, 10), Colours: f.Resolve(_cabinet, palette))).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int total = frames.Sum(f => f.Ms);

        // Works out where in the animation the clock is, blending between frames when it's smooth.
        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(anim.Smooth ? 30 : 15) };
        _playTimer.Tick += (_, _) =>
        {
            var at = (int)clock.ElapsedMilliseconds;
            if (!anim.Loop && at >= total) { StopPlaying(); return; }
            at %= Math.Max(total, 1);
            int i = 0;
            while (i < frames.Count - 1 && at >= frames[i].Ms) { at -= frames[i].Ms; i++; }
            var from = frames[i].Colours;
            var shown = from;
            if (anim.Smooth)
            {
                var to = i + 1 < frames.Count ? frames[i + 1].Colours : anim.Loop ? frames[0].Colours : from;
                shown = Engine.Blend(from, to, (double)at / frames[i].Ms);
            }
            DrawAnimColours(shown);
        };
        _playTimer.Start();
        PlayHereButton.Content = "Stop here";
    }

    void DrawAnimColours(IReadOnlyDictionary<string, Rgb> colours)
    {
        var named = colours.ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        DrawPanel("anim", AnimMenu, AnimMenuStrip, AnimBalls, AnimBallStrip, AnimPlayers, named, _config.Palette);
    }

    void StopPlaying()
    {
        _playTimer?.Stop();
        _playTimer = null;
        if (PlayHereButton != null) PlayHereButton.Content = "Play here";
        DrawAnimPanel();
    }

    void PlayCabinet_Click(object sender, RoutedEventArgs e)
    {
        if (_animName.Length == 0) return;
        SaveAnim();
        Send("animation", _animName);
    }

    void StopAnim_Click(object sender, RoutedEventArgs e)
    {
        StopPlaying();
        Send("off");
    }

    // ================================================================== when things happen

    sealed record EventRow(string Label, string Note, Func<EventAnimations, string> Get, Action<EventAnimations, string> Set);

    static readonly EventRow[] Events =
    {
        new("RetroBat opens", "plays once", a => a.FrontEndStart, (a, v) => a.FrontEndStart = v),
        new("In the menus", "keeps playing", a => a.FrontEnd, (a, v) => a.FrontEnd = v),
        new("Landing on a game", "plays once, then the game's colours", a => a.GameSelected, (a, v) => a.GameSelected = v),
        new("A game starts", "plays once, then the game's colours", a => a.GameStart, (a, v) => a.GameStart = v),
        new("While a game runs", "instead of the game's colours", a => a.GamePlaying, (a, v) => a.GamePlaying = v),
        new("Screen saver", "keeps playing", a => a.ScreenSaver, (a, v) => a.ScreenSaver = v),
        new("RetroBat closes", "plays once, then off", a => a.FrontEndQuit, (a, v) => a.FrontEndQuit = v),
    };

    const string None = "(none)";
    bool _fillingWhen;

    void LoadWhen()
    {
        var settings = Safe(() => _config.Settings, "settings.json") ?? new LightsSettings();
        _fillingWhen = true;
        EventsGrid.Children.Clear();
        EventsGrid.RowDefinitions.Clear();
        var choices = new[] { None }.Concat(_config.AnimationNames).ToList();
        for (int i = 0; i < Events.Length; i++)
        {
            var ev = Events[i];
            EventsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new StackPanel { Margin = new Thickness(0, 4, 12, 4) };
            label.Children.Add(new TextBlock { Text = ev.Label });
            label.Children.Add(new TextBlock { Text = ev.Note, Style = (Style)FindResource("Muted") });
            Grid.SetRow(label, i);
            EventsGrid.Children.Add(label);

            var current = ev.Get(settings.Animations);
            var box = new ComboBox { ItemsSource = choices, Margin = new Thickness(0, 4, 0, 4), VerticalAlignment = VerticalAlignment.Center };
            box.SelectedItem = choices.FirstOrDefault(c => c.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? None;
            box.SelectionChanged += (_, _) =>
            {
                if (_fillingWhen || box.SelectedItem is not string pick) return;
                var s = Safe(() => _config.Settings, "settings.json");
                if (s == null) return;
                ev.Set(s.Animations, pick == None ? "" : pick);
                _config.Write(_config.SettingsFile, s);
                Saved("when animations play");
            };
            Grid.SetRow(box, i);
            Grid.SetColumn(box, 1);
            EventsGrid.Children.Add(box);
        }

        BrowseLight.IsChecked = settings.Browse.LightGames;
        DelaySlider.Value = settings.Browse.DelayMs;
        ShowForSlider.Value = settings.Browse.ShowForSeconds;
        BrightnessSlider.Value = settings.Brightness;
        RedBalance.Value = settings.Balance.Red;
        GreenBalance.Value = settings.Balance.Green;
        BlueBalance.Value = settings.Balance.Blue;
        TrayBox.IsChecked = settings.TrayIcon;
        ShowWhenValues();
        _fillingWhen = false;
    }

    bool _showingWhite;

    void ShowWhite_Click(object sender, RoutedEventArgs e)
    {
        _showingWhite = true;
        ShowWhite();
        FooterText.Text = "Every button is white. Move the sliders until it looks white, not tinted.";
    }

    void ShowWhite() => Send(new[] { "set" }.Concat(_cabinet.Buttons.Select(b => $"{b.Name}=#FFFFFF")).ToArray());

    void ResetBalance_Click(object sender, RoutedEventArgs e)
    {
        RedBalance.Value = GreenBalance.Value = BlueBalance.Value = 100;
    }

    void ShowWhenValues()
    {
        DelayValue.Text = DelaySlider.Value == 0 ? "no wait" : $"{DelaySlider.Value / 1000:0.##} seconds";
        ShowForValue.Text = ShowForSlider.Value == 0 ? "until I move" : ShowForSlider.Value == 1 ? "1 second" : $"{ShowForSlider.Value:0} seconds";
        BrightnessValue.Text = $"{BrightnessSlider.Value:0}%";
        if (RedBalanceValue != null) RedBalanceValue.Text = $"{RedBalance.Value:0}%";
        if (GreenBalanceValue != null) GreenBalanceValue.Text = $"{GreenBalance.Value:0}%";
        if (BlueBalanceValue != null) BlueBalanceValue.Text = $"{BlueBalance.Value:0}%";
    }

    void Browse_Changed(object sender, RoutedEventArgs e)
    {
        if (DelayValue == null || BrightnessValue == null || RedBalance == null || GreenBalance == null || BlueBalance == null || BlueBalanceValue == null) return;
        ShowWhenValues();
        if (_fillingWhen || !_ready) return;
        var s = Safe(() => _config.Settings, "settings.json");
        if (s == null) return;
        s.Browse.LightGames = BrowseLight.IsChecked == true;
        s.Browse.DelayMs = (int)DelaySlider.Value;
        s.Browse.ShowForSeconds = (int)ShowForSlider.Value;
        s.Brightness = (int)BrightnessSlider.Value;
        bool balanceMoved = s.Balance.Red != (int)RedBalance.Value || s.Balance.Green != (int)GreenBalance.Value || s.Balance.Blue != (int)BlueBalance.Value;
        s.Balance.Red = (int)RedBalance.Value;
        s.Balance.Green = (int)GreenBalance.Value;
        s.Balance.Blue = (int)BlueBalance.Value;
        _config.Write(_config.SettingsFile, s);
        Saved("the settings");
        if (balanceMoved && _showingWhite) ShowWhite();
    }

    // ================================================================== colours

    void LoadColours(string? select = null)
    {
        var user = Safe(() => _config.UserColours, "colours.json") ?? new Dictionary<string, string>();
        var items = new List<ColourItem>();
        foreach (var (name, value) in user.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            if (Palette.ParseValue(value) is { } c) items.Add(new ColourItem { Name = name, Value = c, IsUser = true, Note = "yours" });
        foreach (var (name, c) in Palette.BuiltIn.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            if (!user.ContainsKey(name)) items.Add(new ColourItem { Name = name, Value = c, Note = "built in" });
        ColourList.ItemsSource = items;
        ColourList.SelectedItem = items.FirstOrDefault(i => i.Name.Equals(select ?? "", StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
    }

    void ColourList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ColourList.SelectedItem is not ColourItem item) return;
        ColourName.Text = item.Name;
        RSlider.Value = item.Value.R;
        GSlider.Value = item.Value.G;
        BSlider.Value = item.Value.B;
        ShowColour();
        DeleteColourButton.IsEnabled = item.IsUser;
    }

    Rgb SliderColour => new((byte)RSlider.Value, (byte)GSlider.Value, (byte)BSlider.Value);

    void ColourSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ColourPreview == null || HexBox == null) return;
        ShowColour();
    }

    void ShowColour()
    {
        var c = SliderColour;
        ColourPreview.Fill = CabButtonVm.BrushOf(c);
        RValue.Text = c.R.ToString();
        GValue.Text = c.G.ToString();
        BValue.Text = c.B.ToString();
        if (!HexBox.IsKeyboardFocused) HexBox.Text = c.ToString();
    }

    void HexBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var t = HexBox.Text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        if (Palette.ParseValue(t) is { } c)
        {
            RSlider.Value = c.R;
            GSlider.Value = c.G;
            BSlider.Value = c.B;
        }
        ShowColour();
    }

    void SaveColour_Click(object sender, RoutedEventArgs e)
    {
        var name = ColourName.Text.Trim();
        if (name.Length == 0 || name.Contains('#') || name.Contains(','))
        {
            Problem("Give the colour a name (without # or commas).");
            return;
        }
        var user = Safe(() => _config.UserColours, "colours.json");
        if (user == null) return;
        user[name] = SliderColour.ToString();
        _config.Write(_config.ColoursFile, user);
        Saved($"the colour {name}");
        AfterColoursChanged(name);
    }

    void DeleteColour_Click(object sender, RoutedEventArgs e)
    {
        if (ColourList.SelectedItem is not ColourItem { IsUser: true } item) return;
        var user = Safe(() => _config.UserColours, "colours.json");
        if (user == null) return;
        user.Remove(item.Name);
        _config.Write(_config.ColoursFile, user);
        Saved("your colours");
        AfterColoursChanged(null);
    }

    void AfterColoursChanged(string? select)
    {
        LoadColours(select);
        BuildPalettes();
        DrawGamePanel();
    }

    void ShowColour_Click(object sender, RoutedEventArgs e)
    {
        var c = SliderColour;
        Send(new[] { "set" }.Concat(_cabinet.Buttons.Select(b => $"{b.Name}={c}")).ToArray());
    }

    // ================================================================== tabs, folders, updates

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs || !_ready) return;
        if (Tabs.SelectedIndex != 2) StopPlaying();
        if (Tabs.SelectedIndex == 1) { DrawGamePanel(); ShowOnCabinet(); }
        if (Tabs.SelectedIndex == 2) DrawAnimPanel();
    }

    void RetroBatBox_LostFocus(object sender, RoutedEventArgs e) => SetRetroBat(RetroBatBox.Text.Trim());

    void ChooseRetroBat_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Where is RetroBat?" };
        if (Directory.Exists(_setup.RetroBatFolder)) dialog.InitialDirectory = _setup.RetroBatFolder;
        if (dialog.ShowDialog(this) == true) SetRetroBat(dialog.FolderName);
    }

    void SetRetroBat(string folder)
    {
        RetroBatBox.Text = folder;
        if (folder == _setup.RetroBatFolder) return;
        if (folder.Length > 0 && !Directory.Exists(RetroBatGames.RomsFolder(folder)))
            Problem("That folder has no roms folder in it. Pick the main RetroBat folder (the one with RetroBat.exe).");
        _setup.RetroBatFolder = folder;
        _setup.Save(_config);
        LoadSystems();
        ShowRetroBatState();
    }

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { /* nothing to open it with */ }
    }

    void OpenSettings_Click(object sender, RoutedEventArgs e) => Open(_config.Path);

    void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(LogPath)) Open(LogPath);
        else Problem("There's no log yet. It starts when the lights run for the first time.");
    }

    void OpenRepo_Click(object sender, RoutedEventArgs e) => Open(AppInfo.RepoUrl);

    async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdates(quiet: false);

    async System.Threading.Tasks.Task CheckForUpdates(bool quiet)
    {
        UpdateText.Text = "Checking...";
        var (update, problem) = await UpdateCheck.CheckAsync(AppInfo.Version);
        if (update != null)
        {
            UpdateText.Text = $"Version {update.Version} is out.";
            UpdateButton.Tag = update.Url;
            UpdateButton.Content = $"Version {update.Version} is out";
            UpdateButton.Visibility = Visibility.Visible;
        }
        else UpdateText.Text = problem ?? $"You have the newest version ({AppInfo.Version}).";
        if (quiet && update == null) UpdateText.Text = "";
    }

    void UpdateButton_Click(object sender, RoutedEventArgs e) => Open(UpdateButton.Tag as string ?? AppInfo.ReleasesUrl);

    void ShowRetroBatState()
    {
        var rb = _setup.RetroBatFolder;
        bool found = rb.Length > 0 && Directory.Exists(RetroBatGames.RomsFolder(rb));
        ConnectButton.IsEnabled = found;
        DisconnectButton.IsEnabled = false;
        OtherScriptsBox.Visibility = Visibility.Collapsed;
        if (!found)
        {
            RetroBatState.Text = "RetroBat wasn't found. Choose its folder above first.";
            return;
        }

        RetroBatScripts.State state;
        try { state = RetroBatScripts.Check(rb); }
        catch (Exception ex) { RetroBatState.Text = "Couldn't look at RetroBat's scripts: " + ex.Message; return; }

        bool sameExe = state.ExeInScripts != null && string.Equals(Path.GetFullPath(state.ExeInScripts), Path.GetFullPath(EngineLink.ExePath), StringComparison.OrdinalIgnoreCase);
        if (state.Connected && sameExe)
        {
            RetroBatState.Text = "Connected. RetroBat tells the lights what's happening.";
            ConnectButton.Content = "Connect again";
        }
        else if (state.Connected || state.PartlyConnected)
        {
            RetroBatState.Text = state.ExeInScripts != null && !sameExe
                ? $"Connected to a BatLedLights in another folder ({state.ExeInScripts}). Connect again to use this one."
                : "Only partly connected. Connect again to finish.";
            ConnectButton.Content = "Connect again";
        }
        else
        {
            RetroBatState.Text = "Not connected yet.";
            ConnectButton.Content = "Connect";
        }
        DisconnectButton.IsEnabled = state.Connected || state.PartlyConnected;

        var off = Directory.Exists(RetroBatScripts.ScriptsFolder(rb)) &&
                  Directory.GetDirectories(RetroBatScripts.ScriptsFolder(rb))
                      .Any(d => File.Exists(Path.Combine(d, RetroBatScripts.OtherScriptName + RetroBatScripts.SwitchedOff)));
        if (state.OtherScripts.Count > 0)
        {
            OtherScriptsBox.Visibility = Visibility.Visible;
            OtherScriptsText.Text = $"RetroBat also has {state.OtherScripts.Count} BatLedBlinky script{(state.OtherScripts.Count == 1 ? "" : "s")} that send the same events to LEDBlinky. With both running they'll fight over the lights. Switching them off renames them, so they can be switched back on.";
            OthersOffButton.Visibility = Visibility.Visible;
            OthersOnButton.Visibility = Visibility.Collapsed;
        }
        else if (off)
        {
            OtherScriptsBox.Visibility = Visibility.Visible;
            OtherScriptsText.Text = "BatLedBlinky's LEDBlinky scripts are switched off.";
            OthersOffButton.Visibility = Visibility.Collapsed;
            OthersOnButton.Visibility = Visibility.Visible;
        }
    }

    void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(EngineLink.ExePath))
        {
            Problem("BatLedLights.exe needs to be in the same folder as this window before RetroBat can be connected to it.");
            return;
        }
        try
        {
            RetroBatScripts.Connect(_setup.RetroBatFolder, EngineLink.ExePath);
            Saved("the RetroBat connection");
        }
        catch (Exception ex) { Problem("Couldn't add the scripts: " + ex.Message); }
        ShowRetroBatState();
    }

    void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        try { RetroBatScripts.Disconnect(_setup.RetroBatFolder); FooterText.Text = "RetroBat is no longer connected."; }
        catch (Exception ex) { Problem("Couldn't remove the scripts: " + ex.Message); }
        ShowRetroBatState();
    }

    void OthersOff_Click(object sender, RoutedEventArgs e)
    {
        try { RetroBatScripts.SwitchOtherScriptsOff(_setup.RetroBatFolder); FooterText.Text = "The LEDBlinky scripts are switched off."; }
        catch (Exception ex) { Problem("Couldn't switch them off: " + ex.Message); }
        ShowRetroBatState();
    }

    void OthersOn_Click(object sender, RoutedEventArgs e)
    {
        try { RetroBatScripts.SwitchOtherScriptsOn(_setup.RetroBatFolder); FooterText.Text = "The LEDBlinky scripts are switched back on."; }
        catch (Exception ex) { Problem("Couldn't switch them on: " + ex.Message); }
        ShowRetroBatState();
    }

    void TrayBox_Click(object sender, RoutedEventArgs e)
    {
        var s = Safe(() => _config.Settings, "settings.json");
        if (s == null) return;
        s.TrayIcon = TrayBox.IsChecked == true;
        _config.Write(_config.SettingsFile, s);
        Saved("the tray icon setting");
    }

    void AutoUpdateBox_Click(object sender, RoutedEventArgs e)
    {
        _setup.CheckForUpdates = AutoUpdateBox.IsChecked == true;
        _setup.Save(_config);
    }
}
