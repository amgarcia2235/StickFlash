using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>A board picked up for a closer look, and the scenes that replace the wall while a stick is made
/// (Mac: ContentView.details, BoardView and RunViews).</summary>
sealed partial class MainWindow
{
    /// <summary>The version shown on the details page when the board isn't on the stick.</summary>
    readonly Dictionary<string, string> _shownVersion = new();

    UIElement Details(ScanResult r)
    {
        var backdrop = new Border { Background = Theme.Solid(Color.FromArgb(153, 0, 0, 0)) };
        backdrop.MouseLeftButtonDown += (_, _) => CloseDetails();

        var artSide = new Grid { Width = 300, Background = Bench.MatBrush, ClipToBounds = true };
        artSide.Children.Add(new BoardArt(r.Catalog.DisplayName, turnsNarrow: false) { Margin = new Thickness(28), Effect = Bench.Shadow(28, 10, 0.5) });
        var sheet = new ScrollViewer { Content = SpecSheet(r), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.MatDeep, Focusable = false };
        var panel = new Grid();
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(sheet, 1);
        panel.Children.Add(artSide);
        panel.Children.Add(sheet);
        panel.SizeChanged += (_, e) => panel.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);

        var close = Bench.Round(G.Close, 30, Theme.Solid(Color.FromArgb(140, 0, 0, 0)), Brushes.White, CloseDetails, "Close");
        close.HorizontalAlignment = HorizontalAlignment.Left;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(12);

