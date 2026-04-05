using System;
using NAudio.Wave;

namespace CrystalRadio.Services;

public sealed class PlaybackStateChangedEventArgs : EventArgs
{
    public PlaybackState PreviousState { get; set; }
    public PlaybackState CurrentState { get; set; }
}

public sealed class StationChangedEventArgs : EventArgs
{
    public RadioStation? PreviousStation { get; set; }
    public RadioStation? CurrentStation { get; set; }
}

public sealed class VolumeChangedEventArgs : EventArgs
{
    public float PreviousVolume { get; set; }
    public float CurrentVolume { get; set; }
}

public sealed class MetadataChangedEventArgs : EventArgs
{
    public RadioStation? Station { get; set; }
    public string CurrentTrack { get; set; } = string.Empty;
}

public sealed class ErrorEventArgs : EventArgs
{
    public string Message { get; set; } = string.Empty;
    public Exception? Exception { get; set; }
}
