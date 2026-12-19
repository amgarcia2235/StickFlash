using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>Every board, laid out on the mat. Typing narrows the wall, and fewer boards are drawn bigger (Mac: BoardWall).</summary>
sealed partial class MainWindow
{
    const double Gap = 18;
    const string DragFormat = "StickFlash.Board";

    /// <summary>The largest tile that shows every board without scrolling, within reason.</summary>
    (double Width, int Columns) Fit(Size size, int count)
    {
        var n = Math.Max(count, 1);
        var wide = size.Width - 64;
        int Columns(double w) => Math.Max(1, (int)((wide + Gap) / (w + Gap)));
        for (var w = 280.0; w >= 112; w -= 4)
        {
            var rows = (n + Columns(w) - 1) / Columns(w);
            if (rows * (w / 0.86 + Gap) <= size.Height - 12) return (w, Columns(w));
        }
        return (112, Columns(112));
    }

    UIElement Wall()
    {
        if (!M.LibraryExists)
            return Notice("Firmware folder not found", $"StickFlash looks for vendor folders like Supermicro in {M.Root}",
                Bench.Button("Choose Folder…", ChooseLibrary, main: true));
        if (!M.HasScanned)
            return Notice("Laying out your boards…",
                (DateTime.Now - _scanStarted).TotalSeconds > 8
                    ? "Taking longer than usual. If Windows Security blocked StickFlash from your Documents folder (Controlled folder access), allow it there."
                    : "", null);
        if (M.Results.Count == 0)
            return Notice("No boards found", "Put each board's files in a vendor folder, such as Supermicro\\X11SSL-F, then rescan.",
                Bench.Button("Rescan", Rescan, main: true));
        var shown = Shown();
        if (shown.Count == 0)
            return Notice($"No board called “{M.SearchText}”", "Try part of the name, the vendor or a BIOS version.",
                Bench.Button("Show All Boards", () => _search.Text = ""));

        var area = new Size(Math.Max(_scene.ActualWidth, 400), Math.Max(_scene.ActualHeight, 300));
        var (width, columns) = Fit(area, shown.Count);
        var marked = FirstMatch()?.Id;
        var grid = new WrapPanel { Margin = new Thickness(32 - Gap / 2, 6 - Gap / 2, 32, 6), MaxWidth = 64 + columns * (width + Gap) };
        grid.HorizontalAlignment = HorizontalAlignment.Left;
        foreach (var r in shown)
        {
            var tile = Tile(r, width, marked == r.Id);
            tile.Width = width;
            tile.Height = width / 0.86;
            tile.Margin = new Thickness(Gap / 2);
            grid.Children.Add(tile);
        }
        return new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }

