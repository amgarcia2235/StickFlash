using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The library window: sidebar of boards, then the overview or a board page (Mac: ContentView).</summary>
sealed partial class MainWindow : Window
{
    readonly LibraryModel M;
    readonly TextBox _search = new() { FontSize = 13 };
    readonly StackPanel _sidebarList = new() { Margin = new Thickness(8, 0, 8, 8) };
    readonly ContentControl _sidebarOverlay = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly ContentControl _sidebarFooter = new();
    readonly ScrollViewer _detailScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TextBlock _title = Ui.T("StickFlash", 15, FontWeights.SemiBold, wrap: false);
    readonly TextBlock _subtitle = Ui.T("", 12, fg: Theme.Secondary, wrap: false);
    readonly StackPanel _toolbar = new() { Orientation = Orientation.Horizontal };
    readonly Menu _menu = new() { Background = Theme.WindowBg, Padding = new Thickness(4, 2, 4, 2) };

    bool _renderQueued;
    string? _detailFor;
    int _versionIndex;
    int _columns = 2;
    DateTime _scanStarted = DateTime.MinValue;
    readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow(LibraryModel model)
    {
        M = model;
        Title = "StickFlash";
        Width = 1180;
        Height = 760;
        MinWidth = 960;
        MinHeight = 620;
        Background = Theme.WindowBg;
        FontFamily = Theme.Body;
        Icon = AppIcon.Image(64);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = BuildLayout();

        M.Changed += QueueRender;
        M.Error += message => MessageBox.Show(this, message, "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Warning);
        M.MakeStickRequested += OpenMakeStick;
        _search.TextChanged += (_, _) => M.Search(_search.Text);
        _scanTimer.Tick += (_, _) => { if (M.IsScanning) QueueRender(); else _scanTimer.Stop(); };
        PreviewKeyDown += OnKey;
        _detailScroll.SizeChanged += (_, _) =>
        {
            var cols = _detailScroll.ActualWidth >= 330 * 2 + 14 + 48 ? 2 : 1;
            if (cols != _columns) { _columns = cols; QueueRender(); }
        };
        Loaded += (_, _) =>
        {
            if (!M.HasScanned) { _scanStarted = DateTime.Now; _scanTimer.Start(); M.Scan(); }
            WatchSticks();
        };
        Render();
    }

    // MARK: Layout

    UIElement BuildLayout()
    {
        BuildMenu();
        var root = new DockPanel();
        DockPanel.SetDock(_menu, Dock.Top);
        root.Children.Add(_menu);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290), MinWidth = 250, MaxWidth = 380 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        // Sidebar
        var sidebar = new DockPanel { Background = Theme.SidebarBg };
        var searchBox = Ui.WithPlaceholder(_search, "Search boards or versions", G.Search).Pad(10, 10, 10, 8);
        DockPanel.SetDock(searchBox, Dock.Top);
        sidebar.Children.Add(searchBox);
        DockPanel.SetDock(_sidebarFooter, Dock.Bottom);
        sidebar.Children.Add(_sidebarFooter);
        var listArea = new Grid();
        listArea.Children.Add(new ScrollViewer { Content = _sidebarList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        listArea.Children.Add(_sidebarOverlay);
        sidebar.Children.Add(listArea);
        grid.Children.Add(sidebar);

        var splitter = new GridSplitter { Width = 1, Background = Theme.Separator, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);

        // Detail: title bar with toolbar buttons, then the page
        var detail = new DockPanel();
        var bar = new Border
        {
            BorderBrush = Theme.Separator,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Theme.WindowBg,
            Padding = new Thickness(20, 10, 14, 10),
        };
        var barDock = new DockPanel();
        DockPanel.SetDock(_toolbar, Dock.Right);
        barDock.Children.Add(_toolbar);
        barDock.Children.Add(Ui.V(1, _title, _subtitle));
        bar.Child = barDock;
        DockPanel.SetDock(bar, Dock.Top);
        detail.Children.Add(bar);
        detail.Children.Add(_detailScroll);
        Grid.SetColumn(detail, 2);
        grid.Children.Add(detail);

        root.Children.Add(grid);
        return root;
    }

    MenuItem Item(string header, Action action, string? gesture = null, Func<bool>? enabled = null)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => action();
        if (enabled != null) mi.Tag = enabled;
        return mi;
    }

    void BuildMenu()
    {
        var file = new MenuItem { Header = "_File" };
        file.Items.Add(Item("Make Stick…", () => M.MakeStick(M.Selection), "Ctrl+N", () => M.Results.Count > 0));
        file.Items.Add(Item("Format a USB Stick…", OpenFormat));
        file.Items.Add(new Separator());
        file.Items.Add(Item("Choose Library Folder…", ChooseLibrary, "Ctrl+O"));
        file.Items.Add(Item("Rescan Library", Rescan, "Ctrl+R", () => !M.IsScanning));
        file.Items.Add(new Separator());
        file.Items.Add(Item("Settings…", OpenSettings, "Ctrl+,"));
        file.Items.Add(new Separator());
        file.Items.Add(Item("Exit", Close, "Alt+F4"));

        var board = new MenuItem { Header = "_Board" };
        board.Items.Add(Item("Edit Catalog…", EditCatalog, "Ctrl+E", () => M.Selected != null));
        board.Items.Add(Item("Save Catalog", () => { if (M.Selected is { } r) M.Save(r.Id); }, "Ctrl+S",
            () => M.Selected is { } r && (!r.IsSaved || M.Dirty.Contains(r.Id))));
        board.Items.Add(Item("Show in File Explorer", () => { if (M.Selected is { } r) LibraryModel.Reveal(r.Folder); }, null, () => M.Selected != null));

        foreach (var top in new[] { file, board })
        {
            top.SubmenuOpened += (_, _) =>
            {
                foreach (var mi in top.Items.OfType<MenuItem>())
                    if (mi.Tag is Func<bool> f) mi.IsEnabled = f();
            };
            _menu.Items.Add(top);
        }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (!Ui.Ctrl) return;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        switch (e.Key)
        {
            case Key.N when M.Results.Count > 0: M.MakeStick(M.Selection); break;
            case Key.O: ChooseLibrary(); break;
            case Key.R: Rescan(); break;
            case Key.E when M.Selected != null: EditCatalog(); break;
            case Key.S when M.Selected is { } r: M.Save(r.Id); break;
            case Key.OemComma: OpenSettings(); break;
            case Key.F: _search.Focus(); break;
            default: return;
        }
        e.Handled = true;
    }

    // MARK: Actions

    void Rescan()
    {
        if (M.IsScanning) return;
        _scanStarted = DateTime.Now;
        _scanTimer.Start();
        M.Scan();
    }

    public void ChooseLibrary()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder that holds the vendor folders (Supermicro, ASRock Rack, Gigabyte, MSI…)",
            InitialDirectory = M.LibraryExists ? M.Root : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) == true)
        {
            _scanStarted = DateTime.Now;
            _scanTimer.Start();
            M.SetRoot(dialog.FolderName);
        }
    }

    void OpenSettings() => new SettingsWindow(M, this) { Owner = this }.ShowDialog();

    void EditCatalog()
    {
        if (M.Selected is not { } r) return;
        var editor = new CatalogEditorWindow(r.Catalog) { Owner = this };
        if (editor.ShowDialog() == true) M.Update(r.Id, editor.Result);
    }

    void OpenFormat() => new FormatWindow(M) { Owner = this }.ShowDialog();

    void OpenMakeStick(string? preselect, StickMode? mode)
    {
        if (M.Results.Count == 0) return;
        new MakeStickWindow(M, preselect, mode) { Owner = this }.ShowDialog();
    }

    // MARK: Rendering (rebuilt from the model on every change, like a SwiftUI body)

    void QueueRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.InvokeAsync(() => { _renderQueued = false; Render(); }, DispatcherPriority.Background);
    }

    void Render()
    {
        RenderSidebar();
        RenderTitleBar();
        RenderDetail();
    }

    void RenderTitleBar()
    {
        var selected = M.Selected;
        _title.Text = selected?.Catalog.DisplayName ?? "StickFlash";
        _subtitle.Text = selected?.Catalog.Vendor.Raw() ?? $"{M.Results.Count} boards";
        Title = selected != null ? $"{selected.Catalog.DisplayName} – StickFlash" : "StickFlash";

        _toolbar.Children.Clear();
        if (selected != null)
        {
            var isDirty = M.Dirty.Contains(selected.Id);
            _toolbar.Children.Add(Ui.Btn("Edit Catalog…", EditCatalog, "FlatButton", G.Edit, "Edit the catalog (Ctrl+E)").Pad(0, 0, 14, 0));
            var save = Ui.Btn("Save Catalog", () => M.Save(selected.Id), "FlatButton", G.Save, "Write stickflash.json (Ctrl+S)").Pad(0, 0, 14, 0);
            save.IsEnabled = !selected.IsSaved || isDirty;
            _toolbar.Children.Add(save);
            _toolbar.Children.Add(Ui.Btn("Show in File Explorer", () => LibraryModel.Reveal(selected.Folder), "FlatButton", G.Folder).Pad(0, 0, 22, 0));
        }
        var rescan = Ui.Btn("", Rescan, "FlatButton", G.Refresh, "Rescan the firmware library (Ctrl+R)").Pad(0, 0, 14, 0);
        rescan.IsEnabled = !M.IsScanning;
        _toolbar.Children.Add(rescan);
        _toolbar.Children.Add(Ui.Btn("Format…", OpenFormat, "BaseButton", tip: "Erase a USB stick: leave it blank, or make it start FreeDOS, a UEFI shell, or an ISO").Pad(0, 0, 8, 0));
        var make = Ui.Btn("Make Stick", () => M.MakeStick(), "BaseButton", G.Usb, "Make a USB stick (Ctrl+N)");
        make.IsEnabled = M.Results.Count > 0;
        _toolbar.Children.Add(make);
    }

    // MARK: Sidebar

    void RenderSidebar()
    {
        _sidebarList.Children.Clear();
        foreach (var (vendor, boards) in M.Grouped)
        {
            var header = Ui.Row(new UIElement[] { Ui.T(vendor.Raw(), 12, FontWeights.SemiBold, Theme.Secondary, wrap: false) },
                                new UIElement[] { Ui.T(boards.Count.ToString(), 12, fg: Theme.Secondary, wrap: false) });
            header.Margin = new Thickness(8, 12, 8, 4);
            _sidebarList.Children.Add(header);
            foreach (var r in boards) _sidebarList.Children.Add(BoardRow(r));
        }

        UIElement? overlay = null;
        if (M.IsScanning && M.Results.Count == 0)
            overlay = ScanningPlaceholder();
        else if (M.HasScanned && M.Results.Count == 0 && M.LibraryExists && M.SearchText.Length == 0)
            overlay = Ui.Unavailable(G.Folder, "No boards", "No vendor folders with BIOS files were found.");
        else if (M.SearchText.Length > 0 && M.Filtered.Count == 0)
            overlay = Ui.Unavailable(G.Search, $"No Results for “{M.SearchText}”", "Check the spelling or try a new search.");
        _sidebarOverlay.Content = overlay;

        var footer = new DockPanel { Margin = new Thickness(12, 9, 12, 9) };
        var change = Ui.Btn("Change…", ChooseLibrary);
        change.Padding = new Thickness(8, 2, 8, 2);
        DockPanel.SetDock(change, Dock.Right);
        footer.Children.Add(change);
        var parent = Path.GetDirectoryName(M.Root) ?? "";
        footer.Children.Add(Ui.H(8, Ui.Icon(G.Folder, 14, Theme.Secondary),
            Ui.V(1, Ui.T(Path.GetFileName(M.Root), 13, FontWeights.Medium, wrap: false), Ui.T(Fs.HomeShortened(parent), 11, fg: Theme.Secondary, wrap: false))));
        _sidebarFooter.Content = new Border
        {
            BorderBrush = Theme.Separator,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = Theme.SidebarBg,
            Child = footer,
        };
    }

    UIElement ScanningPlaceholder()
    {
        var spinner = Ui.Spinner(20);
        spinner.HorizontalAlignment = HorizontalAlignment.Center;
        var label = Ui.T("Reading library…", fg: Theme.Secondary);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock? slow = null;
        if (DateTime.Now - _scanStarted > TimeSpan.FromSeconds(8))
        {
            slow = Ui.T("Taking longer than usual. If Windows Security blocked StickFlash from your Documents folder (Controlled folder access), allow it there.", 11, fg: Theme.Secondary);
            slow.TextAlignment = TextAlignment.Center;
            slow.MaxWidth = 220;
            slow.HorizontalAlignment = HorizontalAlignment.Center;
        }
        return Ui.V(10, spinner, label, slow);
    }

    UIElement BoardRow(ScanResult result)
    {
        var entry = result.Catalog.Bios.FirstOrDefault();
        var selected = M.Selection == result.Id;

        var sub = new List<string> { entry != null ? $"BIOS {entry.Version}" : "No BIOS found" };
        if (entry != null) sub.Add(entry.Boot == BootMode.Legacy ? "Legacy" : "UEFI");
        var subtitle = Ui.H(4, Ui.T(string.Join(" · ", sub), 11, fg: selected ? Theme.Primary : Theme.Secondary, wrap: false),
            entry?.Status == ReleaseStatus.Beta ? Ui.T("· Beta", 11, fg: Theme.Orange, wrap: false) : null);

        var right = new List<UIElement>();
        if (M.Dirty.Contains(result.Id))
            right.Add(Ui.T("●", 8, fg: Theme.Accent).Tip("Unsaved catalog changes"));
        if (M.CantUse(result)) right.Add(Ui.Icon(G.Error, 14, Theme.Red).Tip("No BIOS image in the folder"));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = Ui.VendorTile(result.Catalog.Vendor, 26);
        var text = Ui.V(2, Ui.T(result.Catalog.DisplayName, 13, FontWeights.Medium, wrap: false), subtitle).Pad(10, 0, 4, 0);
        var r = Ui.Stack(Orientation.Horizontal, 6, right);
        r.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        Grid.SetColumn(r, 2);
        grid.Children.Add(tile);
        grid.Children.Add(text);
        grid.Children.Add(r);

        var row = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(6),
            Background = selected ? Theme.Soft(Theme.Accent, 0.16) : System.Windows.Media.Brushes.Transparent,
            Child = grid,
        };
        var button = new Button { Content = row, Style = Ui.Style("FlatButton") };
        button.Click += (_, _) => M.Select(result.Id);
        Ui.OnRightClick(button,
            ("Make Stick with This Board…", () => M.MakeStick(result.Id)),
            ("Show in File Explorer", () => LibraryModel.Reveal(result.Folder)));
        return button;
    }

    // MARK: Detail

    void RenderDetail()
    {
        var selected = M.Selected;
        var id = selected?.Id;
        var keepOffset = id == _detailFor ? _detailScroll.VerticalOffset : 0;
        if (id != _detailFor) _versionIndex = 0;
        _detailFor = id;
        _detailScroll.Content = selected != null ? BoardPage(selected) : Overview();
        if (keepOffset > 0)
            Dispatcher.InvokeAsync(() => _detailScroll.ScrollToVerticalOffset(keepOffset), DispatcherPriority.Loaded);
    }
}
