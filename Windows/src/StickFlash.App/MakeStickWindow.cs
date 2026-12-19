using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The Make Stick wizard: type → boards → USB stick, then writing and the result (Mac: MakeStickView).</summary>
sealed class MakeStickWindow : Window
{
    readonly LibraryModel M;
    readonly StickSession S = new();
    readonly ContentControl _host = new();
    readonly TextBox _filter = new() { Width = 220 };
    readonly Grid _filterBox;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    bool _renderQueued;
    double _boardsOffset = -1;
    ScrollViewer? _boardsScroll;

    public MakeStickWindow(LibraryModel model, string? preselect, StickMode? startMode)
    {
        M = model;
        Title = "Make a Stick";
        Width = 860;
        Height = 700;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.WindowBg;
        FontFamily = Theme.Body;
        ShowInTaskbar = false;
        Content = _host;
        _filterBox = Ui.WithPlaceholder(_filter, "Filter");
        _filter.TextChanged += (_, _) => S.SetQuery(_filter.Text);

        if (startMode is { } m)
        {
            S.Mode = m;
            S.GoTo(StickSession.Step.Boards);
        }
        if (preselect != null && M.Results.Any(r => r.Id == preselect))
        {
            S.Mode = StickMode.Single;
            S.SetPicked(new[] { preselect });
        }
        S.ComputeModeBlockers(M.Results);
        S.Changed += QueueRender;
        _clock.Tick += (_, _) => { if (S.IsWriting) QueueRender(); };

        Loaded += (_, _) => { S.StartPolling(M.AllowDiskImages); _clock.Start(); };
        Closing += OnClosing;
        Closed += (_, _) => { S.StopPolling(); _clock.Stop(); };
        PreviewKeyDown += OnKey;
        Render();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        // Like interactiveDismissDisabled: no closing halfway through a write.
        if (S.IsWriting)
        {
            e.Cancel = true;
            MessageBox.Show(this, Iso ? "The ISO is being made. Wait until it finishes." : "The stick is being written. Wait until it finishes.", "StickFlash", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !S.IsWriting) { Close(); e.Handled = true; }
    }

    void QueueRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.InvokeAsync(() => { _renderQueued = false; Render(); }, DispatcherPriority.Background);
    }

    bool Iso => S.Mode == StickMode.Iso;
    DiskInfo? Disk => S.DiskList.FirstOrDefault(d => d.Identifier == S.DiskID);

    void Render()
    {
        if (_boardsScroll != null) _boardsOffset = _boardsScroll.VerticalOffset;
        _boardsScroll = null;
        if (_filterBox.Parent is Panel p) p.Children.Remove(_filterBox);

        switch (S.Run)
        {
            case StickSession.Writing:
                _host.Content = WritingView();
                break;
            case StickSession.Done done:
                _host.Content = DoneView(done.Report, done.Instructions);
                break;
            case StickSession.IsoDone iso:
                _host.Content = IsoDoneView(iso.Report, iso.Instructions);
                break;
            case StickSession.Failed failed:
                _host.Content = FailedView(failed.Message);
                break;
            default:
            {
                var dock = new DockPanel();
                var header = Header();
                DockPanel.SetDock(header, Dock.Top);
                dock.Children.Add(header);
                var footer = Footer();
                DockPanel.SetDock(footer, Dock.Bottom);
                dock.Children.Add(footer);
                dock.Children.Add(S.CurrentStep switch
                {
                    StickSession.Step.Type => TypeStep(),
                    StickSession.Step.Boards => BoardsStep(),
                    _ => StickStep(),
                });
                _host.Content = dock;
                break;
            }
        }
    }

    // MARK: Header with steps

