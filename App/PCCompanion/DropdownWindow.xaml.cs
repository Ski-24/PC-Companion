using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Point = System.Windows.Point;

namespace PCCompanion;

public partial class DropdownWindow : Window
{
    public event Action<int>? Selected;

    private static readonly SolidColorBrush C_HOVER = new(Color.FromRgb(0x2A, 0x3A, 0x4A));
    private static readonly SolidColorBrush C_BG    = new(Color.FromRgb(0x1A, 0x22, 0x2D));
    private static readonly SolidColorBrush C_SEL   = new(Color.FromRgb(0x7C, 0xFF, 0x91));
    private static readonly SolidColorBrush C_TEXT  = new(Colors.White);

    private const int RowH           = 36;
    private const int MaxVisibleRows = 6;

    // Guard against re-entrant Close() calls.
    // Set to true before invoking Selected or calling Close() so that OnDeactivated
    // (which can fire during Selected.Invoke due to WPF message processing) becomes a no-op.
    private bool _isClosing;

    public DropdownWindow(IList<string> items, int selectedIndex, FrameworkElement anchor)
    {
        InitializeComponent();

        int visible  = Math.Min(items.Count, MaxVisibleRows);
        Width  = anchor.ActualWidth;
        Height = visible * RowH;
        PositionAt(anchor);

        Scroll.MaxHeight = visible * RowH;

        for (int i = 0; i < items.Count; i++)
        {
            int  idx     = i;
            bool current = i == selectedIndex;

            var row = new TextBlock
            {
                Text              = items[i],
                FontFamily        = new FontFamily("Segoe UI"),
                FontSize          = 12,
                ToolTip           = items[i],
                Foreground        = current ? C_SEL : C_TEXT,
                Background        = C_BG,
                Padding           = new Thickness(12, 0, 0, 0),
                Height            = RowH,
                TextTrimming      = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor            = Cursors.Hand,
            };

            row.MouseLeftButtonDown += (_, _) =>
            {
                if (_isClosing) return;
                _isClosing = true;   // guard before Selected.Invoke — WPF may fire Deactivated inside
                Selected?.Invoke(idx);
                Close();
            };

            row.MouseEnter += (_, _) => row.Background = C_HOVER;
            row.MouseLeave += (_, _) => row.Background = C_BG;

            ItemsStack.Children.Add(row);
        }
    }

    private void PositionAt(FrameworkElement anchor)
    {
        // PointToScreen and Screen.WorkingArea use pixels. WPF window coordinates use DIPs.
        var origin = anchor.PointToScreen(new Point(0, 0));
        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point((int)origin.X, (int)origin.Y));
        var area = screen.WorkingArea;
        var toDip = PresentationSource.FromVisual(anchor)!.CompositionTarget!.TransformFromDevice;
        var work = new Rect(toDip.Transform(new Point(area.Left, area.Top)),
            toDip.Transform(new Point(area.Right, area.Bottom)));
        var top = toDip.Transform(origin);
        var bottom = toDip.Transform(anchor.PointToScreen(new Point(0, anchor.ActualHeight)));
        Width = Math.Min(Width, work.Width);
        Height = Math.Min(Height, work.Height);
        Left = Math.Clamp(top.X, work.Left, work.Right - Width);
        double below = bottom.Y + 2;
        double above = top.Y - Height - 2;
        Top = below + Height > work.Bottom && above >= work.Top
            ? above : Math.Clamp(below, work.Top, work.Bottom - Height);
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        if (_isClosing) return;
        _isClosing = true;
        Close();
    }
}