    FrameworkElement Tile(ScanResult r, double tileWidth, bool marked)
    {
        var name = r.Catalog.DisplayName;
        var e = r.Catalog.Bios.FirstOrDefault();
        var blocked = M.CantUse(r);
        var size = tileWidth > 200 ? 18 : tileWidth > 150 ? 14 : 12;

        if (S.Contains(r.Id))
        {
            // Its place stays marked, so the wall doesn't reshuffle.
            var inner = new Grid();
            inner.Children.Add(Bench.Dashed(5, 0.45));
            var n = Bench.BoardName(name, size, Theme.Dim);
            n.HorizontalAlignment = HorizontalAlignment.Center;
            var on = Ui.T("On the stick", 11, fg: Theme.Dim, wrap: false);
            on.HorizontalAlignment = HorizontalAlignment.Center;
            var label = Ui.V(2, n, on);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(6);
            inner.Children.Add(label);
            inner.Background = Brushes.Transparent;
            var placeholder = Bench.Plain(inner, () => S.Remove(r.Id), "Take it off the stick");
            placeholder.IsEnabled = !S.IsBusy;
            Ui.OnRightClick(placeholder, ("Details", () => OpenDetails(r.Id)), ("Show in File Explorer", () => LibraryModel.Reveal(r.Folder)));
            return placeholder;
        }

        var face = BoardTile(r, e != null ? $"BIOS {e.Version} · {(e.Boot == BootMode.Legacy ? "Legacy" : "UEFI")}" : "No BIOS image", size, blocked, marked);
        var button = Bench.Plain(face, () => { if (blocked) OpenDetails(r.Id); else S.Add(r); },
            blocked ? "See why it can't go on a stick" : "Put on the stick");
        System.Windows.Automation.AutomationProperties.SetName(button, blocked ? $"{name}, can't go on a stick" : $"Put {name} on the stick");
        Ui.OnRightClick(button, ("Details", () => OpenDetails(r.Id)), ("Show in File Explorer", () => LibraryModel.Reveal(r.Folder)));
        if (!blocked) Draggable(button, r.Id);

        // Opens the details; a warning sign instead of the "i" when there's something to read first.
        var warn = r.Warnings.Count > 0 || M.ReadFirst.Contains(r.Id) || e?.Status == ReleaseStatus.Beta;
        var corner = Bench.Round(warn ? "!" : "i", 20, warn ? Theme.Esd : Theme.Solid(Color.FromArgb(179, 0, 0, 0)), warn ? Brushes.Black : Brushes.White,
            () => OpenDetails(r.Id), warn ? "Read before flashing" : "Details");
        if (corner.Content is Border { Child: TextBlock glyph }) { glyph.FontFamily = Theme.Body; glyph.FontWeight = FontWeights.Heavy; glyph.FontSize = 12; }
        corner.HorizontalAlignment = HorizontalAlignment.Right;
        corner.VerticalAlignment = VerticalAlignment.Top;
        corner.Margin = new Thickness(5);
        corner.Opacity = warn ? 1 : 0;

        var cell = new Grid { RenderTransformOrigin = new Point(0.5, 0.5) };
        var scale = new ScaleTransform(1, 1);
        cell.RenderTransform = scale;
        cell.Children.Add(button);
        cell.Children.Add(corner);
        cell.MouseEnter += (_, _) => { corner.Opacity = 1; if (!SystemParameters.ClientAreaAnimation) return; scale.ScaleX = scale.ScaleY = 1.03; };
        cell.MouseLeave += (_, _) => { corner.Opacity = warn ? 1 : 0; scale.ScaleX = scale.ScaleY = 1; };
        cell.IsEnabled = !S.IsBusy;
        return cell;
    }

    /// <summary>A board with its name: under it on the bench, beside it on the stick (Mac: BoardTile).</summary>
    static FrameworkElement BoardTile(ScanResult r, string detail, double nameSize, bool blocked = false, bool marked = false, bool beside = false)
    {
        var art = new BoardArt(r.Catalog.DisplayName, gray: blocked)
        {
            Opacity = blocked ? 0.55 : 1,
            Effect = Bench.Shadow(8, 3, 0.4),
            HorizontalAlignment = beside ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = beside ? VerticalAlignment.Center : VerticalAlignment.Bottom,
        };
        var artCell = new Grid();
        artCell.Children.Add(art);
        if (blocked)
        {
            artCell.Children.Add(new Border
            {
                Background = Theme.Alarm, Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = Ui.T("CAN'T USE", nameSize, FontWeights.Heavy, Brushes.Black, wrap: false),
            });
        }
        if (marked)
        {
            artCell.Children.Add(new Border
            {
                BorderBrush = Theme.Esd, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(6),
                Margin = new Thickness(-6), IsHitTestVisible = false,
            });
        }

        var name = Bench.BoardName(r.Catalog.DisplayName, nameSize);
        if (beside) { name.TextWrapping = TextWrapping.Wrap; name.MaxHeight = nameSize * 2.6; }
        var text = Ui.V(1, name, detail.Length == 0 ? null : Ui.T(detail, Math.Max(10, nameSize - 2), fg: Theme.Dim, wrap: false));

        var grid = new Grid { Background = Brushes.Transparent };
        if (beside)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(text, 1);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            text.Margin = new Thickness(0, 5, 0, 0);
            Grid.SetRow(text, 1);
        }
        grid.Children.Add(artCell);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>Boards can be dragged onto the stick as well as clicked.</summary>
    static void Draggable(Button button, string id)
    {
        Point? down = null;
        button.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(button);
        button.PreviewMouseLeftButtonUp += (_, _) => down = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (down is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(button);
            if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance * 2
                && Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
            down = null;
            button.ReleaseMouseCapture();
            DragDrop.DoDragDrop(button, new DataObject(DragFormat, id), DragDropEffects.Copy);
        };
    }
}
