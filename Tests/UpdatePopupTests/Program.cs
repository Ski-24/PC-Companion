using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PCCompanion;

// Exercise the real flyout in an invisible, non-activating host. No app startup,
// native input, update service, network requests, or installation.
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var banner = new Border { Width = 384, Height = 42 };
        var host = new Window
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            AllowsTransparency = true, Opacity = 0, IsHitTestVisible = false,
            Left = -10000, Top = -10000, SizeToContent = SizeToContent.WidthAndHeight,
            Content = banner
        };
        var notes = new UpdateNotesFlyout { PlacementTarget = banner };
        notes.Child.Opacity = 0;
        notes.Child.IsHitTestVisible = false;
        try
        {
            host.Show();
            var body = string.Join("\n", Enumerable.Repeat("A line of release notes", 80));
            notes.Toggle("v2.0.0", body);
            Flush();
            Check(notes.IsOpen && notes.StaysOpen && Mouse.Captured is null, "opens without mouse capture");
            Check(!notes.HandleScreenClick(Center(banner)) && notes.IsOpen, "opening click leaves notes visible");
            notes.Child.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            Flush();
            Check(notes.IsOpen, "leaving the notes does not dismiss them");
            Check(notes.NotesScroller.ScrollableHeight > 0, "long notes scroll above the footer");
            Check(notes.HandleScreenClick(Center(notes.NotesScroller)) && notes.IsOpen, "inside click keeps notes open");
            Check(notes.InstallButton.ActualHeight > 0 && notes.InstallButton.ActualWidth > 0,
                "footer is visible when notes overflow");
            Check(notes.HandleScreenClick(Center(notes.InstallButton)) && notes.IsOpen, "footer click reaches Update now");

            int requests = 0;
            notes.InstallRequested += (_, _) => { requests++; notes.SetProgress("Downloading… 20%"); };
            Click(notes.InstallButton);
            Check(requests == 1 && !notes.InstallButton.IsEnabled, "one click starts one request");
            var outside = notes.Child.PointToScreen(new Point(-20, -20));
            Check(!notes.HandleScreenClick(outside) && !notes.IsOpen, "outside click dismisses the notes");
            Flush();
            notes.Toggle("v2.0.0", body);
            Flush();
            Click(notes.InstallButton);
            Check(requests == 1 && Equals(notes.InstallButton.Content, "Downloading… 20%"),
                "reopening during a download preserves progress and prevents a duplicate");
            notes.SetProgress(null);
            Check(notes.InstallButton.IsEnabled && Equals(notes.InstallButton.Content, "Update now"),
                "failed download can be retried");
            Click(notes.CloseButton);
            Check(!notes.IsOpen, "close button dismisses the notes");
            Flush();
            notes.Toggle("v2.0.0", body);
            Flush();
            notes.InstallButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(notes.Child), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(!notes.IsOpen, "Escape in the notes dismisses them");
        }
        finally
        {
            notes.IsOpen = false;
            host.Close();
        }
    }

    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static Point Center(FrameworkElement element) =>
        element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
    }
}
