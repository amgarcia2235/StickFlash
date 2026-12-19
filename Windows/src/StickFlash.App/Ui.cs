using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>Colors and fonts: the Mac app's workbench. An anti-static mat in dark blue, with the yellow of
/// anti-static warning labels for the one thing to press next (Mac: Style.swift).</summary>
static class Theme
{
    public static readonly Color MatColor = Color.FromRgb(23, 64, 92);        // Mac: Color.mat (0.09, 0.25, 0.36)
    public static readonly Color MatDeepColor = Color.FromRgb(13, 38, 56);    // Mac: Color.matDeep (0.05, 0.15, 0.22)
    public static readonly Color EsdColor = Color.FromRgb(255, 204, 51);      // Mac: Color.esd (1.0, 0.80, 0.20)
    public static readonly Color AlarmColor = Color.FromRgb(255, 122, 107);   // Mac: Color.alarm (1.0, 0.48, 0.42)
    public static readonly Brush Mat = Solid(MatColor);
    public static readonly Brush MatDeep = Solid(MatDeepColor);
    public static readonly Brush Esd = Solid(EsdColor);
    public static readonly Brush Alarm = Solid(AlarmColor);
    /// <summary>Mac: Color.dim, white at 74%.</summary>
    public static readonly Brush Dim = Solid(Color.FromArgb(189, 255, 255, 255));

    public static readonly Color AccentColor = EsdColor;
    public static readonly Brush Accent = Esd;
    public static readonly Brush Primary = Solid(Colors.White);
    public static readonly Brush Secondary = Dim;
    public static readonly Brush Tertiary = Solid(Color.FromArgb(128, 255, 255, 255));
    public static readonly Brush WindowBg = MatDeep;
    public static readonly Brush SidebarBg = Mat;
    public static readonly Brush CardBg = Solid(Color.FromRgb(22, 50, 70));
    public static readonly Brush Separator = Solid(Color.FromArgb(56, 255, 255, 255));
    public static readonly Brush Green = Solid(Color.FromRgb(126, 214, 126));
    public static readonly Brush Red = Alarm;
    public static readonly Brush Orange = Solid(Color.FromRgb(255, 179, 71));
    public static readonly Brush Purple = Solid(Color.FromRgb(195, 163, 255));
    public static readonly Brush Teal = Solid(Color.FromRgb(79, 209, 197));
    public static readonly Brush Brown = Solid(Color.FromRgb(217, 160, 102));
    public static readonly Brush Indigo = Solid(Color.FromRgb(165, 180, 252));
    public static readonly Brush Yellow = Esd;

    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    public static readonly FontFamily Body = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI");

    public static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static Brush Soft(Brush brush, double opacity)
    {
        var c = ((SolidColorBrush)brush).Color;
        return Solid(Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B));
    }
}

/// <summary>Segoe Fluent / MDL2 glyphs standing in for the Mac's SF Symbols.</summary>
static class G
{
    public const string Refresh = "", Add = "", Usb = "", Check = "", Seal = "",
        Error = "", Warning = "", Folder = "", Copy = "", Info = "", Edit = "",
        Save = "", Calendar = "", Power = "", Search = "", List = "", Bolt = "",
        Shield = "", Settings = "", Terminal = "", Chip = "", Server = "", Wrench = "",
        Document = "", Spinner = "", Chevron = "", BoxOn = "", BoxOff = "",
        RadioOn = "", RadioOff = "", Flask = "", Clipboard = "", Dot = "",
        Close = "\uE711", Lifebuoy = "", Disc = "", Steps = "", ArrowRight = "";
}

