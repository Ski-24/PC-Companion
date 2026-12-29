using Windows.Media.Control;

namespace PCCompanion.Watch;

internal static class MediaSession
{
    private static async Task<GlobalSystemMediaTransportControlsSession?> Current()
    {
        try { return (await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetCurrentSession(); }
        catch { return null; }
    }

    public static async Task<Choice[]> Choices()
    {
        try
        {
            if (await Current() is not { } session) return [];
            var info = session.GetPlaybackInfo();
            var options = info.Controls;
            var binding = session.SourceAppUserModelId;
            List<Choice> items = [];
            if (options.IsPreviousEnabled) items.Add(new("previous", "Previous", Binding: binding));
            if (info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            {
                if (options.IsPauseEnabled || options.IsPlayPauseToggleEnabled)
                    items.Add(new("pause", "Pause", Binding: binding));
            }
            else if (options.IsPlayEnabled || options.IsPlayPauseToggleEnabled)
                items.Add(new("play", "Play", Binding: binding));
            if (options.IsNextEnabled) items.Add(new("next", "Next", Binding: binding));
            if (options.IsPlaybackPositionEnabled && session.GetTimelineProperties() is { } timeline &&
                timeline.MaxSeekTime > timeline.MinSeekTime)
            {
                items.Add(new("seekBack", "Back 10 seconds", Binding: binding));
                items.Add(new("seekForward", "Forward 10 seconds", Binding: binding));
            }
            return items.ToArray();
        }
        catch { return []; }
    }

    public static async Task<bool> Apply(Choice item, Func<bool> current)
    {
        if (await Current() is not { } session || session.SourceAppUserModelId != item.Binding || !current()) return false;
        var info = session.GetPlaybackInfo();
        var options = info.Controls;
        bool playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        if (item.Id is "seekBack" or "seekForward")
        {
            if (!options.IsPlaybackPositionEnabled) return false;
            var timeline = session.GetTimelineProperties();
            if (timeline == null || timeline.MaxSeekTime <= timeline.MinSeekTime) return false;
            // Timeline position is sampled at LastUpdatedTime. Account for playback since then.
            double elapsed = playing ? Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds) : 0;
            var desired = timeline.Position.TotalSeconds + elapsed * (info.PlaybackRate ?? 1) +
                (item.Id == "seekBack" ? -10 : 10);
            var seconds = Math.Clamp(desired, timeline.MinSeekTime.TotalSeconds, timeline.MaxSeekTime.TotalSeconds);
            return current() && await session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(seconds).Ticks);
        }
        return item.Id switch
        {
            "previous" when options.IsPreviousEnabled => await session.TrySkipPreviousAsync(),
            "next" when options.IsNextEnabled => await session.TrySkipNextAsync(),
            "play" when !playing && options.IsPlayEnabled => await session.TryPlayAsync(),
            "pause" when playing && options.IsPauseEnabled => await session.TryPauseAsync(),
            "play" when !playing && options.IsPlayPauseToggleEnabled => await session.TryTogglePlayPauseAsync(),
            "pause" when playing && options.IsPlayPauseToggleEnabled => await session.TryTogglePlayPauseAsync(),
            _ => false
        };
    }
}
