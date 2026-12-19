using System.Windows;
using System.Windows.Controls;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>One board's page (Mac: BoardDetailView).</summary>
sealed partial class MainWindow
{
    UIElement BoardPage(ScanResult result)
    {
        var catalog = result.Catalog;
        var isDirty = M.Dirty.Contains(result.Id);
        var entry = _versionIndex >= 0 && _versionIndex < catalog.Bios.Count ? catalog.Bios[_versionIndex] : catalog.Bios.FirstOrDefault();

        var page = new StackPanel { Margin = new Thickness(24), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Stretch };
        void Add(UIElement e, double top = 18) { if (e is FrameworkElement fe && page.Children.Count > 0) fe.Margin = new Thickness(0, top, 0, 0); page.Children.Add(e); }

        Add(Header(result, entry));
        if (isDirty || (!result.IsSaved && result.NewVersions.Count > 0)) Add(SaveBanner(result, isDirty));
        if (catalog.Bios.Count > 1)
        {
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            for (var i = 0; i < catalog.Bios.Count; i++)
            {
                var index = i;
                var b = Ui.Btn($"BIOS {catalog.Bios[i].Version}", () => { _versionIndex = index; QueueRender(); },
                               index == (entry != null ? catalog.Bios.IndexOf(entry) : 0) ? "PrimaryButton" : "BaseButton");
                b.Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0);
                seg.Children.Add(b);
            }
            Add(seg);
        }
        if (entry != null)
        {
            var cards = new List<UIElement> { HowItFlashes(result, entry) };
            if (M.IsMissing(result, entry)) cards.Add(MissingCard(result, entry));
            if (result.Warnings.Count > 0 || result.NewVersions.Count > 0) cards.Add(WarningsCard(result));
            var steps = VendorSteps.Read(Fs.Join(result.Folder, entry.Path), catalog.PostFlash);
            if (steps.Before.Count > 0)
                cards.Add(Ui.Card("Before flashing", G.Warning, Theme.Orange,
                    Ui.Stack(Orientation.Vertical, 8, steps.Before.Select((s, i) => Ui.NumberedStep(i + 1, s)))));
            cards.Add(AfterFlashing(catalog, steps.After));
            if (catalog.Bmc.Count > 0) cards.Add(BmcCard(catalog));
            cards.Add(FilesCard(result));
            Add(CardGrid(cards));
        }
        else
        {
            Add(Ui.Unavailable(G.Document, "No BIOS image found", "Add the vendor's BIOS file to this board's folder, then rescan.").Pad(0, 60, 0, 0) as UIElement);
        }
        return page;
    }

    /// <summary>LazyVGrid(.adaptive(minimum: 330)): one or two columns, rows aligned at the top.</summary>
    UIElement CardGrid(List<UIElement> cards)
    {
        var grid = new Grid();
        for (var c = 0; c < _columns; c++)
        {
            if (c > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        var rows = (cards.Count + _columns - 1) / _columns;
        for (var r = 0; r < rows; r++)
        {
            if (r > 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            if (card is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(card, (i / _columns) * 2);
            Grid.SetColumn(card, (i % _columns) * 2);
            grid.Children.Add(card);
        }
        return grid;
    }

    UIElement Header(ScanResult result, BiosEntry? entry)
    {
        var catalog = result.Catalog;
        var pills = new WrapPanel();
        void Pill(UIElement e) { if (e is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 6, 4); pills.Children.Add(e); }
        if (entry != null)
        {
            Pill(Ui.Pill($"BIOS {entry.Version}", tint: Theme.Primary));
            if (entry.Date is { } date) Pill(Ui.Pill(date, G.Calendar, Theme.Secondary));
            Pill(Ui.Pill(entry.Boot == BootMode.Legacy ? "Legacy boot" : "UEFI boot", G.Power, entry.Boot.Tint()));
            if (entry.Status == ReleaseStatus.Beta) Pill(Ui.Pill("Beta", G.Flask, Theme.Purple));
            if (M.IsMissing(result, entry)) Pill(Ui.Pill("Image missing", G.Error, Theme.Red));
        }
        if (catalog.Aliases.Count > 1)
            Pill(Ui.T($"Also: {string.Join(", ", catalog.Aliases.Skip(1))}", 11, fg: Theme.Secondary, wrap: false));

        var name = new TextBox
        {
            Text = catalog.DisplayName, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
            FontSize = 30, FontWeight = FontWeights.Bold, FontFamily = Theme.Display, Padding = new Thickness(0),
        };
        var vendor = Ui.T(catalog.Vendor.Raw().ToUpperInvariant(), 11, FontWeights.SemiBold, Theme.Secondary, wrap: false);
        var text = Ui.V(6, vendor, name, pills);

        var make = Ui.Btn("Make Stick", () => M.MakeStick(result.Id), "PrimaryButton", G.Usb);
        make.Padding = new Thickness(16, 7, 16, 7);
        make.IsEnabled = entry != null;
        make.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = Ui.VendorTile(catalog.Vendor, 56);
        text.Margin = new Thickness(16, 0, 16, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(make, 2);
        grid.Children.Add(tile);
        grid.Children.Add(text);
        grid.Children.Add(make);
        return grid;
    }

    UIElement SaveBanner(ScanResult result, bool isDirty)
    {
        var save = Ui.Btn("Save Catalog", () => M.Save(result.Id), "PrimaryButton");
        save.Padding = new Thickness(10, 3, 10, 3);
        var row = Ui.Row(
            new UIElement[]
            {
                Ui.Icon(G.Edit, 14, Theme.Accent),
                Ui.T(isDirty ? "You have catalog changes that aren't saved yet."
                             : $"New in this folder: BIOS {string.Join(", ", result.NewVersions)}. Save to add it to the catalog."),
            },
            new UIElement[] { save }, 10);
        return new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Background = Theme.Soft(Theme.Accent, 0.10), Child = row };
    }

    // MARK: Cards

    UIElement HowItFlashes(ScanResult result, BiosEntry e)
    {
        var catalog = result.Catalog;
        var keys = Ui.Row(
            new UIElement[]
            {
                Ui.T("Boot menu", wrap: false), Ui.KeyCap(catalog.BootKey),
                Ui.T("· pick the", fg: Theme.Secondary, wrap: false), Ui.T(e.Boot == BootMode.Legacy ? "non-UEFI entry" : "UEFI: entry", wrap: false),
            },
            new UIElement[] { Ui.T("Setup", wrap: false), Ui.KeyCap(catalog.SetupKey) }, 6);

        var body = Ui.V(10,
            Ui.T(e.Recipe.DisplayName(), 16, FontWeights.SemiBold),
            keys,
            StickCommand(catalog, e) is { } cmd ? Ui.V(4, Ui.T("Runs on the stick", 11, fg: Theme.Secondary), Ui.CodeLine(cmd)) : null,
            Ui.V(4, Ui.T("On the stick", 11, fg: Theme.Secondary), Ui.CodeLine(StickFolder(catalog, e))),
            e.Notes is { } notes ? Ui.T(notes, 13, fg: Theme.Secondary) : null);
        return Ui.Card("How it flashes", G.Bolt, Theme.Yellow, body);
    }

    UIElement MissingCard(ScanResult result, BiosEntry e) =>
        Ui.Card("The BIOS image is missing", G.Error, Theme.Red, Ui.V(10,
            Ui.T($"{e.Image} isn't in the folder, so this BIOS can't go on a stick.", 13, fg: Theme.Secondary),
            Ui.Btn("Check Again", () => { M.CheckFiles(result); QueueRender(); })));

    UIElement WarningsCard(ScanResult result)
    {
        var list = new StackPanel();
        if (result.NewVersions.Count > 0)
            list.Children.Add(Ui.H(6, Ui.Icon(G.Add, 13, Theme.Accent),
                Ui.T($"New in folder, not in the saved catalog: {string.Join(", ", result.NewVersions)}", fg: Theme.Accent)));
        foreach (var w in result.Warnings)
        {
            var grid = new Grid { Margin = new Thickness(0, list.Children.Count > 0 ? 8 : 0, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var dot = Ui.T("●", 7, fg: Theme.Orange);
            dot.VerticalAlignment = VerticalAlignment.Top;
            dot.Margin = new Thickness(0, 5, 0, 0);
            var t = Ui.T(w);
            Grid.SetColumn(t, 1);
            grid.Children.Add(dot);
            grid.Children.Add(t);
            list.Children.Add(grid);
        }
        return Ui.Card("Check before using", G.Warning, Theme.Orange, list);
    }

    UIElement AfterFlashing(BoardCatalog catalog, List<string> steps)
    {
        var list = Ui.Stack(Orientation.Vertical, 8, steps.Select((s, i) => Ui.NumberedStep(i + 1, s)));
        if (catalog.Recovery is { } recovery)
        {
            list.Children.Add(Ui.Separator(4));
            list.Children.Add(Ui.H(6, Ui.Icon(G.Lifebuoy, 13, Theme.Secondary), Ui.T(recovery, 13, fg: Theme.Secondary)));
        }
        return Ui.Card("After flashing", G.Clipboard, Theme.Accent, list);
    }

    UIElement BmcCard(BoardCatalog catalog)
    {
        var list = new List<UIElement?>();
        foreach (var b in catalog.Bmc)
        {
            list.Add(Ui.H(8, Ui.T($"BMC {b.Version}", 13, FontWeights.SemiBold, wrap: false), Ui.Pill("Flash from the BMC web UI", tint: Theme.Teal)));
            if (b.Path is { } p) list.Add(Ui.CodeLine(p));
        }
        list.Add(Ui.T("Sticks are BIOS only. On X10 and older, flash the BIOS first, then the BMC. After a BMC flash, set date, time and NTP.", 13, fg: Theme.Secondary));
        return Ui.Card("BMC firmware", G.Server, Theme.Teal, Ui.Stack(Orientation.Vertical, 8, list));
    }

    UIElement FilesCard(ScanResult result)
    {
        var lines = result.ImageCandidates.Select(f => (G.Chip, f)).Concat(result.Scripts.Select(f => (G.Terminal, f))).ToList();
        UIElement body;
        if (lines.Count == 0) body = Ui.T("No images or scripts found.", fg: Theme.Secondary);
        else
            body = Ui.Stack(Orientation.Vertical, 4, lines.Select(l =>
                (UIElement)Ui.H(6, Ui.Icon(l.Item1, 12, Theme.Secondary),
                    new TextBox
                    {
                        Text = l.Item2, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
                        FontFamily = Theme.Mono, FontSize = 12, Padding = new Thickness(0),
                    })));
        return Ui.Card("Package files", G.Copy, Theme.Secondary, body);
    }

    /// <summary>The command as it runs on the stick: legacy images get their DOS 8.3 name there.</summary>
    static string? StickCommand(BoardCatalog catalog, BiosEntry e)
    {
        if (e.Command is not { } cmd) return null;
        if (e.Boot == BootMode.Legacy)
        {
            var name = Fs.LastComponent(e.Image);
            cmd = cmd.Replace(name, StickNames.DosImageName(name, catalog.Board, e.Version));
        }
        return cmd;
    }

    static string StickFolder(BoardCatalog catalog, BiosEntry e)
    {
        var boot = e.Boot == BootMode.Legacy ? BootMode.Legacy : BootMode.Uefi;
        var top = boot == BootMode.Legacy ? "FW" : "UEFI";
        return $"\\{top}\\{StickNames.BoardFolder(catalog.Vendor, catalog.Board, boot)}\\{StickNames.VersionFolder(e.Version)}";
    }
}
