using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace PCCompanion.Watch;

// All calls are from the HTTPS worker, never via WPF, CLI or the command pipe.
internal sealed class WindowsOutput : IOutputControl, IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _devices = new();
    private long _generation;

    private readonly Action _changed;

    public WindowsOutput(Action changed)
    {
        _changed = changed;
        _devices.RegisterEndpointNotificationCallback(this);
    }

    public Output Read()
    {
        long generation = Interlocked.Read(ref _generation);
        using var device = AudioManager.OpenDefaultOutput(_devices);
        return Snapshot(device, generation);
    }

    public bool TryApply(Output expected, AudioWrite write)
    {
        using var device = AudioManager.OpenDefaultOutput(_devices);
        if (device.ID != write.OutputId || expected != Snapshot(device, Interlocked.Read(ref _generation)))
            return false;
        using var current = AudioManager.OpenDefaultOutput(_devices);
        if (current.ID != device.ID || expected.Generation != Interlocked.Read(ref _generation)) return false;

        // Never resolve the default again for either setter. Even a switch
        // between these COM calls cannot redirect a write to another device.
        var volume = device.AudioEndpointVolume;
        if (write.Muted == true) volume.Mute = true;
        if (write.Volume is int percent) volume.MasterVolumeLevelScalar = percent / 100f;
        if (write.Muted == false) volume.Mute = false;
        return expected.Generation == Interlocked.Read(ref _generation);
    }

    private static Output Snapshot(MMDevice device, long generation)
    {
        var volume = device.AudioEndpointVolume;
        return new(device.ID, device.FriendlyName,
            (int)Math.Round(100 * volume.MasterVolumeLevelScalar, MidpointRounding.AwayFromZero),
            volume.Mute, generation);
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
    {
        // Also invalidate A → B → A even if the Watch missed both changes.
        if (flow != DataFlow.Render || role != Role.Multimedia) return;
        Interlocked.Increment(ref _generation);
        _changed();
    }

    public void OnDeviceStateChanged(string id, DeviceState state) { }
    public void OnDeviceAdded(string id) { }
    public void OnDeviceRemoved(string id) { }
    public void OnPropertyValueChanged(string id, PropertyKey key) { }

    public void Dispose()
    {
        try { _devices.UnregisterEndpointNotificationCallback(this); }
        finally { _devices.Dispose(); }
    }
}
