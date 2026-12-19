using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>Erases a USB stick and sets it up, with the main choices Rufus has (Mac: FormatPanel).</summary>
sealed class FormatWindow : Window
{
    readonly LibraryModel M;
    readonly StickSession S = new();
    FormatOptions _o = new();
    ImageKind? _image;
    string? _imageProblem;

    /// <param name="disk">The drive in the stick's plug, picked as soon as the list shows it.</param>
    public FormatWindow(LibraryModel model, string? disk = null)
    {
        M = model;
        S.Changed += () =>
        {
            if (disk != null && S.DiskID == null && !S.IsWriting && S.DiskList.Any(d => d.Identifier == disk)) S.SelectDisk(disk);
            disk = null;
        };
        Title = "Format a USB Stick";
        Width = 660;
        Height = 700;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.WindowBg;
        Foreground = Theme.Primary;
        FontFamily = Theme.Body;
        ShowInTaskbar = false;
        S.Changed += () => Dispatcher.InvokeAsync(Render, DispatcherPriority.Background);
        Loaded += (_, _) => S.StartPolling(M.AllowDiskImages);
        Closing += OnClosing;
        Closed += (_, _) => S.StopPolling();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !S.IsWriting) { e.Handled = true; Close(); } };
        Render();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!S.IsWriting) return;
        e.Cancel = true;
        MessageBox.Show(this, "The stick is being formatted. Wait until it finishes.", "StickFlash", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void Render() => Content = S.Run switch
    {
        StickSession.Writing => Working(),
        StickSession.Formatted f => Finished(f),
        StickSession.Failed f => Failed(f.Message),
        _ => Choose(),
    };

    static readonly string[] Boots = { "Nothing, just files", "FreeDOS", "UEFI shell", "ISO or disk image…" };
    static readonly string[] DefaultNames = { "USB STICK", "FREEDOS", "UEFI SHELL" };
    bool Exact => _o.Boot == FormatBoot.Image && _image == ImageKind.Exact;
    bool NeedsTemplate => _o.Boot is FormatBoot.FreeDos or FormatBoot.UefiShell && !S.TemplateReady;

    UIElement Choose()
    {
        var page = Ui.V(14,
            Ui.T("Choose the USB stick", 16, FontWeights.SemiBold), StickParts.DiskList(S),
            Ui.T("What should be on it?", 16, FontWeights.SemiBold),
            Field("Starts", Pick(Boots, (int)_o.Boot, i => SetBoot((FormatBoot)i))),
            _o.Boot == FormatBoot.Image ? Field("Image", Ui.H(10, Ui.T(Path.GetFileName(_o.Image ?? ""), 13), Ui.Btn("Change…", ChooseImage))) : null,
            Exact ? null : Field("Partition table", Pick(_o.Schemes.Select(x => x == FormatScheme.Mbr ? "MBR" : "GPT").ToArray(), Array.IndexOf(_o.Schemes, _o.Scheme), i => Set(_o with { Scheme = _o.Schemes[i] }))),
            Exact ? null : Field("File system", Pick(_o.FileSystems.Select(Label).ToArray(), Array.IndexOf(_o.FileSystems, _o.FileSystem), i => Set(_o with { FileSystem = _o.FileSystems[i] }))),
            Exact ? null : Field("Name", NameBox()),
            Ui.T(Hint, 12, fg: Theme.Secondary),
            _imageProblem is { } p ? Ui.T(p, 13, fg: Theme.Red) : null,
            NeedsTemplate ? StickParts.TemplateCard(S, this) : null);
        page.Margin = new Thickness(22);

        var go = Ui.Btn("Erase and Format…", Confirm, "DangerButton", G.Usb);
        go.IsEnabled = S.DiskID != null && !NeedsTemplate && _imageProblem == null && !S.TemplateBuilding;
        return WithButtons(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Ui.Btn("Cancel", Close), go);
    }

    static string Label(FormatFileSystem f) => f switch { FormatFileSystem.ExFat => "exFAT", FormatFileSystem.Ntfs => "NTFS", _ => "FAT32" };

    static UIElement Field(string label, UIElement control)
    {
        var name = Ui.T(label, 13, wrap: false);
        name.Width = 120;
        name.VerticalAlignment = VerticalAlignment.Center;
        return Ui.H(0, name, control);
    }

    static ComboBox Pick(string[] items, int selected, Action<int> changed)
    {
        var box = new ComboBox { Width = 280, ItemsSource = items, SelectedIndex = selected, IsEnabled = items.Length > 1, Padding = new Thickness(8, 5, 8, 5) };
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0 && box.SelectedIndex != selected) changed(box.SelectedIndex); };
        return box;
    }

    // Typing doesn't redraw the window, so the cursor stays where it is.
    TextBox NameBox()
    {
        var box = new TextBox { Width = 280, Text = _o.Name, MaxLength = 11, CharacterCasing = CharacterCasing.Upper, Padding = new Thickness(6, 4, 6, 4) };
        box.TextChanged += (_, _) => _o = _o with { Name = box.Text };
        return box;
    }

    void Set(FormatOptions o) { _o = o; Dispatcher.InvokeAsync(Render, DispatcherPriority.Background); }

    void SetBoot(FormatBoot boot)
    {
        if (boot == FormatBoot.Image) { ChooseImage(); return; }
        (_image, _imageProblem) = (null, null);
        Change(boot, null);
    }

    void Change(FormatBoot boot, string? image)
    {
        var name = DefaultNames.Contains(_o.Name) ? boot switch { FormatBoot.FreeDos => "FREEDOS", FormatBoot.UefiShell => "UEFI SHELL", _ => "USB STICK" } : _o.Name;
        Set((_o with { Boot = boot, Image = image, Name = name }).Checked());
    }

    void ChooseImage()
    {
        var dialog = new OpenFileDialog { Title = "Choose an ISO or a disk image. It isn't changed.", Filter = "Disk images (*.iso;*.img;*.raw;*.dd;*.bin)|*.iso;*.img;*.raw;*.dd;*.bin|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true) { Set(_o); return; }
        try { (_image, _imageProblem) = (ImageFile.Inspect(dialog.FileName), null); }
        catch (Exception e) { (_image, _imageProblem) = (null, e.Message); }
        Change(FormatBoot.Image, dialog.FileName);
    }

    string Hint => _o.Boot switch
    {
        FormatBoot.FreeDos => "Starts to a DOS prompt. Needs legacy boot at the server.",
        FormatBoot.UefiShell => "Starts to the UEFI Shell> prompt. Needs UEFI boot with Secure Boot off.",
        FormatBoot.Image => Exact ? "The image is written as it is, then read back and compared." : "The ISO's files are copied to a FAT32 stick. It starts in UEFI mode only.",
        _ => _o.FileSystem == FormatFileSystem.Fat32 ? "FAT32 works everywhere but can't hold files over 4 GB." : $"{Label(_o.FileSystem)} holds big files. Servers and DOS can't start from it, and most can't read it.",
    };

    void Confirm()
    {
        if (S.DiskList.FirstOrDefault(d => d.Identifier == S.DiskID) is not { } disk) return;
        var options = _o.Checked();
        var answer = MessageBox.Show(this,
            $"Format “{disk.DisplayName}” ({disk.SizeText}, Disk {disk.Number})?\n\n{disk.ContentsText}\n\nEverything on it is erased, and this can't be undone. Windows will ask for permission (UAC).\n\nChoose Yes to erase and format it.",
            "Erase and Format", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) S.Format(options, disk, M.AllowDiskImages);
    }

    UIElement Working()
    {
        var spinner = Ui.Spinner(40);
        spinner.HorizontalAlignment = HorizontalAlignment.Center;
        return Middle(spinner, "Formatting the stick…", S.Message);
    }

    UIElement Finished(StickSession.Formatted f)
    {
        var (o, at) = (f.Report.Options, f.Report.Drive);
        var title = o.Boot switch { FormatBoot.FreeDos => "FreeDOS stick ready", FormatBoot.UefiShell => "UEFI shell stick ready", FormatBoot.Image => "The image is on the stick", _ => "Stick is blank" };
        var text = o.Boot switch
        {
            FormatBoot.FreeDos => "1. Copy your DOS tools onto it. DOS wants short names, like FLASH.EXE.\n2. At the server, pick the stick's entry WITHOUT \"UEFI\". FreeDOS needs legacy boot.\n3. If it says \"Press any key to boot from USB\", press a key. You get a C:\\> prompt.",
            FormatBoot.UefiShell => "1. Copy your .efi and .nsh files onto it.\n2. At the server, turn Secure Boot off and pick the stick's \"UEFI:\" entry.\n3. At Shell>, type fs0: to open the stick, then ls to see its files. Try fs1: if it isn't there.",
            FormatBoot.Image when f.Report.Files > 0 => $"All {f.Report.Files} files were read back and match. At the server, pick the stick's \"UEFI:\" entry (turn off Secure Boot if it won't start). This one doesn't start in legacy mode.",
            FormatBoot.Image => "At the server, pick the stick in the boot menu. If Windows offers to format the stick, choose Cancel: that's normal for some images.",
            _ => $"An empty {Label(o.FileSystem)} stick.",
        };
        var open = Ui.Btn("Open the Stick", () => LibraryModel.Reveal(at ?? ""), glyph: G.Folder);
        open.IsEnabled = at != null;
        return WithButtons(Middle(Ui.Icon(G.Seal, 56, Theme.Green), title, (at == null ? "" : $"It's at {at}\n\n") + text + "\n\nUse Safely Remove Hardware before unplugging."),
            open, Ui.Btn("Done", Close, "PrimaryButton"));
    }

    UIElement Failed(string message) => WithButtons(Middle(Ui.Icon(G.Error, 56, Theme.Red), "The stick wasn't formatted", message),
        Ui.Btn("Close", Close), Ui.Btn("Back", S.BackToStick, "PrimaryButton"));

    static UIElement Middle(FrameworkElement icon, string title, string text)
    {
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var head = Ui.T(title, 24, FontWeights.Bold);
        head.HorizontalAlignment = HorizontalAlignment.Center;
        var body = Ui.T(text, 13, fg: Theme.Secondary);
        body.MaxWidth = 520;
        body.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = Ui.V(16, icon, head, body);
        stack.VerticalAlignment = VerticalAlignment.Center;
        return stack;
    }

    static UIElement WithButtons(UIElement content, Button left, Button right)
    {
        var bar = new Border
        {
            Padding = new Thickness(22, 14, 22, 14), BorderBrush = Theme.Separator, BorderThickness = new Thickness(0, 1, 0, 0),
            Child = Ui.Row(new UIElement[] { left }, new UIElement[] { right }),
        };
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(content);
        return dock;
    }
}