    FrameworkElement Header()
    {
        var steps = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var step in Enum.GetValues<StickSession.Step>())
        {
            var i = (int)step;
            var done = i < (int)S.CurrentStep;
            var current = step == S.CurrentStep;
            var circle = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Background = current || done ? Theme.Accent : Theme.Separator,
                Child = done
                    ? Ui.Icon(G.Check, 10, System.Windows.Media.Brushes.White).Pad(5, 0, 0, 0)
                    : new TextBlock
                    {
                        Text = (i + 1).ToString(), FontSize = 11, FontWeight = FontWeights.Bold,
                        Foreground = current ? System.Windows.Media.Brushes.White : Theme.Secondary,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
            };
            steps.Children.Add(Ui.H(6, circle, Ui.T(Iso && step == StickSession.Step.Stick ? "Save" : StickSession.StepTitles[i], 13, current ? FontWeights.SemiBold : FontWeights.Normal,
                current ? Theme.Primary : Theme.Secondary, wrap: false)).Pad(i == 0 ? 0 : 6, 0, 0, 0));
            if (step != StickSession.Step.Stick)
                steps.Children.Add(new Border { Width = 22, Height = 1, Background = Theme.Separator, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        var row = Ui.Row(new UIElement[] { Ui.T("Make a Stick", 20, FontWeights.Bold, wrap: false) }, new UIElement[] { steps });
        return new Border
        {
            Padding = new Thickness(22, 16, 22, 16),
            BorderBrush = Theme.Separator,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row,
        };
    }

    // MARK: Footer

    FrameworkElement Footer()
    {
        var plan = S.Preview(M.Results);
        var right = new List<UIElement?>();
        if (S.CurrentStep != StickSession.Step.Type)
        {
            right.Add(Ui.T(SummaryText(plan), 13, fg: Theme.Secondary, wrap: false));
            right.Add(Ui.Btn("Back", () => S.GoTo((StickSession.Step)Math.Max(0, (int)S.CurrentStep - 1))));
        }
        Button next;
        switch (S.CurrentStep)
        {
            case StickSession.Step.Type:
                next = Ui.Btn("Continue", () => S.GoTo(StickSession.Step.Boards), "PrimaryButton");
                break;
            case StickSession.Step.Boards:
                next = Ui.Btn("Continue", () => S.GoTo(StickSession.Step.Stick), "PrimaryButton");
                next.IsEnabled = S.Picked.Count > 0 && plan.Blockers.Count == 0;
                break;
            default:
                next = Iso ? Ui.Btn("Save ISO…", SaveIso, "PrimaryButton", G.Disc) : Ui.Btn("Erase and Write…", ConfirmAndWrite, "DangerButton", G.Usb);
                next.IsEnabled = (Iso || S.DiskID != null) && S.TemplateReady && plan.Blockers.Count == 0 && S.Picked.Count > 0;
                break;
        }
        next.IsDefault = true;
        right.Add(next);
        var cancel = Ui.Btn("Cancel", Close);
        cancel.IsCancel = true;
        var row = Ui.Row(new UIElement[] { cancel }, right, 12);
        return new Border
        {
            Padding = new Thickness(22, 14, 22, 14),
            BorderBrush = Theme.Separator,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = row,
        };
    }

    string SummaryText(StickPlan plan)
    {
        var n = S.Picked.Count;
        if (n == 0) return "No boards picked";
        return $"{n} board{(n == 1 ? "" : "s")} · {plan.Copies.Count} files · {Fs.FormatBytes(plan.TotalBytes)}";
    }

    void SaveIso()
    {
        if (S.Selections(M.Results).FirstOrDefault() is not { } pick) return;
        var dialog = new SaveFileDialog
        {
            Title = "Save the ISO. Mount it in the BMC's remote console.",
            FileName = IsoWriter.FileName(pick), DefaultExt = ".iso", Filter = "Disc images (*.iso)|*.iso",
        };
        if (dialog.ShowDialog(this) == true) S.SaveIso(M.Results, dialog.FileName);
    }

    void ConfirmAndWrite()
    {
        var disk = Disk;
        var title = disk == null ? "Erase the stick?" : $"Erase “{disk.DisplayName}” ({disk.SizeText}, Disk {disk.Number})?";
        var contents = disk == null ? "" : $"{disk.ContentsText}\n\n";
        var answer = MessageBox.Show(this,
            $"{title}\n\n{contents}Everything on this disk is erased and replaced. This can't be undone. Windows will ask for permission (UAC) to write the boot template.\n\nChoose Yes to erase and write.",
            "Erase and Write", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) S.Write(M.Results, M.AllowDiskImages);
    }

    // MARK: Step 1: type

    UIElement TypeStep()
    {
        var cards = new UniformGrid { Columns = 2, Rows = 2 };
        foreach (var mode in StickModeText.All)
        {
            var selected = S.Mode == mode;
            var top = Ui.Row(new UIElement[] { Ui.Icon(MainWindow.ModeGlyph(mode), 26, Theme.Accent) },
                             new UIElement[] { Ui.Icon(selected ? G.RadioOn : G.RadioOff, 18, selected ? Theme.Accent : Theme.Tertiary) });
            var head = Ui.V(10, top, Ui.T(mode.Raw(), 14, FontWeights.SemiBold), Ui.T(mode.Summary(), 13, fg: Theme.Secondary));
            var best = Ui.T(mode.BestFor(), 11, fg: Theme.Secondary);
            var dock = new DockPanel { LastChildFill = false, Height = 132 };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(best, Dock.Bottom);
            dock.Children.Add(head);
            dock.Children.Add(best);
            var card = Ui.ChoiceCard(selected, () => S.Mode = mode, dock);
            card.Margin = new Thickness(mode is StickMode.Menu or StickMode.Auto ? 0 : 7, mode is StickMode.Menu or StickMode.Single ? 0 : 7,
                                        mode is StickMode.Menu or StickMode.Auto ? 7 : 0, mode is StickMode.Menu or StickMode.Single ? 7 : 0);
            cards.Children.Add(card);
        }
        var info = Ui.Card(null, null, null, Ui.H(10, Ui.Icon(G.Info, 15, Theme.Accent),
            Ui.T("Every stick boots into the FreeDOS and UEFI menus and carries AFUDOS, AFUEFI and the vendor scripts. Each file is read back and compared before the stick ejects.").Pad(0, 0, 30, 0)));
        return Ui.V(16, Ui.T("What kind of stick?", 16, FontWeights.SemiBold), cards, info).Pad(22);
    }

    // MARK: Step 2: boards

    UIElement BoardsStep()
    {
        var q = S.Query.Trim().ToLowerInvariant();
        var rows = q.Length == 0 ? M.Results : M.Results.Where(r =>
            new[] { r.Catalog.Board, r.Catalog.Vendor.Raw() }.Concat(r.Catalog.Aliases).Any(s => s.ToLowerInvariant().Contains(q))).ToList();

        var right = new List<UIElement?> { _filterBox };
        if (!S.Mode.HoldsOneBoard())
        {
            var all = S.Picked.Count == M.Results.Count;
            var b = Ui.Btn(all ? "Select None" : "Select All", () => S.SetPicked(all ? Array.Empty<string>() : M.Results.Select(r => r.Id)));
            b.Padding = new Thickness(8, 2, 8, 2);
            right.Add(b);
        }
        var head = Ui.Row(new UIElement[] { Ui.T(S.Mode.HoldsOneBoard() ? "Pick the board" : "Pick the boards", 16, FontWeights.SemiBold, wrap: false) }, right);

        var list = new StackPanel();
        var alt = false;
        FrameworkElement? firstPicked = null;
        foreach (var r in rows)
        {
            var row = BoardRow(r);
            row.Background = alt ? Theme.Solid(System.Windows.Media.Color.FromRgb(0xF7, 0xF7, 0xF7)) : Theme.CardBg;
            alt = !alt;
            list.Children.Add(row);
            if (firstPicked == null && S.Picked.Contains(r.Id)) firstPicked = row;
        }
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _boardsScroll = scroll;
        var restore = _boardsOffset;
        scroll.Loaded += (_, _) =>
        {
            if (restore >= 0) scroll.ScrollToVerticalOffset(restore);
            else firstPicked?.BringIntoView();
        };
        var frame = new Border { BorderBrush = Theme.Separator, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = scroll, ClipToBounds = true };

        var dock = new DockPanel { Margin = new Thickness(22) };
        DockPanel.SetDock(head, Dock.Top);
        head.Margin = new Thickness(0, 0, 0, 12);
        dock.Children.Add(head);
        var plan = S.Preview(M.Results);
        if (plan.Blockers.FirstOrDefault() is { } blocker && S.Picked.Count > 0)
        {
            var b = Ui.H(6, Ui.Icon(G.Error, 13, Theme.Red), Ui.T(blocker, 13, fg: Theme.Red)).Pad(0, 12, 0, 0);
            DockPanel.SetDock(b, Dock.Bottom);
            dock.Children.Add(b);
        }
        dock.Children.Add(frame);
        return dock;
    }

    Border BoardRow(ScanResult r)
    {
        var on = S.Picked.Contains(r.Id);
        var autoBlock = S.ModeBlocker(r.Id);
        var cantUse = M.CantUse(r);
        var disabled = autoBlock != null || cantUse;

        var glyph = S.Mode.HoldsOneBoard() ? (on ? G.RadioOn : G.RadioOff) : (on ? G.BoxOn : G.BoxOff);
        var detail = autoBlock ?? (cantUse ? "The BIOS image isn't in the folder." : $"{r.Catalog.Vendor.Raw()} · BIOS {r.Catalog.Bios.FirstOrDefault()?.Version ?? "–"}");
        var left = new UIElement[]
        {
            Ui.Icon(glyph, 18, on ? Theme.Accent : Theme.Tertiary),
            Ui.VendorTile(r.Catalog.Vendor, 24),
            Ui.V(1, Ui.T(r.Catalog.DisplayName, 13, FontWeights.Medium, wrap: false),
                    Ui.T(detail, 11, fg: disabled ? Theme.Red : Theme.Secondary, wrap: false)),
        };
        var right = new List<UIElement?>();
        if (r.Catalog.Bios.FirstOrDefault() is { } e)
        {
            if (e.Status == ReleaseStatus.Beta) right.Add(Ui.Pill("Beta", tint: Theme.Purple));
            right.Add(Ui.Pill(e.Boot == BootMode.Legacy ? "Legacy" : "UEFI", tint: e.Boot.Tint()));
        }
        var row = Ui.Row(left, right, 10);
        row.Opacity = disabled ? 0.5 : 1;

        var button = new Button { Content = row, Style = Ui.Style("FlatButton"), Padding = new Thickness(10, 7, 12, 7) };
        button.Click += (_, _) => { if (!disabled) S.Toggle(r.Id); };
        var tip = autoBlock ?? (cantUse ? "The BIOS image isn't in the folder." : null);
        if (tip != null) button.ToolTip = tip;
        return new Border { Child = button };
    }

    // MARK: Step 3: stick

    UIElement StickStep()
    {
        var content = Ui.V(16,
            S.TemplateReady ? null : StickParts.TemplateCard(S, this),
            Iso ? null : Ui.T("Choose the USB stick", 16, FontWeights.SemiBold),
            Iso ? null : StickParts.DiskList(S),
            Review());
        content.Margin = new Thickness(22);
        return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    UIElement Review()
    {
        var plan = S.Preview(M.Results);
        var warnings = plan.Warnings.ToList();

        var items = new List<UIElement?>
        {
            Ui.H(8, Ui.Icon(MainWindow.ModeGlyph(S.Mode), 14, Theme.Accent), Ui.T(Iso ? S.Mode.Raw() : $"{S.Mode.Raw()} stick", 13, FontWeights.SemiBold)),
        };
        items.AddRange(plan.Boards.Select(b => (UIElement)Ui.T($"• {b}", 13)));
        if (warnings.Count > 0 || plan.Blockers.Count > 0)
        {
            items.Add(Ui.Separator(4));
            items.AddRange(plan.Blockers.Select(b => (UIElement)Line(G.Error, Theme.Red, b)));
            items.AddRange(warnings.Select(w => (UIElement)Line(G.Warning, Theme.Orange, w)));
        }
        return Ui.Card("Review", G.Clipboard, Theme.Accent, Ui.Stack(Orientation.Vertical, 6, items));

        static UIElement Line(string glyph, System.Windows.Media.Brush tint, string text)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = Ui.Icon(glyph, 13, tint);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 2, 0, 0);
            var t = Ui.T(text, 13, fg: tint);
            Grid.SetColumn(t, 1);
            grid.Children.Add(icon);
            grid.Children.Add(t);
            return grid;
        }
    }

    // MARK: Writing

    UIElement WritingView()
    {
        var phases = new StackPanel();
        foreach (var p in WritePhaseText.All)
        {
            UIElement mark = p < S.Phase ? Ui.Icon(G.Seal, 16, Theme.Green)
                           : p == S.Phase ? Ui.Spinner(14)
                           : Ui.Icon(G.RadioOff, 16, Theme.Tertiary);
            var markBox = new Border { Width = 20, Child = mark };
            var right = new List<UIElement?>();
            if (p == S.Phase && S.PhaseFraction is { } f)
                right.Add(Ui.T($"{f * 100:0}%", 13, fg: Theme.Secondary, wrap: false));
            var row = Ui.Row(new UIElement[] { markBox, Ui.T(Iso ? IsoPhase(p) : p.Title(), 13, p == S.Phase ? FontWeights.SemiBold : FontWeights.Normal, p <= S.Phase ? Theme.Primary : Theme.Secondary, wrap: false) }, right, 10);
            row.Margin = new Thickness(0, phases.Children.Count == 0 ? 0 : 12, 0, 0);
            phases.Children.Add(row);
            if (p == S.Phase)
            {
                var bar = new ProgressBar { Height = 6, Margin = new Thickness(30, 8, 0, 0), Minimum = 0, Maximum = 1 };
                if (S.PhaseFraction is { } frac) bar.Value = frac; else bar.IsIndeterminate = true;
                phases.Children.Add(bar);
                if (p == WritePhase.Erasing && !Iso)
                    phases.Children.Add(Ui.T("Writing the boot template usually takes 1–3 minutes. Windows asks for permission (UAC) first.", 11, fg: Theme.Secondary).Pad(30, 6, 0, 0));
            }
        }
        var box = new Border { Width = 460, Padding = new Thickness(20), CornerRadius = new CornerRadius(12), Background = Theme.CardBg, BorderBrush = Theme.Separator, BorderThickness = new Thickness(1), Child = phases };

        var elapsed = (int)(DateTime.Now - S.StartedAt).TotalSeconds;
        var icon = Ui.Icon(Iso ? G.Disc : G.Usb, 54, Theme.Accent);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var message = new TextBlock { Text = S.Message, FontFamily = Theme.Mono, FontSize = 11, Foreground = Theme.Secondary, TextTrimming = TextTrimming.CharacterEllipsis, Width = 500, TextAlignment = TextAlignment.Center };
        var stack = Ui.V(22,
            icon,
            Center(Ui.T(Iso ? "Making the ISO…" : "Writing the stick…", 22, FontWeights.Bold)),
            Center(Ui.T(Iso ? "Every file is read back out of the ISO before it's saved." : "Don't unplug the stick until it says it's safe.", 13, fg: Theme.Secondary)),
            box,
            message,
            Center(Ui.T($"{elapsed / 60}:{elapsed % 60:00} elapsed", 11, fg: Theme.Tertiary)));
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        stack.VerticalAlignment = VerticalAlignment.Center;
        return stack;
    }

    static TE Center<TE>(TE e) where TE : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Center; return e; }

