using System.Windows;
using System.Windows.Controls;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>Edits a copy of the catalog; nothing is written to disk until Save Catalog (Mac: CatalogEditor).</summary>
sealed class CatalogEditorWindow : Window
{
    readonly BoardCatalog _draft;
    public BoardCatalog Result => _draft;

    public CatalogEditorWindow(BoardCatalog catalog)
    {
        _draft = catalog.Clone();
        Title = $"Edit Catalog – {catalog.DisplayName}";
        Width = 600;
        Height = 700;
        MinWidth = 560;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.WindowBg;
        Foreground = Theme.Primary;
        FontFamily = Theme.Body;
        ShowInTaskbar = false;

        var form = new StackPanel { Margin = new Thickness(20) };
        form.Children.Add(Section("Board",
            Field("Names (comma-separated)", ListField(_draft.Aliases, v => _draft.Aliases = v)),
            Field("SMBIOS board names to accept at boot", ListField(_draft.SmbiosMatch, v => _draft.SmbiosMatch = v)),
            Field("Boot menu key", Text(_draft.BootKey, v => _draft.BootKey = v)),
            Field("Setup key", Text(_draft.SetupKey, v => _draft.SetupKey = v)),
            Field("After flashing (one step per line)", Lines(_draft.PostFlash, v => _draft.PostFlash = v)),
            Field("Recovery notes", Text(_draft.Recovery ?? "", v => _draft.Recovery = Opt(v), multiline: true))));

        foreach (var entry in _draft.Bios)
        {
            var e = entry;
            var boot = Combo(Enum.GetValues<BootMode>(), e.Boot, b => b.DisplayName(), v => e.Boot = v);
            var recipe = Combo(Enum.GetValues<Recipe>(), e.Recipe, r => r.DisplayName(), v =>
            {
                e.Recipe = v;
                e.Boot = v.Boot();
                boot.SelectedIndex = Array.IndexOf(Enum.GetValues<BootMode>(), e.Boot);
            });
            form.Children.Add(Section($"BIOS {e.Version}",
                Field("Recipe", recipe),
                Field("Boot", boot),
                Field("Status", Combo(Enum.GetValues<ReleaseStatus>(), e.Status, s => s.Raw(), v => e.Status = v)),
                Field("Date (YYYY-MM-DD)", Text(e.Date ?? "", v => e.Date = Opt(v))),
                Field("Command", Text(e.Command ?? "", v => e.Command = Opt(v), mono: true)),
                Field("Vendor download page", Text(e.VendorUrl ?? "", v => e.VendorUrl = Opt(v))),
                Field("Notes", Text(e.Notes ?? "", v => e.Notes = Opt(v), multiline: true))));
        }

        var cancel = Ui.Btn("Cancel", () => { DialogResult = false; });
        cancel.IsCancel = true;
        var done = Ui.Btn("Done", () => { DialogResult = true; }, "PrimaryButton");
        done.IsDefault = true;
        var footer = Ui.Row(new UIElement[] { Ui.T("Changes are kept in the app until you press Save Catalog.", 11, fg: Theme.Secondary, wrap: false) },
                            new UIElement[] { cancel, done });
        var footerBorder = new Border { Padding = new Thickness(16), BorderBrush = Theme.Separator, BorderThickness = new Thickness(0, 1, 0, 0), Child = footer };

        var dock = new DockPanel();
        DockPanel.SetDock(footerBorder, Dock.Bottom);
        dock.Children.Add(footerBorder);
        dock.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
    }

    static string? Opt(string v) => v.Length == 0 ? null : v;

    static UIElement Section(string title, params UIElement[] fields)
    {
        var panel = Ui.Stack(Orientation.Vertical, 10, fields);
        return Ui.Card(title, null, null, panel).Pad(0, 0, 0, 14);
    }

    static UIElement Field(string label, FrameworkElement control) =>
        Ui.V(4, Ui.T(label, 12, fg: Theme.Secondary), control);

    static TextBox Text(string value, Action<string> set, bool mono = false, bool multiline = false)
    {
        var box = new TextBox { Text = value };
        if (mono) box.FontFamily = Theme.Mono;
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 48;
            box.VerticalContentAlignment = VerticalAlignment.Top;
        }
        box.TextChanged += (_, _) => set(box.Text);
        return box;
    }

    static TextBox ListField(List<string> value, Action<List<string>> set) =>
        Text(string.Join(", ", value), v => set(v.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList()));

    static TextBox Lines(List<string> value, Action<List<string>> set)
    {
        var box = Text(string.Join("\n", value), v => set(v.Split('\r', '\n').Where(s => s.Length > 0).ToList()), multiline: true);
        box.MinHeight = 70;
        return box;
    }

    static ComboBox Combo<T>(T[] values, T current, Func<T, string> label, Action<T> set)
    {
        var combo = new ComboBox();
        foreach (var v in values) combo.Items.Add(label(v));
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(values, current));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) set(values[combo.SelectedIndex]); };
        return combo;
    }
}
