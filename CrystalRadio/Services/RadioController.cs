using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrystalRadio.Audio;

namespace CrystalRadio.Services;

public class RadioController : IRadioService, IDisposable
{
    private readonly IAudioPlayer _audioPlayer;
    private readonly Configuration _configuration;
    private readonly IcyMetadataService _metadataService = new();
    private readonly List<RadioStation> _stations = new();
    private readonly List<RadioStation> _customStations = new();
    private readonly HashSet<string> _favoriteIds = new();
    private readonly Dictionary<string, RadioStation> _favoriteStations = new();

    private RadioStation? _currentStation;
    private PlaybackState _currentState = PlaybackState.Stopped;
    private float _volume = 0.5f;
    private CancellationTokenSource? _metadataCts;

    public RadioStation? CurrentStation => _currentStation;
    public PlaybackState CurrentState => _currentState;

    public float Volume
    {
        get => _volume;
        set
        {
            if (Math.Abs(_volume - value) < 0.0001f)
                return;

            var oldValue = _volume;
            _volume = Math.Clamp(value, 0.0f, 1.0f);
            _audioPlayer.SetVolume(_volume);

            VolumeChanged?.Invoke(this, new VolumeChangedEventArgs
            {
                OldVolume = oldValue,
                NewVolume = _volume
            });
        }
    }

    public IReadOnlyList<RadioStation> Stations => _stations.AsReadOnly();
    public IReadOnlyList<RadioStation> FavoriteStations => _favoriteStations.Values.OrderBy(s => s.Name).ToList().AsReadOnly();
    public IReadOnlyList<RadioStation> CustomStations => _customStations.AsReadOnly();

    public event EventHandler? PlaybackStateChanged;
    public event EventHandler? StationChanged;
    public event EventHandler? VolumeChanged;
    public event EventHandler? ErrorOccurred;
    public event EventHandler? MetadataChanged;

    public RadioController(IAudioPlayer audioPlayer, Configuration configuration)
    {
        _audioPlayer = audioPlayer;
        _configuration = configuration;

        foreach (var id in configuration.FavoriteStationIds)
            _favoriteIds.Add(id);

        ReloadCustomStations();
        LoadFavoriteStationsFromConfiguration();
    }

    public void Dispose()
    {
        StopMetadataReading();
    }

    public void ReloadCustomStations()
    {
        _customStations.Clear();

        foreach (var custom in _configuration.CustomStations)
        {
            if (string.IsNullOrWhiteSpace(custom.Name) || string.IsNullOrWhiteSpace(custom.StreamUrl))
                continue;

            var station = new RadioStation
            {
                Id = $"custom:{custom.Id}",
                Name = custom.Name,
                StreamUrl = custom.StreamUrl,
                Genre = custom.Genre,
                Description = custom.Description,
                WebsiteUrl = string.IsNullOrWhiteSpace(custom.WebsiteUrl) ? null : custom.WebsiteUrl,
                IsFavorite = _favoriteIds.Contains($"custom:{custom.Id}"),
                IsCustom = true,
                Source = "Custom"
            };

            _customStations.Add(station);

            if (station.IsFavorite)
                _favoriteStations[station.Id] = station;
        }
    }

    private void LoadFavoriteStationsFromConfiguration()
    {
        _favoriteStations.Clear();

        foreach (var favorite in _configuration.FavoriteStations)
        {
            if (string.IsNullOrWhiteSpace(favorite.Id) ||
                string.IsNullOrWhiteSpace(favorite.Name) ||
                string.IsNullOrWhiteSpace(favorite.StreamUrl))
            {
                continue;
            }

            _favoriteStations[favorite.Id] = new RadioStation
            {
                Id = favorite.Id,
                Name = favorite.Name,
                StreamUrl = favorite.StreamUrl,
                Genre = favorite.Genre,
                Description = favorite.Description,
                Country = favorite.Country,
                Language = favorite.Language,
                IconUrl = favorite.IconUrl,
                WebsiteUrl = favorite.WebsiteUrl,
                IsFavorite = true,
                IsCustom = favorite.IsCustom,
                Source = favorite.Source
            };
        }
    }

    private void SaveFavoriteStationsToConfiguration()
    {
        _configuration.FavoriteStationIds = _favoriteIds.OrderBy(x => x).ToList();

        _configuration.FavoriteStations = _favoriteStations.Values
            .OrderBy(x => x.Name)
            .Select(x => new FavoriteStationConfig
            {
                Id = x.Id,
                Name = x.Name,
                StreamUrl = x.StreamUrl,
                Genre = x.Genre,
                Description = x.Description,
                Country = x.Country,
                Language = x.Language,
                IconUrl = x.IconUrl,
                WebsiteUrl = x.WebsiteUrl,
                IsCustom = x.IsCustom,
                Source = x.Source
            })
            .ToList();

        _configuration.Save();
    }

