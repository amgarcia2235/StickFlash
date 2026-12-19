using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>Pieces the Make Stick and Format windows share.</summary>
static class StickParts
{
    public static UIElement TemplateCard(StickSession S, Window owner)
    {
        var right = new List<UIElement?>();
        var left = new List<UIElement?>();
        if (S.TemplateBuilding)
        {
            left.Add(Ui.Spinner(14));
            left.Add(Ui.T(S.TemplateMessage ?? "Building…", 13, wrap: false));
        }
        else
        {
            if (S.TemplateMessage is { } msg) left.Add(Ui.T(msg, 13, fg: Theme.Red).Pad(0, 0, 0, 0));
            if (File.Exists(AppSettings.DefaultNY1Image))
            {
                right.Add(Ui.Btn("Choose Another Image…", () => ChooseImage(S, owner)));
                right.Add(Ui.Btn("Build from NY1-BIOS-USB.img", () => S.BuildTemplate(AppSettings.DefaultNY1Image), "PrimaryButton"));
            }
            else
            {
                right.Add(Ui.Btn("Choose NY1 Image…", () => ChooseImage(S, owner), "PrimaryButton"));
            }
        }
        var body = Ui.V(12,
            Ui.T("Sticks boot from a template made from your NY1 stick image. StickFlash copies the image and empties its board folders. The original isn't changed. (A template.img built by the Mac app also works: copy it to %LOCALAPPDATA%\\StickFlash.)", 13, fg: Theme.Secondary),
            Ui.Row(left, right));
        return Ui.Card("One-time setup: boot template", G.Wrench, Theme.Orange, body);
    }

    static void ChooseImage(StickSession S, Window owner)
    {
        var folder = Path.GetDirectoryName(AppSettings.DefaultNY1Image);
        var dialog = new OpenFileDialog
        {
            Title = "Choose the NY1 stick image (.img). StickFlash works on a copy.",
            Filter = "Disk images (*.img)|*.img|All files (*.*)|*.*",
            InitialDirectory = folder != null && Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(owner) == true) S.BuildTemplate(dialog.FileName);
    }

    public static UIElement DiskList(StickSession S)
    {
        if (S.DiskList.Count == 0)
        {
            var row = Ui.H(14, Ui.Spinner(16),
                Ui.V(2, Ui.T("Plug in a USB stick", 14, FontWeights.SemiBold),
                        Ui.T("It shows up here on its own. Internal disks are never listed.", 13, fg: Theme.Secondary)));
            row.MinHeight = 60;
            return Ui.Card(null, null, null, row);
        }
        var list = new List<UIElement>();
        foreach (var d in S.DiskList)
        {
            var selected = S.DiskID == d.Identifier;
            var detail = $"{d.SizeText} · {(d.IsVirtual ? "Disk image (testing)" : d.BusProtocol)} · Disk {d.Number}"
                         + (d.Volumes.Count == 0 ? "" : " · " + string.Join(", ", d.Volumes.Select(v => v.TrimEnd('\\'))));
            var row = Ui.Row(
                new UIElement[]
                {
                    Ui.Icon(d.IsVirtual ? G.Disc : G.Usb, 26, Theme.Accent).Pad(0, 0, 6, 0),
                    Ui.V(2, Ui.T(d.MediaName.Length == 0 ? d.Identifier : d.MediaName, 14, FontWeights.SemiBold, wrap: false),
                            Ui.T(detail, 13, fg: Theme.Secondary, wrap: false)),
                },
                new UIElement[] { Ui.Icon(selected ? G.RadioOn : G.RadioOff, 18, selected ? Theme.Accent : Theme.Tertiary) }, 14);
            var id = d.Identifier;
            list.Add(Ui.ChoiceCard(selected, () => S.SelectDisk(id), row));
        }
        return Ui.Stack(Orientation.Vertical, 10, list);
    }
}
