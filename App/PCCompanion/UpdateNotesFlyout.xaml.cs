using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Point = System.Windows.Point;

namespace PCCompanion;

public partial class UpdateNotesFlyout : Popup
{
    public event EventHandler? InstallRequested;
    public event EventHandler? GitHubRequested;

    public UpdateNotesFlyout() => InitializeComponent();

    internal void Toggle(string tag, string notes)
    {
        if (IsOpen) { IsOpen = false; return; }
        NotesTitle.Text = $"What's new in {tag}";
        NotesText.Text = notes;
        NotesScroller.ScrollToTop();
        IsOpen = true;
    }

    // The existing window hook supplies screen pixels only on mouse-down. Use the
    // flyout's own visual (it may be outside the owner) and never capture the mouse.
    // The banner handles its own click, which can arrive before or after the hook.
    internal bool HandleScreenClick(Point screenPoint)
    {
        if (!IsOpen) return false;
        if (ContainsPoint(Child)) return true;
        if (!ContainsPoint(PlacementTarget)) IsOpen = false;
        return false;

        bool ContainsPoint(UIElement? element) =>
            element is { IsVisible: true } &&
            new Rect(element.RenderSize).Contains(element.PointFromScreen(screenPoint));
    }

    internal void SetProgress(string? status)
    {
        InstallButton.IsEnabled = status is null;
        InstallButton.Content = status ?? "Update now";
    }

    private void OnInstall(object sender, RoutedEventArgs e)
    {
        if (InstallButton.IsEnabled) InstallRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnGitHub(object sender, RoutedEventArgs e) => GitHubRequested?.Invoke(this, EventArgs.Empty);
    private void OnClose(object sender, RoutedEventArgs e) => IsOpen = false;

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        IsOpen = false;
        e.Handled = true;
    }
}