    public async Task LoadStationsAsync()
    {
        ReloadCustomStations();

        try
        {
            var stationTasks = new[]
            {
            LoadStationsFromApi("/json/stations/topvote/20"),
            LoadStationsFromApi("/json/stations/bytag/jazz?limit=10"),
            LoadStationsFromApi("/json/stations/bytag/rock?limit=10"),
            LoadStationsFromApi("/json/stations/bytag/classical?limit=10"),
            LoadStationsFromApi("/json/stations/bytag/electronic?limit=10")
        };

            var stationLists = await Task.WhenAll(stationTasks);

            var apiStations = stationLists
                .SelectMany(list => list)
                .GroupBy(s => s.Id)
                .Select(g => g.First())
                .Take(100)
                .ToList();

            _stations.Clear();

            foreach (var station in _customStations)
                _stations.Add(station);

            foreach (var station in apiStations)
            {
                station.IsFavorite = _favoriteIds.Contains(station.Id);
                station.Source = "Radio Browser";
                _stations.Add(station);

                if (station.IsFavorite)
                    _favoriteStations[station.Id] = station;
            }

            RefreshFavoriteReferencesFromStations();
            SaveFavoriteStationsToConfiguration();
            SaveStationCache(apiStations);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[RadioController] Failed to load online stations. Falling back to cache.");

            var cachedStations = LoadStationCache();

            _stations.Clear();

            foreach (var station in _customStations)
                _stations.Add(station);

            foreach (var station in cachedStations)
            {
                station.IsFavorite = _favoriteIds.Contains(station.Id);
                _stations.Add(station);

                if (station.IsFavorite)
                    _favoriteStations[station.Id] = station;
            }

            RefreshFavoriteReferencesFromStations();
            SaveFavoriteStationsToConfiguration();

            if (_stations.Count == 0)
            {
                ErrorOccurred?.Invoke(this, new ErrorEventArgs
                {
                    Message = $"Failed to load stations and no cache is available: {ex.Message}",
                    Exception = ex
                });

                throw;
            }

            ErrorOccurred?.Invoke(this, new ErrorEventArgs
            {
                Message = "Online station directory unavailable. Showing cached/local stations instead.",
                Exception = ex
            });
        }
    }

    private async Task<List<RadioStation>> LoadStationsFromApi(string pathAndQuery)
    {
        var response = await GetStringWithFallbackAsync(pathAndQuery);
        return ParseStationsJson(response);
    }

    private List<RadioStation> ParseStationsJson(string json)
    {
        try
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };

            var dtoList = JsonSerializer.Deserialize<List<RadioBrowserStationDto>>(json, options) ?? new();

