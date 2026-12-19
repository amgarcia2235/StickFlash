using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>One plain window in the style of Rufus: Drive Properties, Format Options, Status, then START.
/// Controls are made once and updated in place, so a drop-down stays open while the disk list refreshes.</summary>
sealed class MainWindow : Window
{
    /// <summary>What START makes. The first four use the firmware library; the rest are Rufus's own choices.</summary>
    enum Make { Menu, Single, Auto, Iso, FreeDos, UefiShell, Image, Blank }

    static readonly (Make Make, string Text)[] Makes =
    {
        (Make.Menu, "Firmware stick: menu (many boards)"),
        (Make.Single, "Firmware stick: single board"),
        (Make.Auto, "Firmware stick: auto-flash one board"),
        (Make.Iso, "iKVM ISO file (no USB stick)"),
        (Make.FreeDos, "FreeDOS"),
        (Make.UefiShell, "UEFI shell"),
        (Make.Image, "Disk or ISO image (please select)"),
        (Make.Blank, "Non bootable"),
    };

    readonly LibraryModel M;
    public StickSession Session { get; } = new();
    StickSession S => Session;

    // Drive Properties
    readonly ComboBox _device = new() { Height = 24 };
    readonly ComboBox _boot = new() { Height = 24 };
    readonly Button _select = new() { Content = "SELECT", Width = 76, Height = 24, Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBox _filter = new() { Height = 22, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _filterHint = new() { Text = "Search boards", Foreground = Brushes.Gray, IsHitTestVisible = false, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _boards = new();
    readonly ScrollViewer _boardScroll = new() { Height = 178, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Border _boardBox = new() { BorderBrush = new SolidColorBrush(Color.FromRgb(0xAB, 0xAD, 0xB3)), BorderThickness = new Thickness(1), Background = Brushes.White };
    readonly TextBlock _boardsLabel = new() { Text = "Boards" };
    readonly FrameworkElement _boardSection;
    readonly ComboBox _scheme = new() { Height = 24 };
    readonly ComboBox _target = new() { Height = 24, IsEnabled = false };

    // Format Options
    readonly TextBox _label = new() { Height = 24, MaxLength = 11, CharacterCasing = CharacterCasing.Upper, VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox _fileSystem = new() { Height = 24 };
    readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) };

    // Status
    readonly ProgressBar _progress = new() { Height = 24, Minimum = 0, Maximum = 1 };
    readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _notes = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly Button _start = new() { Content = "START", Width = 86, Height = 26 };
    readonly Button _close = new() { Content = "CLOSE", Width = 86, Height = 26, Margin = new Thickness(8, 0, 0, 0) };
    readonly TextBlock _footer = new() { Foreground = Brushes.DimGray, Margin = new Thickness(8, 3, 8, 3) };
    readonly List<Button> _tools = new();

    Make _make = Make.Menu;
    FormatOptions _format = new(Name: "USB STICK");
    ImageKind? _imageKind;
    string? _imageProblem;
    /// <summary>The version picked in a row whose board isn't ticked yet.</summary>
    readonly Dictionary<string, string> _rowVersion = new();
    bool _updating;
    bool _queued;
    string _planKey = "", _listKey = "";
    bool _pollingImages;

    public MainWindow(LibraryModel model)
    {
        M = model;
        Title = $"StickFlash {typeof(MainWindow).Assembly.GetName().Version?.ToString(2)}";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
        Icon = AppIcon.Image(64);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        _boardSection = BoardSection();
        Content = Build();
        Wire();
        Update();
    }

    // MARK: Layout

    UIElement Build()
    {
        var page = new StackPanel { Margin = new Thickness(14, 8, 14, 10) };

        page.Children.Add(Heading("Drive Properties"));
        page.Children.Add(Label("Device"));
        page.Children.Add(WithButton(_device, Tool(G.Refresh, "Look for USB sticks again", () => S.StartPolling(M.AllowDiskImages), margin: 6)));
        page.Children.Add(Label("Boot selection"));
        page.Children.Add(WithButton(_boot, _select));
        page.Children.Add(_boardSection);
        page.Children.Add(TwoColumns(("Partition scheme", _scheme), ("Target system", _target)));

        page.Children.Add(Heading("Format Options"));
        page.Children.Add(TwoColumns(("Volume label", _label), ("File system", _fileSystem)));
        page.Children.Add(_hint);

        page.Children.Add(Heading("Status"));
        var bar = new Grid();
        bar.Children.Add(_progress);
        bar.Children.Add(_status);
        page.Children.Add(bar);

        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_start);
        right.Children.Add(_close);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(Tool(G.Folder, "Choose the firmware folder (Ctrl+O)", ChooseLibrary));
        tools.Children.Add(Tool(G.Info, "About the board: how it flashes and the steps at the server (Ctrl+I)", ShowBoardInfo));
        tools.Children.Add(Tool(G.Edit, "Edit the board's stickflash.json (Ctrl+E)", EditCatalog));
        tools.Children.Add(Tool(G.Settings, "Settings (Ctrl+,)", OpenSettings));
        tools.Children.Add(_notes);
        buttons.Children.Add(tools);
        page.Children.Add(buttons);

        var footer = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xD5, 0xD5)), BorderThickness = new Thickness(0, 1, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)), Child = _footer,
        };
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(page);
        return root;
    }

    FrameworkElement BoardSection()
    {
        var filter = new Grid { Width = 190 };
        filter.Children.Add(_filter);
        filter.Children.Add(_filterHint);
        var head = new DockPanel { Margin = new Thickness(0, 8, 0, 3) };
        DockPanel.SetDock(filter, Dock.Right);
        head.Children.Add(filter);
        _boardsLabel.VerticalAlignment = VerticalAlignment.Bottom;
        head.Children.Add(_boardsLabel);
        _boardScroll.Content = _boards;
        _boardBox.Child = _boardScroll;
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(_boardBox);
        return stack;
    }

    static UIElement Heading(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 17, Margin = new Thickness(0, 10, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        var line = new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var dock = new DockPanel();
        DockPanel.SetDock(t, Dock.Left);
        dock.Children.Add(t);
        dock.Children.Add(line);
        return dock;
    }

    static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 6, 0, 3) };

    static UIElement WithButton(FrameworkElement main, FrameworkElement button)
    {
        var dock = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        dock.Children.Add(button);
        dock.Children.Add(main);
        return dock;
    }

    static UIElement TwoColumns((string Label, FrameworkElement Control) left, (string Label, FrameworkElement Control) right)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var l = new StackPanel();
        l.Children.Add(Label(left.Label));
        l.Children.Add(left.Control);
        var r = new StackPanel();
        r.Children.Add(Label(right.Label));
        r.Children.Add(right.Control);
        Grid.SetColumn(r, 2);
        grid.Children.Add(l);
        grid.Children.Add(r);
        return grid;
    }

    Button Tool(string glyph, string tip, Action action, double margin = 0)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 14 },
            Width = 28, Height = 26, ToolTip = tip, Margin = new Thickness(margin, 0, margin == 0 ? 4 : 0, 0),
        };
        ToolTipService.SetShowOnDisabled(b, true);
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => action();
        _tools.Add(b);
        return b;
    }

    // MARK: Events

    void Wire()
    {
        _boot.ItemsSource = Makes.Select(m => m.Text).ToList();
        _boot.SelectedIndex = 0;
        _boot.SelectionChanged += (_, _) => { if (!_updating && _boot.SelectedIndex >= 0) ChooseMake(Makes[_boot.SelectedIndex].Make); };
        _select.Click += (_, _) => ChooseImage();
        _device.SelectionChanged += (_, _) =>
        {
            if (_updating || _device.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            S.SelectDisk(id);
        };
        _scheme.SelectionChanged += (_, _) =>
        {
            if (_updating || _scheme.SelectedIndex < 0 || !IsFormat) return;
            _format = (_format with { Scheme = _format.Schemes[_scheme.SelectedIndex] }).Checked();
            Queue();
        };
        _fileSystem.SelectionChanged += (_, _) =>
        {
            if (_updating || _fileSystem.SelectedIndex < 0 || !IsFormat) return;
            _format = (_format with { FileSystem = _format.FileSystems[_fileSystem.SelectedIndex] }).Checked();
            Queue();
        };
        _label.TextChanged += (_, _) => { if (!_updating && IsFormat) _format = _format with { Name = _label.Text }; };
        _filter.TextChanged += (_, _) =>
        {
            _filterHint.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            M.Search(_filter.Text);
        };
        _start.Click += (_, _) => Start();
        _close.Click += (_, _) => Close();

        M.Changed += Queue;
        M.Error += message => MessageBox.Show(this, message, "StickFlash", MessageBoxButton.OK, MessageBoxImage.Warning);
        S.Changed += Queue;
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Closed += (_, _) => S.StopPolling();
        Loaded += (_, _) =>
        {
            if (!M.HasScanned) M.Scan();
            _pollingImages = M.AllowDiskImages;
            S.StartPolling(_pollingImages);
        };
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && !S.IsBusy) { M.Scan(); e.Handled = true; return; }
        if (!Ui.Ctrl) return;
        switch (e.Key)
        {
            case Key.O when !S.IsBusy: ChooseLibrary(); break;
            case Key.R when !S.IsBusy: M.Scan(); break;
            case Key.I: ShowBoardInfo(); break;
            case Key.E when !S.IsBusy: EditCatalog(); break;
            case Key.F: _filter.Focus(); _filter.SelectAll(); break;
            case Key.OemComma: OpenSettings(); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!S.IsWriting) return;
        var answer = MessageBox.Show(this,
            "A stick is still being written. If you close now, it won't be usable until you write it again.\n\nClose anyway?",
            "StickFlash", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }

    // MARK: State

    bool IsFormat => _make is Make.FreeDos or Make.UefiShell or Make.Image or Make.Blank;
    bool UsesBoards => !IsFormat;
    static StickMode ModeOf(Make m) => m switch { Make.Single => StickMode.Single, Make.Auto => StickMode.Auto, Make.Iso => StickMode.Iso, _ => StickMode.Menu };

    void ChooseMake(Make make)
    {
        if (S.IsBusy) return;
        if (make == Make.Image && _format.Image == null) { ChooseImage(); return; }
        if (!IsFormatMake(make) && ModeOf(make).HoldsOneBoard() && S.Picks.Count > 1)
        {
            // Keep the first ticked board, as Rufus keeps one image.
            foreach (var p in S.Picks.Skip(1).ToList()) S.Remove(p.Id);
        }
        _make = make;
        if (IsFormatMake(make))
        {
            var boot = make switch { Make.FreeDos => FormatBoot.FreeDos, Make.UefiShell => FormatBoot.UefiShell, Make.Image => FormatBoot.Image, _ => FormatBoot.Nothing };
            var defaults = new[] { "USB STICK", "FREEDOS", "UEFI SHELL", "STICKFLASH" };
            var name = defaults.Contains(_format.Name) ? boot switch { FormatBoot.FreeDos => "FREEDOS", FormatBoot.UefiShell => "UEFI SHELL", _ => "USB STICK" } : _format.Name;
            _format = (_format with { Boot = boot, Name = name, Image = boot == FormatBoot.Image ? _format.Image : null }).Checked();
        }
        else S.Choose(ModeOf(make));
        Queue();
    }

    static bool IsFormatMake(Make m) => m is Make.FreeDos or Make.UefiShell or Make.Image or Make.Blank;

    void ChooseImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an ISO or a disk image. It isn't changed.",
            Filter = "Disk images (*.iso;*.img;*.raw;*.dd;*.bin)|*.iso;*.img;*.raw;*.dd;*.bin|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) { Queue(); return; }
        try { (_imageKind, _imageProblem) = (ImageFile.Inspect(dialog.FileName), null); }
        catch (Exception e) { (_imageKind, _imageProblem) = (null, e.Message); }
        _format = _format with { Image = dialog.FileName };
        ChooseMake(Make.Image);
    }

    // MARK: Update (model → controls)

    void Queue()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.InvokeAsync(() => { _queued = false; Update(); }, DispatcherPriority.Background);
    }

    void Update()
    {
        if (M.AllowDiskImages != _pollingImages && IsLoaded) { _pollingImages = M.AllowDiskImages; S.StartPolling(_pollingImages); }
        var key = $"{S.Mode}|{string.Join(",", S.Picks.Select(p => p.Id + "#" + p.Version))}|{M.Generation}|{M.Results.Count}";
        if (key != _planKey) { _planKey = key; S.Replan(M); }

        _updating = true;
        try
        {
            var busy = S.IsBusy;
            _boot.SelectedIndex = Array.FindIndex(Makes, m => m.Make == _make);
            if (_make == Make.Image && _format.Image is { } img)
                ((List<string>)_boot.ItemsSource)[6] = Path.GetFileName(img);
            _boot.Items.Refresh();
            _boot.SelectedIndex = Array.FindIndex(Makes, m => m.Make == _make);
            _boot.IsEnabled = !busy;
            _select.IsEnabled = !busy;

            UpdateDevices(busy);
            UpdateBoards(busy);
            UpdateFormat(busy);
            UpdateStatus(busy);
            foreach (var t in _tools) t.IsEnabled = !busy;
            _tools[2].IsEnabled = !busy && CurrentBoard() != null; // edit
            _tools[1].IsEnabled = CurrentBoard() != null;         // info
        }
        finally { _updating = false; }
    }

    void UpdateDevices(bool busy)
    {
        var items = new List<ComboBoxItem>();
        if (_make == Make.Iso)
            items.Add(new ComboBoxItem { Content = "Not needed: START saves an .iso file", Tag = null });
        else if (S.DiskList.Count == 0)
            items.Add(new ComboBoxItem { Content = "Plug in a USB stick (4 GB or bigger)", Tag = null });
        else
            foreach (var d in S.DiskList)
            {
                var vols = d.Volumes.Count == 0 ? "" : " " + string.Join(" ", d.Volumes.Select(v => v.TrimEnd('\\')));
                var problem = S.DiskProblems.GetValueOrDefault(d.Identifier);
                items.Add(new ComboBoxItem
                {
                    Content = $"{d.DisplayName} ({vols.Trim()}{(vols.Length > 0 ? ", " : "")}Disk {d.Number}) [{d.SizeText}]{(d.IsVirtual ? " (disk image)" : "")}"
                              + (problem != null ? " – can't use" : ""),
                    Tag = d.Identifier,
                    IsEnabled = problem == null,
                    ToolTip = problem,
                });
            }
        var same = _device.Items.Count == items.Count
                   && _device.Items.Cast<ComboBoxItem>().Zip(items).All(p => Equals(p.First.Content, p.Second.Content) && p.First.IsEnabled == p.Second.IsEnabled);
        if (!same)
        {
            _device.Items.Clear();
            foreach (var i in items) _device.Items.Add(i);
        }
        var sel = _make == Make.Iso ? 0 : _device.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string?)i.Tag == S.DiskID);
        _device.SelectedIndex = sel >= 0 ? sel : 0;
        _device.IsEnabled = !busy && _make != Make.Iso && S.DiskList.Count > 0;
    }

    void UpdateBoards(bool busy)
    {
        // Always shown, like Rufus's fixed layout; greyed out when the boot selection doesn't use boards.
        _boardSection.IsEnabled = UsesBoards;
        _boardSection.Opacity = UsesBoards ? 1 : 0.5;
        var one = ModeOf(_make).HoldsOneBoard();
        _boardsLabel.Text = !UsesBoards ? "Boards (not used for this boot selection)" : one ? "Board (tick one)" : $"Boards ({S.Picks.Count} ticked)";

        var shown = M.Grouped.SelectMany(g => g.Boards).ToList();
        var key = $"{_planKey}|{M.SearchText}|{M.IsScanning}|{M.HasScanned}|{busy}|{one}|{string.Join(",", _rowVersion)}";
        if (key == _listKey) return;
        _listKey = key;
        var offset = _boardScroll.VerticalOffset;
        _boards.Children.Clear();
        if (!M.LibraryExists) _boards.Children.Add(Empty($"Firmware folder not found: {M.Root}. Choose it with the folder button below."));
        else if (!M.HasScanned) _boards.Children.Add(Empty("Reading the firmware folder…"));
        else if (M.Results.Count == 0) _boards.Children.Add(Empty("No boards found. Put each board's files in a vendor folder, such as Supermicro\\X11SSL-F, then press F5."));
        else if (shown.Count == 0) _boards.Children.Add(Empty($"No board matches “{M.SearchText}”."));
        foreach (var r in shown) _boards.Children.Add(BoardRow(r, busy));
        Dispatcher.InvokeAsync(() => _boardScroll.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
    }

    static UIElement Empty(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(8) };

    UIElement BoardRow(ScanResult r, bool busy)
    {
        var picked = S.Contains(r.Id);
        var blocked = M.CantUse(r);
        var version = S.VersionOf(r.Id) ?? _rowVersion.GetValueOrDefault(r.Id) ?? r.Catalog.Bios.FirstOrDefault()?.Version;
        var entry = r.Catalog.Bios.FirstOrDefault(b => b.Version == version);

        var grid = new Grid { Margin = new Thickness(4, 1, 4, 1), Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });

        var warn = !blocked && (r.Warnings.Count > 0 || M.ReadFirst.Contains(r.Id) || entry?.Status == ReleaseStatus.Beta);
        var check = new CheckBox
        {
            IsChecked = picked,
            IsEnabled = !busy && !blocked,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = $"{r.Catalog.Vendor.Raw()} {r.Catalog.DisplayName}" + (blocked ? "  (BIOS image missing)" : "") + (warn ? "  ⚠" : ""),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = blocked ? Brushes.Gray : Brushes.Black,
            },
            ToolTip = blocked ? "The BIOS image isn't in the folder, so it can't go on a stick."
                : warn ? "Read the board's notes first: select it and press the i button." : null,
        };
        ToolTipService.SetShowOnDisabled(check, true);
        check.Checked += (_, _) => { if (!_updating) Tick(r, version); };
        check.Unchecked += (_, _) => { if (!_updating) S.Remove(r.Id); };
        grid.Children.Add(check);

        UIElement versionCell;
        if (r.Catalog.Bios.Count > 1)
        {
            var box = new ComboBox { ItemsSource = r.Catalog.Bios.Select(b => b.Version).ToList(), SelectedItem = version, Height = 22, IsEnabled = !busy, FontSize = 11 };
            box.SelectionChanged += (_, _) =>
            {
                if (_updating || box.SelectedItem is not string v) return;
                _rowVersion[r.Id] = v;
                if (S.Contains(r.Id)) S.Add(r, v); else Queue();
            };
            versionCell = box;
        }
        else versionCell = new TextBlock { Text = version != null ? $"BIOS {version}" : "no BIOS", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
        Grid.SetColumn(versionCell, 1);
        grid.Children.Add(versionCell);

        var boot = new TextBlock { Text = entry == null ? "" : entry.Boot == BootMode.Legacy ? "Legacy" : "UEFI", Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(boot, 2);
        grid.Children.Add(boot);

        grid.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { _infoFor = r.Id; ShowBoardInfo(); } else _infoFor = r.Id; };
        Ui.OnRightClick(grid, ("About this board…", () => { _infoFor = r.Id; ShowBoardInfo(); }),
            ("Edit stickflash.json…", () => { _infoFor = r.Id; EditCatalog(); }),
            ("Show in File Explorer", () => LibraryModel.Reveal(r.Folder)));
        return grid;
    }

    /// <summary>A one-board stick holds the board just ticked; a menu stick adds it.</summary>
    void Tick(ScanResult r, string? version)
    {
        if (ModeOf(_make).HoldsOneBoard())
            foreach (var p in S.Picks.Where(p => p.Id != r.Id).ToList()) S.Remove(p.Id);
        S.Add(r, version);
        _infoFor = r.Id;
    }

    void UpdateFormat(bool busy)
    {
        var exact = _make == Make.Image && _imageKind == ImageKind.Exact;
        string[] schemes, systems;
        int scheme, system;
        if (IsFormat)
        {
            schemes = _format.Schemes.Select(s => s == FormatScheme.Mbr ? "MBR" : "GPT").ToArray();
            scheme = Array.IndexOf(_format.Schemes, _format.Scheme);
            systems = _format.FileSystems.Select(FsName).ToArray();
            system = Array.IndexOf(_format.FileSystems, _format.FileSystem);
            if (!_label.IsKeyboardFocused) _label.Text = _format.Name;
        }
        else
        {
            // Firmware sticks come from the boot template; an ISO is an ISO.
            schemes = new[] { _make == Make.Iso ? "ISO 9660 (El Torito)" : "MBR" };
            systems = new[] { _make == Make.Iso ? "ISO 9660" : "FAT32" };
            scheme = system = 0;
            _label.Text = _make == Make.Iso ? "" : "STICKFLASH";
        }
        Fill(_scheme, exact ? new[] { "As in the image" } : schemes, exact ? 0 : scheme);
        Fill(_fileSystem, exact ? new[] { "As in the image" } : systems, exact ? 0 : system);
        _scheme.IsEnabled = !busy && IsFormat && !exact && schemes.Length > 1;
        _fileSystem.IsEnabled = !busy && IsFormat && !exact && systems.Length > 1;
        _label.IsEnabled = !busy && IsFormat && !exact;

        var targets = _make switch
        {
            Make.FreeDos => "BIOS (legacy)",
            Make.UefiShell => "UEFI (Secure Boot off)",
            Make.Image => exact ? "As in the image" : "UEFI",
            Make.Blank => "Not bootable",
            _ => S.Selections(M.Results) switch
            {
                { Count: 0 } => "BIOS or UEFI",
                var sels when sels.All(s => s.Entry.Boot == BootMode.Legacy) => "BIOS (legacy)",
                var sels when sels.All(s => s.Entry.Boot != BootMode.Legacy) => "UEFI (Secure Boot off)",
                _ => "BIOS or UEFI",
            },
        };
        Fill(_target, new[] { targets }, 0);

        _hint.Text = _make switch
        {
            Make.Menu => "A NY1-style menu: pick the board, back up, then flash at the server. Every flash is a full wipe of the BIOS settings.",
            Make.Single => "The menu with one board, plus the BIOS file at the root for ASRock Instant Flash.",
            Make.Auto => "Boots, shows what it will flash, waits for one key, backs up, flashes and writes RESULT.TXT.",
            Make.Iso => "A file to mount in the BMC's remote console (iKVM virtual media). It can't save a BIOS backup.",
            Make.FreeDos => "Starts to a DOS prompt. Needs legacy boot at the server.",
            Make.UefiShell => "Starts to the UEFI Shell> prompt. Needs UEFI boot with Secure Boot off.",
            Make.Image => _imageProblem ?? (exact ? "The image is written as it is, then read back and compared."
                                                  : "The ISO's files are copied to a FAT32 stick. It starts in UEFI mode only."),
            _ => _format.FileSystem == FormatFileSystem.Fat32 ? "FAT32 works everywhere but can't hold files over 4 GB."
                : $"{FsName(_format.FileSystem)} holds big files. Servers and DOS can't start from it, and most can't read it.",
        };
        _hint.Foreground = _make == Make.Image && _imageProblem != null ? Brushes.Firebrick : Brushes.DimGray;
    }

    static string FsName(FormatFileSystem f) => f switch { FormatFileSystem.ExFat => "exFAT", FormatFileSystem.Ntfs => "NTFS", _ => "FAT32 (Default)" };

    static void Fill(ComboBox box, string[] items, int selected)
    {
        if (box.Items.Count != items.Length || !box.Items.Cast<object>().Select(o => o.ToString()).SequenceEqual(items))
        {
            box.Items.Clear();
            foreach (var i in items) box.Items.Add(i);
        }
        box.SelectedIndex = Math.Max(0, selected);
    }

    void UpdateStatus(bool busy)
    {
        var green = new SolidColorBrush(Color.FromRgb(0x06, 0xB0, 0x25));
        var notes = UsesBoards && S.Picks.Count > 0 ? S.Plan.Warnings.ToList() : new List<string>();
        var problems = UsesBoards && S.Picks.Count > 0 ? S.Problems(M) : new List<string>();

        if (S.TemplateBuilding)
        {
            _progress.IsIndeterminate = true;
            _status.Text = S.TemplateMessage ?? "Building the boot template…";
        }
        else if (S.Run is StickSession.Writing)
        {
            _progress.IsIndeterminate = false;
            _progress.Value = S.Progress;
            _progress.Foreground = green;
            var phase = S.IsFormat ? new[] { "Checking", "Formatting", "Copying files", "Reading back", "Finishing" }[(int)S.Phase] : S.Phase.Title();
            _status.Text = $"{phase}: {(int)Math.Round(S.Progress * 100)}%";
        }
        else
        {
            _progress.IsIndeterminate = false;
            var reason = WhyNot(problems);
            _progress.Value = reason == null || S.Run is StickSession.Done or StickSession.IsoDone or StickSession.Formatted ? 1 : 0;
            _progress.Foreground = green;
            _status.Text = S.Run switch
            {
                StickSession.Failed => "FAILED – see the message",
                _ when reason != null => reason,
                _ => "READY",
            };
        }

        _notes.Inlines.Clear();
        if (problems.Count > 0 || notes.Count > 0)
        {
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(
                problems.Count > 0 ? $"Can't {(_make == Make.Iso ? "save" : "write")} yet" : notes.Count == 1 ? "1 note" : $"{notes.Count} notes"))
            {
                Foreground = problems.Count > 0 ? Brushes.Firebrick : Brushes.RoyalBlue,
            };
            link.Click += (_, _) => MessageBox.Show(this, string.Join("\n\n", problems.Select(p => "✖ " + p).Concat(notes)),
                problems.Count > 0 ? "What stops this stick" : "Notes for this stick", MessageBoxButton.OK, problems.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            _notes.Inlines.Add(link);
        }

        _start.IsEnabled = !busy && !S.TemplateBuilding && (WhyNot(problems) == null || NeedsTemplate);
        _start.Content = _make == Make.Iso ? "SAVE…" : "START";
        _close.IsEnabled = true;

        var boards = M.HasScanned ? $"{M.Results.Count} boards in {Path.GetFileName(M.Root.TrimEnd('\\', '/'))}" : "Reading the firmware folder…";
        var sticks = S.DiskList.Count == 1 ? "1 device found" : $"{S.DiskList.Count} devices found";
        _footer.Text = $"{boards}   ·   {sticks}";
    }

    /// <summary>Firmware sticks, ISOs, FreeDOS and the UEFI shell all start from the boot template.</summary>
    bool NeedsTemplate => !S.TemplateReady && (UsesBoards || _make is Make.FreeDos or Make.UefiShell);

    /// <summary>Why START can't run yet, in a few words for the status bar; null when it can.</summary>
    string? WhyNot(List<string> problems)
    {
        if (_make != Make.Iso && S.Disk == null) return S.DiskList.Count == 0 ? "Plug in a USB stick" : "Choose a device";
        if (IsFormat)
        {
            if (_make == Make.Image && (_format.Image == null || _imageProblem != null)) return "Choose a usable image";
            if (NeedsTemplate) return "Press START to set up the boot template";
            return null;
        }
        if (S.Picks.Count == 0) return ModeOf(_make).HoldsOneBoard() ? "Tick a board" : "Tick one or more boards";
        if (problems.Count > 0) return "Can't make this stick: see the red link";
        if (NeedsTemplate) return "Press START to set up the boot template";
        return null;
    }

    // MARK: START

    void Start()
    {
        if (S.IsBusy) return;
        if (NeedsTemplate) { SetUpTemplate(); return; }

        if (_make == Make.Iso)
        {
            if (!S.CanWrite(M) || S.Selections(M.Results).FirstOrDefault() is not { } pick) return;
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var dialog = new SaveFileDialog
            {
                Title = "Save the ISO. Mount it in the BMC's remote console.",
                FileName = IsoWriter.FileName(pick), DefaultExt = ".iso", Filter = "Disc images (*.iso)|*.iso",
                InitialDirectory = Directory.Exists(downloads) ? downloads : null,
            };
            if (dialog.ShowDialog(this) == true) { _waiting = true; S.SaveIso(M, dialog.FileName); }
            return;
        }

        if (S.Disk is not { } d) return;
        if (UsesBoards && !S.CanWrite(M)) return;
        S.Confirming = true;
        var answer = MessageBox.Show(this,
            $"WARNING: ALL DATA ON DEVICE '{d.DisplayName}' ({d.SizeText}, Disk {d.Number}) WILL BE DESTROYED.\n\n{d.ContentsText}\n\n"
            + "To continue with this operation, click OK. To quit, click Cancel.\n\nWindows asks for permission (UAC) to write the stick.",
            "StickFlash", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        S.Confirming = false;
        if (answer != MessageBoxResult.OK) return;
        _waiting = true;
        if (IsFormat) S.Format(_format.Checked(), d, M.AllowDiskImages);
        else S.Write(M, d);
    }

    /// <summary>The finished message, shown once per START.</summary>
    bool _waiting;

    void SetUpTemplate()
    {
        var ny1 = AppSettings.DefaultNY1Image;
        if (File.Exists(ny1))
        {
            var answer = MessageBox.Show(this,
                $"Sticks start from a boot template made from your NY1 stick image:\n\n{ny1}\n\nStickFlash works on a copy; the image isn't changed. Make the template now? Press START again when it's done.",
                "StickFlash: one-time setup", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.Yes) { S.BuildTemplate(ny1); return; }
            if (answer == MessageBoxResult.Cancel) return;
        }
        var folder = Path.GetDirectoryName(ny1);
        var dialog = new OpenFileDialog
        {
            Title = "Choose the NY1 stick image (.img). StickFlash works on a copy.",
            Filter = "Disk images (*.img)|*.img|All files (*.*)|*.*",
            InitialDirectory = folder != null && Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) == true) S.BuildTemplate(dialog.FileName);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        S.Changed += ShowOutcome;
    }

    void ShowOutcome()
    {
        if (!_waiting || S.IsBusy) return;
        switch (S.Run)
        {
            case StickSession.Done d:
                _waiting = false;
                Dispatcher.InvokeAsync(() => StepsWindow.Show(this, "Stick ready",
                    $"All {d.Report.FilesVerified} files were read back and match. " + (d.Report.Ejected ? "You can unplug it now." : "Eject it before you unplug it."),
                    d.Instructions));
                break;
            case StickSession.IsoDone d:
                _waiting = false;
                Dispatcher.InvokeAsync(() => StepsWindow.Show(this, "ISO ready",
                    $"All {d.Report.FilesVerified} files were read back and match. Saved as {d.Report.Path}.", d.Instructions, d.Report.Path));
                break;
            case StickSession.Formatted f:
                _waiting = false;
                Dispatcher.InvokeAsync(() => StepsWindow.Show(this, "Format finished", FormatSummary(f.Report), "", f.Report.Drive));
                break;
            case StickSession.Failed f:
                _waiting = false;
                Dispatcher.InvokeAsync(() => MessageBox.Show(this,
                    f.Message + "\n\nDon't use this stick at a server. Nothing on this PC or in the firmware folder was changed.",
                    "StickFlash: the stick wasn't finished", MessageBoxButton.OK, MessageBoxImage.Error));
                break;
        }
    }

    static string FormatSummary(FormatReport r)
    {
        var o = r.Options;
        var what = o.Boot switch
        {
            FormatBoot.FreeDos => "FreeDOS stick. Copy your DOS tools onto it (short names, like FLASH.EXE). At the server, pick the stick's entry WITHOUT \"UEFI\"; you get a C:\\> prompt.",
            FormatBoot.UefiShell => "UEFI shell stick. Copy your .efi and .nsh files onto it. At the server, turn Secure Boot off and pick the stick's \"UEFI:\" entry. At Shell>, type fs0: then ls.",
            FormatBoot.Image when r.Files > 0 => $"All {r.Files} files were read back and match. At the server, pick the stick's \"UEFI:\" entry. It doesn't start in legacy mode.",
            FormatBoot.Image => "The image was written and read back. At the server, pick the stick in the boot menu. If Windows offers to format the stick, choose Cancel.",
            _ => $"An empty {FsName(o.FileSystem).Replace(" (Default)", "")} stick.",
        };
        return (r.Drive == null ? "" : $"It's at {r.Drive}. ") + what + " Use Safely Remove Hardware before unplugging.";
    }

    // MARK: Tools

    /// <summary>The board the i and edit buttons are about: the last one clicked or ticked.</summary>
    string? _infoFor;

    ScanResult? CurrentBoard() =>
        M.Results.FirstOrDefault(r => r.Id == _infoFor) ?? (S.Picks.Count > 0 ? M.Results.FirstOrDefault(r => r.Id == S.Picks[^1].Id) : null);

    void ShowBoardInfo()
    {
        if (CurrentBoard() is not { } r) { MessageBox.Show(this, "Click a board in the list first.", "StickFlash"); return; }
        var v = S.VersionOf(r.Id) ?? _rowVersion.GetValueOrDefault(r.Id);
        StepsWindow.Show(this, $"{r.Catalog.Vendor.Raw()} {r.Catalog.DisplayName}", "", BoardText.Describe(r, v, M), r.Folder, isBoard: true);
    }

    public void ChooseLibrary()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder that holds the vendor folders (Supermicro, ASRock Rack, Gigabyte, MSI…)",
            InitialDirectory = M.LibraryExists ? M.Root : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) == true) M.SetRoot(dialog.FolderName);
    }

    void OpenSettings() => new SettingsWindow(M, this) { Owner = this }.ShowDialog();

    void EditCatalog()
    {
        if (S.IsBusy || CurrentBoard() is not { } r) return;
        var editor = new CatalogEditorWindow(r.Catalog) { Owner = this };
        if (editor.ShowDialog() == true)
        {
            M.Update(r.Id, editor.Result);
            M.Save(r.Id);
        }
    }
}
