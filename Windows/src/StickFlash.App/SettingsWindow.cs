using System.Windows;
using System.Windows.Controls;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>Settings: library folder, boot template, testing (Mac: SettingsView).</summary>
sealed class SettingsWindow : Window
{
    readonly LibraryModel M;
    readonly MainWindow _main;

    public SettingsWindow(LibraryModel model, MainWindow main)
    {
        M = model;
        _main = main;
        Title = "StickFlash Settings";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.WindowBg;
        Foreground = Theme.Primary;
        FontFamily = Theme.Body;
        ShowInTaskbar = false;
        Render();
    }

    void Render()
    {
        var library = Ui.Row(
            new UIElement[] { Ui.T("Folder", 13, wrap: false) },
            new UIElement[]
            {
                new TextBlock { Text = Fs.HomeShortened(M.Root), Foreground = Theme.Secondary, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center },
                Ui.Btn("Change…", () => { _main.ChooseLibrary(); Render(); }),
            });

        var exists = StickTemplate.Exists;
        var templateRows = new List<UIElement?>
        {
            Ui.Row(new UIElement[] { Ui.T("Status", 13, wrap: false) }, new UIElement[]
            {
                exists ? Ui.H(6, Ui.Icon(G.Seal, 14, Theme.Green), Ui.T("Ready", 13, fg: Theme.Green, wrap: false))
                       : Ui.H(6, Ui.Icon(G.Warning, 14, Theme.Orange), Ui.T("Not built yet: set it up next to the stick", 13, fg: Theme.Orange, wrap: false)),
            }),
        };
        if (exists)
        {
            templateRows.Add(Ui.Row(new UIElement[] { Ui.T("Location", 13, wrap: false) }, new UIElement[]
            {
                Ui.T(@"%LOCALAPPDATA%\StickFlash", 13, fg: Theme.Secondary, wrap: false),
                Ui.Btn("Show", () => LibraryModel.Reveal(StickTemplate.DefaultPath)),
            }));
            templateRows.Add(Ui.Row(new UIElement[] { Ui.T("Rebuild", 13, wrap: false) }, new UIElement[]
            {
                Ui.Btn("Delete Template", () =>
                {
                    _main.Session.ForgetTemplate();
                    Render();
                }, tip: "The stick at the bottom of the window then offers to build it again from the NY1 image."),
            }));
        }

        var allow = new CheckBox { Content = "Show disk images as stick targets", IsChecked = M.AllowDiskImages, FontSize = 13, Foreground = Theme.Primary };
        allow.Checked += (_, _) => M.AllowDiskImages = true;
        allow.Unchecked += (_, _) => M.AllowDiskImages = false;

        var close = Ui.Btn("Close", Close, "PrimaryButton");
        close.IsDefault = true;
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;

        Content = Ui.V(14,
            Ui.Card("Firmware library", G.Folder, Theme.Accent, library),
            Ui.Card("Boot template", G.Wrench, Theme.Orange, Ui.Stack(Orientation.Vertical, 10, templateRows)),
            Ui.Card("Testing", G.Disc, Theme.Secondary, Ui.V(8, allow,
                Ui.T("For trying the whole flow on an attached VHD (Disk Management → Attach VHD) instead of a real USB stick. Internal disks are never listed.", 11, fg: Theme.Secondary))),
            close).Pad(20);
    }
}