            return dtoList
                .Where(x => !string.IsNullOrWhiteSpace(x.stationuuid) &&
                            !string.IsNullOrWhiteSpace(x.name) &&
                            !string.IsNullOrWhiteSpace(x.url_resolved))
                .Select(x => new RadioStation
                {
                    Id = x.stationuuid ?? string.Empty,
                    Name = x.name ?? string.Empty,
                    StreamUrl = x.url_resolved ?? string.Empty,
                    Genre = x.tags ?? string.Empty,
                    Country = x.country ?? string.Empty,
                    Language = x.language ?? string.Empty,
                    IconUrl = string.IsNullOrWhiteSpace(x.favicon) ? null : x.favicon,
                    WebsiteUrl = string.IsNullOrWhiteSpace(x.homepage) ? null : x.homepage,
                    Description = string.Empty,
                    Source = "Radio Browser"
                })
                .ToList();
        }
        catch
        {
            return new List<RadioStation>();
        }
    }

    public IEnumerable<RadioStation> SearchStations(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _stations;

        var lowerQuery = query.ToLowerInvariant();

        return _stations.Where(s =>
            s.Name.ToLowerInvariant().Contains(lowerQuery) ||
            s.Genre.ToLowerInvariant().Contains(lowerQuery) ||
            s.Country.ToLowerInvariant().Contains(lowerQuery) ||
            s.Language.ToLowerInvariant().Contains(lowerQuery) ||
            s.Description.ToLowerInvariant().Contains(lowerQuery));
    }

    public async Task<List<RadioStation>> SearchStationsAsync(string query, int limit = 50)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query))
                return _stations.Take(limit).ToList();

            var localCustomResults = _customStations.Where(s =>
                    s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Genre.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

            using var httpClient = new HttpClient();
            var encodedQuery = Uri.EscapeDataString(query);
            var response = await GetStringWithFallbackAsync($"/json/stations/search?name={encodedQuery}&limit={limit}");
            var stations = ParseStationsJson(response);

            foreach (var station in stations)
            {
                station.IsFavorite = _favoriteIds.Contains(station.Id);

                if (station.IsFavorite)
                    _favoriteStations[station.Id] = station;
            }

            SaveFavoriteStationsToConfiguration();

            return localCustomResults
                .Concat(stations)
                .GroupBy(s => s.Id)
                .Select(g => g.First())
                .Take(limit)
                .ToList();
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, new ErrorEventArgs
            {
                Message = $"Search failed: {ex.Message}",
                Exception = ex
            });

            return SearchStations(query).Take(limit).ToList();
        }
    }

    public async Task PlayStationAsync(RadioStation station)
    {
        if (_currentStation?.Id == station.Id && _currentState == PlaybackState.Playing)
            return;

        try
        {
            var previousStation = _currentStation;
            SetPlaybackState(PlaybackState.Loading);
            StopMetadataReading();

            await _audioPlayer.PlayAsync(station.StreamUrl);

            _currentStation = station;
            SetPlaybackState(PlaybackState.Playing);

            StationChanged?.Invoke(this, new StationChangedEventArgs
            {
                PreviousStation = previousStation,
                CurrentStation = _currentStation
            });

            StartMetadataReading();
        }
        catch (Exception ex)
        {
            SetPlaybackState(PlaybackState.Error);
            ErrorOccurred?.Invoke(this, new ErrorEventArgs
            {
                Message = $"Failed to play station {station.Name}: {ex.Message}",
                Exception = ex
            });
        }
    }

    public void Stop()
    {
        if (_currentState == PlaybackState.Stopped)
            return;

        var previousStation = _currentStation;
        _audioPlayer.Stop();
        StopMetadataReading();
        _currentStation = null;
        SetPlaybackState(PlaybackState.Stopped);

        StationChanged?.Invoke(this, new StationChangedEventArgs
        {
            PreviousStation = previousStation,
            CurrentStation = null
        });
    }

    public void Pause()
    {
        if (_currentState != PlaybackState.Playing)
            return;

        _audioPlayer.Pause();
        StopMetadataReading();
        SetPlaybackState(PlaybackState.Paused);
    }

    public void Resume()
    {
        if (_currentState != PlaybackState.Paused)
            return;

        _audioPlayer.Resume();
        SetPlaybackState(PlaybackState.Playing);
        StartMetadataReading();
    }

    public void AddFavorite(RadioStation station)
    {
        if (_favoriteIds.Add(station.Id))
        {
            station.IsFavorite = true;
            _favoriteStations[station.Id] = station;
            SaveFavoriteStationsToConfiguration();
        }
    }

    public void RemoveFavorite(RadioStation station)
    {
        if (_favoriteIds.Remove(station.Id))
        {
            station.IsFavorite = false;
            _favoriteStations.Remove(station.Id);
            SaveFavoriteStationsToConfiguration();
        }
    }

    private void RefreshFavoriteReferencesFromStations()
    {
        foreach (var station in _stations)
        {
            if (_favoriteIds.Contains(station.Id))
            {
                station.IsFavorite = true;
                _favoriteStations[station.Id] = station;
            }
        }
    }

    private void SetPlaybackState(PlaybackState newState)
    {
        if (_currentState == newState)
            return;

        var oldState = _currentState;
        _currentState = newState;

        PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs
        {
            OldState = oldState,
            NewState = newState
        });
    }

    private void StartMetadataReading()
    {
        if (_currentStation == null)
            return;

        StopMetadataReading();
        _metadataCts = new CancellationTokenSource();
        _ = ReadMetadataLoopAsync(_metadataCts.Token);
    }

    private void StopMetadataReading()
    {
        _metadataCts?.Cancel();
        _metadataCts?.Dispose();
        _metadataCts = null;
    }

    private async Task ReadMetadataLoopAsync(CancellationToken cancellationToken)
    {
        if (_currentStation == null)
            return;

        var stationId = _currentStation.Id;

        while (!cancellationToken.IsCancellationRequested &&
               _currentStation != null &&
               _currentStation.Id == stationId &&
               (_currentState == PlaybackState.Playing || _currentState == PlaybackState.Loading))
        {
            try
            {
                Plugin.Log.Debug($"[RadioController] Attempting to read metadata for {_currentStation.Name}");

                var streamInfo = await _metadataService.GetIcyMetadataAsync(
                    _currentStation.StreamUrl,
                    10000,
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(streamInfo.StreamTitle) &&
                    _currentStation != null &&
                    _currentStation.Id == stationId)
                {
                    if (_currentStation.CurrentTrack != streamInfo.StreamTitle)
                    {
                        _currentStation.CurrentTrack = streamInfo.StreamTitle;
                        _currentStation.LastMetadataUpdate = DateTime.UtcNow;

                        Plugin.Log.Debug($"[RadioController] Updated track: {_currentStation.CurrentTrack}");

                        MetadataChanged?.Invoke(this, new MetadataChangedEventArgs
                        {
                            Station = _currentStation,
                            CurrentTrack = _currentStation.CurrentTrack,
                            UpdateTime = _currentStation.LastMetadataUpdate.Value
                        });
                    }
                }
                else
                {
                    Plugin.Log.Debug($"[RadioController] No stream title found for {_currentStation?.Name}");
                }

                await Task.Delay(30000, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (TimeoutException ex)
            {
                Plugin.Log.Debug($"[RadioController] Metadata timeout for {_currentStation?.Name}: {ex.Message}");

                try
                {
                    await Task.Delay(10000, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"[RadioController] Metadata read error for {_currentStation?.Name}: {ex.Message}");

                try
                {
                    await Task.Delay(15000, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static readonly string[] RadioBrowserHttpsServers =
{
    "https://de1.api.radio-browser.info",
    "https://nl1.api.radio-browser.info",
    "https://fr1.api.radio-browser.info"
};

    private static readonly string[] RadioBrowserHttpServers =
    {
    "http://de1.api.radio-browser.info",
    "http://nl1.api.radio-browser.info",
    "http://fr1.api.radio-browser.info"
};

    private async Task<string> GetStringWithFallbackAsync(string pathAndQuery, CancellationToken cancellationToken = default)
    {
        var urls = new List<string>();

        urls.AddRange(RadioBrowserHttpsServers.Select(baseUrl => $"{baseUrl}{pathAndQuery}"));

        if (_configuration.AllowInsecureHttpFallback)
            urls.AddRange(RadioBrowserHttpServers.Select(baseUrl => $"{baseUrl}{pathAndQuery}"));

        Exception? lastException = null;

        foreach (var url in urls)
        {
            try
            {
                using var httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(8)
                };

                using var response = await httpClient.GetAsync(url, cancellationToken);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                lastException = ex;
                Plugin.Log.Debug($"[RadioController] Station API request failed: {url} | {ex.Message}");
            }
        }

        throw lastException ?? new Exception("No Radio Browser servers were reachable.");
    }

    private void SaveStationCache(IEnumerable<RadioStation> stations)
    {
        _configuration.CachedStations = stations
            .OrderBy(x => x.Name)
            .Select(x => new FavoriteStationConfig
            {
                Id = x.Id,
                Name = x.Name,
                StreamUrl = x.StreamUrl,
                Genre = x.Genre,
                Description = x.Description,
                Country = x.Country,
                Language = x.Language,
                IconUrl = x.IconUrl,
                WebsiteUrl = x.WebsiteUrl,
                IsCustom = x.IsCustom,
                Source = x.Source
            })
            .ToList();

        _configuration.CachedStationsUpdatedUtc = DateTime.UtcNow;
        _configuration.Save();
    }

    private List<RadioStation> LoadStationCache()
    {
        return (_configuration.CachedStations ?? new List<FavoriteStationConfig>())
            .Where(x => !string.IsNullOrWhiteSpace(x.Id)
                     && !string.IsNullOrWhiteSpace(x.Name)
                     && !string.IsNullOrWhiteSpace(x.StreamUrl))
            .Select(x => new RadioStation
            {
                Id = x.Id,
                Name = x.Name,
                StreamUrl = x.StreamUrl,
                Genre = x.Genre ?? string.Empty,
                Description = x.Description ?? string.Empty,
                Country = x.Country ?? string.Empty,
                Language = x.Language ?? string.Empty,
                IconUrl = x.IconUrl,
                WebsiteUrl = x.WebsiteUrl,
                IsCustom = x.IsCustom,
                Source = string.IsNullOrWhiteSpace(x.Source) ? "Cached" : x.Source
            })
            .ToList();
    }

    private sealed class RadioBrowserStationDto
    {
        public string? stationuuid { get; set; }
        public string? name { get; set; }
        public string? url_resolved { get; set; }
        public string? tags { get; set; }
        public string? country { get; set; }
        public string? language { get; set; }
        public string? favicon { get; set; }
        public string? homepage { get; set; }
    }
}
