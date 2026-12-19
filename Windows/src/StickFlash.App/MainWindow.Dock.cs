using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The stick at the bottom of the bench. The plug is the real USB drive; the body holds the boards and the controls
/// (Mac: StickDock).</summary>
sealed partial class MainWindow
{
    UIElement StickDock()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var plug = S.Mode == StickMode.Iso ? Disc() : Plug();
        plug.Height = 122;
        plug.VerticalAlignment = VerticalAlignment.Center;
        var body = StickBody();
        body.Height = 196;
        Grid.SetColumn(body, 1);
        grid.Children.Add(plug);
        grid.Children.Add(body);
        return grid;
    }

    // MARK: Plug

    /// <summary>An ISO needs no drive, so the plug is gone.</summary>
    FrameworkElement Disc()
    {
        var stack = Ui.V(4, Ui.Icon(G.Disc, 30, Theme.Primary).Pad(0, 0, 0, 2), Ui.T("No USB stick needed", 14, FontWeights.Bold), Ui.T("Mount it over iKVM", 13));
        stack.Margin = new Thickness(12);
        stack.VerticalAlignment = VerticalAlignment.Center;
        return stack;
    }

    FrameworkElement Plug()
    {
        var d = S.Disk;
        var present = d != null;
        var shape = new Border
        {
            CornerRadius = new CornerRadius(6, 0, 0, 6),
            Background = present ? new LinearGradientBrush(Color.FromRgb(224, 224, 224), Color.FromRgb(178, 178, 178), 90) : Theme.Solid(Color.FromArgb(13, 255, 255, 255)),
            BorderBrush = present ? Theme.Solid(Color.FromArgb(128, 255, 255, 255)) : null,
            BorderThickness = new Thickness(present ? 1.5 : 0),
        };
        var fg = present ? Theme.Solid(Color.FromArgb(217, 0, 0, 0)) : Theme.Primary;
        var lines = new List<UIElement?>();
        if (d != null)
        {
            var title = Ui.T(d.DisplayName, 14, FontWeights.Bold, fg);
            title.MaxHeight = 40;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            lines.Add(title);
            lines.Add(Ui.T($"{d.SizeText} · {(d.IsVirtual ? "disk image" : $"Disk {d.Number}")}", 13, fg: fg, wrap: false));
        }
        else if (S.DiskList.Count == 1 && S.DiskProblems.TryGetValue(S.DiskList[0].Identifier, out var why))
        {
            lines.Add(Ui.T("Can't use this drive", 14, FontWeights.Bold, fg));
            var t = Ui.T(why, 11, fg: fg);
            t.MaxHeight = 58;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.ToolTip = why;
            lines.Add(t);
        }
        else if (S.DiskList.Count == 0)
        {
            lines.Add(Ui.T("Plug in a USB stick", 14, FontWeights.Bold, fg));
            lines.Add(Ui.T("4 GB or bigger", 13, fg: fg));
        }
        else lines.Add(Ui.T("Choose a drive", 14, FontWeights.Bold, fg));

        // The drive's own buttons.
        var buttons = new List<UIElement?>();
        if (present)
        {
            var format = new Button
            {
                Content = "Format…", Style = Ui.Style("BaseButton"), Background = Theme.Solid(Color.FromArgb(199, 0, 0, 0)),
                Foreground = Brushes.White, Height = 28, Padding = new Thickness(12, 0, 12, 0), FontSize = 13,
                ToolTip = "Erase this drive: leave it blank, or make it start FreeDOS, a UEFI shell, or an ISO.",
            };
            format.Click += (_, _) => OpenFormat();
            buttons.Add(format);
        }
        if (S.DiskList.Count > 1)
        {
            var choose = new Button { Content = present ? "Change" : "Choose", Style = Ui.Style("LinkButton"), Foreground = present ? Brushes.Black : Theme.Esd, FontSize = 13 };
            choose.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = choose, Placement = PlacementMode.Top };
                foreach (var x in S.DiskList)
                {
                    var bad = S.DiskProblems.ContainsKey(x.Identifier);
                    var mi = new MenuItem { Header = x.Title + (bad ? " (can't be used)" : ""), IsEnabled = !bad, IsChecked = x.Identifier == S.DiskID };
                    if (bad) mi.ToolTip = S.DiskProblems[x.Identifier];
                    var id = x.Identifier;
                    mi.Click += (_, _) => S.SelectDisk(id);
                    menu.Items.Add(mi);
                }
                menu.IsOpen = true;
            };
            buttons.Add(choose);
        }
        if (buttons.Count > 0) lines.Add(Ui.Stack(Orientation.Horizontal, 10, buttons).Pad(0, 4, 0, 0));

        var content = Ui.Stack(Orientation.Vertical, 4, lines);
        content.Margin = new Thickness(12);
        content.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.Children.Add(shape);
        if (!present)
        {
            var dash = Bench.Dashed(6, 0.55);
            grid.Children.Add(dash);
        }
        grid.Children.Add(content);
        grid.IsEnabled = !S.IsBusy;
        return grid;
    }

    // MARK: Body

    FrameworkElement StickBody()
    {
        var corners = new CornerRadius(12, 64, 64, 12);
        var outline = new Border
        {
            CornerRadius = corners,
            BorderBrush = Theme.Solid(Color.FromArgb(64, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };
        var shell = new Border
        {
            CornerRadius = corners,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(51, 51, 51), 0), new(Color.FromRgb(28, 28, 28), 0.5), new(Color.FromRgb(18, 18, 18), 1),
            }, 90),
            Effect = Bench.Shadow(28, 8, 0.45),
        };

        // Fills with yellow as it's written.
        var fill = new Border { Background = Theme.Solid(Color.FromArgb(107, 255, 204, 51)), HorizontalAlignment = HorizontalAlignment.Left };
        var fillHost = new Grid { ClipToBounds = true };
        fillHost.Children.Add(fill);
        fillHost.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * Math.Clamp(S.Progress, 0, 1);
        fillHost.Loaded += (_, _) => fill.Width = fillHost.ActualWidth * Math.Clamp(S.Progress, 0, 1);
        var clip = new Border { CornerRadius = corners, Child = fillHost };
        fillHost.SizeChanged += (_, e) => fillHost.Clip = Bench.Rounded(e.NewSize, corners);

        // The keyring hole: you can see the mat through it.
        var hole = new Border
        {
            Width = 20, Height = 62, CornerRadius = new CornerRadius(10), Background = Theme.Mat,
            BorderBrush = Theme.Solid(Color.FromArgb(77, 255, 255, 255)), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0),
        };

        var controls = new DockPanel { LastChildFill = false };
        var left = Ui.H(14, ModeSwitch(), NotesButton());
        left.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(left, System.Windows.Controls.Dock.Left);
        controls.Children.Add(left);
        var right = S.TemplateReady ? MainButton() : TemplateSetup();
        DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
        controls.Children.Add(right);
        controls.IsEnabled = !S.IsBusy;

        var inner = new DockPanel { Margin = new Thickness(18, 16, 74, 16) };
        DockPanel.SetDock(controls, System.Windows.Controls.Dock.Bottom);
        inner.Children.Add(controls);
        inner.Children.Add(Boards());

        var root = new Grid { AllowDrop = true };
        root.Children.Add(shell);
        root.Children.Add(clip);
        root.Children.Add(hole);
        root.Children.Add(inner);
        root.Children.Add(outline);
        root.DragEnter += (_, e) => Dropping(e, outline, true);
        root.DragOver += (_, e) => Dropping(e, outline, true);
        root.DragLeave += (_, _) => { outline.BorderBrush = Theme.Solid(Color.FromArgb(64, 255, 255, 255)); outline.BorderThickness = new Thickness(1); };
        root.Drop += (_, e) =>
        {
            outline.BorderBrush = Theme.Solid(Color.FromArgb(64, 255, 255, 255));
            outline.BorderThickness = new Thickness(1);
            if (e.Data.GetData(DragFormat) is string id && M.Results.FirstOrDefault(r => r.Id == id) is { } r && !M.CantUse(r)) S.Add(r);
        };
        return root;
    }

    void Dropping(DragEventArgs e, Border outline, bool over)
    {
        var ok = !S.IsBusy && e.Data.GetDataPresent(DragFormat);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (ok && over) { outline.BorderBrush = Theme.Esd; outline.BorderThickness = new Thickness(3); }
    }

    UIElement Boards()
    {
        var picked = S.Picks.Select(p => M.Results.FirstOrDefault(r => r.Id == p.Id)).OfType<ScanResult>().ToList();
        if (picked.Count == 0)
        {
            // About the boards, not the drive: a drive that's plugged in may be full.
            var stack = Ui.V(4, Ui.T("No board picked", 22, FontWeights.Bold), Ui.T("Click a board, or drag it here.", 17, fg: Theme.Dim));
            if (S.Mode != StickMode.Iso && S.Disk is { } d && (d.VolumeLabels.Any(l => l.Length > 0) || d.UsedBytes != null))
                stack.Children.Add(Ui.T($"{d.ContentsText} Writing erases all of it.", 13, fg: Theme.Esd));
            return stack;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in picked)
        {
            var tile = BoardTile(r, $"BIOS {S.VersionOf(r.Id)}", 12, beside: true);
            tile.Width = 196;
            tile.Height = 100;
            var open = Bench.Plain(tile, () => OpenDetails(r.Id), "Show details");
            var remove = Bench.Round(G.Close, 20, Theme.Solid(Color.FromArgb(191, 0, 0, 0)), Brushes.White, () => S.Remove(r.Id), $"Take {r.Catalog.DisplayName} off the stick");
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            remove.VerticalAlignment = VerticalAlignment.Top;
            remove.Margin = new Thickness(0, 4, 4, 0);
            var cell = new Grid { Margin = new Thickness(0, 0, 30, 0), IsEnabled = !S.IsBusy };
            cell.Children.Add(open);
            cell.Children.Add(remove);
            row.Children.Add(cell);
        }
        return new ScrollViewer
        {
            Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false, Padding = new Thickness(0, 0, 0, 8),
        };
    }

    /// <summary>The slide switch on the stick: how it flashes, or an ISO instead of a stick.</summary>
    UIElement ModeSwitch()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var m in StickModeText.All)
        {
            var on = S.Mode == m;
            var why = m.HoldsOneBoard() && S.Picks.Count > 1 ? "Holds one board only."
                : m == StickMode.Auto ? S.AutoBlocker : m == StickMode.Iso ? S.IsoBlocker : null;
            var label = Ui.T(m.Raw(), 13, FontWeights.SemiBold, on ? Brushes.Black : why == null ? Brushes.White : Theme.Solid(Color.FromArgb(102, 255, 255, 255)), wrap: false);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var knob = new Border
            {
                Background = on ? Theme.Solid(Color.FromRgb(235, 235, 235)) : Brushes.Transparent,
                CornerRadius = new CornerRadius(5), Height = 30, Padding = new Thickness(12, 0, 12, 0), Child = label,
            };
            var mode = m;
            var b = Bench.Plain(knob, () => S.Choose(mode), why ?? Blurb(m));
            b.IsEnabled = why == null || on;
            ToolTipService.SetShowOnDisabled(b, true);
            System.Windows.Automation.AutomationProperties.SetName(b, m.Raw() + (on ? ", selected" : ""));
            row.Children.Add(b);
        }
        return new Border
        {
            Padding = new Thickness(3), CornerRadius = new CornerRadius(8),
            Background = Theme.Solid(Color.FromArgb(153, 0, 0, 0)),
            BorderBrush = Theme.Solid(Color.FromArgb(51, 255, 255, 255)), BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    static string Blurb(StickMode m) => m switch
    {
        StickMode.Menu => "Pick the board and the steps at the server.",
        StickMode.Single => "The menu, plus the BIOS file for Instant Flash.",
        StickMode.Auto => "One key press backs up, then flashes.",
        _ => "A file for the remote console. No backup is saved.",
    };

    UIElement? NotesButton()
    {
        var problems = S.Picks.Count == 0 ? new List<string>() : S.Problems(M);
        var notes = S.Picks.Count == 0 ? new List<string>() : S.Plan.Warnings;
        if (problems.Count == 0 && notes.Count == 0) return null;
        var text = problems.Count == 0 ? notes.Count == 1 ? "1 note" : $"{notes.Count} notes" : S.Mode == StickMode.Iso ? "Can't save yet" : "Can't write yet";
        var tint = problems.Count == 0 ? Brushes.White : Theme.Alarm;
        var face = Ui.H(6, Ui.Icon(problems.Count == 0 ? G.Info : G.Error, 14, tint), Ui.T(text, 13, FontWeights.SemiBold, tint, wrap: false));
        face.VerticalAlignment = VerticalAlignment.Center;

        var list = new StackPanel();
        foreach (var p in problems)
        {
            var line = Ui.H(8, Ui.Icon(G.Error, 13, Theme.Alarm), Bench.Selectable(p, 13));
            ((FrameworkElement)line.Children[0]).VerticalAlignment = VerticalAlignment.Top;
            ((FrameworkElement)line.Children[1]).MaxWidth = 330;
            list.Children.Add(line.Pad(0, list.Children.Count == 0 ? 0 : 10, 0, 0));
        }
        foreach (var n in notes) list.Children.Add(Bench.Selectable(n, 13).Pad(0, list.Children.Count == 0 ? 0 : 10, 0, 0));
        var popup = new Popup
        {
            StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Top, VerticalOffset = -8,
            Child = new Border
            {
                Background = Theme.CardBg, BorderBrush = Theme.Separator, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18), Width = 400, Effect = Bench.Shadow(18, 6, 0.5),
                Child = new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            },
        };
        var b = Bench.Plain(face, () => popup.IsOpen = !popup.IsOpen);
        popup.PlacementTarget = b;
        var host = new Grid();
        host.Children.Add(b);
        host.Children.Add(popup);
        return host;
    }

    FrameworkElement MainButton()
    {
        var b = Bench.Button(S.Mode == StickMode.Iso ? "Save ISO…" : "Erase and Write…", Start, main: true,
            tip: S.Mode == StickMode.Iso ? "Saves a file to mount in the BMC's remote console (Ctrl+Enter)" : "Erases the stick and writes it (Ctrl+Enter)");
        b.IsEnabled = S.CanWrite(M);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    FrameworkElement TemplateSetup()
    {
        var items = new List<UIElement?>();
        if (S.TemplateBuilding) items.Add(Ui.Spinner(14));
        var msg = Ui.T(S.TemplateMessage ?? "First, make the boot template from your NY1 image.", 13);
        msg.MaxWidth = 340;
        msg.MaxHeight = 38;
        msg.TextTrimming = TextTrimming.CharacterEllipsis;
        msg.ToolTip = S.TemplateMessage;
        items.Add(msg);
        if (File.Exists(AppSettings.DefaultNY1Image))
            items.Add(Bench.Button("Make It", () => S.BuildTemplate(AppSettings.DefaultNY1Image), main: true));
        items.Add(Bench.Button("Choose Image…", () =>
        {
            var folder = Path.GetDirectoryName(AppSettings.DefaultNY1Image);
            var dialog = new OpenFileDialog
            {
                Title = "Choose the NY1 stick image (.img). StickFlash works on a copy.",
                Filter = "Disk images (*.img)|*.img|All files (*.*)|*.*",
                InitialDirectory = folder != null && Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog(this) == true) S.BuildTemplate(dialog.FileName);
        }));
        var row = Ui.Stack(Orientation.Horizontal, 10, items);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.IsEnabled = !S.TemplateBuilding;
        return row;
    }
}
