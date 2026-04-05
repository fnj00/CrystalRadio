using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrystalRadio.Audio;
using NAudio.Wave;

namespace CrystalRadio.Services;

public class RadioController : IRadioService, IDisposable
{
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

    private readonly IAudioPlayer _audioPlayer;
    private readonly Configuration _configuration;
    private readonly IcyMetadataService _metadataService = new();

    private readonly List<RadioStation> _stations = new();
    private readonly List<RadioStation> _customStations = new();
    private readonly List<RadioStation> _recentlyPlayed = new();
    private readonly HashSet<string> _favoriteIds = new();
    private readonly Dictionary<string, RadioStation> _favoriteStations = new();
    private readonly SemaphoreSlim _playLock = new(1, 1);

    private RadioStation? _currentStation;
    private PlaybackState _currentState = PlaybackState.Stopped;
    private float _volume = 0.5f;
    private CancellationTokenSource? _metadataCts;
    private CancellationTokenSource? _reconnectCts;
    private bool _isReconnectInProgress;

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
                PreviousVolume = oldValue,
                CurrentVolume = _volume
            });
        }
    }

    public IReadOnlyList<RadioStation> Stations => _stations;
    public IReadOnlyList<RadioStation> FavoriteStations => _favoriteStations.Values.OrderBy(x => x.Name).ToList();
    public IReadOnlyList<RadioStation> CustomStations => _customStations;
    public IReadOnlyList<RadioStation> RecentlyPlayed => _recentlyPlayed;

    public event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;
    public event EventHandler<StationChangedEventArgs>? StationChanged;
    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;
    public event EventHandler<ErrorEventArgs>? ErrorOccurred;
    public event EventHandler<MetadataChangedEventArgs>? MetadataChanged;

    public RadioController(IAudioPlayer audioPlayer, Configuration configuration)
    {
        _audioPlayer = audioPlayer;
        _configuration = configuration;

        foreach (var id in _configuration.FavoriteStationIds)
            _favoriteIds.Add(id);

        LoadFavoriteStationsFromConfiguration();
        ReloadCustomStations();
        LoadRecentStationsFromConfiguration();

        _audioPlayer.SetVolume(_volume);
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
                LoadStationsFromApi("/json/stations/bytag/electronic?limit=10"),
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
                station.Source = string.IsNullOrWhiteSpace(station.Source) ? "Radio Browser" : station.Source;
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
            _stations.Clear();

            foreach (var station in _customStations)
                _stations.Add(station);

            var cached = LoadStationCache();
            foreach (var station in cached)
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
                RaiseError($"Failed to load stations and no cache is available: {ex.Message}", ex);
                throw;
            }

            RaiseError("Online station directory unavailable. Showing cached/local stations instead.", ex);
        }
    }

    public IEnumerable<RadioStation> SearchStations(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _stations.OrderByDescending(x => x.IsFavorite).ThenBy(x => x.Name);

        var lower = query.Trim().ToLowerInvariant();

        return _stations
            .Where(s =>
                s.Name.ToLowerInvariant().Contains(lower) ||
                s.Genre.ToLowerInvariant().Contains(lower) ||
                s.Country.ToLowerInvariant().Contains(lower) ||
                s.Language.ToLowerInvariant().Contains(lower) ||
                s.Description.ToLowerInvariant().Contains(lower))
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.Name);
    }

    public async Task<List<RadioStation>> SearchStationsAsync(string query, int limit = 50)
    {
        if (string.IsNullOrWhiteSpace(query))
            return SearchStations(query).Take(limit).ToList();

        try
        {
            var encodedQuery = Uri.EscapeDataString(query.Trim());
            var json = await GetStringWithFallbackAsync($"/json/stations/search?name={encodedQuery}&limit={limit}");
            var stations = ParseStationsJson(json);

            foreach (var station in stations)
                station.IsFavorite = _favoriteIds.Contains(station.Id);

            return stations
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .Take(limit)
                .ToList();
        }
        catch (Exception ex)
        {
            RaiseError($"Error searching stations online. Showing local results instead. {ex.Message}", ex);
            return SearchStations(query).Take(limit).ToList();
        }
    }

    public async Task<List<RadioStation>> GetStationsByCategoryAsync(string category, int limit = 30)
    {
        if (string.IsNullOrWhiteSpace(category))
            return _stations.Take(limit).ToList();

        try
        {
            var encoded = Uri.EscapeDataString(category.Trim());
            var json = await GetStringWithFallbackAsync($"/json/stations/bytag/{encoded}?limit={limit}");
            var stations = ParseStationsJson(json);

            foreach (var station in stations)
                station.IsFavorite = _favoriteIds.Contains(station.Id);

            return stations
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .Take(limit)
                .ToList();
        }
        catch (Exception ex)
        {
            RaiseError($"Failed to load category '{category}'. Showing local results instead.", ex);
            return SearchStations(category).Take(limit).ToList();
        }
    }

    public async Task PlayStationAsync(RadioStation station)
    {
        await _playLock.WaitAsync();

        try
        {
            CancelReconnect();

            if (_currentStation?.Id == station.Id && _currentState == PlaybackState.Playing)
                return;

            var previousStation = _currentStation;

            SetPlaybackState(PlaybackState.Loading);
            StopMetadataReading();

            var success = await _audioPlayer.PlayAsync(station.StreamUrl);
            if (!success)
                throw new InvalidOperationException("Audio player returned false while starting playback.");

            _currentStation = station;
            _currentStation.CurrentTrack ??= string.Empty;

            AddToRecentStations(station);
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

            RaiseError($"Failed to play station {station.Name}: {ex.Message}", ex);

            if (_configuration.EnableAutoReconnect)
                _ = TryReconnectOrFailoverAsync(station, ex);
        }
        finally
        {
            _playLock.Release();
        }
    }

    public void Stop()
    {
        CancelReconnect();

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
        CancelReconnect();

        if (_currentState != PlaybackState.Playing)
            return;

        _audioPlayer.Pause();
        StopMetadataReading();
        SetPlaybackState(PlaybackState.Paused);
    }

    public void Resume()
    {
        CancelReconnect();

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

    public void ReloadCustomStations()
    {
        _customStations.Clear();

        foreach (var config in _configuration.CustomStations)
        {
            if (string.IsNullOrWhiteSpace(config.Name) || string.IsNullOrWhiteSpace(config.StreamUrl))
                continue;

            _customStations.Add(new RadioStation
            {
                Id = config.Id,
                Name = config.Name,
                StreamUrl = config.StreamUrl,
                Genre = config.Genre ?? string.Empty,
                Description = config.Description ?? string.Empty,
                WebsiteUrl = config.WebsiteUrl,
                Country = string.Empty,
                Language = string.Empty,
                IconUrl = null,
                IsCustom = true,
                Source = "Custom",
                IsFavorite = _favoriteIds.Contains(config.Id),
            });
        }
    }

    private void SetPlaybackState(PlaybackState newState)
    {
        if (_currentState == newState)
            return;

        var previousState = _currentState;
        _currentState = newState;

        PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs
        {
            PreviousState = previousState,
            CurrentState = _currentState
        });
    }

    private void StartMetadataReading()
    {
        StopMetadataReading();

        if (_currentStation == null || string.IsNullOrWhiteSpace(_currentStation.StreamUrl))
            return;

        _metadataCts = new CancellationTokenSource();
        var token = _metadataCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && _currentStation != null && _currentState == PlaybackState.Playing)
            {
                try
                {
                    var icyInfo = await _metadataService.GetIcyMetadataAsync(_currentStation.StreamUrl, cancellationToken: token);
                    var metadata = icyInfo.CurrentTrack ?? icyInfo.StreamTitle ?? string.Empty;

                    if (!string.IsNullOrWhiteSpace(metadata) && _currentStation != null)
                    {
                        if (!string.Equals(_currentStation.CurrentTrack, metadata, StringComparison.Ordinal))
                        {
                            _currentStation.CurrentTrack = metadata;
                            MetadataChanged?.Invoke(this, new MetadataChangedEventArgs
                            {
                                Station = _currentStation,
                                CurrentTrack = metadata
                            });
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    private void StopMetadataReading()
    {
        _metadataCts?.Cancel();
        _metadataCts?.Dispose();
        _metadataCts = null;
    }

    private void CancelReconnect()
    {
        _reconnectCts?.Cancel();
        _reconnectCts?.Dispose();
        _reconnectCts = null;
        _isReconnectInProgress = false;
    }

    private async Task TryReconnectOrFailoverAsync(RadioStation failedStation, Exception originalException)
    {
        if (_isReconnectInProgress)
            return;

        _isReconnectInProgress = true;
        _reconnectCts = new CancellationTokenSource();
        var token = _reconnectCts.Token;

        try
        {
            for (var attempt = 1; attempt <= Math.Max(1, _configuration.AutoReconnectAttempts); attempt++)
            {
                RaiseError($"Stream lost. Reconnecting to {failedStation.Name} ({attempt}/{_configuration.AutoReconnectAttempts})...", originalException);

                await Task.Delay(Math.Max(250, _configuration.AutoReconnectDelayMs), token);

                try
                {
                    var success = await _audioPlayer.PlayAsync(failedStation.StreamUrl);
                    if (!success)
                        continue;

                    _currentStation = failedStation;
                    SetPlaybackState(PlaybackState.Playing);
                    StartMetadataReading();

                    RaiseError($"Reconnected to {failedStation.Name}.", null);
                    return;
                }
                catch
                {
                }
            }

            if (_configuration.EnableStationFailover)
            {
                var fallback = GetFailoverStation(failedStation);
                if (fallback != null)
                {
                    RaiseError($"Could not reconnect to {failedStation.Name}. Switching to {fallback.Name}.", originalException);
                    await PlayStationAsync(fallback);
                    return;
                }
            }

            SetPlaybackState(PlaybackState.Error);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _isReconnectInProgress = false;
        }
    }

    private RadioStation? GetFailoverStation(RadioStation failedStation)
    {
        var recent = _recentlyPlayed.FirstOrDefault(x => x.Id != failedStation.Id);
        if (recent != null)
            return recent;

        var favorite = FavoriteStations.FirstOrDefault(x => x.Id != failedStation.Id);
        if (favorite != null)
            return favorite;

        return _stations.FirstOrDefault(x => x.Id != failedStation.Id);
    }

    private void LoadRecentStationsFromConfiguration()
    {
        _recentlyPlayed.Clear();

        foreach (var item in _configuration.RecentlyPlayedStations
                     .OrderByDescending(x => x.LastPlayedUtc)
                     .Take(20))
        {
            if (string.IsNullOrWhiteSpace(item.Id) ||
                string.IsNullOrWhiteSpace(item.Name) ||
                string.IsNullOrWhiteSpace(item.StreamUrl))
                continue;

            _recentlyPlayed.Add(new RadioStation
            {
                Id = item.Id,
                Name = item.Name,
                StreamUrl = item.StreamUrl,
                Genre = item.Genre,
                Description = item.Description,
                Country = item.Country,
                Language = item.Language,
                IconUrl = item.IconUrl,
                WebsiteUrl = item.WebsiteUrl,
                IsCustom = item.IsCustom,
                Source = item.Source,
                IsFavorite = _favoriteIds.Contains(item.Id),
            });
        }
    }

    private void AddToRecentStations(RadioStation station)
    {
        _recentlyPlayed.RemoveAll(x => x.Id == station.Id);

        _recentlyPlayed.Insert(0, new RadioStation
        {
            Id = station.Id,
            Name = station.Name,
            StreamUrl = station.StreamUrl,
            Genre = station.Genre,
            Description = station.Description,
            Country = station.Country,
            Language = station.Language,
            IconUrl = station.IconUrl,
            WebsiteUrl = station.WebsiteUrl,
            IsCustom = station.IsCustom,
            Source = station.Source,
            IsFavorite = station.IsFavorite,
            CurrentTrack = station.CurrentTrack
        });

        if (_recentlyPlayed.Count > 20)
            _recentlyPlayed.RemoveRange(20, _recentlyPlayed.Count - 20);

        _configuration.RecentlyPlayedStations = _recentlyPlayed.Select(x => new RecentStationConfig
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
            Source = x.Source,
            LastPlayedUtc = DateTime.UtcNow
        }).ToList();

        _configuration.Save();
    }

    private void LoadFavoriteStationsFromConfiguration()
    {
        _favoriteStations.Clear();

        foreach (var favorite in _configuration.FavoriteStations)
        {
            if (string.IsNullOrWhiteSpace(favorite.Id) ||
                string.IsNullOrWhiteSpace(favorite.Name) ||
                string.IsNullOrWhiteSpace(favorite.StreamUrl))
                continue;

            var station = new RadioStation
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
                IsCustom = favorite.IsCustom,
                Source = favorite.Source,
                IsFavorite = true,
            };

            _favoriteStations[station.Id] = station;
        }
    }

    private void RefreshFavoriteReferencesFromStations()
    {
        foreach (var station in _stations.Where(x => _favoriteIds.Contains(x.Id)))
            _favoriteStations[station.Id] = station;
    }

    private void SaveFavoriteStationsToConfiguration()
    {
        _configuration.FavoriteStationIds = _favoriteIds.ToList();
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
                Source = x.Source,
            })
            .ToList();

        _configuration.Save();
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
                Source = string.IsNullOrWhiteSpace(x.Source) ? "Cached" : x.Source,
            })
            .ToList();
    }

    private async Task<List<RadioStation>> LoadStationsFromApi(string pathAndQuery)
    {
        var json = await GetStringWithFallbackAsync(pathAndQuery);
        return ParseStationsJson(json);
    }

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

    private static List<RadioStation> ParseStationsJson(string json)
    {
        var result = new List<RadioStation>();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var id = GetString(item, "stationuuid");
            var name = GetString(item, "name");
            var streamUrl = GetString(item, "url_resolved");
            if (string.IsNullOrWhiteSpace(streamUrl))
                streamUrl = GetString(item, "url");

            if (string.IsNullOrWhiteSpace(id) ||
                string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(streamUrl))
                continue;

            result.Add(new RadioStation
            {
                Id = id,
                Name = name,
                StreamUrl = streamUrl,
                Genre = GetString(item, "tags"),
                Description = GetString(item, "codec"),
                Country = GetString(item, "country"),
                Language = GetString(item, "language"),
                IconUrl = GetString(item, "favicon"),
                WebsiteUrl = GetString(item, "homepage"),
                IsCustom = false,
                Source = "Radio Browser",
            });
        }

        return result;
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
            return string.Empty;

        if (property.ValueKind == JsonValueKind.Null)
            return string.Empty;

        return property.GetString() ?? string.Empty;
    }

    private void RaiseError(string message, Exception? exception)
    {
        ErrorOccurred?.Invoke(this, new ErrorEventArgs
        {
            Message = message,
            Exception = exception
        });
    }

    public void Dispose()
    {
        CancelReconnect();
        StopMetadataReading();
        _audioPlayer.Stop();
        _playLock.Dispose();
    }
}
