using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The workbench pieces (Mac: BoardArt.swift and Style.swift).</summary>
static class Bench
{
    /// <summary>The anti-static mat with its printed grid: fine lines every 24 px, a bold one every fifth.</summary>
    public static Brush MatBrush { get; } = MakeMat();

    static Brush MakeMat()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Theme.Mat, null, new RectangleGeometry(new Rect(0, 0, 120, 120))));
        var fine = new Pen(Theme.Solid(Color.FromArgb(9, 255, 255, 255)), 1);
        var bold = new Pen(Theme.Solid(Color.FromArgb(20, 255, 255, 255)), 1);
        for (var i = 0; i < 5; i++)
        {
            var at = i * 24 + 0.5;
            var pen = i == 0 ? bold : fine;
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(at, 0), new Point(at, 120))));
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, at), new Point(120, at))));
        }
        group.Freeze();
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 120, 120),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 120, 120),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        brush.Freeze();
        return brush;
    }

    public static DropShadowEffect Shadow(double radius, double depth, double opacity) =>
        new() { BlurRadius = radius, ShadowDepth = depth, Direction = 270, Opacity = opacity, Color = Colors.Black };

    /// <summary>Mac: BenchButton. Yellow for the next step, quiet for everything else.</summary>
    public static Button Button(string text, Action action, bool main = false, string? tip = null)
    {
        var b = new Button
        {
            Content = text,
            Style = Ui.Style(main ? "PrimaryButton" : "BaseButton"),
            FontSize = 14,
            Height = 36,
            Padding = new Thickness(16, 0, 16, 0),
        };
        if (tip != null) b.ToolTip = tip;
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>A button with no chrome around any content (Mac: .buttonStyle(.plain)).</summary>
    public static Button Plain(UIElement content, Action action, string? tip = null)
    {
        var b = new Button
        {
            Content = content,
            Style = Ui.Style("FlatButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        if (tip != null) b.ToolTip = tip;
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>Round icon button: the board corner's "i" or "!", the close cross.</summary>
    public static Button Round(string glyph, double size, Brush fill, Brush fg, Action action, string tip)
    {
        var face = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = fill,
            Child = new TextBlock
            {
                Text = glyph, FontFamily = Theme.Icons, FontSize = size * 0.5, Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var b = Plain(face, action, tip);
        b.Width = size;
        b.Height = size;
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    /// <summary>Mac: Font.board, board names as they're printed on the board.</summary>
    public static TextBlock BoardName(string name, double size, Brush? fg = null) => new()
    {
        Text = name, FontFamily = Theme.Mono, FontSize = size, FontWeight = FontWeights.Bold,
        Foreground = fg ?? Theme.Primary, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
    };

    /// <summary>Mac: SpecRow. Label on the left, value on the right, a hairline above.</summary>
    public static UIElement SpecRow(string label, params UIElement?[] content)
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Ui.T(label, 13, fg: Theme.Secondary);
        l.VerticalAlignment = VerticalAlignment.Top;
        var body = Ui.V(6, content);
        Grid.SetColumn(body, 1);
        grid.Children.Add(l);
        grid.Children.Add(body);
        return Ui.V(0, new Border { Height = 1, Background = Theme.Separator }, grid);
    }

    /// <summary>Mac: StepList. Yellow numbers, then the step.</summary>
    public static UIElement StepList(IEnumerable<string> steps, bool large = false)
    {
        var panel = new StackPanel();
        var i = 0;
        foreach (var s in steps)
        {
            i++;
            var grid = new Grid { Margin = new Thickness(0, i == 1 ? 0 : 10, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(large ? 38 : 26) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var n = Ui.T(i.ToString(), large ? 22 : 13, FontWeights.Bold, Theme.Esd, wrap: false);
            n.VerticalAlignment = VerticalAlignment.Top;
            n.HorizontalAlignment = HorizontalAlignment.Right;
            n.Margin = new Thickness(0, 0, 10, 0);
            var t = Selectable(s, large ? 18 : 13);
            Grid.SetColumn(t, 1);
            grid.Children.Add(n);
            grid.Children.Add(t);
            panel.Children.Add(grid);
        }
        return panel;
    }

    /// <summary>Text that can be selected and copied, without a box around it (Mac: .textSelection(.enabled)).</summary>
    public static TextBox Selectable(string text, double size = 13, Brush? fg = null, FontFamily? font = null) => new()
    {
        Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        Foreground = fg ?? Theme.Primary, FontSize = size, FontFamily = font ?? (size >= 20 ? Theme.Display : Theme.Body),
        TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0), Margin = new Thickness(-2, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Top,
    };

    /// <summary>A rectangle with a dashed outline (the empty plug, a board's place while it's on the stick).</summary>
    public static Rectangle Dashed(double radius, double opacity) => new()
    {
        Stroke = Theme.Solid(Color.FromArgb((byte)(opacity * 255), 255, 255, 255)),
        StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3.3 }, RadiusX = radius, RadiusY = radius,
        IsHitTestVisible = false,
    };

    /// <summary>A rectangle with a different radius at each corner, for clipping (Mac: UnevenRoundedRectangle).</summary>
    public static Geometry Rounded(Size size, CornerRadius c)
    {
        double w = size.Width, h = size.Height;
        double tl = Math.Min(c.TopLeft, Math.Min(w, h) / 2), tr = Math.Min(c.TopRight, Math.Min(w, h) / 2);
        double br = Math.Min(c.BottomRight, Math.Min(w, h) / 2), bl = Math.Min(c.BottomLeft, Math.Min(w, h) / 2);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(tl, 0), true, true);
            ctx.LineTo(new Point(w - tr, 0), false, false);
            ctx.ArcTo(new Point(w, tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(w, h - br), false, false);
            ctx.ArcTo(new Point(w - br, h), new Size(br, br), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(bl, h), false, false);
            ctx.ArcTo(new Point(0, h - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(0, tl), false, false);
            ctx.ArcTo(new Point(tl, 0), new Size(tl, tl), 0, false, SweepDirection.Clockwise, false, false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>A motherboard drawn from its measured layout. Boards nobody has measured get a blank one (Mac: BoardArt).</summary>
sealed class BoardArt : FrameworkElement
{
    readonly BoardLayout? _layout;
    /// <summary>Lays very long, narrow boards on their side so they fit a tile.</summary>
    readonly bool _turned;
    readonly bool _gray;

    public BoardArt(string board, bool turnsNarrow = true, bool gray = false)
    {
        _layout = BoardLayout.Of(board);
        _turned = turnsNarrow && (_layout?.Ratio ?? 1) < 0.5;
        _gray = gray;
        SnapsToDevicePixels = false;
    }

    /// <summary>Width over height as drawn.</summary>
    double Aspect => _turned ? 1 / (_layout?.Ratio ?? 1) : _layout?.Ratio ?? 1;

    protected override Size MeasureOverride(Size available)
    {
        var a = Aspect;
        double w = available.Width, h = available.Height;
        if (double.IsInfinity(w) && double.IsInfinity(h)) return new Size(100 * a, 100);
        if (double.IsInfinity(w)) return new Size(h * a, h);
        if (double.IsInfinity(h)) return new Size(w, w / a);
        return w / h > a ? new Size(h * a, h) : new Size(w, w / a);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var a = Aspect;
        double W = ActualWidth, H = ActualHeight;
        if (W <= 0 || H <= 0) return;
        var fit = W / H > a ? new Size(H * a, H) : new Size(W, W / a);
        dc.PushTransform(new TranslateTransform((W - fit.Width) / 2, (H - fit.Height) / 2));
        if (_turned)
        {
            // Rotated a quarter turn to the left, as on the Mac.
            dc.PushTransform(new TranslateTransform(0, fit.Height));
            dc.PushTransform(new RotateTransform(-90));
            Draw(dc, new Size(fit.Height, fit.Width));
            dc.Pop(); dc.Pop();
        }
        else Draw(dc, fit);
        dc.Pop();
    }

    Color Paint(Color c)
    {
        if (!_gray) return c;
        var y = (byte)(0.3 * c.R + 0.59 * c.G + 0.11 * c.B);
        return Color.FromArgb(c.A, y, y, y);
    }

    Brush B(Color c) { var b = new SolidColorBrush(Paint(c)); b.Freeze(); return b; }
    static Color White(double w, double alpha = 1) => Color.FromArgb((byte)(alpha * 255), (byte)(w * 255), (byte)(w * 255), (byte)(w * 255));
    static Color Rgb(double r, double g, double b) => Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));

    static Color ColorOf(char c) => c switch
    {
        'k' => White(0.09),
        'b' => Rgb(0.16, 0.30, 0.78),
        'w' => White(0.93),
        't' => Rgb(0.06, 0.56, 0.60),
        'c' => Rgb(0.33, 0.70, 0.90),
        'o' => Rgb(0.93, 0.55, 0.14),
        'r' => Rgb(0.78, 0.14, 0.16),
        _ => White(0.74),
    };

    void Draw(DrawingContext g, Size s)
    {
        var l = _layout;
        var unit = Math.Min(s.Width, s.Height) / 100;
        var mask = l?.Mask == 'k' ? White(0.17) : l?.Mask == 'u' ? Rgb(0.08, 0.30, 0.58) : Rgb(0.07, 0.40, 0.26);
        void Fill(Rect r, Color c, double radius = 0) => g.DrawRoundedRectangle(B(c), null, r, radius * unit, radius * unit);
        Rect R(BoardLayout.Part p) => new(p.X * s.Width, p.Y * s.Height, p.W * s.Width, p.H * s.Height);

        // Ports stick out past the top edge, so the board itself starts a little lower.
        Geometry pcb = new RectangleGeometry(new Rect(0, s.Height * 0.02, s.Width, s.Height * 0.98), 1.5 * unit, 1.5 * unit);
        foreach (var p in l?.Parts ?? Array.Empty<BoardLayout.Part>())
            if (p.Kind == BoardLayout.Kind.Cutout)
                pcb = new CombinedGeometry(GeometryCombineMode.Exclude, pcb, new RectangleGeometry(R(p)));
        g.DrawGeometry(B(mask), new Pen(B(White(1, 0.28)), Math.Max(0.5, 0.5 * unit)), pcb);

        if (l == null)
        {
            var side = 26 * unit;
            Fill(new Rect((s.Width - side) / 2, (s.Height - side) / 2, side, side), White(0.10), 1.5);
            return;
        }

        foreach (var p in l.Parts)
        {
            var r = R(p);
            var c = ColorOf(p.Colors.Length > 0 ? p.Colors[0] : 's');
            var shortSide = Math.Min(r.Width, r.Height);
            switch (p.Kind)
            {
                case BoardLayout.Kind.Cutout: break;
                case BoardLayout.Kind.Memory:
                case BoardLayout.Kind.FlatMemory:
                {
                    var flat = p.Kind == BoardLayout.Kind.FlatMemory;
                    var n = p.Colors.Length;
                    var step = (flat ? r.Height : r.Width) / n;
                    for (var i = 0; i < n; i++)
                    {
                        var k = p.Colors[i];
                        var at = i * step + step * 0.14;
                        var thick = step * 0.72;
                        var slot = flat ? new Rect(r.X, r.Y + at, r.Width, thick) : new Rect(r.X + at, r.Y, thick, r.Height);
                        Fill(slot, ColorOf(k), 0.4);
                        if (k == 'k' && l.Mask == 'k') g.DrawRectangle(null, new Pen(B(White(1, 0.22)), 0.5), slot);
                        var clip = (flat ? r.Width : r.Height) * 0.035;
                        foreach (var end in new[] { 0.0, 1.0 })
                            Fill(flat ? new Rect(r.X + end * (r.Width - clip), slot.Y, clip, thick)
                                      : new Rect(slot.X, r.Y + end * (r.Height - clip), thick, clip), White(0.85));
                    }
                    break;
                }
                case BoardLayout.Kind.Socket:
                case BoardLayout.Kind.PlasticSocket:
                {
                    var metal = p.Kind == BoardLayout.Kind.Socket;
                    Fill(r, White(metal ? 0.78 : 0.12), 2);
                    Fill(Inset(r, shortSide * 0.14, shortSide * 0.16), White(metal ? 0.14 : 0.26), 1);
                    Fill(Inset(r, r.Width * 0.36, r.Height * 0.36), Rgb(0.86, 0.72, 0.38));
                    break;
                }
                case BoardLayout.Kind.Heatsink:
                {
                    var dark = p.Colors.Length > 0 && p.Colors[0] == 'k';
                    Fill(r, White(dark ? 0.07 : 0.80), 1);
                    var gap = Math.Max(3 * unit, 2);
                    var wide = r.Width > r.Height;
                    var pen = new Pen(B(dark ? White(1, 0.20) : White(0, 0.28)), Math.Max(0.5, 0.7 * unit));
                    for (var d = gap; d < (wide ? r.Width : r.Height); d += gap)
                        g.DrawLine(pen, wide ? new Point(r.X + d, r.Y) : new Point(r.X, r.Y + d),
                                        wide ? new Point(r.X + d, r.Bottom) : new Point(r.Right, r.Y + d));
                    break;
                }
                case BoardLayout.Kind.Slot:
                {
                    Fill(r, c, 0.4);
                    var groove = r.Width > r.Height ? Inset(r, r.Width * 0.04, r.Height * 0.36) : Inset(r, r.Width * 0.36, r.Height * 0.04);
                    Fill(groove, p.Colors.Length > 0 && p.Colors[0] == 'k' ? White(1, 0.30) : White(0, 0.75));
                    break;
                }
                case BoardLayout.Kind.Battery:
                {
                    var d = Math.Min(r.Width, r.Height);
                    g.DrawEllipse(B(White(0.84)), null, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), d / 2, d / 2);
                    break;
                }
                default: // ports and connectors
                    Fill(r, c, 0.5);
                    g.DrawRoundedRectangle(null, new Pen(B(p.Colors.Length > 0 && p.Colors[0] == 'k' ? White(1, 0.25) : White(0, 0.35)), 0.5), r, 0.5 * unit, 0.5 * unit);
                    break;
            }
        }
    }

    static Rect Inset(Rect r, double dx, double dy) =>
        r.Width > 2 * dx && r.Height > 2 * dy ? new Rect(r.X + dx, r.Y + dy, r.Width - 2 * dx, r.Height - 2 * dy) : r;
}