/// <summary>Small view builders, one per SwiftUI component in the Mac app.</summary>
static class Ui
{
    public static TextBlock T(string text, double size = 13, FontWeight? weight = null, Brush? fg = null, bool wrap = true, FontFamily? font = null)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = fg ?? Theme.Primary,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            FontFamily = font ?? (size >= 20 ? Theme.Display : Theme.Body),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static TextBlock Icon(string glyph, double size = 14, Brush? fg = null) => new()
    {
        Text = glyph,
        FontFamily = Theme.Icons,
        FontSize = size,
        Foreground = fg ?? Theme.Secondary,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The Mac's ProgressView spinner.</summary>
    public static FrameworkElement Spinner(double size = 14)
    {
        var icon = Icon(G.Spinner, size, Theme.Secondary);
        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        var rotate = new RotateTransform();
        icon.RenderTransform = rotate;
        rotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        return icon;
    }

    public static StackPanel Stack(Orientation o, double spacing, IEnumerable<UIElement?> children)
    {
        var panel = new StackPanel { Orientation = o };
        var first = true;
        foreach (var child in children)
        {
            if (child == null) continue;
            if (!first && child is FrameworkElement fe)
            {
                var m = fe.Margin;
                fe.Margin = o == Orientation.Horizontal ? new Thickness(m.Left + spacing, m.Top, m.Right, m.Bottom)
                                                         : new Thickness(m.Left, m.Top + spacing, m.Right, m.Bottom);
            }
            panel.Children.Add(child);
            first = false;
        }
        return panel;
    }

    public static StackPanel H(double spacing, params UIElement?[] children) => Stack(Orientation.Horizontal, spacing, children);
    public static StackPanel V(double spacing, params UIElement?[] children) => Stack(Orientation.Vertical, spacing, children);

    /// <summary>Row with a stretching middle: left items, flexible gap, right items (HStack with Spacer()).</summary>
    public static DockPanel Row(IEnumerable<UIElement?> left, IEnumerable<UIElement?> right, double spacing = 8)
    {
        var dock = new DockPanel { LastChildFill = true };
        var r = Stack(Orientation.Horizontal, spacing, right);
        DockPanel.SetDock(r, Dock.Right);
        dock.Children.Add(r);
        var l = Stack(Orientation.Horizontal, spacing, left);
        dock.Children.Add(l);
        return dock;
    }

    public static Border Separator(double margin = 0) => new()
    {
        Height = 1,
        Background = Theme.Separator,
        Margin = new Thickness(0, margin, 0, margin),
    };

    public static Border Card(string? title, string? glyph, Brush? tint, UIElement content)
    {
        UIElement? header = null;
        if (title != null)
            header = H(8, glyph != null ? Icon(glyph, 15, tint ?? Theme.Secondary) : null, T(title, 14, FontWeights.SemiBold));
        return new Border
        {
            Background = Theme.CardBg,
            BorderBrush = Theme.Separator,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Child = V(12, header, content),
        };
    }

    public static Border Pill(string text, string? glyph = null, Brush? tint = null)
    {
        var t = tint ?? Theme.Secondary;
        return new Border
        {
            Background = Theme.Soft(t, 0.13),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = H(4, glyph != null ? Icon(glyph, 10, t) : null, T(text, 11, FontWeights.SemiBold, t, wrap: false)),
        };
    }

    public static Brush Tint(this BootMode b) => b == BootMode.Legacy ? Theme.Brown : Theme.Indigo;

    public static (Color Top, Color Bottom) Colors(this Vendor v) => v switch
    {
        Vendor.Supermicro => (Color.FromRgb(46, 140, 87), Color.FromRgb(26, 102, 64)),
        Vendor.AsrockRack or Vendor.Asrock => (Color.FromRgb(64, 115, 217), Color.FromRgb(38, 77, 166)),
        Vendor.Gigabyte => (Color.FromRgb(242, 140, 38), Color.FromRgb(204, 97, 20)),
        Vendor.Msi => (Color.FromRgb(217, 51, 56), Color.FromRgb(153, 26, 36)),
        _ => (Color.FromRgb(150, 150, 150), Color.FromRgb(110, 110, 110)),
    };

    public static string Initials(this Vendor v) => v switch
    {
        Vendor.Supermicro => "SM",
        Vendor.AsrockRack => "AR",
        Vendor.Asrock => "AS",
        Vendor.Gigabyte => "GB",
        Vendor.Msi => "MSI",
        _ => "?",
    };

    public static Border VendorTile(Vendor vendor, double size = 28)
    {
        var (top, bottom) = vendor.Colors();
        var initials = vendor.Initials();
        var text = T(initials, size * (initials.Length > 2 ? 0.30 : 0.38), FontWeights.Bold, Brushes.White, wrap: false);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.24),
            Background = new LinearGradientBrush(top, bottom, 90),
            Child = text,
            ToolTip = vendor.Raw(),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static Border KeyCap(string key) => new()
    {
        Background = Theme.WindowBg,
        BorderBrush = Theme.Separator,
        BorderThickness = new Thickness(1, 1, 1, 2),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = T(key, 12, FontWeights.SemiBold, wrap: false),
    };

    public static Button CopyButton(string text)
    {
        var icon = Icon(G.Copy, 13, Theme.Secondary);
        var b = new Button { Content = icon, Style = Style("FlatButton"), Padding = new Thickness(4), ToolTip = "Copy" };
        b.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); } catch { return; }
            icon.Text = G.Check;
            icon.Foreground = Theme.Green;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            timer.Tick += (_, _) => { timer.Stop(); icon.Text = G.Copy; icon.Foreground = Theme.Secondary; };
            timer.Start();
        };
        return b;
    }

    /// <summary>Monospaced value with a copy button, for commands, paths and hashes.</summary>
    public static Border CodeLine(string text)
    {
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = Theme.Mono,
            FontSize = 12.5,
            Padding = new Thickness(0),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copy = CopyButton(text);
        DockPanel.SetDock(copy, Dock.Right);
        var dock = new DockPanel();
        dock.Children.Add(copy);
        dock.Children.Add(box);
        return new Border
        {
            Background = Theme.Solid(Color.FromArgb(90, 0, 0, 0)),
            BorderBrush = Theme.Separator,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 6, 6),
            Child = dock,
        };
    }

    public static Border NumberBadge(int n, double size = 20) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = Theme.Soft(Theme.Accent, 0.15),
        VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock
        {
            Text = n.ToString(),
            FontSize = size * 0.55,
            FontWeight = FontWeights.Bold,
            Foreground = Theme.Accent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    public static UIElement NumberedStep(int n, string text)
    {
        var badge = NumberBadge(n);
        badge.Margin = new Thickness(0, 0, 10, 0);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var t = T(text);
        t.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(t, 1);
        grid.Children.Add(badge);
        grid.Children.Add(t);
        return grid;
    }

    /// <summary>Selectable card used for stick types and target disks.</summary>
    public static Button ChoiceCard(bool selected, Action action, UIElement content, double? minHeight = null)
    {
        var border = new Border
        {
            Background = selected ? Theme.Soft(Theme.Accent, 0.08) : Theme.CardBg,
            BorderBrush = selected ? Theme.Accent : Theme.Separator,
            BorderThickness = new Thickness(selected ? 2 : 1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(selected ? 13 : 14),
            Child = content,
        };
        if (minHeight is { } h) border.MinHeight = h;
        var b = new Button { Content = border, Style = Style("FlatButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        b.Click += (_, _) => action();
        return b;
    }

    public static Button Btn(string text, Action action, string style = "BaseButton", string? glyph = null, string? tip = null)
    {
        var fg = style is "PrimaryButton" or "DangerButton" ? Brushes.Black : style == "LinkButton" ? Theme.Accent : Theme.Primary;
        object content = glyph == null
            ? text
            : H(6, Icon(glyph, 13, fg), T(text, 13, style is "PrimaryButton" or "DangerButton" ? FontWeights.SemiBold : FontWeights.Normal, fg, wrap: false));
        var b = new Button { Content = content, Style = Style(style) };
        if (tip != null) b.ToolTip = tip;
        b.Click += (_, _) => action();
        return b;
    }

    public static System.Windows.Style Style(string key) => (System.Windows.Style)Application.Current.FindResource(key);

    public static TE Pad<TE>(this TE e, double l, double t, double r, double b) where TE : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }
    public static TE Pad<TE>(this TE e, double all) where TE : FrameworkElement { e.Margin = new Thickness(all); return e; }
    public static TE Tip<TE>(this TE e, string? tip) where TE : FrameworkElement { if (!string.IsNullOrEmpty(tip)) e.ToolTip = tip; return e; }

    /// <summary>The Mac's ContentUnavailableView: icon, title, description, optional actions.</summary>
    public static FrameworkElement Unavailable(string glyph, string title, string description, UIElement? actions = null)
    {
        var icon = Icon(glyph, 40, Theme.Tertiary);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var t = T(title, 18, FontWeights.SemiBold);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        var d = T(description, 13, fg: Theme.Secondary);
        d.TextAlignment = TextAlignment.Center;
        d.HorizontalAlignment = HorizontalAlignment.Center;
        d.MaxWidth = 420;
        if (actions is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = V(10, icon, t, d, actions != null ? new Border { Child = actions, Margin = new Thickness(0, 6, 0, 0) } : null);
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        stack.VerticalAlignment = VerticalAlignment.Center;
        return stack;
    }

    public static void OnRightClick(FrameworkElement e, params (string Label, Action Action)[] items)
    {
        var menu = new ContextMenu();
        foreach (var (label, action) in items)
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        e.ContextMenu = menu;
    }

    /// <summary>Placeholder text drawn over an empty TextBox.</summary>
    public static Grid WithPlaceholder(TextBox box, string placeholder, string? glyph = null)
    {
        var hint = T(placeholder, 13, fg: Theme.Tertiary, wrap: false);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(glyph != null ? 30 : 9, 0, 0, 0);
        void Update() => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update();
        Update();
        var grid = new Grid();
        if (glyph != null)
        {
            box.Padding = new Thickness(28, 5, 6, 5);
            var icon = Icon(glyph, 13, Theme.Tertiary);
            icon.Margin = new Thickness(9, 0, 0, 0);
            icon.IsHitTestVisible = false;
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            grid.Children.Add(box);
            grid.Children.Add(icon);
        }
        else grid.Children.Add(box);
        grid.Children.Add(hint);
        return grid;
    }

    public static bool Ctrl => (Keyboard.Modifiers & ModifierKeys.Control) != 0;
}
