namespace PCCompanion.Watch;

// Only these two relative player actions can be granted. The binding stays on
// the PC and is checked against the live foreground document on every tap.
internal static class VideoPlayer
{
    public static bool IsPlayerRoot(string id, string classes) =>
        id == "movie_player" || classes.Split(' ').Contains("html5-video-player");

    public static bool IsPlayerSlider(string classes) =>
        classes.Split(' ').Any(c => c is "ytp-progress-bar" or "ytp-volume-panel" or "ytp-volume-slider");

    public static bool IsVideo(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.IdnHost is "www.youtube.com" or "youtube.com" or "m.youtube.com" &&
        (url.AbsolutePath == "/watch" || url.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal) ||
         url.AbsolutePath.StartsWith("/live/", StringComparison.Ordinal) ||
         url.AbsolutePath.StartsWith("/embed/", StringComparison.Ordinal));

    public static Choice[] Choices(string? binding) => string.IsNullOrEmpty(binding) ? [] :
        [new("videoUp", "YouTube volume up", Binding: binding),
         new("videoDown", "YouTube volume down", Binding: binding)];

    public static bool Apply(Choice item, string? focused, Func<bool> current, Func<bool, bool> step) =>
        item.Id is "videoUp" or "videoDown" && !string.IsNullOrEmpty(focused) &&
        item.Binding == focused && current() && step(item.Id == "videoUp");
}