        var card = new Grid { MaxWidth = 1060, MaxHeight = 720, Margin = new Thickness(36) };
        card.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = Theme.MatDeep, Effect = Bench.Shadow(40, 12, 0.6) });
        card.Children.Add(panel);
        card.Children.Add(close);

        var root = new Grid();
        root.Children.Add(backdrop);
        root.Children.Add(card);
        return root;
    }

    /// <summary>A board's spec sheet (Mac: BoardView).</summary>
    UIElement SpecSheet(ScanResult r)
    {
        var catalog = r.Catalog;
        // The version on the stick wins, so the page and the stick always agree.
        var v = S.VersionOf(r.Id) ?? _shownVersion.GetValueOrDefault(r.Id);
        var e = catalog.Bios.FirstOrDefault(b => b.Version == v) ?? catalog.Bios.FirstOrDefault();

        var page = new StackPanel { Margin = new Thickness(36), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

        // Header
        var name = Bench.Selectable(catalog.DisplayName, 30, font: Theme.Mono);
        name.FontWeight = FontWeights.Bold;
        name.TextWrapping = TextWrapping.NoWrap;
        var title = Ui.V(4, name, Ui.T(catalog.Vendor.Raw(), 17, fg: Theme.Dim));
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 24) };
        if (e != null)
        {
            Button action;
            if (S.Contains(r.Id)) action = Bench.Button("Take Off Stick", () => S.Remove(r.Id));
            else
            {
                var version = e.Version;
                action = Bench.Button("Put on Stick", () => { S.Add(r, version); CloseDetails(); }, main: true);
                action.IsEnabled = !M.IsMissing(r, e) && !S.IsBusy;
            }
            action.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(action, System.Windows.Controls.Dock.Right);
            header.Children.Add(action);
        }
        header.Children.Add(title);
        page.Children.Add(header);

        if (e == null)
        {
            page.Children.Add(Bench.SpecRow("BIOS", Ui.T("No BIOS image in this folder"),
                Ui.T("Add the vendor's BIOS file, then rescan.", fg: Theme.Dim), Bench.Button("Show in File Explorer", () => LibraryModel.Reveal(r.Folder)).Left()));
            if (catalog.Bmc.FirstOrDefault() is { } b0) page.Children.Add(BmcRow(b0));
            return page;
        }

        // BIOS, with a switch between versions when the folder has more than one.
        var biosLines = new List<UIElement?>();
        if (catalog.Bios.Count > 1)
        {
            var row = new WrapPanel();
            foreach (var b in catalog.Bios)
            {
                var on = b.Version == e.Version;
                var version = b.Version;
                var pill = Bench.Button(version, () =>
                {
                    _shownVersion[r.Id] = version;
                    if (S.Contains(r.Id)) S.Add(r, version); else QueueRender();
                }, main: on);
                pill.Height = 30;
                pill.Padding = new Thickness(12, 0, 12, 0);
                pill.Margin = new Thickness(0, 0, 6, 4);
                row.Children.Add(pill);
            }
            biosLines.Add(row);
        }
        else biosLines.Add(Ui.T(e.Version, 13, FontWeights.SemiBold));
        if (e.Date != null || e.Status == ReleaseStatus.Beta)
            biosLines.Add(Ui.T(string.Join(" · ", new[] { e.Status == ReleaseStatus.Beta ? "Beta" : null, e.Date }.OfType<string>()), fg: Theme.Dim));
        if (e.Notes is { } notes) biosLines.Add(Ui.T(notes));
        page.Children.Add(Bench.SpecRow("BIOS", biosLines.ToArray()));
        page.Children.Add(Bench.SpecRow("Boots as", Ui.T(e.Boot == BootMode.Legacy ? "Legacy (FreeDOS)" : "UEFI shell")));
        if (StickCommand(catalog, e) is { } cmd)
        {
            var line = new DockPanel();
            var copy = Ui.CopyButton(cmd);
            copy.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(copy, System.Windows.Controls.Dock.Right);
            line.Children.Add(copy);
            line.Children.Add(Bench.Selectable(cmd, 13, font: Theme.Mono));
            page.Children.Add(Bench.SpecRow("Runs", line));
        }
        if (M.IsMissing(r, e))
            page.Children.Add(Bench.SpecRow("File",
                Ui.H(6, Ui.Icon(G.Error, 14, Theme.Alarm), Ui.T("The BIOS image is missing", 13, FontWeights.SemiBold, wrap: false)),
                Ui.T($"{e.Image} isn't in the folder, so this BIOS can't go on a stick.", fg: Theme.Dim),
                Bench.Button("Check Again", () => { M.CheckFiles(r); QueueRender(); }).Left()));
        if (catalog.Bmc.FirstOrDefault() is { } bmc) page.Children.Add(BmcRow(bmc));
        if (r.Warnings.Count > 0)
            page.Children.Add(Bench.SpecRow("Read first", r.Warnings.Select(w =>
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var icon = Ui.Icon(G.Warning, 13, Theme.Orange);
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, 2, 0, 0);
                var t = Ui.T(w);
                Grid.SetColumn(t, 1);
                g.Children.Add(icon);
                g.Children.Add(t);
                return (UIElement?)g;
            }).ToArray()));

        var package = Fs.Join(r.Folder, e.Path);
        var vendor = VendorSteps.Read(package, catalog.PostFlash);
        var middle = StickPlanner.NeedsBmcLogin(package)
            ? "Start the flash by hand: its script needs the BMC login, and Read first in the menu shows what to type. The backup may fail, because Supermicro says the AFU tool doesn't work on this board."
            : e.Recipe == Recipe.GigabyteUefi && StickPlanner.NeedsGigabyteTool(package, e.Script ?? "f.nsh")
            ? "Back up from the menu. The stick can't flash this board, because the download lacks Gigabyte's own flash tool. Update the BIOS from the BMC web UI with RBU/image.RBU."
            : "Back up, then flash. It's a full wipe, so saved BIOS settings are erased. Don't power off while it runs.";
        var steps = vendor.Before.Concat(new[] { $"Press {catalog.BootKey} at power-on for the boot menu, and pick {BootEntry(e.Boot)}.", middle }).Concat(vendor.After);
        page.Children.Add(Bench.SpecRow("At the server", Bench.StepList(steps),
            catalog.Recovery is { } rec ? Ui.T($"If it won't boot: {rec}", fg: Theme.Dim).Pad(0, 4, 0, 0) : null));

        page.Children.Add(new Border { Height = 1, Background = Theme.Separator });
        var edit = Bench.Button("Edit Details…", EditCatalog, tip: "Edit stickflash.json (Ctrl+E)");
        edit.IsEnabled = S.IsIdle;
        page.Children.Add(Ui.H(10, edit, Bench.Button("Show in File Explorer", () => LibraryModel.Reveal(r.Folder))).Pad(0, 16, 0, 0));
        return page;
    }

    static string BootEntry(BootMode b) => b == BootMode.Legacy ? "the entry without “UEFI” in its name" : "the entry that starts with “UEFI:” (Secure Boot off)";

    static UIElement BmcRow(BmcEntry b) =>
        Bench.SpecRow("BMC", Ui.T(b.Version, 13, FontWeights.SemiBold), Ui.T("Update it from the BMC web page.", fg: Theme.Dim));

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

    // MARK: Run scenes

    /// <summary>Shared frame for the finished scenes, printed straight on the mat.</summary>
    static UIElement RunPage(string title, string subtitle, params UIElement?[] content)
    {
        var t = Ui.T(title, 44, FontWeights.Bold);
        var stack = Ui.V(26, Ui.V(6, t, Ui.T(subtitle, 17, fg: Theme.Dim)));
        foreach (var c in content) if (c != null) { if (c is FrameworkElement fe) fe.Margin = new Thickness(0, 26, 0, 0); stack.Children.Add(c); }
        stack.Margin = new Thickness(56, 40, 56, 40);
        stack.MaxWidth = 1000;
        stack.HorizontalAlignment = HorizontalAlignment.Left;
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }

    UIElement WritingView()
    {
        var percent = new TextBlock
        {
            Text = $"{(int)Math.Round(S.Progress * 100)}%", FontFamily = Theme.Mono, FontSize = 150, FontWeight = FontWeights.Bold,
            Foreground = Theme.Primary, HorizontalAlignment = HorizontalAlignment.Center,
        };
        var big = new Viewbox { Child = percent, StretchDirection = StretchDirection.DownOnly, MaxHeight = 200 };
        string title;
        if (S.IsFormat) title = new[] { "Get ready", "Format and write", "Copy files", "Read it back", "Finish" }[(int)S.Phase];
        else if (S.Mode == StickMode.Iso) title = S.Phase switch { WritePhase.Erasing => "Make the boot disk", WritePhase.Finishing => "Save the ISO", _ => S.Phase.Title() };
        else title = S.Phase.Title();
        var sub = S.IsFormat ? S.Phase == WritePhase.Erasing ? "Windows may ask for permission. A big image takes a few minutes." : "Leave the stick plugged in until this says it's ready."
            : S.Mode == StickMode.Iso ? "Every file is read back and checked before the ISO is saved."
            : S.Phase == WritePhase.Erasing ? "Usually 1 to 3 minutes. Windows may ask for permission (UAC)."
            : "Leave the stick plugged in until this says it's ready.";
        _elapsed = Ui.T("0:00", 15, fg: Theme.Dim, wrap: false);
        _elapsed.FontFamily = Theme.Mono;
        var lines = new UIElement[] { Ui.T(title, 26, FontWeights.SemiBold, wrap: false), Ui.T(sub, 17, fg: Theme.Dim, wrap: false),
                                      Ui.T(S.Message, 13, fg: Theme.Tertiary, wrap: false), _elapsed };
        foreach (FrameworkElement l in lines) l.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = Ui.V(10, big, lines[0], lines[1], lines[2], lines[3]);
        stack.VerticalAlignment = VerticalAlignment.Center;
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        return stack;
    }

    UIElement DoneView(int files, string instructions, string? iso, bool ejected)
    {
        var (steps, notes) = ServerSteps.Parse(instructions);
        var server = Ui.V(14, Ui.T("At the server", 22, FontWeights.SemiBold), Bench.StepList(steps, large: true));
        foreach (var n in notes) server.Children.Add(Ui.T(n, 13, fg: Theme.Dim).Pad(0, 14, 0, 0));
        var done = Bench.Button("Done", () => S.Clear(), main: true);
        done.IsDefault = true;
        var buttons = Ui.H(10, done,
            iso != null ? Bench.Button("Show in File Explorer", () => LibraryModel.Reveal(iso))
                        : Bench.Button("Write Another Like This", S.ToIdle),
            CopyStepsButton(instructions, "Copy Steps"));
        return RunPage(iso == null ? "Stick ready" : "ISO ready",
            $"All {files} files were read back and match. "
            + (iso != null ? $"Saved as {Path.GetFileName(iso)}." : ejected ? "You can unplug it now." : "Eject it in File Explorer before you unplug it."),
            server, buttons);
    }

    UIElement FormattedView(FormatReport report)
    {
        var o = report.Options;
        var title = o.Boot switch
        {
            FormatBoot.Nothing => "Stick is blank",
            FormatBoot.FreeDos => "FreeDOS stick ready",
            FormatBoot.UefiShell => "UEFI shell stick ready",
            _ => $"{Path.GetFileNameWithoutExtension(o.Image ?? "The image")} is on the stick",
        };
        string[] steps = o.Boot switch
        {
            FormatBoot.Nothing => Array.Empty<string>(),
            FormatBoot.FreeDos => new[] { "Copy your DOS tools onto it in File Explorer. DOS wants short names, like FLASH.EXE.",
                                          "At the server, pick the stick's entry WITHOUT \"UEFI\". FreeDOS needs legacy boot.",
                                          "If it says \"Press any key to boot from USB\", press a key. You get a C:\\> prompt." },
            FormatBoot.UefiShell => new[] { "Copy your .efi and .nsh files onto it in File Explorer.",
                                            "At the server, turn Secure Boot off and pick the stick's \"UEFI:\" entry.",
                                            "At Shell>, type fs0: to open the stick, then ls to see its files. Try fs1: if it isn't there." },
            _ => report.Files > 0
                ? new[] { "At the server, turn off Secure Boot if it won't start, and pick the stick's \"UEFI:\" entry. This one doesn't start in legacy mode." }
                : new[] { "At the server, pick the stick in the boot menu.", "If Windows offers to format the stick, choose Cancel. That's normal for some images." },
        };
        var done = Bench.Button("Done", S.ToIdle, main: true);
        done.IsDefault = true;
        var buttons = Ui.H(10, done, report.Drive is { } drive ? Bench.Button("Open in File Explorer", () => OpenFolder(drive)) : null);
        return RunPage(title,
            (report.Files > 0 ? $"All {report.Files} files were read back and match. "
                : o.FileSystem == FormatFileSystem.Fat32 || o.Boot == FormatBoot.Image ? "What was written was read back and matches. " : "")
            + "Eject it in File Explorer before you unplug it.",
            steps.Length > 0 ? Ui.V(14, Ui.T("To use it", 22, FontWeights.SemiBold), Bench.StepList(steps, large: true)) : null,
            buttons);
    }

    UIElement FailedView(string message)
    {
        var iso = S.Mode == StickMode.Iso && !S.IsFormat;
        var text = Bench.Selectable(message, 13, font: Theme.Mono);
        var box = new Border { Background = Theme.Solid(Color.FromArgb(89, 0, 0, 0)), CornerRadius = new CornerRadius(8), Padding = new Thickness(14), Child = text };
        var back = Bench.Button(iso ? "Back to the ISO" : "Back to the Stick", S.ToIdle, main: true);
        back.IsDefault = true;
        return RunPage(iso ? "The ISO wasn't saved" : S.IsFormat ? "The stick wasn't formatted" : "The stick wasn't finished",
            (iso ? "" : "Don't use it at a server. ") + "Nothing on this PC or in the firmware folder was changed.",
            box, Ui.H(10, back, CopyStepsButton(message, "Copy Message")));
    }

    static Button CopyStepsButton(string text, string title)
    {
        Button? b = null;
        b = Bench.Button(title, () =>
        {
            try { Clipboard.SetText(text); } catch { return; }
            b!.Content = "Copied";
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) => { timer.Stop(); b.Content = title; };
            timer.Start();
        });
        return b;
    }

    static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }
}

static class LayoutExtensions
{
    public static T Left<T>(this T e) where T : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Left; return e; }
}
