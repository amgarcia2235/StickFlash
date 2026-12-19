using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The workbench: boards on the mat, and the stick they go on (Mac: ContentView).
/// Everything below the search box is rebuilt from the model on each change, like a SwiftUI body.</summary>
sealed partial class MainWindow : Window
{
    readonly LibraryModel M;
    public StickSession Session { get; } = new();
    StickSession S => Session;

    readonly Grid _root = new();
    readonly Grid _bench = new();
    readonly UIElement _top;
    readonly ContentControl _scene = new() { Focusable = false };
    readonly ContentControl _dock = new() { Focusable = false };
    readonly ContentControl _overlay = new() { Focusable = false };
    readonly TextBox _search = new();
    readonly TextBlock _returnHint = Ui.T("", 18, fg: Theme.Dim, wrap: false);
    readonly Button _clear;
    readonly Button _folder;

    bool _renderQueued;
    string _planKey = "";
    bool _pollingImages;
    DateTime _scanStarted = DateTime.Now;
    bool _slowShown;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    TextBlock? _elapsed;

    public MainWindow(LibraryModel model)
    {
        M = model;
        Title = "StickFlash";
        Width = 1320;
        Height = 860;
        MinWidth = 1060;
        MinHeight = 660;
        Background = Theme.MatDeep;
        Foreground = Theme.Primary;
        FontFamily = Theme.Body;
        Icon = AppIcon.Image(64);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        _clear = Bench.Button("Clear", () => _search.Text = "", tip: "Clear search");
        _folder = FolderButton();
        _top = BuildTop();

        // Mat, then the scene over the stick, then a board picked up for a closer look.
        _bench.Background = Bench.MatBrush;
        _bench.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _bench.RowDefinitions.Add(new RowDefinition());
        _bench.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_scene, 1);
        Grid.SetRow(_dock, 2);
        _dock.Margin = new Thickness(32, 12, 32, 32);
        _bench.Children.Add(_top);
        _bench.Children.Add(_scene);
        _bench.Children.Add(_dock);
        _root.Children.Add(_bench);
        _root.Children.Add(_overlay);
        Content = _root;

        M.Changed += QueueRender;
        M.Error += message => MessageBox.Show(this, message, "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Warning);
        S.Changed += QueueRender;
        _search.TextChanged += (_, _) => M.Search(_search.Text);
        _scene.SizeChanged += (_, e) => { if (Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 1 || Math.Abs(e.PreviousSize.Height - e.NewSize.Height) > 1) QueueRender(); };
        _clock.Tick += (_, _) => Tick();
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Closed += (_, _) => S.StopPolling();
        Loaded += (_, _) =>
        {
            if (!M.HasScanned) { _scanStarted = DateTime.Now; M.Scan(); }
            _pollingImages = M.AllowDiskImages;
            S.StartPolling(_pollingImages);
            _clock.Start();
            _search.Focus();
        };
        Render();
    }

    // MARK: Top bar

