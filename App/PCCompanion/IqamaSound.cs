using System.IO;
using System.Reflection;
using NAudio.Wave;

namespace PCCompanion;

// Plays the embedded iqama alarm (LogicalName "iqama.mp3") from memory — no temp file.
// One playback at a time; a new Play() cancels any still-ringing one.
static class IqamaSound
{
    private static WaveOutEvent? _output;

    public static void Stop()
    {
        // PlaybackStopped owns disposal even when stopped early.
        var output = Interlocked.Exchange(ref _output, null);
        try { output?.Stop(); }
        catch (Exception ex) { Logger.Log($"IqamaSound.Stop: {ex.Message}"); }
    }

    // volume: 0.0 (silent) .. 1.0 (full).
    public static void Play(float volume)
    {
        Stop();
        if (volume <= 0) return;
        try
        {
            using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("iqama.mp3");
            if (res is null) { Logger.Log("IqamaSound: embedded iqama.mp3 not found."); return; }

            // Copy to a seekable MemoryStream so the reader owns the data after this method returns.
            var ms = new MemoryStream();
            res.CopyTo(ms);
            ms.Position = 0;

            var reader = new Mp3FileReader(ms);
            var output = new WaveOutEvent();
            void Release()
            {
                // The previous clip can finish after a new one has started.
                Interlocked.CompareExchange(ref _output, null, output);
                try { output.Dispose(); reader.Dispose(); ms.Dispose(); } catch { }
            }

            try
            {
                output.Init(reader);
                output.Volume = Math.Clamp(volume, 0f, 1f);
                output.PlaybackStopped += (_, _) => Release();
                _output = output;
                output.Play();
            }
            catch
            {
                Release(); // no PlaybackStopped event if the device cannot start
                throw;
            }
            Logger.Log("IqamaSound: playing iqama alarm.");
        }
        catch (Exception ex) { Logger.Log($"IqamaSound.Play: {ex.Message}"); }
    }
}
