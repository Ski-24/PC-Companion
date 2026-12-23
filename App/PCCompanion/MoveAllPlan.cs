using System.Drawing;

namespace PCCompanion;

// A handle by itself may be reused after a window closes.
internal readonly record struct AppWindow(nint Handle, uint ProcessId, uint ThreadId, string Executable);

internal sealed record MoveAllPlan(bool BringBack, List<AppWindow> Windows, int ProtectedCount,
    Dictionary<AppWindow, Rectangle> ReturnPositions)
{
    internal readonly record struct Candidate(AppWindow Window, bool OnSecondary, bool Protected);

    // Only bring back windows this session actually moved. If the only ones left
    // are protected, keep their positions but let the next batch go out.
    internal static MoveAllPlan Create(IEnumerable<Candidate> candidates,
        IReadOnlyDictionary<AppWindow, Rectangle> saved)
    {
        var outgoing = new List<AppWindow>();
        var returning = new List<AppWindow>();
        var positions = new Dictionary<AppWindow, Rectangle>();
        int protectedOutgoing = 0, protectedReturning = 0;
        foreach (var item in candidates)
        {
            if (item.OnSecondary)
            {
                if (!saved.TryGetValue(item.Window, out var original)) continue;
                positions[item.Window] = original;
                if (item.Protected) protectedReturning++;
                else returning.Add(item.Window);
            }
            else if (item.Protected) protectedOutgoing++;
            else outgoing.Add(item.Window);
        }

        return returning.Count > 0 || (protectedReturning > 0 && outgoing.Count == 0)
            ? new(true, returning, protectedReturning, positions)
            : new(false, outgoing, protectedOutgoing, positions);
    }

    internal void RecordSuccess(AppWindow window, Rectangle original)
    {
        if (BringBack) ReturnPositions.Remove(window);
        else ReturnPositions[window] = original;
    }

    // Explorer shares a process with the desktop and taskbar.
    internal static bool IsActive(AppWindow window, nint foreground, uint foregroundProcess) =>
        window.Handle == foreground ||
        (window.ProcessId == foregroundProcess && !window.Executable.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase));

    // Best effort. Windowed games may run outside the common library folders.
    private static readonly string[] GameFolders =
    [
        @"\steamapps\common\", @"\Epic Games\", @"\XboxGames\", @"\GOG Games\",
        @"\Riot Games\", @"\EA Games\", @"\Origin Games\", @"\Games\"
    ];

    internal static bool LooksLikeGame(string path, string windowClass) =>
        windowClass is "UnityWndClass" or "UnrealWindow" ||
        path.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(@"\RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(@"\Minecraft.Windows.exe", StringComparison.OrdinalIgnoreCase) ||
        GameFolders.Any(folder => path.Contains(folder, StringComparison.OrdinalIgnoreCase));

    // A captioned window may fill a smaller display after we fit its bounds.
    // Keep it eligible for the return trip, along with ordinary maximized apps.
    internal static bool IsFullScreen(Rectangle frame, Rectangle screen, bool maximized, bool hasCaption) =>
        !hasCaption && (frame == screen || (!maximized && frame.Contains(screen)));

    internal static Rectangle FitOnDisplay(Rectangle window, Rectangle source, Rectangle destination)
    {
        int width = Math.Clamp(window.Width, 1, destination.Width);
        int height = Math.Clamp(window.Height, 1, destination.Height);
        int x = Math.Clamp(window.X - source.X + destination.X, destination.Left, destination.Right - width);
        int y = Math.Clamp(window.Y - source.Y + destination.Y, destination.Top, destination.Bottom - height);
        return new Rectangle(x, y, width, height);
    }
}