    static string IsoPhase(WritePhase p) => p switch
    {
        WritePhase.Erasing => "Make the boot disk",
        WritePhase.Copying => "Make the ISO",
        WritePhase.Finishing => "Save the ISO",
        _ => p.Title(),
    };

    UIElement DoneView(WriteReport report, string instructions)
    {
        var name = report.Disk.MediaName.Length == 0 ? report.Disk.Identifier : report.Disk.MediaName;
        var summary = $"{report.FilesVerified} files verified on {name}" + (report.Ejected ? " · ejected, safe to unplug." : ". Use Safely Remove Hardware before unplugging.");
        return Finished("Stick ready", summary, instructions, Ui.Btn("Make Another Stick", S.Reset));
    }

    UIElement IsoDoneView(IsoReport report, string instructions) =>
        Finished("ISO ready", $"{report.FilesVerified} files checked. Saved as {Path.GetFileName(report.Path)}.", instructions,
                 Ui.Btn("Show in File Explorer", () => LibraryModel.Reveal(report.Path), glyph: G.Folder));

    UIElement Finished(string title, string summary, string instructions, Button other)
    {
        var icon = Center(Ui.Icon(G.Seal, 60, Theme.Green)).Pad(0, 28, 0, 0);
        var text = new TextBox
        {
            Text = instructions, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
            FontFamily = Theme.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 250,
        };
        var copyRow = Ui.Row(Array.Empty<UIElement>(), new UIElement[] { Ui.CopyButton(instructions), Ui.T("Copy instructions", 11, fg: Theme.Secondary, wrap: false) }, 4);
        var card = Ui.Card("At the server", G.Server, Theme.Accent, Ui.V(8, text, copyRow)).Pad(40, 0, 40, 0);

        var buttons = Ui.Row(new UIElement[] { other },
                             new UIElement[] { Ui.Btn("Done", Close, "PrimaryButton") });
        buttons.Margin = new Thickness(22, 0, 22, 16);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(Ui.V(16, icon, Center(Ui.T(title, 26, FontWeights.Bold)), Center(Ui.T(summary, 13, fg: Theme.Secondary)), card));
        return dock;
    }

    UIElement FailedView(string message)
    {
        var icon = Center(Ui.Icon(G.Error, 56, Theme.Red)).Pad(0, 36, 0, 0);
        var text = new TextBox
        {
            Text = message, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
            FontFamily = Theme.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 200,
        };
        var card = Ui.Card(null, null, null, text).Pad(40, 0, 40, 0);
        var buttons = Ui.Row(new UIElement[] { Ui.Btn("Close", Close) },
                             new UIElement[] { Ui.Btn(Iso ? "Back" : "Back to Stick Choice", S.BackToStick, "PrimaryButton") });
        buttons.Margin = new Thickness(22, 0, 22, 16);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(Ui.V(16, icon, Center(Ui.T(Iso ? "The ISO wasn't saved" : "The stick wasn't finished", 26, FontWeights.Bold)),
            Center(Ui.T((Iso ? "" : "Don't use this stick. ") + "Nothing on this PC or in the library was changed.", 13, fg: Theme.Secondary)), card));
        return dock;
    }
}
