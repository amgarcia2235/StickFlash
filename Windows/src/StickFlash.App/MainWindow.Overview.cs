using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The home page when no board is selected (Mac: LibraryOverview).</summary>
sealed partial class MainWindow
{
    List<DiskInfo> _sticks = new();

    public static string ModeGlyph(StickMode m) => m switch
    {
        StickMode.Menu => G.List,
        StickMode.Single => G.Chip,
        StickMode.Iso => G.Disc,
        _ => G.Bolt,
    };

    async void WatchSticks()
    {
        while (IsLoaded)
        {
            var images = M.AllowDiskImages;
            List<DiskInfo> found;
            try { found = await Task.Run(() => Disks.ListExternal(images)); }
            catch { found = new List<DiskInfo>(); }
            if (!found.SequenceEqual(_sticks))
            {
                _sticks = found;
                if (M.Selected == null) QueueRender();
            }
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    UIElement Overview()
    {
        if (!M.LibraryExists)
        {
            return Ui.Unavailable(G.Folder, "Firmware library not found",
                $"StickFlash looks for vendor folders like Supermicro and ASRock Rack in\n{M.Root}",
                Ui.Btn("Choose Library Folder…", ChooseLibrary, "PrimaryButton")).Pad(0, 120, 0, 0) as UIElement;
        }

        var attention = M.Results.Where(r => r.Warnings.Count > 0 || M.CantUse(r)).ToList();
        var page = Ui.V(30, Hero(), StickTypes(), HowItWorks(), attention.Count > 0 ? AttentionCard(attention) : null, Footer());
        page.Margin = new Thickness(36, 32, 36, 32);
        page.MaxWidth = 940;
        page.HorizontalAlignment = HorizontalAlignment.Center;
        return page;
    }

    UIElement Hero()
    {
        var icon = new Image { Source = AppIcon.Image(256), Width = 104, Height = 104, VerticalAlignment = VerticalAlignment.Center };
        var make = Ui.Btn("Make Stick", () => M.MakeStick(), "PrimaryButton", G.Usb);
        make.Padding = new Thickness(20, 9, 20, 9);
        make.FontSize = 15;
        make.IsEnabled = M.Results.Count > 0;

        var format = Ui.Btn("Format…", OpenFormat, "BaseButton", tip: "Erase a USB stick: leave it blank, or make it start FreeDOS, a UEFI shell, or an ISO");
        format.Padding = new Thickness(16, 9, 16, 9);
        format.FontSize = 15;

        UIElement status;
        if (_sticks.FirstOrDefault() is { } first)
            status = Ui.H(6, Ui.Icon(G.Seal, 14, Theme.Green),
                Ui.T(_sticks.Count == 1 ? $"{first.Title} · {first.SizeText} plugged in" : $"{_sticks.Count} USB sticks plugged in", 13, wrap: false));
        else
            status = Ui.H(6, Ui.Icon(G.Usb, 14, Theme.Secondary), Ui.T("Plug in a USB stick (4 GB or more)", 13, fg: Theme.Secondary, wrap: false));

        var text = Ui.V(10,
            Ui.T("Make a BIOS flash stick", 30, FontWeights.Bold),
            Ui.T("Plug in a USB stick, pick the board and BIOS version. StickFlash builds a bootable stick with the flash tools, the vendor scripts and step-by-step instructions for the server.", 16, fg: Theme.Secondary),
            Ui.H(14, make, format, status).Pad(0, 4, 0, 0));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        text.Margin = new Thickness(22, 0, 0, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        return grid;
    }

    UIElement StickTypes()
    {
        var cards = new UniformGrid { Columns = 2, Rows = 2 };
        foreach (var mode in StickModeText.All)
        {
            var start = Ui.H(4, Ui.T("Start", 13, FontWeights.SemiBold, Theme.Accent, wrap: false), Ui.Icon(G.ArrowRight, 12, Theme.Accent));
            var bestFor = Ui.T(mode.BestFor(), 11, fg: Theme.Tertiary);
            var top = Ui.V(8, Ui.Icon(ModeGlyph(mode), 26, Theme.Accent), Ui.T(mode.Raw(), 14, FontWeights.SemiBold),
                Ui.T(mode.Summary(), 13, fg: Theme.Secondary));
            var bottom = Ui.V(8, bestFor, start);
            var dock = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            dock.Children.Add(top);
            dock.Children.Add(bottom);
            var card = Ui.ChoiceCard(false, () => M.MakeStick(mode: mode), dock, 170);
            card.IsEnabled = M.Results.Count > 0;
            card.Margin = new Thickness(mode is StickMode.Menu or StickMode.Auto ? 0 : 7, mode is StickMode.Menu or StickMode.Single ? 0 : 7,
                                        mode is StickMode.Menu or StickMode.Auto ? 7 : 0, mode is StickMode.Menu or StickMode.Single ? 7 : 0);
            cards.Children.Add(card);
        }
        return Ui.V(12, Ui.T("Pick a stick type to start", 16, FontWeights.SemiBold), cards);
    }

    UIElement HowItWorks()
    {
        UIElement Step(int n, string title, string text)
        {
            var header = Ui.H(8, Ui.NumberBadge(n, 24), Ui.T(title, 14, FontWeights.SemiBold));
            return Ui.V(6, header, Ui.T(text, 13, fg: Theme.Secondary)).Pad(0, 0, 24, 0);
        }
        var grid = new UniformGrid { Columns = 3, Rows = 1 };
        grid.Children.Add(Step(1, "Pick", "Choose the stick type, the boards and the BIOS version."));
        grid.Children.Add(Step(2, "Write", "The stick is erased, made bootable, and every file is read back and compared before it ejects."));
        grid.Children.Add(Step(3, "Flash", "At the server press the boot key (F11, or F12 on Gigabyte), pick the board, back up, flash."));
        return Ui.Card("How it works", G.Steps, Theme.Accent, grid);
    }

    UIElement AttentionCard(List<ScanResult> attention)
    {
        var list = new StackPanel();
        foreach (var r in attention)
        {
            var warnings = r.Warnings;
            var more = warnings.Count - 1;
            var line = Ui.Row(
                new UIElement?[]
                {
                    Ui.VendorTile(r.Catalog.Vendor, 22),
                    Ui.T(r.Catalog.DisplayName, 13, FontWeights.Medium, wrap: false),
                    new TextBlock
                    {
                        Text = warnings.FirstOrDefault() ?? "The BIOS image is missing", FontSize = 13, Foreground = Theme.Secondary,
                        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560,
                    },
                },
                new UIElement?[]
                {
                    more > 0 ? Ui.T($"+{more}", 11, fg: Theme.Secondary, wrap: false) : null,
                    Ui.Icon(G.Chevron, 11, Theme.Tertiary),
                }, 10);
            line.Margin = new Thickness(0, 7, 0, 7);
            var button = new Button { Content = line, Style = Ui.Style("FlatButton"), ToolTip = string.Join("\n", warnings) };
            button.Click += (_, _) => M.Select(r.Id);
            list.Children.Add(button);
            if (r != attention.Last()) list.Children.Add(Ui.Separator());
        }
        return Ui.Card("Check these before flashing", G.Warning, Theme.Orange, list);
    }

    UIElement Footer()
    {
        var path = Fs.HomeShortened(M.Root);
        var text = M.IsScanning && M.Results.Count == 0 ? $"Reading {path}…" : $"{M.Results.Count} boards from {M.Results.Select(r => r.Catalog.Vendor).Distinct().Count()} vendors in {path}";
        return Ui.H(6, Ui.Icon(G.Folder, 11, Theme.Tertiary), Ui.T(text, 11, fg: Theme.Tertiary));
    }
}