    UIElement BuildTop()
    {
        _search.FontSize = 30;
        _search.FontWeight = FontWeights.Bold;
        _search.FontFamily = Theme.Display;
        _search.Background = Brushes.Transparent;
        _search.BorderThickness = new Thickness(0);
        _search.Padding = new Thickness(0);
        _search.Foreground = Theme.Primary;
        System.Windows.Automation.AutomationProperties.SetName(_search, "Find a board");
        var prompt = Ui.T("Which board is in the server?", 30, FontWeights.Bold, Theme.Solid(Color.FromArgb(153, 255, 255, 255)), wrap: false);
        prompt.FontFamily = Theme.Display;
        prompt.IsHitTestVisible = false;
        prompt.Margin = new Thickness(2, 0, 0, 0);
        _search.TextChanged += (_, _) => prompt.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !Ui.Ctrl) { TakeFirst(); e.Handled = true; }
            else if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Text = ""; e.Handled = true; }
        };
        var field = new Grid();
        field.Children.Add(_search);
        field.Children.Add(prompt);

        var right = Ui.H(16, _returnHint, _clear, _folder);
        right.VerticalAlignment = VerticalAlignment.Center;
        var dock = new DockPanel { Margin = new Thickness(32, 14, 32, 14) };
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(field);
        return dock;
    }

    Button FolderButton()
    {
        var label = Ui.T("", 13, FontWeights.SemiBold, wrap: false);
        var face = Ui.H(6, Ui.Icon(G.Folder, 14, Theme.Primary), label, Ui.Icon(G.Chevron, 10, Theme.Dim));
        face.VerticalAlignment = VerticalAlignment.Center;
        var b = Bench.Plain(face, () => { }, null);
        b.Padding = new Thickness(6);
        b.Loaded += (_, _) => { label.Text = Path.GetFileName(M.Root.TrimEnd('\\', '/')); b.ToolTip = M.Root; };
        b.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void Add(string text, Action a, string? gesture = null, bool enabled = true)
            {
                var mi = new MenuItem { Header = text, InputGestureText = gesture ?? "", IsEnabled = enabled };
                mi.Click += (_, _) => a();
                menu.Items.Add(mi);
            }
            Add("Choose Firmware Folder…", ChooseLibrary, "Ctrl+O", !S.IsBusy);
            Add("Show Folder in File Explorer", () => LibraryModel.Reveal(M.Root));
            Add("Rescan Library", Rescan, "Ctrl+R", !S.IsBusy && !M.IsScanning);
            menu.Items.Add(new Separator());
            Add("Settings…", OpenSettings, "Ctrl+,");
            menu.IsOpen = true;
        };
        return b;
    }

    // MARK: Keys and actions

    void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && M.Selected != null && _overlay.Content != null) { CloseDetails(); e.Handled = true; return; }
        if (!Ui.Ctrl) return;
        switch (key)
        {
            case Key.F: CloseDetails(); _search.Focus(); _search.SelectAll(); break;
            case Key.O when !S.IsBusy: ChooseLibrary(); break;
            case Key.R when !S.IsBusy: Rescan(); break;
            case Key.E when M.Selected != null && S.IsIdle: EditCatalog(); break;
            case Key.D when M.Selected is { } r && !S.IsBusy:
                if (S.Contains(r.Id)) S.Remove(r.Id); else if (!M.CantUse(r)) S.Add(r);
                break;
            case Key.Enter when S.CanWrite(M): Start(); break;
            case Key.OemComma: OpenSettings(); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!S.IsWriting) return;
        var answer = MessageBox.Show(this,
            (S.IsFormat ? "If you close now, the stick won't be usable until you format it again."
                        : "If you close now, the stick won't be usable until you write it again.")
            + "\n\nChoose Yes to close anyway, or No to keep writing.",
            "A stick is still being written", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        // Yes closes anyway; the default is to keep writing.
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }

    void Rescan()
    {
        if (M.IsScanning) return;
        _scanStarted = DateTime.Now;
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
            M.SetRoot(dialog.FolderName);
            if (_folder.Content is StackPanel p && p.Children[1] is TextBlock t) t.Text = Path.GetFileName(M.Root.TrimEnd('\\', '/'));
            _folder.ToolTip = M.Root;
        }
    }

    void OpenSettings() => new SettingsWindow(M, this) { Owner = this }.ShowDialog();

    void EditCatalog()
    {
        if (M.Selected is not { } r) return;
        var editor = new CatalogEditorWindow(r.Catalog) { Owner = this };
        if (editor.ShowDialog() == true)
        {
            M.Update(r.Id, editor.Result);
            M.Save(r.Id);
        }
    }

    void OpenFormat()
    {
        if (S.IsBusy) return;
        new FormatWindow(M, S.DiskID) { Owner = this }.ShowDialog();
    }

    void OpenDetails(string id) => M.Select(id);
    void CloseDetails() => M.Select(null);

    /// <summary>The main button: an ISO asks where to save, a stick asks before erasing.</summary>
    void Start()
    {
        if (!S.CanWrite(M)) return;
        if (S.Mode == StickMode.Iso)
        {
            if (S.Selections(M.Results).FirstOrDefault() is not { } pick) return;
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var dialog = new SaveFileDialog
            {
                Title = "Save the ISO. Mount it in the BMC's remote console; it doesn't save a BIOS backup.",
                FileName = IsoWriter.FileName(pick), DefaultExt = ".iso", Filter = "Disc images (*.iso)|*.iso",
                InitialDirectory = Directory.Exists(downloads) ? downloads : null,
            };
            if (dialog.ShowDialog(this) == true) S.SaveIso(M, dialog.FileName);
            return;
        }
        if (S.Disk is not { } d) return;
        S.Confirming = true;
        var answer = MessageBox.Show(this,
            $"{d.ContentsText} Everything on it is replaced, and this can't be undone. Windows asks for permission (UAC) to write the boot template.\n\nChoose Yes to erase and write.",
            $"Erase “{d.DisplayName}” ({d.SizeText}, Disk {d.Number})?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        S.Confirming = false;
        if (answer == MessageBoxResult.Yes) S.Write(M, d);
    }

    /// <summary>Return puts the first usable match on the stick.</summary>
    void TakeFirst()
    {
        if (FirstMatch() is not { } r) return;
        S.Add(r);
        _search.Text = "";
    }

    ScanResult? FirstMatch() =>
        M.SearchText.Length == 0 || S.IsBusy ? null : Shown().FirstOrDefault(r => !S.Contains(r.Id) && !M.CantUse(r));

    List<ScanResult> Shown() => M.Grouped.SelectMany(g => g.Boards).ToList();

    void Tick()
    {
        if (_elapsed != null && S.IsWriting)
        {
            var s = Math.Max(0, (int)(DateTime.Now - S.StartedAt).TotalSeconds);
            _elapsed.Text = $"{s / 60}:{s % 60:00}";
        }
        // A slow first scan says why after 8 seconds.
        if (!_slowShown && M.IsScanning && !M.HasScanned && (DateTime.Now - _scanStarted).TotalSeconds > 8) { _slowShown = true; QueueRender(); }
    }

    // MARK: Rendering

    void QueueRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.InvokeAsync(() => { _renderQueued = false; Render(); }, DispatcherPriority.Background);
    }

    void Render()
    {
        if (M.AllowDiskImages != _pollingImages && IsLoaded) { _pollingImages = M.AllowDiskImages; S.StartPolling(_pollingImages); }
        var key = $"{S.Mode}|{string.Join(",", S.Picks.Select(p => p.Id + "#" + p.Version))}|{M.Generation}|{M.Results.Count}";
        if (key != _planKey) { _planKey = key; S.Replan(M); }

        Title = S.IsWriting ? $"{(int)(S.Progress * 100)}% – StickFlash" : "StickFlash";
        _elapsed = null;
        var idle = S.IsIdle;
        _top.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        var match = FirstMatch();
        _returnHint.Text = match != null ? $"Enter adds {match.Catalog.DisplayName}" : "";
        _returnHint.Visibility = match != null ? Visibility.Visible : Visibility.Collapsed;
        _clear.Visibility = M.SearchText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        _scene.Content = S.Run switch
        {
            StickSession.Writing => WritingView(),
            StickSession.Done d => DoneView(d.Report.FilesVerified, d.Instructions, null, d.Report.Ejected),
            StickSession.IsoDone d => DoneView(d.Report.FilesVerified, d.Instructions, d.Report.Path, false),
            StickSession.Formatted f => FormattedView(f.Report),
            StickSession.Failed f => FailedView(f.Message),
            _ => Wall(),
        };
        _dock.Content = StickDock();
        _overlay.Content = idle && M.Selected is { } r ? Details(r) : null;
        _bench.IsEnabled = _overlay.Content == null;
        Tick();
    }

    /// <summary>A big message in the middle of the mat, with one button.</summary>
    static UIElement Notice(string title, string text, UIElement? action)
    {
        var t = Ui.T(title, 26, FontWeights.Bold);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        var d = Ui.T(text, 17, fg: Theme.Dim);
        d.TextAlignment = TextAlignment.Center;
        d.HorizontalAlignment = HorizontalAlignment.Center;
        d.MaxWidth = 640;
        if (action is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = Ui.V(12, t, d, action);
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        stack.VerticalAlignment = VerticalAlignment.Center;
        stack.Margin = new Thickness(40);
        return stack;
    }
}
