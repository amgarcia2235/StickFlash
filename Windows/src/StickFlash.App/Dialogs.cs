using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>A plain message window with selectable text: the steps at the server after a stick is made,
/// or everything about one board.</summary>
static class StepsWindow
{
    public static void Show(Window owner, string title, string summary, string body, string? path = null, bool isBoard = false)
    {
        var w = new Window
        {
            Title = title, Owner = owner, Width = 600, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)), FontFamily = new FontFamily("Segoe UI"), FontSize = 12,
        };
        var page = new StackPanel { Margin = new Thickness(16) };
        page.Children.Add(new TextBlock { Text = title, FontSize = 17, Margin = new Thickness(0, 0, 0, 6) });
        if (summary.Length > 0) page.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        if (body.Length > 0)
            page.Children.Add(new TextBox
            {
                Text = body, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 460, MinHeight = 120, Padding = new Thickness(4),
            });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        Button Add(string text, Action a)
        {
            var b = new Button { Content = text, MinWidth = 86, Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0) };
            b.Click += (_, _) => a();
            buttons.Children.Add(b);
            return b;
        }
        if (body.Length > 0)
        {
            Button? copy = null;
            copy = Add(isBoard ? "Copy" : "Copy Steps", () =>
            {
                try { Clipboard.SetText(body); copy!.Content = "Copied"; } catch { }
            });
        }
        if (path != null) Add("Show in File Explorer", () => LibraryModel.Reveal(path));
        var ok = Add("OK", w.Close);
        ok.IsDefault = true;
        ok.IsCancel = true;
        page.Children.Add(buttons);
        w.Content = page;
        w.ShowDialog();
    }
}

/// <summary>Everything about one board as plain text (Mac: BoardView).</summary>
static class BoardText
{
    public static string Describe(ScanResult r, string? version, LibraryModel model)
    {
        var c = r.Catalog;
        var e = c.Bios.FirstOrDefault(b => b.Version == version) ?? c.Bios.FirstOrDefault();
        var lines = new List<string>();
        if (e == null)
        {
            lines.Add("No BIOS image in this folder. Add the vendor's BIOS file, then press F5.");
        }
        else
        {
            var extra = string.Join(", ", new[] { e.Status == ReleaseStatus.Beta ? "BETA" : null, e.Date }.OfType<string>());
            lines.Add($"BIOS        {e.Version}{(extra.Length > 0 ? $"  ({extra})" : "")}" + (c.Bios.Count > 1 ? $"   also in the folder: {string.Join(", ", c.Bios.Where(b => b != e).Select(b => b.Version))}" : ""));
            lines.Add($"Boots as    {(e.Boot == BootMode.Legacy ? "Legacy (FreeDOS)" : "UEFI shell")}");
            if (Command(c, e) is { } cmd) lines.Add($"Runs        {cmd}");
            lines.Add($"Boot menu   {c.BootKey}    Setup  {c.SetupKey}");
            if (e.Notes is { } n) lines.Add($"Notes       {n}");
            if (model.IsMissing(r, e)) lines.Add($"MISSING     {e.Image} isn't in the folder, so this BIOS can't go on a stick.");
        }
        foreach (var b in c.Bmc) lines.Add($"BMC         {b.Version}: update it from the BMC web page.");
        if (r.Warnings.Count > 0)
        {
            lines.Add("");
            lines.Add("READ FIRST");
            lines.AddRange(r.Warnings.Select(w => "  ! " + w));
        }
        if (e != null)
        {
            var package = Fs.Join(r.Folder, e.Path);
            var vendor = VendorSteps.Read(package, c.PostFlash);
            var middle = StickPlanner.NeedsBmcLogin(package)
                ? "Start the flash by hand: its script needs the BMC login, and Read first in the menu shows what to type. The backup may fail, because Supermicro says the AFU tool doesn't work on this board."
                : e.Recipe == Recipe.GigabyteUefi && StickPlanner.NeedsGigabyteTool(package, e.Script ?? "f.nsh")
                ? "Back up from the menu. The stick can't flash this board, because the download lacks Gigabyte's own flash tool. Update the BIOS from the BMC web UI with RBU/image.RBU."
                : "Back up, then flash. It's a full wipe, so saved BIOS settings are erased. Don't power off while it runs.";
            var steps = vendor.Before
                .Append($"Press {c.BootKey} at power-on for the boot menu, and pick {(e.Boot == BootMode.Legacy ? "the entry without \"UEFI\" in its name" : "the entry that starts with \"UEFI:\" (Secure Boot off)")}.")
                .Append(middle).Concat(vendor.After).ToList();
            lines.Add("");
            lines.Add("AT THE SERVER");
            for (var i = 0; i < steps.Count; i++) lines.Add($"  {i + 1}. {steps[i]}");
            if (c.Recovery is { } rec) { lines.Add(""); lines.Add($"If it won't boot: {rec}"); }
        }
        lines.Add("");
        lines.Add($"Folder      {r.Folder}");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The command as it runs on the stick: legacy images get their DOS 8.3 name there.</summary>
    static string? Command(BoardCatalog catalog, BiosEntry e)
    {
        if (e.Command is not { } cmd) return null;
        if (e.Boot == BootMode.Legacy)
        {
            var name = Fs.LastComponent(e.Image);
            cmd = cmd.Replace(name, StickNames.DosImageName(name, catalog.Board, e.Version));
        }
        return cmd;
    }
}
