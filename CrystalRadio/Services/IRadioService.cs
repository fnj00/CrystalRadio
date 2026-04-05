using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CrystalRadio.Services;

public interface IRadioService
{
    RadioStation? CurrentStation { get; }
    PlaybackState CurrentState { get; }

    float Volume { get; set; }

    IReadOnlyList<RadioStation> Stations { get; }
    IReadOnlyList<RadioStation> FavoriteStations { get; }
    IReadOnlyList<RadioStation> CustomStations { get; }
    IReadOnlyList<RadioStation> RecentlyPlayed { get; }

    Task PlayStationAsync(RadioStation station);
    void Stop();
    void Pause();
    void Resume();

    void AddFavorite(RadioStation station);
    void RemoveFavorite(RadioStation station);

    Task LoadStationsAsync();
    IEnumerable<RadioStation> SearchStations(string query);
    Task<List<RadioStation>> SearchStationsAsync(string query, int limit = 50);
    Task<List<RadioStation>> GetStationsByCategoryAsync(string category, int limit = 30);

    void ReloadCustomStations();

    event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;
    event EventHandler<StationChangedEventArgs>? StationChanged;
    event EventHandler<VolumeChangedEventArgs>? VolumeChanged;
    event EventHandler<ErrorEventArgs>? ErrorOccurred;
    event EventHandler<MetadataChangedEventArgs>? MetadataChanged;
}
